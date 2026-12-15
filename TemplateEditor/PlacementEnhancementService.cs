using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.UtilityNetwork;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Editing;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor;

internal static class PlacementEnhancementService
{
	// Candidate overlays are disposable ArcGIS resources. A monotonically
	// increasing version prevents a slow, stale update from replacing the most
	// recently requested highlight.
	private sealed class CandidateSelectionOverlay : IDisposable
	{
		private readonly MapView _view;

		private readonly bool _isSplitCandidate;

		private IDisposable _overlay;

		private int _updateVersion;

		public CandidateSelectionOverlay(MapView view, bool isSplitCandidate)
		{
			_view = view;
			_isSplitCandidate = isSplitCandidate;
		}

		public async Task UpdateAsync(FeatureCandidate candidate)
		{
			long highlight = PlacementTiming.Start();
			int updateVersion = Interlocked.Increment(ref _updateVersion);
			IDisposable nextOverlay = await QueuedTask.Run(() =>
			{
				// Skip requests overtaken while waiting for the map thread.
				if (updateVersion != Volatile.Read(ref _updateVersion) || candidate?.Geometry == null ||
					_view == null || !ReferenceEquals(_view, MapView.Active))
					return null;
				return MappingExtensions.AddOverlay(_view, candidate.Geometry, CreateSelectedCandidateSymbol(candidate.Geometry, _isSplitCandidate), -1.0);
			});
			if (updateVersion != Volatile.Read(ref _updateVersion) || !ReferenceEquals(_view, MapView.Active))
			{
				nextOverlay?.Dispose();
				return;
			}
			IDisposable previousOverlay = _overlay;
			_overlay = nextOverlay;
			previousOverlay?.Dispose();
			if (nextOverlay != null)
				PlacementTiming.Record("Hints: update selected target", highlight);
		}

		public void Dispose()
		{
			Interlocked.Increment(ref _updateVersion);
			_overlay?.Dispose();
			_overlay = null;
		}
	}

	// Placement callbacks can overlap. Serialize prompts so two modal workflows
	// cannot compete for the ArcGIS UI or apply edits to the wrong placement.
	private static readonly SemaphoreSlim EnhancementPromptGate = new SemaphoreSlim(1, 1);

	private static readonly Dictionary<string, string> FacilityIdFieldCache = new Dictionary<string, string>(StringComparer.Ordinal);

	private static readonly Dictionary<string, LayerMetadata> LayerMetadataCache = new Dictionary<string, LayerMetadata>(StringComparer.Ordinal);

	private static readonly Dictionary<string, SpatialReference> LayerSpatialReferenceCache = new Dictionary<string, SpatialReference>(StringComparer.Ordinal);

	private static readonly object CacheLock = new object();

	private static GeometryType GetFeatureLayerShapeType(FeatureLayer layer)
	{
		FeatureClass featureClass = layer?.GetFeatureClass();
		try
		{
			FeatureClassDefinition definition = featureClass?.GetDefinition();
			try
			{
				return (definition != null) ? definition.GetShapeType() : (GeometryType)0;
			}
			finally
			{
				((IDisposable)definition)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)featureClass)?.Dispose();
		}
	}

	internal static Task ClearMetadataCacheAsync()
	{
		if (QueuedTask.OnWorker)
		{
			ClearMetadataCache();
			return Task.CompletedTask;
		}
		return QueuedTask.Run((Action)ClearMetadataCache, TaskCreationOptions.None);
	}

	private static void ClearMetadataCache()
	{
		lock (CacheLock)
		{
			foreach (LayerMetadata metadata in LayerMetadataCache.Values)
			{
				foreach (Field field in metadata.Fields ?? Enumerable.Empty<Field>())
				{
					((IDisposable)field)?.Dispose();
				}
				((IDisposable)metadata.Definition)?.Dispose();
			}
			LayerMetadataCache.Clear();
			LayerSpatialReferenceCache.Clear();
			FacilityIdFieldCache.Clear();
		}
	}

	public static async Task<PlacementEnhancementResult> ApplyPostPlacementEnhancementsAsync(IReadOnlyList<PlacedFeatureContext> createdFeatures, IReadOnlyList<ExistingAssociationPair> existingAssociations = null)
	{
		PlacementEnhancementResult result = new PlacementEnhancementResult();
		if (createdFeatures == null || createdFeatures.Count == 0)
		{
			return result;
		}
		foreach (PlacedFeatureContext feature in createdFeatures)
			if (feature != null) feature.EnhancementResult = result;
		MapView map = MapView.Active;
		string tool = FrameworkApplication.CurrentTool;
		long promptGateWait = PlacementTiming.Start();
		bool enteredPromptGate = await EnhancementPromptGate.WaitAsync(TimeSpan.FromSeconds(30.0));
		PlacementTiming.Record(enteredPromptGate ? "Targets: wait for previous prompt" : "Targets: prompt wait timed out", promptGateWait);
		if (enteredPromptGate)
		{
			try
			{
				HashSet<string> processedSplitPointKeys = new HashSet<string>(StringComparer.Ordinal);
				foreach (PlacedFeatureContext createdFeature in createdFeatures)
				{
					if (!ReferenceEquals(MapView.Active, map) || FrameworkApplication.CurrentTool != tool)
					{
						return result;
					}
					if (createdFeature?.Layer != null && createdFeature.Geometry != null && createdFeature.ObjectID > 0 && createdFeature.AllowPlacementEnhancements)
					{
						await RunEnhancementStepAsync("line split", () => TryPromptForLineSplitAsync(createdFeature, createdFeatures, processedSplitPointKeys), result);
						await WaitForEnhancementSettleAsync();
						if (!ReferenceEquals(MapView.Active, map) || FrameworkApplication.CurrentTool != tool)
						{
							return result;
						}
						await RunEnhancementStepAsync("association", () => TryPromptForAssociationsAsync(createdFeature, createdFeatures, existingAssociations), result);
						await WaitForEnhancementSettleAsync();
					}
				}
				return result;
			}
			finally
			{
				EnhancementPromptGate.Release();
			}
		}
		result.RecordFailure();
		await ShowMessageBoxAsync("Another placement prompt is open.\n\nFinish it, then check the new feature for missed splits or associations.", "Template Editor", MessageBoxButton.OK);
		return result;
	}

	private static async Task RunEnhancementStepAsync(string stepName, Func<Task> action, PlacementEnhancementResult result)
	{
		try
		{
			await action();
		}
		catch (Exception ex)
		{
			result.RecordFailure();
			LogService.LogException("Automatic " + stepName + " step failed.", ex);
			TemplateEditorSettings settings = AddinConfiguration.Settings;
			if (settings != null && !settings.ShowAutomaticStepDiagnostics)
			{
				return;
			}
			await ShowMessageBoxAsync($"Could not complete the automatic {stepName}.\n\n{ex.Message}\n\nPlacement continues.", "Automatic Step Failed", MessageBoxButton.OK);
		}
	}

	private static async Task WaitForEnhancementSettleAsync()
	{
		await ((DispatcherObject)Application.Current).Dispatcher.InvokeAsync((Action)delegate
		{
		});
	}

	private static async Task TryPromptForLineSplitAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, HashSet<string> processedSplitPointKeys)
	{
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		if (settings == null || !settings.EnableLineSplitPrompts || string.Equals(settings.SplitPromptMode, "Never", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		string groupName = createdFeature.Template?.GroupLayer?.ToUpperInvariant();
		GeometryType createdShapeType = await QueuedTask.Run<GeometryType>((Func<GeometryType>)delegate
		{
			return GetFeatureLayerShapeType(createdFeature.Layer);
		}, TaskCreationOptions.None);
		if (GeometryTypeHelper.IsPoint(createdShapeType))
		{
			if (settings.EnablePointPlacementSplitPrompt && settings.SplitPointPlacementGroups.Contains(groupName))
			{
				MapPoint splitAnchor = createdFeature.SplitPointOverride ?? createdFeature.Geometry as MapPoint;
				if (splitAnchor != null)
				{
					await TryPromptForSingleSplitPointAsync(createdFeature, featuresCreatedByOperation, processedSplitPointKeys, splitAnchor, "Split at the original insert point?");
				}
			}
		}
		else
		{
			if (!GeometryTypeHelper.IsPolyline(createdShapeType))
			{
				return;
			}
			if (!settings.EnableLineEndpointSplitPrompt || !settings.SplitLinePlacementGroups.Contains(groupName))
			{
				return;
			}
			Geometry geometry = createdFeature.Geometry;
			Polyline polyline = (Polyline)(object)((geometry is Polyline) ? geometry : null);
			if (polyline == null || ((Geometry)polyline).PointCount < 2)
			{
				return;
			}
			List<string> availableOptions = new List<string>();
			MapPoint startPoint = ((IEnumerable<MapPoint>)((Multipart)polyline).Points).First();
			MapPoint endPoint = ((IEnumerable<MapPoint>)((Multipart)polyline).Points).Last();
			List<FeatureCandidate> list = ((!settings.EnableSplitAtLineStartPoint || (settings.SuppressDuplicateSplitPrompts && WasSplitPointProcessed(processedSplitPointKeys, startPoint))) ? new List<FeatureCandidate>() : (await FindSplitCandidatesAsync(createdFeature, featuresCreatedByOperation, startPoint)));
			List<FeatureCandidate> startCandidates = list;
			List<FeatureCandidate> list2 = ((!settings.EnableSplitAtLineEndPoint || (settings.SuppressDuplicateSplitPrompts && WasSplitPointProcessed(processedSplitPointKeys, endPoint))) ? new List<FeatureCandidate>() : (await FindSplitCandidatesAsync(createdFeature, featuresCreatedByOperation, endPoint)));
			List<FeatureCandidate> endCandidates = list2;
			bool hasStartCandidate = startCandidates.Count > 0;
			bool hasEndCandidate = endCandidates.Count > 0;
			if (hasStartCandidate)
			{
				availableOptions.Add("Start");
			}
			if (hasEndCandidate)
			{
				availableOptions.Add("End");
			}
			if (availableOptions.Count == 0)
			{
				return;
			}
			if (availableOptions.Count == 1)
			{
				if (hasStartCandidate)
				{
					await TryPromptForSingleSplitPointAsync(createdFeature, featuresCreatedByOperation, processedSplitPointKeys, startPoint, "Split at the start point?", startCandidates);
				}
				else
				{
					await TryPromptForSingleSplitPointAsync(createdFeature, featuresCreatedByOperation, processedSplitPointKeys, endPoint, "Split at the end point?", endCandidates);
				}
				return;
			}
			bool splitAtStart;
			bool splitAtEnd;
			if (PlacementMapPrompt.UseMap && MapView.Active is MapView map)
			{
				(splitAtStart, splitAtEnd) = await PlacementMapPrompt.ChooseSplitAsync(map, hasStartCandidate, hasEndCandidate);
			}
			else
			{
				var dialog = await ShowDialogAsync(() => new LineSplitChoiceDialog(availableOptions));
				splitAtStart = dialog.Accepted && dialog.SplitAtStart;
				splitAtEnd = dialog.Accepted && dialog.SplitAtEnd;
			}
			if (splitAtStart || splitAtEnd)
			{
				if (splitAtStart)
				{
					await TryPromptForSingleSplitPointAsync(createdFeature, featuresCreatedByOperation, processedSplitPointKeys, startPoint, "Split at the start point?", startCandidates);
				}
				if (splitAtEnd)
				{
					await TryPromptForSingleSplitPointAsync(createdFeature, featuresCreatedByOperation, processedSplitPointKeys, endPoint, "Split at the end point?", endCandidates);
				}
			}
		}
	}

	private static async Task TryPromptForSingleSplitPointAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, HashSet<string> processedSplitPointKeys, MapPoint splitPoint, string message, List<FeatureCandidate> splitCandidates = null)
	{
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		if ((settings?.SuppressDuplicateSplitPrompts ?? false) && WasSplitPointProcessed(processedSplitPointKeys, splitPoint))
		{
			return;
		}
		List<FeatureCandidate> list = splitCandidates;
		List<FeatureCandidate> list2 = list;
		if (list2 == null)
		{
			List<FeatureCandidate> list3;
			splitCandidates = (list3 = await FindSplitCandidatesAsync(createdFeature, featuresCreatedByOperation, splitPoint));
			list2 = list3;
		}
		_ = list2;
		if (splitCandidates.Count == 0)
		{
			return;
		}
		if (settings?.SuppressDuplicateSplitPrompts ?? false)
		{
			TrackProcessedSplitPoint(processedSplitPointKeys, splitPoint);
		}
		FeatureCandidate featureCandidate = ((splitCandidates.Count != 1) ? (await ChooseCandidateAsync(createdFeature, "Choose a Line to Split", "Select a line to preview it on the map.", splitCandidates, isSplitCandidate: true)) : splitCandidates[0]);
		FeatureCandidate splitCandidate = featureCandidate;
		if (splitCandidate == null)
		{
			return;
		}
		if (splitCandidates.Count != 1 || !string.Equals(settings?.SplitPromptMode, "AutoWhenOne", StringComparison.OrdinalIgnoreCase))
		{
			using (await ShowCandidateContextAsync(createdFeature, splitCandidate, isSplitCandidate: true))
			{
				if (!(await ShowConfirmationAsync(message + "\n\n" + splitCandidate.Label, "Split Existing Line", "Split", "Skip")))
				{
					return;
				}
			}
		}
		if (await ExecuteSplitAsync(splitCandidate.Layer, splitCandidate.ObjectID, splitPoint))
			createdFeature.EnhancementResult?.RecordSplit();
	}

	private static string GetSplitPointKey(MapPoint point)
	{
		if (point == null)
		{
			return null;
		}
		SpatialReference spatialReference = ((Geometry)point).SpatialReference;
		int value = ((spatialReference != null) ? spatialReference.Wkid : 0);
		long value2 = (long)Math.Round(point.X * 1000000.0);
		long value3 = (long)Math.Round(point.Y * 1000000.0);
		return $"{value2}|{value3}|{value}";
	}

	private static void TrackProcessedSplitPoint(HashSet<string> processedSplitPointKeys, MapPoint splitPoint)
	{
		if (processedSplitPointKeys != null && splitPoint != null)
		{
			string splitPointKey = GetSplitPointKey(splitPoint);
			if (splitPointKey != null)
			{
				processedSplitPointKeys.Add(splitPointKey);
			}
		}
	}

	private static bool WasSplitPointProcessed(HashSet<string> processedSplitPointKeys, MapPoint splitPoint)
	{
		if (splitPoint == null || processedSplitPointKeys == null)
		{
			return false;
		}
		string splitPointKey = GetSplitPointKey(splitPoint);
		return splitPointKey != null && processedSplitPointKeys.Contains(splitPointKey);
	}

	private static bool AreSameSplitPoint(MapPoint firstPoint, MapPoint secondPoint)
	{
		if (firstPoint == null || secondPoint == null)
		{
			return false;
		}
		return Math.Abs(firstPoint.X - secondPoint.X) <= 1E-06 && Math.Abs(firstPoint.Y - secondPoint.Y) <= 1E-06 && (((Geometry)firstPoint).SpatialReference == null || ((Geometry)secondPoint).SpatialReference == null || ((Geometry)firstPoint).SpatialReference.Wkid == ((Geometry)secondPoint).SpatialReference.Wkid);
	}

	private static async Task TryPromptForAssociationsAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, IReadOnlyList<ExistingAssociationPair> existingAssociations)
	{
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		string groupName = createdFeature.Template?.GroupLayer?.ToUpperInvariant();
		if (settings == null || !settings.EnableAssociationPrompts)
		{
			return;
		}
		bool useRuleCatalogSearchScope = AssociationRuleCatalog.Current.HasRules;
		bool createdFeatureIsLine = GeometryTypeHelper.IsPolyline(await QueuedTask.Run<GeometryType>((Func<GeometryType>)delegate
		{
			return GetFeatureLayerShapeType(createdFeature.Layer);
		}, TaskCreationOptions.None));
		if (string.Equals(settings.AssociationPromptMode, "Never", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (useRuleCatalogSearchScope)
		{
			if (settings.EnableStructuralAttachmentPrompts)
			{
				await PromptForMultipleAssociationsAsync(candidates: ExcludeExistingAssociationCandidates(candidates: await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.AssociationPlacementGroups, Enumerable.Empty<string>(), settings.StructuralAttachmentSearchDistance, (AssociationType)3, "Structural attachment", createdFeatureIsAssociationSource: true), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, title: "Structural Attachment", prompt: "Attach the features below to the placed structure.");
			}
			if (settings.EnableContainmentBoundaryPrompts && IsLineOrPolygonGeometry(createdFeature.Geometry))
			{
				await PromptForMultipleAssociationsAsync(candidates: ExcludeExistingAssociationCandidates(candidates: await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.AssociationPlacementGroups, Enumerable.Empty<string>(), settings.ContainmentBoundarySearchDistance, (AssociationType)2, "Contain in this structure container", createdFeatureIsAssociationSource: true, IsLineOrPointGeometry), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, title: "Containment", prompt: "Add the features below to the placed container.");
			}
		}
		if (!useRuleCatalogSearchScope && !settings.AssociationPlacementGroups.Contains(groupName))
		{
			if (settings.EnableStructuralAttachmentPrompts && settings.StructuralAttachmentTargetGroups.Contains(groupName))
			{
				await PromptForMultipleAssociationsAsync(candidates: ExcludeExistingAssociationCandidates(candidates: await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.AssociationPlacementGroups, Enumerable.Empty<string>(), settings.StructuralAttachmentSearchDistance, (AssociationType)3, "Structural attachment", createdFeatureIsAssociationSource: true), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, title: "Structural Attachment", prompt: "Attach the features below to the placed structure.");
			}
			if (settings.EnableContainmentBoundaryPrompts && IsContainmentContainerTarget(createdFeature, settings))
			{
				await PromptForMultipleAssociationsAsync(candidates: ExcludeExistingAssociationCandidates(candidates: await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.AssociationPlacementGroups, Enumerable.Empty<string>(), settings.ContainmentBoundarySearchDistance, (AssociationType)2, "Contain in this structure container", createdFeatureIsAssociationSource: true, IsLineOrPointGeometry), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, title: "Containment", prompt: "Add the features below to the placed container.");
			}
		}
		else if ((!settings.EnableStructuralAttachmentPrompts || (createdFeatureIsLine && !settings.EnableLineAssociationPrompts && !settings.EnableLineStructuralAttachmentPrompts) || !(await PromptForAssociationAsync(candidates: ExcludeExistingAssociationCandidates(candidates: MergeUniqueCandidates(await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.StructuralAttachmentTargetGroups, settings.StructuralAttachmentTargetLayerNames, settings.StructuralAttachmentSearchDistance, (AssociationType)3, "Structural attachment"), await FindSelectedAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, (AssociationType)3, "Selected structural attachment")), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, singlePrompt: "Structural Attachment", chooserPrompt: "Choose an attachment target.")).WasCreated || !settings.StopAfterFirstSuccessfulAssociation) && (!settings.EnableJunctionJunctionConnectivityPrompts || createdFeatureIsLine || !(await PromptForAssociationAsync(candidates: ExcludeExistingAssociationCandidates(candidates: MergeUniqueCandidates(await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.JunctionJunctionConnectivityTargetGroups, settings.JunctionJunctionConnectivityTargetLayerNames, settings.JunctionJunctionConnectivitySearchDistance, (AssociationType)1, "Junction-junction connectivity"), await FindSelectedAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, (AssociationType)1, "Selected junction")), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, singlePrompt: "Junction Connectivity", chooserPrompt: "Choose a junction to connect.")).WasCreated || !settings.StopAfterFirstSuccessfulAssociation) && (settings.EnableContainmentPointPrompts || settings.EnableContainmentBoundaryPrompts))
		{
			List<FeatureCandidate> containmentCandidates = new List<FeatureCandidate>();
			if (settings.EnableContainmentPointPrompts && (!createdFeatureIsLine || settings.EnableLineAssociationPrompts || settings.EnableLineContainmentPointPrompts))
			{
				List<FeatureCandidate> list = containmentCandidates;
				list.AddRange(await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.ContainmentPointTargetGroups, settings.ContainmentPointTargetLayerNames, settings.ContainmentPointSearchDistance, (AssociationType)2, "Containment in structure point", createdFeatureIsAssociationSource: false, IsPointGeometry));
			}
			if (settings.EnableContainmentBoundaryPrompts && (!createdFeatureIsLine || settings.EnableLineContainmentBoundaryPrompts))
			{
				List<FeatureCandidate> list2 = containmentCandidates;
				list2.AddRange(await FindAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, settings.ContainmentBoundaryTargetGroups, settings.ContainmentBoundaryTargetLayerNames, settings.ContainmentBoundarySearchDistance, (AssociationType)2, "Containment in structure container", createdFeatureIsAssociationSource: false, IsLineOrPolygonGeometry));
			}
			IEnumerable<FeatureCandidate> first = containmentCandidates;
			await PromptForAssociationAsync(candidates: ExcludeExistingAssociationCandidates(candidates: MergeUniqueCandidates(first, await FindSelectedAssociationCandidatesAsync(createdFeature, featuresCreatedByOperation, (AssociationType)2, "Selected containment target")), createdFeature: createdFeature, existingAssociations: existingAssociations), createdFeature: createdFeature, singlePrompt: "Containment", chooserPrompt: "Choose a container.");
		}
	}

	private static async Task<List<FeatureCandidate>> FindSelectedAssociationCandidatesAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, AssociationType associationType, string labelPrefix)
	{
		if (!AssociationRuleCatalog.Current.HasRules || createdFeature?.Layer == null)
		{
			return new List<FeatureCandidate>();
		}
		FeatureLayerInfo createdFeatureInfo = await GetPlacedFeatureInfoAsync(createdFeature);
		if (createdFeatureInfo == null)
		{
			return new List<FeatureCandidate>();
		}
		HashSet<string> createdFeatureKeys = BuildCreatedFeatureKeySet(featuresCreatedByOperation);
		long selectedSearch = PlacementTiming.Start();
		return await QueuedTask.Run<List<FeatureCandidate>>((Func<List<FeatureCandidate>>)delegate
		{
			List<FeatureCandidate> list = new List<FeatureCandidate>();
			MapView active = MapView.Active;
			object obj;
			if (active == null)
			{
				obj = null;
			}
			else
			{
				Map map = active.Map;
				obj = ((map != null) ? map.GetLayersAsFlattenedList().OfType<FeatureLayer>() : null);
			}
			if (obj == null)
			{
				obj = Enumerable.Empty<FeatureLayer>();
			}
			foreach (FeatureLayer item in (IEnumerable<FeatureLayer>)obj)
			{
				List<long> list2;
				try
				{
					using Selection selection = item.GetSelection();
					list2 = selection?.GetObjectIDs()?.ToList();
				}
				catch (Exception exception)
				{
					LogService.LogException("Selected association candidate selection could not be read for layer '" + item.Name + "'.", exception);
					continue;
				}
				if (list2 != null && list2.Count != 0)
				{
					RowCursor val;
					try
					{
						val = ((BasicFeatureLayer)item).Search(new QueryFilter
						{
							ObjectIDs = list2
						}, (TimeRange)null, (RangeExtent)null, (CIMFloorFilterSettings)null);
					}
					catch (Exception exception)
					{
						LogService.LogException("Selected association candidate search failed for layer '" + ((MapMember)item).Name + "'.", exception);
						continue;
					}
					if (val == null)
					{
						LogService.Write("Selected association candidate search returned no cursor for layer '" + ((MapMember)item).Name + "'.");
						continue;
					}
					try
					{
						while (val.MoveNext())
						{
							Feature val2 = (Feature)val.Current;
							try
							{
								if (!IsFeatureInSet(createdFeatureKeys, item, ((Row)val2).GetObjectID()) && IsAllowedAssociationCandidate(associationType, item, val2, createdFeatureInfo, createdFeatureIsAssociationSource: false))
								{
									Geometry shape = val2.GetShape();
									string owningGroupName = MapMemberLookupService.GetOwningGroupName(item);
									list.Add(new FeatureCandidate
									{
										Layer = item,
										ObjectID = ((Row)val2).GetObjectID(),
										Geometry = shape,
										Label = $"{labelPrefix}: {owningGroupName}/{((MapMember)item).Name} (OID {((Row)val2).GetObjectID()})",
										Distance = GetCompatibleDistance(createdFeature.Geometry, shape),
										AssociationType = associationType
									});
								}
							}
							finally
							{
								((IDisposable)val2)?.Dispose();
							}
						}
					}
					catch (Exception exception)
					{
						LogService.LogException("Selected association candidate results could not be read for layer '" + ((MapMember)item).Name + "'.", exception);
					}
					finally
					{
						((IDisposable)val)?.Dispose();
					}
				}
			}
			PlacementTiming.Record("Targets: query selected features", selectedSearch, list.Count);
			return list;
		}, TaskCreationOptions.None);
	}

	private static List<FeatureCandidate> MergeUniqueCandidates(IEnumerable<FeatureCandidate> first, IEnumerable<FeatureCandidate> second)
	{
		return (from @group in (first ?? Enumerable.Empty<FeatureCandidate>()).Concat(second ?? Enumerable.Empty<FeatureCandidate>()).GroupBy<FeatureCandidate, string>(delegate (FeatureCandidate candidate)
			{
				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(2, 3);
				FeatureLayer layer = candidate.Layer;
				defaultInterpolatedStringHandler.AppendFormatted((layer != null) ? ((MapMember)layer).URI : null);
				defaultInterpolatedStringHandler.AppendLiteral("|");
				defaultInterpolatedStringHandler.AppendFormatted(candidate.ObjectID);
				defaultInterpolatedStringHandler.AppendLiteral("|");
				defaultInterpolatedStringHandler.AppendFormatted<AssociationType>(candidate.AssociationType);
				return defaultInterpolatedStringHandler.ToStringAndClear();
			}, StringComparer.Ordinal)
				select @group.OrderBy((FeatureCandidate candidate) => candidate.Distance).First() into candidate
				orderby candidate.Distance
				select candidate).ToList();
	}

	private static List<FeatureCandidate> ExcludeExistingAssociationCandidates(PlacedFeatureContext createdFeature, List<FeatureCandidate> candidates, IReadOnlyList<ExistingAssociationPair> existingAssociations)
	{
		if (candidates == null || candidates.Count == 0 || existingAssociations == null || existingAssociations.Count == 0)
		{
			return candidates ?? new List<FeatureCandidate>();
		}
		return candidates.Where((FeatureCandidate candidate) => !existingAssociations.Any(delegate (ExistingAssociationPair existingAssociation)
		{
			return existingAssociation.Matches(candidate.AssociationType, (MapMember)(object)createdFeature.Layer, createdFeature.ObjectID, (MapMember)(object)candidate.Layer, candidate.ObjectID);
		})).ToList();
	}

	private static bool IsContainmentContainerTarget(PlacedFeatureContext createdFeature, TemplateEditorSettings settings)
	{
		string groupName = createdFeature?.Template?.GroupLayer?.ToUpperInvariant();
		if (settings?.ContainmentBoundaryTargetGroups?.Contains(groupName) != true)
		{
			return false;
		}
		List<string> targetLayers = settings.ContainmentBoundaryTargetLayerNames ?? new List<string>();
		return targetLayers.Count == 0 ||
			targetLayers.Contains(createdFeature.Layer?.Name?.ToUpperInvariant()) ||
			targetLayers.Contains(createdFeature.Template?.SubtypeLayer?.ToUpperInvariant());
	}

	private static async Task<AssociationPromptResult> PromptForAssociationAsync(PlacedFeatureContext createdFeature, List<FeatureCandidate> candidates, string singlePrompt, string chooserPrompt)
	{
		if (candidates == null || candidates.Count == 0)
		{
			return AssociationPromptResult.NotAttempted;
		}
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		FeatureCandidate featureCandidate = ((candidates.Count != 1) ? (await ChooseCandidateAsync(createdFeature, singlePrompt, chooserPrompt, candidates, isSplitCandidate: false)) : candidates[0]);
		FeatureCandidate chosenCandidate = featureCandidate;
		if (chosenCandidate == null)
		{
			return AssociationPromptResult.NotAttempted;
		}
		if (candidates.Count != 1 || (!string.Equals(settings?.AssociationPromptMode, "AutoWhenOne", StringComparison.OrdinalIgnoreCase) && !string.Equals(settings?.AssociationPromptMode, "ReviewMultipleOnly", StringComparison.OrdinalIgnoreCase)))
		{
			using (await ShowCandidateContextAsync(createdFeature, chosenCandidate, isSplitCandidate: false))
			{
				if (!(await ShowConfirmationAsync(chosenCandidate.Label, singlePrompt, "Create association", "Skip")))
				{
					return AssociationPromptResult.NotAttempted;
				}
			}
		}
		try
		{
			await ExecuteAssociationAsync(createdFeature, chosenCandidate);
			createdFeature.EnhancementResult?.RecordAssociation(chosenCandidate.AssociationType);
			return AssociationPromptResult.Created(chosenCandidate);
		}
		catch (Exception ex)
		{
			createdFeature.EnhancementResult?.RecordFailure();
			await ShowMessageBoxAsync(ex.Message, "Association Failed", MessageBoxButton.OK);
			return AssociationPromptResult.Failed(chosenCandidate);
		}
	}

	private static async Task<int> PromptForMultipleAssociationsAsync(PlacedFeatureContext createdFeature, List<FeatureCandidate> candidates, string title, string prompt)
	{
		if (candidates == null || candidates.Count == 0)
		{
			return 0;
		}
		if (candidates.Count == 1)
		{
			return (await PromptForAssociationAsync(createdFeature, candidates, title, prompt)).WasCreated ? 1 : 0;
		}
		string candidateSummary = string.Join("\n", from featureCandidate in candidates.Take(12)
													select "\u2022 " + featureCandidate.Label);
		string additionalText = ((candidates.Count > 12) ? $"\n+ {candidates.Count - 12} more" : string.Empty);
		using (await ShowCandidateContextAsync(createdFeature, candidates, isSplitCandidate: false))
		{
			if (!(await ShowConfirmationAsync($"{prompt}\n\n{candidates.Count} candidates\n{candidateSummary}{additionalText}", title, "Create Associations", "Skip")))
			{
				return 0;
			}
		}
		int createdCount = 0;
		List<AssociationType> createdTypes = new List<AssociationType>();
		List<string> failures = new List<string>();
		await QueuedTask.Run((Action)delegate
		{
			foreach (FeatureCandidate candidate in candidates)
			{
				try
				{
					ExecuteAssociation(createdFeature, candidate, showProgressor: false);
					createdCount++;
					createdTypes.Add(candidate.AssociationType);
				}
				catch (Exception ex)
				{
					failures.Add(candidate.Label + ": " + ex.Message);
				}
			}
		}, TaskCreationOptions.None);
		foreach (AssociationType type in createdTypes)
			createdFeature.EnhancementResult?.RecordAssociation(type);
		if (failures.Count > 0)
		{
			createdFeature.EnhancementResult?.RecordFailure();
			string displayedFailures = string.Join("\n", failures.Take(8));
			string additionalFailureText = ((failures.Count > 8) ? $"\n\n{failures.Count - 8} more association failure(s) were not shown." : string.Empty);
			await ShowMessageBoxAsync($"Created: {createdCount}\nFailed: {failures.Count}\n\n{displayedFailures}{additionalFailureText}", "Association Results", MessageBoxButton.OK);
		}
		return createdCount;
	}

	private static async Task<List<FeatureCandidate>> FindSplitCandidatesAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, MapPoint point)
	{
		if (createdFeature == null || point == null)
		{
			return new List<FeatureCandidate>();
		}
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		Geometry searchGeometry = await CreateSearchGeometryAsync((Geometry)(object)point, settings.SplitSearchDistance);
		HashSet<string> createdFeatureKeys = BuildCreatedFeatureKeySet(featuresCreatedByOperation);
		return await FindFeatureCandidatesAsync(settings.SplitTargetLineGroups, settings.SplitTargetLayerNames, searchGeometry, point, (FeatureLayer layer, Feature feature, Geometry geometry) => !IsFeatureInSet(createdFeatureKeys, layer, ((Row)feature).GetObjectID()) && (!settings.SplitOnlyInteriorCandidates || IsInteriorSplitCandidate(geometry, point)) && IsIncludedSplitCandidate(settings, layer, feature), "Line", useRuleCatalogSearchScope: false, settings.MaxSplitCandidatesToReview);
	}

	private static bool IsIncludedSplitCandidate(TemplateEditorSettings settings, FeatureLayer layer, Feature feature)
	{
		if (settings.SplitIncludedAssetGroups == null || settings.SplitIncludedAssetGroups.Count == 0)
		{
			return true;
		}
		try
		{
			FeatureLayerInfo info = GetFeatureLayerInfo(layer, feature);
			return settings.IsSplitCandidateIncluded(info?.TableName, info?.AssetGroup);
		}
		catch (Exception exception)
		{
			LogService.LogException($"Could not resolve the asset group for split candidate layer '{layer.Name}'.", exception);
			return false;
		}
	}

	private static HashSet<string> BuildCreatedFeatureKeySet(IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		if (featuresCreatedByOperation != null)
		{
			foreach (PlacedFeatureContext item in featuresCreatedByOperation)
			{
				if (item?.Layer != null && item.ObjectID > 0)
				{
					hashSet.Add($"{((MapMember)item.Layer).URI}|{item.ObjectID}");
				}
			}
		}
		return hashSet;
	}

	private static bool IsFeatureInSet(HashSet<string> createdFeatureKeys, FeatureLayer layer, long objectId)
	{
		if (createdFeatureKeys == null || layer == null || objectId <= 0)
		{
			return false;
		}
		string item = $"{((MapMember)layer).URI}|{objectId}";
		return createdFeatureKeys.Contains(item);
	}

	private static bool WasCreatedByOperation(IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, FeatureLayer layer, long objectId)
	{
		return featuresCreatedByOperation?.Any((PlacedFeatureContext feature) => feature?.Layer == layer && feature.ObjectID == objectId) ?? false;
	}

	private static async Task<List<FeatureCandidate>> FindAssociationCandidatesAsync(PlacedFeatureContext createdFeature, IReadOnlyList<PlacedFeatureContext> featuresCreatedByOperation, IEnumerable<string> targetGroups, IEnumerable<string> targetLayerNames, double searchDistance, AssociationType associationType, string labelPrefix, bool createdFeatureIsAssociationSource = false, Func<Geometry, bool> geometryPredicate = null)
	{
		long preparation = PlacementTiming.Start();
		Geometry searchGeometry = await CreateSearchGeometryAsync(createdFeature.Geometry, searchDistance);
		AssociationRuleCatalog catalog = AssociationRuleCatalog.Current;
		bool useRuleCatalogSearchScope = catalog.HasRules;
		if (!catalog.IsAvailable)
		{
			return new List<FeatureCandidate>();
		}
		FeatureLayerInfo createdFeatureInfo = catalog.HasRules ? await GetPlacedFeatureInfoAsync(createdFeature) : null;
		if (catalog.HasRules && createdFeatureInfo == null)
		{
			return new List<FeatureCandidate>();
		}
		Func<LayerSearchContext, bool> layerContextPredicate = null;
		if (catalog.HasRules && createdFeatureInfo != null)
		{
			HashSet<string> allowedCounterpartTables = catalog.GetAllowedCounterpartTables(associationType, createdFeatureInfo, createdFeatureIsAssociationSource);
			if (allowedCounterpartTables != null)
			{
				if (allowedCounterpartTables.Count == 0)
				{
					return new List<FeatureCandidate>();
				}
				layerContextPredicate = delegate (LayerSearchContext context)
				{
					HashSet<string> hashSet = allowedCounterpartTables;
					string owningGroupName = context.OwningGroupName;
					FeatureLayer layer = context.Layer;
					return hashSet.Contains(NormalizeAssociationName(ResolveUtilityNetworkTableName(owningGroupName, (layer != null) ? ((MapMember)layer).Name : null)));
				};
			}
		}
		HashSet<string> createdFeatureKeys = BuildCreatedFeatureKeySet(featuresCreatedByOperation);
		PlacementTiming.Record("Targets: prepare association search", preparation);
		List<FeatureCandidate> candidates = await FindFeatureCandidatesAsync(targetGroups, targetLayerNames, searchGeometry, createdFeature.Geometry, delegate (FeatureLayer layer, Feature feature, Geometry geometry)
		{
			return (geometryPredicate == null || geometryPredicate(geometry)) && !IsFeatureInSet(createdFeatureKeys, layer, ((Row)feature).GetObjectID()) && IsAllowedAssociationCandidate(associationType, layer, feature, createdFeatureInfo, createdFeatureIsAssociationSource);
		}, labelPrefix, useRuleCatalogSearchScope, int.MaxValue, layerContextPredicate);
		foreach (FeatureCandidate candidate in candidates)
		{
			candidate.AssociationType = associationType;
			candidate.CreatedFeatureIsAssociationSource = createdFeatureIsAssociationSource;
		}
		return candidates;
	}

	private static bool IsPointGeometry(Geometry geometry)
	{
		return geometry is MapPoint || geometry is Multipoint;
	}

	private static bool IsLineOrPolygonGeometry(Geometry geometry)
	{
		return geometry is Polyline || geometry is Polygon;
	}

	private static bool IsLineOrPointGeometry(Geometry geometry)
	{
		return geometry is Polyline || geometry is MapPoint || geometry is Multipoint;
	}

	private static async Task<FeatureLayerInfo> GetPlacedFeatureInfoAsync(PlacedFeatureContext createdFeature)
	{
		if (createdFeature?.AssociationInfo != null)
		{
			return createdFeature.AssociationInfo;
		}
		if (createdFeature?.Layer == null || createdFeature.ObjectID <= 0)
		{
			return null;
		}
		createdFeature.AssociationInfo = await QueuedTask.Run<FeatureLayerInfo>((Func<FeatureLayerInfo>)delegate
		{
			QueryFilter val = new QueryFilter
			{
				ObjectIDs = new List<long> { createdFeature.ObjectID }
			};
			RowCursor val2;
			try
			{
				val2 = ((BasicFeatureLayer)createdFeature.Layer).Search(val, (TimeRange)null, (RangeExtent)null, (CIMFloorFilterSettings)null);
			}
			catch (Exception exception)
			{
				LogService.LogException("Placed feature association lookup failed for layer '" + ((MapMember)createdFeature.Layer).Name + "'.", exception);
				return null;
			}
			if (val2 == null)
			{
				LogService.Write("Placed feature association lookup returned no cursor for layer '" + ((MapMember)createdFeature.Layer).Name + "'.");
				return null;
			}
			try
			{
				if (val2.MoveNext())
				{
					Feature val3 = (Feature)val2.Current;
					try
					{
						return GetFeatureLayerInfo(createdFeature.Layer, val3);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
				}
				return (FeatureLayerInfo)null;
			}
			catch (Exception exception)
			{
				LogService.LogException("Placed feature association results could not be read for layer '" + ((MapMember)createdFeature.Layer).Name + "'.", exception);
				return null;
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}, TaskCreationOptions.None);
		return createdFeature.AssociationInfo;
	}

	private static bool IsAllowedAssociationCandidate(AssociationType associationType, FeatureLayer candidateLayer, Feature candidateFeature, FeatureLayerInfo createdFeatureInfo, bool createdFeatureIsAssociationSource)
	{
		AssociationRuleCatalog current = AssociationRuleCatalog.Current;
		if (!current.HasRules || createdFeatureInfo == null || candidateFeature == null)
		{
			return true;
		}
		FeatureLayerInfo featureLayerInfo = GetFeatureLayerInfo(candidateLayer, candidateFeature);
		return createdFeatureIsAssociationSource ? current.Allows(associationType, createdFeatureInfo, featureLayerInfo) : current.Allows(associationType, featureLayerInfo, createdFeatureInfo);
	}

	private static FeatureLayerInfo GetFeatureLayerInfo(FeatureLayer layer, Feature feature)
	{
		if (layer == null || feature == null)
		{
			return null;
		}
		string uRI = ((MapMember)layer).URI;
		LayerMetadata value;
		lock (CacheLock)
		{
			if (!LayerMetadataCache.TryGetValue(uRI, out value))
			{
				TableDefinition definition = (TableDefinition)(object)layer.GetFeatureClass().GetDefinition();
				value = new LayerMetadata
				{
					Definition = definition,
					Fields = (((definition == null) ? null : definition.GetFields()?.ToList()) ?? new List<Field>()),
					OwningGroupName = MapMemberLookupService.GetOwningGroupName(layer)
				};
				LayerMetadataCache[uRI] = value;
			}
		}
		string layerAssetGroupName = GetLayerAssetGroupName(layer, value.OwningGroupName, feature, value.Fields, value.Definition);
		string resolvedFieldText = GetResolvedFieldText(feature, value.Fields, value.Definition, "ASSETTYPE");
		return new FeatureLayerInfo
		{
			TableName = ResolveUtilityNetworkTableName(value.OwningGroupName, ((MapMember)layer).Name),
			AssetGroup = layerAssetGroupName,
			AssetType = resolvedFieldText
		};
	}

	private static string GetLayerAssetGroupName(FeatureLayer layer, string owningGroupName, Feature feature, IReadOnlyList<Field> fields, TableDefinition definition)
	{
		if (((Layer)layer).Parent is SubtypeGroupLayer && !string.Equals(((MapMember)layer).Name, owningGroupName, StringComparison.OrdinalIgnoreCase))
		{
			return ((MapMember)layer).Name;
		}
		string resolvedFieldText = GetResolvedFieldText(feature, fields, definition, "ASSETGROUP");
		return string.IsNullOrWhiteSpace(resolvedFieldText) ? ((MapMember)layer).Name : resolvedFieldText;
	}

	private static string GetResolvedFieldText(Feature feature, IReadOnlyList<Field> fields, TableDefinition definition, string requestedFieldName)
	{
		Field val = fields.FirstOrDefault((Field candidate) => string.Equals(candidate.Name, requestedFieldName, StringComparison.OrdinalIgnoreCase));
		if (val == null)
		{
			return null;
		}
		object obj = ((Row)feature)[val.Name];
		if (obj == null || obj == DBNull.Value)
		{
			return null;
		}
		Subtype subtype = FeatureInfoCache.GetSubtype(definition, feature);
		string text = FeatureInfoCache.GetDomainDescription(val.GetDomain(subtype), obj) ?? FeatureInfoCache.GetDomainDescription(val.GetDomain((Subtype)null), obj);
		return string.IsNullOrWhiteSpace(text) ? Convert.ToString(obj) : text;
	}

	private static string ResolveUtilityNetworkTableName(string owningGroupName, string layerName)
	{
		string text = NormalizeAssociationName(owningGroupName) ?? NormalizeAssociationName(layerName);
		if (string.IsNullOrWhiteSpace(text))
		{
			return owningGroupName ?? layerName;
		}
		if (text.Contains("ELECTRICASSEMBLY"))
		{
			return "ElectricAssembly";
		}
		if (text.Contains("ELECTRICDEVICE"))
		{
			return "ElectricDevice";
		}
		if (text.Contains("ELECTRICJUNCTIONOBJECT"))
		{
			return "ElectricJunctionObject";
		}
		if (text.Contains("ELECTRICEDGEOBJECT"))
		{
			return "ElectricEdgeObject";
		}
		if (text.Contains("ELECTRICJUNCTION"))
		{
			return "ElectricJunction";
		}
		if (text.Contains("ELECTRICLINE"))
		{
			return "ElectricLine";
		}
		if (text.Contains("STRUCTUREJUNCTIONOBJECT"))
		{
			return "StructureJunctionObject";
		}
		if (text.Contains("STRUCTUREEDGEOBJECT"))
		{
			return "StructureEdgeObject";
		}
		if (text.Contains("STRUCTUREBOUNDARY"))
		{
			return "StructureBoundary";
		}
		if (text.Contains("STRUCTUREJUNCTION"))
		{
			return "StructureJunction";
		}
		if (text.Contains("STRUCTURELINE"))
		{
			return "StructureLine";
		}
		return owningGroupName ?? layerName;
	}

	private static string NormalizeAssociationName(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}
		return value.Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty)
			.ToUpperInvariant();
	}

	private static bool IsSplitAllowedForPlacedFeature(PlacedFeatureContext createdFeature)
	{
		string owningGroupName = createdFeature?.Template?.GroupLayer;
		object layerName;
		if (createdFeature == null)
		{
			layerName = null;
		}
		else
		{
			FeatureLayer layer = createdFeature.Layer;
			layerName = ((layer != null) ? ((MapMember)layer).Name : null);
		}
		string a = ResolveUtilityNetworkTableName(owningGroupName, (string)layerName);
		return string.Equals(a, "ElectricDevice", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "ElectricJunction", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsElectricLineLayerContext(LayerSearchContext context)
	{
		if (context?.Layer == null)
		{
			return false;
		}
		string a = ResolveUtilityNetworkTableName(context.OwningGroupName, ((MapMember)context.Layer).Name);
		return string.Equals(a, "ElectricLine", StringComparison.OrdinalIgnoreCase);
	}

	private static List<LayerSearchContext> BuildLayerSearchContexts(IEnumerable<string> targetGroupNames, IEnumerable<string> targetLayerNames, bool useRuleCatalogSearchScope, Func<LayerSearchContext, bool> layerContextPredicate)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (targetGroupNames != null)
		{
			foreach (string targetGroupName in targetGroupNames)
			{
				if (!string.IsNullOrWhiteSpace(targetGroupName))
				{
					hashSet.Add(targetGroupName.ToUpperInvariant());
				}
			}
		}
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (targetLayerNames != null)
		{
			foreach (string targetLayerName in targetLayerNames)
			{
				if (!string.IsNullOrWhiteSpace(targetLayerName))
				{
					hashSet2.Add(targetLayerName.ToUpperInvariant());
				}
			}
		}
		if (!useRuleCatalogSearchScope && hashSet.Count == 0)
		{
			return new List<LayerSearchContext>();
		}
		IEnumerable<FeatureLayer> enumerable = (useRuleCatalogSearchScope ? MapView.Active?.Map?.GetLayersAsFlattenedList().OfType<FeatureLayer>() ?? Enumerable.Empty<FeatureLayer>() : MapMemberLookupService.GetFeatureLayersForGroups(hashSet));
		List<LayerSearchContext> list = new List<LayerSearchContext>();
		foreach (FeatureLayer item in enumerable)
		{
			try
			{
				if (useRuleCatalogSearchScope || hashSet2.Count <= 0 || hashSet2.Contains(item.Name.ToUpperInvariant()))
				{
					LayerSearchContext layerSearchContext = new LayerSearchContext
					{
						Layer = item,
						OwningGroupName = MapMemberLookupService.GetOwningGroupName(item)
					};
					if (layerContextPredicate == null || layerContextPredicate(layerSearchContext))
					{
						list.Add(layerSearchContext);
					}
				}
			}
			catch (Exception exception)
			{
				LogService.LogException("Automatic candidate search could not inspect a map layer.", exception);
			}
		}
		return list;
	}

	private static async Task<List<FeatureCandidate>> FindFeatureCandidatesAsync(IEnumerable<string> targetGroupNames, IEnumerable<string> targetLayerNames, Geometry searchGeometry, Geometry sourceGeometry, Func<FeatureLayer, Feature, Geometry, bool> includePredicate, string labelPrefix, bool useRuleCatalogSearchScope = false, int maxCandidates = int.MaxValue, Func<LayerSearchContext, bool> layerContextPredicate = null)
	{
		if (MapView.Active == null || searchGeometry == null)
		{
			return new List<FeatureCandidate>();
		}
		long mapQueue = PlacementTiming.Start();
		return await QueuedTask.Run<List<FeatureCandidate>>((Func<List<FeatureCandidate>>)delegate
		{
			PlacementTiming.Record("Targets: wait for map thread", mapQueue);
			long layerLookup = PlacementTiming.Start();
			List<LayerSearchContext> layerContexts = BuildLayerSearchContexts(targetGroupNames, targetLayerNames, useRuleCatalogSearchScope, layerContextPredicate);
			PlacementTiming.Record("Targets: resolve search layers", layerLookup, layerContexts.Count);
			long search = PlacementTiming.Start();
			int capacity = Math.Min(maxCandidates, 100);
			List<FeatureCandidate> list = new List<FeatureCandidate>(capacity);
			foreach (LayerSearchContext item in layerContexts)
			{
				if (list.Count >= maxCandidates)
				{
					break;
				}
				FeatureLayer layer = item.Layer;
				Geometry filterGeometry;
				Geometry sourceGeometry2;
				try
				{
					SpatialReference layerSpatialReference = GetLayerSpatialReference(layer);
					filterGeometry = ProjectGeometry(searchGeometry, layerSpatialReference);
					sourceGeometry2 = ProjectGeometry(sourceGeometry, layerSpatialReference);
				}
				catch (Exception exception)
				{
					LogService.LogException("Could not project automatic search geometry for layer '" + ((layer != null) ? ((MapMember)layer).Name : null) + "'.", exception);
					continue;
				}
				SpatialQueryFilter val = new SpatialQueryFilter
				{
					FilterGeometry = filterGeometry,
					SpatialRelationship = (SpatialRelationship)1
				};
				RowCursor val2;
				try
				{
					val2 = ((BasicFeatureLayer)layer).Search((QueryFilter)(object)val, (TimeRange)null, (RangeExtent)null, (CIMFloorFilterSettings)null);
				}
				catch (Exception exception2)
				{
					LogService.LogException("Automatic candidate search failed for layer '" + ((layer != null) ? ((MapMember)layer).Name : null) + "'.", exception2);
					continue;
				}
				if (val2 == null)
				{
					LogService.Write("Automatic candidate search returned no cursor for layer '" + ((MapMember)layer).Name + "'.");
					continue;
				}
				string name = ((MapMember)layer).Name;
				string owningGroupName = item.OwningGroupName;
				RowCursor val3 = val2;
				try
				{
					while (val2.MoveNext() && list.Count < maxCandidates)
					{
						Feature val4 = (Feature)val2.Current;
						try
						{
							Geometry shape = val4.GetShape();
							if (includePredicate(layer, val4, shape))
							{
								double distance = GetDistance(sourceGeometry2, shape);
								string label = labelPrefix + ": " + owningGroupName + "/" + name + " (OID " + ((Row)val4).GetObjectID() + ")";
								list.Add(new FeatureCandidate
								{
									Layer = layer,
									ObjectID = ((Row)val4).GetObjectID(),
									Geometry = shape,
									Label = label,
									Distance = distance
								});
							}
						}
						finally
						{
							((IDisposable)val4)?.Dispose();
						}
					}
				}
				catch (Exception exception)
				{
					LogService.LogException("Automatic candidate results could not be read for layer '" + name + "'.", exception);
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
			}
			if (list.Count > 1)
			{
				list.Sort(delegate (FeatureCandidate a, FeatureCandidate b)
				{
					int num = a.Distance.CompareTo(b.Distance);
					return (num != 0) ? num : a.ObjectID.CompareTo(b.ObjectID);
				});
			}
			PlacementTiming.Record("Targets: query, filter and sort", search, list.Count);
			return list;
		}, TaskCreationOptions.None);
	}

	private static double GetCompatibleDistance(Geometry sourceGeometry, Geometry candidateGeometry)
	{
		if (sourceGeometry == null || candidateGeometry == null)
		{
			return 0.0;
		}
		try
		{
			Geometry val = ProjectGeometry(sourceGeometry, candidateGeometry.SpatialReference);
			return GeometryEngine.Instance.Distance(val, candidateGeometry);
		}
		catch (Exception exception)
		{
			LogService.LogException("Automatic candidate distance could not be calculated with compatible spatial references.", exception);
			return double.MaxValue;
		}
	}

	private static double GetDistance(Geometry sourceGeometry, Geometry candidateGeometry)
	{
		if (sourceGeometry == null || candidateGeometry == null)
		{
			return 0.0;
		}
		try
		{
			return GeometryEngine.Instance.Distance(sourceGeometry, candidateGeometry);
		}
		catch (Exception exception)
		{
			LogService.LogException("Automatic candidate distance could not be calculated.", exception);
			return double.MaxValue;
		}
	}

	private static SpatialReference GetLayerSpatialReference(FeatureLayer layer)
	{
		if (layer == null)
		{
			return null;
		}
		string uri = ((MapMember)layer).URI;
		lock (CacheLock)
		{
			if (LayerSpatialReferenceCache.TryGetValue(uri, out SpatialReference cached))
			{
				return cached;
			}
		}
		SpatialReference spatialReference;
		using (FeatureClass featureClass = layer.GetFeatureClass())
		using (FeatureClassDefinition definition = featureClass?.GetDefinition())
		{
			spatialReference = definition?.GetSpatialReference();
		}
		lock (CacheLock)
		{
			LayerSpatialReferenceCache[uri] = spatialReference;
		}
		return spatialReference;
	}

	private static Geometry ProjectGeometry(Geometry geometry, SpatialReference outputSpatialReference)
	{
		if (geometry == null || outputSpatialReference == null)
		{
			return geometry;
		}
		SpatialReference spatialReference = geometry.SpatialReference;
		if (spatialReference == null || SpatialReference.AreEqual(spatialReference, outputSpatialReference, true, false))
		{
			return geometry;
		}
		return GeometryEngine.Instance.Project(geometry, outputSpatialReference);
	}

	private static bool IsInteriorSplitCandidate(Geometry candidateGeometry, MapPoint splitPoint)
	{
		Polyline val = (Polyline)(object)((candidateGeometry is Polyline) ? candidateGeometry : null);
		if (val == null || splitPoint == null || ((Geometry)val).PointCount < 2)
		{
			return true;
		}
		return !AreSameSplitPoint(((IEnumerable<MapPoint>)((Multipart)val).Points).First(), splitPoint) && !AreSameSplitPoint(((IEnumerable<MapPoint>)((Multipart)val).Points).Last(), splitPoint);
	}

	private static string GetFeatureIdentifier(Feature feature, FeatureLayer layer)
	{
		string uRI = ((MapMember)layer).URI;
		string value;
		lock (CacheLock)
		{
			if (!FacilityIdFieldCache.TryGetValue(uRI, out value))
			{
				value = (from field in ((TableDefinition)layer.GetFeatureClass().GetDefinition()).GetFields()
						 select field.Name).FirstOrDefault((string fieldName) => string.Equals(fieldName, "FACILITYID", StringComparison.OrdinalIgnoreCase));
				FacilityIdFieldCache[uRI] = value;
			}
		}
		if (!string.IsNullOrWhiteSpace(value))
		{
			object obj = ((Row)feature)[value];
			string text = Convert.ToString(obj);
			if (!string.IsNullOrWhiteSpace(text))
			{
				return "Facility ID " + text;
			}
		}
		return "OID " + ((Row)feature).GetObjectID();
	}

	private static async Task<Geometry> CreateSearchGeometryAsync(Geometry geometry, double searchDistance)
	{
		return await QueuedTask.Run<Geometry>((Func<Geometry>)delegate
		{
			if (geometry == null)
			{
				return (Geometry)null;
			}
			return (searchDistance <= 0.0) ? geometry : GeometryEngine.Instance.Buffer(geometry, searchDistance);
		}, TaskCreationOptions.None);
	}

	private static async Task<bool> ExecuteSplitAsync(FeatureLayer targetLayer, long targetObjectId, MapPoint splitPoint)
	{
		return await QueuedTask.Run((Func<bool>)delegate
		{
			EditOperation val = new EditOperation
			{
				Name = "Split underlying line",
				ProgressMessage = "Splitting underlying line...",
				ShowProgressor = true
			};
			val.Split((Layer)(object)targetLayer, targetObjectId, (Geometry)(object)splitPoint);
			if (val.IsEmpty)
				return false;
			if (!val.Execute())
			{
				throw new InvalidOperationException(string.IsNullOrWhiteSpace(val.ErrorMessage) ? "The line split did not complete." : val.ErrorMessage);
			}
			return true;
		}, TaskCreationOptions.None);
	}

	private static async Task ExecuteAssociationAsync(PlacedFeatureContext createdFeature, FeatureCandidate candidate)
	{
		await QueuedTask.Run((Action)(() => ExecuteAssociation(createdFeature, candidate, showProgressor: true)), TaskCreationOptions.None);
	}

	private static void ExecuteAssociation(PlacedFeatureContext createdFeature, FeatureCandidate candidate, bool showProgressor)
	{
		EditOperation operation = new EditOperation
		{
			Name = "Create association",
			ProgressMessage = "Creating association...",
			ShowProgressor = showProgressor
		};
		RowHandle target = new RowHandle((MapMember)(object)candidate.Layer, candidate.ObjectID);
		RowHandle source = new RowHandle((MapMember)(object)createdFeature.Layer, createdFeature.ObjectID);
		RowHandle from = candidate.CreatedFeatureIsAssociationSource ? source : target;
		RowHandle to = candidate.CreatedFeatureIsAssociationSource ? target : source;
		AssociationDescription description = (int)candidate.AssociationType != 2
			? new AssociationDescription(candidate.AssociationType, from, to)
			: new AssociationDescription((AssociationType)2, from, to, !candidate.CreatedFeatureIsAssociationSource && createdFeature.Layer != null);
		operation.Create(description);
		if (!operation.IsEmpty && !operation.Execute())
		{
			throw new InvalidOperationException(string.IsNullOrWhiteSpace(operation.ErrorMessage) ? "The association could not be created." : operation.ErrorMessage);
		}
	}

	private static async Task<FeatureCandidate> ChooseCandidateAsync(PlacedFeatureContext createdFeature, string title, string prompt, IReadOnlyList<FeatureCandidate> candidates, bool isSplitCandidate)
	{
		if (candidates == null || candidates.Count == 0)
		{
			return null;
		}
		MapView view = MapView.Active;
		using (await ShowSourceContextAsync(createdFeature))
		{
			if (!isSplitCandidate)
			{
				await FocusCandidatesAsync(createdFeature, candidates);
			}
			if (view == null || !ReferenceEquals(view, MapView.Active))
				return null;
			using var selectedOverlay = new CandidateSelectionOverlay(view, isSplitCandidate);
			List<string> labels = candidates.Select(candidate => candidate.Label).ToList();
			string message = prompt + "\nNearest first.";
			void Highlight(int index) => TaskObservationService.Forget(
				selectedOverlay.UpdateAsync(candidates[index]), "Candidate selection highlight update failed.");

			Highlight(0);
			if (PlacementMapPrompt.UseMap)
			{
				int? index = await PlacementMapPrompt.ChooseAsync(view, title, message, labels, Highlight);
				return index.HasValue ? candidates[index.Value] : null;
			}

			var dialog = await ShowDialogAsync(() => new CandidateChoiceDialog(title, message, labels, Highlight));
			return ReferenceEquals(view, MapView.Active) && dialog.Result == CandidateChoiceResult.UseCandidate ? candidates[dialog.SelectedIndex] : null;
		}
	}

	private static async Task<IDisposable> ShowCandidateContextAsync(PlacedFeatureContext createdFeature, FeatureCandidate candidate, bool isSplitCandidate)
	{
		if (candidate == null)
		{
			return null;
		}
		return await ShowCandidateContextAsync(createdFeature, new FeatureCandidate[1] { candidate }, isSplitCandidate);
	}

	private static async Task<IDisposable> ShowSourceContextAsync(PlacedFeatureContext createdFeature)
	{
		if (createdFeature?.Geometry == null)
		{
			return null;
		}
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		return await QueuedTask.Run<IDisposable>((Func<IDisposable>)delegate
		{
			MapView active = MapView.Active;
			return (active != null) ? MappingExtensions.AddOverlay(active, createdFeature.Geometry, CreateSourceHintSymbol(createdFeature.Geometry, settings), -1.0) : null;
		}, TaskCreationOptions.None);
	}

	private static async Task<IDisposable> ShowCandidateContextAsync(PlacedFeatureContext createdFeature, IEnumerable<FeatureCandidate> candidates, bool isSplitCandidate)
	{
		List<FeatureCandidate> candidateList = (candidates ?? Enumerable.Empty<FeatureCandidate>()).Where((FeatureCandidate candidate) => candidate?.Layer != null && candidate.ObjectID > 0 && candidate.Geometry != null).ToList();
		if (candidateList.Count == 0)
		{
			return null;
		}
		if (!isSplitCandidate)
		{
			await FocusCandidatesAsync(createdFeature, candidateList);
		}
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		int num;
		if (!isSplitCandidate)
		{
			TemplateEditorSettings templateEditorSettings = settings;
			num = ((templateEditorSettings == null || !templateEditorSettings.HighlightAssociationCandidates) ? 1 : 0);
		}
		else
		{
			TemplateEditorSettings templateEditorSettings2 = settings;
			num = ((templateEditorSettings2 == null || !templateEditorSettings2.HighlightSplitCandidates) ? 1 : 0);
		}
		if (num != 0)
		{
			return null;
		}
		IDisposable overlay = null;
		long hintQueue = PlacementTiming.Start();
		await QueuedTask.Run((Action)delegate
		{
			PlacementTiming.Record("Hints: wait for map thread", hintQueue);
			long hints = PlacementTiming.Start();
			List<IDisposable> list = new List<IDisposable>();
			if (MapView.Active != null)
			{
				var symbols = new Dictionary<Type, CIMSymbolReference>();
				foreach (FeatureCandidate item in candidateList)
				{
					Type shapeType = item.Geometry.GetType();
					if (!symbols.TryGetValue(shapeType, out CIMSymbolReference symbol))
					{
						symbol = isSplitCandidate ? CreateSplitCandidateSymbol(item.Geometry, settings) : CreateAssociationTargetSymbol(item.Geometry, settings);
						symbols.Add(shapeType, symbol);
					}
					list.Add(MappingExtensions.AddOverlay(MapView.Active, item.Geometry, symbol, -1.0));
				}
				if (createdFeature?.Geometry != null)
				{
					list.Add(MappingExtensions.AddOverlay(MapView.Active, createdFeature.Geometry, CreateSourceHintSymbol(createdFeature.Geometry, settings), -1.0));
				}
			}
			overlay = new OverlayGroup(list);
			PlacementTiming.Record("Hints: submit candidate overlays", hints, list.Count);
		}, TaskCreationOptions.None);
		return overlay;
	}

	private static async Task FocusCandidatesAsync(PlacedFeatureContext createdFeature, IEnumerable<FeatureCandidate> candidates)
	{
		MapView view = MapView.Active;
		if (view == null)
		{
			return;
		}
		long focusCheck = PlacementTiming.Start();
		Envelope target = await QueuedTask.Run<Envelope>((Func<Envelope>)delegate
		{
			Envelope current = view.Extent;
			SpatialReference spatialReference = current?.SpatialReference;
			List<Geometry> geometries = (candidates ?? Enumerable.Empty<FeatureCandidate>())
				.Select(candidate => candidate?.Geometry)
				.Where(geometry => geometry != null)
				.ToList();
			if (createdFeature?.Geometry != null)
			{
				geometries.Add(createdFeature.Geometry);
			}
			if (geometries.Count == 0 || current == null)
			{
				return null;
			}
			double xmin = double.MaxValue;
			double ymin = double.MaxValue;
			double xmax = double.MinValue;
			double ymax = double.MinValue;
			foreach (Geometry geometry in geometries)
			{
				Envelope extent = ProjectGeometry(geometry, spatialReference).Extent;
				xmin = Math.Min(xmin, extent.XMin);
				ymin = Math.Min(ymin, extent.YMin);
				xmax = Math.Max(xmax, extent.XMax);
				ymax = Math.Max(ymax, extent.YMax);
			}
			if (xmin >= current.XMin && ymin >= current.YMin && xmax <= current.XMax && ymax <= current.YMax)
			{
				return null;
			}
			double xPadding = Math.Max((xmax - xmin) * 0.25, current.Width * 0.2);
			double yPadding = Math.Max((ymax - ymin) * 0.25, current.Height * 0.2);
			return EnvelopeBuilderEx.CreateEnvelope(xmin - xPadding, ymin - yPadding, xmax + xPadding, ymax + yPadding, spatialReference);
		}, TaskCreationOptions.None);
		PlacementTiming.Record("Hints: check target visibility", focusCheck);
		if (target != null && ReferenceEquals(view, MapView.Active))
		{
			long zoom = PlacementTiming.Start();
			await view.ZoomToAsync(target, TimeSpan.FromMilliseconds(150), true);
			PlacementTiming.Record("Hints: focus map on targets", zoom);
		}
	}

	private static CIMSymbolReference CreateSelectedCandidateSymbol(Geometry geometry, bool isSplitCandidate)
	{
		CIMColor val = ColorFactory.Instance.CreateRGBColor(255.0, 215.0, 0.0, isSplitCandidate ? 85.0 : 60.0);
		CIMColor val2 = ColorFactory.Instance.CreateRGBColor(255.0, 215.0, 0.0, 100.0);
		if (geometry is Polyline)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructLineSymbol(val2, 7.0, (SimpleLineStyle)0));
		}
		if (geometry is Polygon)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructPolygonSymbol(val, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(val2, 4.0, (SimpleLineStyle)0)));
		}
		return CreatePointHintSymbol(val, val2, 24.0, 3.0);
	}

	private static CIMSymbolReference CreateSourceHintSymbol(Geometry geometry, TemplateEditorSettings settings)
	{
		CIMColor val = CreateHintColor(settings?.HintSourceColorHex, "#00FF50", 75.0);
		CIMColor val2 = CreateHintColor(settings?.HintSourceColorHex, "#00FF50", 100.0);
		if (geometry is Polyline)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructLineSymbol(val2, 4.0, (SimpleLineStyle)0));
		}
		if (geometry is Polygon)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructPolygonSymbol(val, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(val2, 2.0, (SimpleLineStyle)0)));
		}
		return CreatePointHintSymbol(val, val2, 10.0, 1.5);
	}

	private static CIMSymbolReference CreateSplitCandidateSymbol(Geometry geometry, TemplateEditorSettings settings)
	{
		CIMColor val = CreateHintColor(settings?.HintSplitCandidateColorHex, "#FF0000", 60.0);
		CIMColor val2 = CreateHintColor(settings?.HintSplitCandidateColorHex, "#FF0000", 100.0);
		if (geometry is Polyline)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructLineSymbol(val2, 5.0, SimpleLineStyle.Dash));
		}
		if (geometry is Polygon)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructPolygonSymbol(val, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(val2, 3.0, SimpleLineStyle.Dash)));
		}
		return CreatePointHintSymbol(val, val2, 12.0, 1.75, SimpleMarkerStyle.Square);
	}

	private static CIMSymbolReference CreateAssociationTargetSymbol(Geometry geometry, TemplateEditorSettings settings)
	{
		CIMColor val = CreateHintColor(settings?.HintAssociationTargetColorHex, "#FF0000", 35.0);
		CIMColor val2 = CreateHintColor(settings?.HintAssociationTargetColorHex, "#FF0000", 100.0);
		if (geometry is Polyline)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructLineSymbol(val2, 5.0, SimpleLineStyle.Dot));
		}
		if (geometry is Polygon)
		{
			return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructPolygonSymbol(val, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(val2, 3.0, SimpleLineStyle.Dot)));
		}
		return CreatePointHintSymbol(val, val2, 19.0, 2.25);
	}

	private static CIMSymbolReference CreatePointHintSymbol(CIMColor fillColor, CIMColor outlineColor, double size, double outlineWidth, SimpleMarkerStyle markerStyle = SimpleMarkerStyle.Circle)
	{
		CIMPolygonSymbol symbol = SymbolFactory.Instance.ConstructPolygonSymbol(fillColor, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(outlineColor, outlineWidth, (SimpleLineStyle)0));
		CIMPointSymbol val = SymbolFactory.Instance.ConstructPointSymbol(fillColor, size, markerStyle);
		CIMSymbolLayer[] array = ((CIMMultiLayerSymbol)val).SymbolLayers ?? Array.Empty<CIMSymbolLayer>();
		foreach (CIMSymbolLayer val2 in array)
		{
			CIMVectorMarker val3 = (CIMVectorMarker)(object)((val2 is CIMVectorMarker) ? val2 : null);
			if (val3 != null && val3.MarkerGraphics != null)
			{
				CIMMarkerGraphic[] markerGraphics = val3.MarkerGraphics;
				foreach (CIMMarkerGraphic val4 in markerGraphics)
				{
					val4.Symbol = (CIMSymbol)(object)symbol;
				}
			}
		}
		return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)val);
	}

	private static CIMColor CreateHintColor(string hexColor, string fallbackHexColor, double alpha)
	{
		string text = NormalizeHintColor(hexColor, fallbackHexColor);
		int num = Convert.ToInt32(text.Substring(1, 2), 16);
		int num2 = Convert.ToInt32(text.Substring(3, 2), 16);
		int num3 = Convert.ToInt32(text.Substring(5, 2), 16);
		return ColorFactory.Instance.CreateRGBColor((double)num, (double)num2, (double)num3, alpha);
	}

	private static string NormalizeHintColor(string hexColor, string fallbackHexColor)
	{
		string text = (hexColor ?? string.Empty).Trim();
		if (text.StartsWith("#", StringComparison.Ordinal))
		{
			text = text.Substring(1);
		}
		if (text.Length != 6 || text.Any((char c) => !Uri.IsHexDigit(c)))
		{
			return fallbackHexColor;
		}
		return "#" + text;
	}

	private static async Task<MessageBoxResult> ShowMessageBoxAsync(string message, string title, MessageBoxButton buttons)
	{
		return await ((DispatcherObject)Application.Current).Dispatcher.InvokeAsync<MessageBoxResult>((Func<MessageBoxResult>)(() => DialogService.Show(message, title, buttons)));
	}

	internal static async Task<bool> ShowConfirmationAsync(string message, string title, string confirmLabel = "Yes", string cancelLabel = "No")
	{
		if (PlacementMapPrompt.UseMap && MapView.Active is MapView map)
		{
			return await PlacementMapPrompt.ConfirmAsync(map, title, message, confirmLabel, cancelLabel);
		}

		EnhancementConfirmationDialog dialog = await ShowDialogAsync(() => new EnhancementConfirmationDialog(title, message, confirmLabel, cancelLabel));
		return dialog.Accepted;
	}

	private static async Task<TDialog> ShowDialogAsync<TDialog>(Func<TDialog> createDialog) where TDialog : Window
	{
		long dispatch = PlacementTiming.Start();
		TaskCompletionSource<TDialog> completion = new TaskCompletionSource<TDialog>();
		await ((DispatcherObject)Application.Current).Dispatcher.InvokeAsync((Action)delegate
		{
			PlacementTiming.Record("Target dialog: wait for UI thread", dispatch);
			long render = PlacementTiming.Start();
			TDialog val = createDialog();
			if (render != 0)
			{
				void OnRendered(object sender, EventArgs args)
				{
					val.ContentRendered -= OnRendered;
					PlacementTiming.Record("Target dialog: construct and render", render);
				}
				val.ContentRendered += OnRendered;
			}
			Window window = Application.Current?.MainWindow;
			if (window != null && val != window)
			{
				val.Owner = window;
			}
			IDisposable decisionOutline = WindowPlacementHelper.ShowPendingMapDecision();
			val.Closed += delegate
			{
				decisionOutline?.Dispose();
				completion.TrySetResult(val);
			};
			val.Show();
		});
		return await completion.Task;
	}
}
