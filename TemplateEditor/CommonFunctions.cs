using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.UtilityNetwork;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Editing;
using ArcGIS.Desktop.Editing.Attributes;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using Domain = ArcGIS.Core.Data.Domain;
using Subtype = ArcGIS.Core.Data.Subtype;
using CodedValueDomain = ArcGIS.Core.Data.CodedValueDomain;
using RangeDomain = ArcGIS.Core.Data.RangeDomain;

namespace TemplateEditor;

internal static class CommonFunctions
{
	// Placement is assembled in two phases: build one ArcGIS EditOperation on
	// the MCT, then execute it before running optional association/enhancement
	// work. Keep ArcGIS rows and definitions inside their QueuedTask scope.
	private sealed class PlacementBuildResult
	{
		public EditOperation Operation { get; set; }

		public Action UpdateSelection { get; set; }

		public List<PlacedFeatureContext> CreatedFeatures { get; set; }

		public List<FeatureInfo> FeatureInfos { get; set; }

		public List<AssociationObject> ConfiguredAssociations { get; set; }

		public bool ApplyConfiguredAssociations { get; set; }

		public PlacementEnhancementResult InlineActions { get; set; }
	}

	private sealed class ConfiguredAssociationResult
	{
		public static ConfiguredAssociationResult Empty => new ConfiguredAssociationResult();

		public int AttemptedCount { get; set; }

		public List<ExistingAssociationPair> CreatedPairs { get; } = new List<ExistingAssociationPair>();

		public List<string> Failures { get; } = new List<string>();
		public List<string> Unresolved { get; } = new();
		public List<AssociationObject> Retryable { get; } = new();

		public int CreatedCount => CreatedPairs.Count;

		public int FailedCount => Math.Max(Failures.Count, AttemptedCount - CreatedCount);

		public bool HasFailures => FailedCount > 0;
	}

	private sealed class PlacementOptions
	{
		public static PlacementOptions Full { get; } = new PlacementOptions
		{
			OperationName = "Create template features",
			IncludeConfiguredAssociations = true,
			IncludeDefaultAttributes = true
		};

		public static PlacementOptions WithoutAssociations { get; } = new PlacementOptions
		{
			OperationName = "Create template features without associations",
			IncludeConfiguredAssociations = false,
			IncludeDefaultAttributes = true
		};

		public static PlacementOptions MinimalAttributes { get; } = new PlacementOptions
		{
			OperationName = "Create template features with minimal attributes",
			IncludeConfiguredAssociations = false,
			IncludeDefaultAttributes = false
		};

		public string OperationName { get; private set; }

		public bool IncludeConfiguredAssociations { get; private set; }

		public bool IncludeDefaultAttributes { get; private set; }
	}

	private static readonly Dictionary<string, bool> _simplePointTemplateCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

	private static readonly object _simplePointTemplateCacheLock = new object();

	private static CIMSymbolReference _cachedPreviewPointSymbol;

	private static CIMSymbolReference _cachedPreviewLineSymbol;

	private static CIMSymbolReference _cachedPreviewPolygonSymbol;

	internal static void ClearPreviewGeometryCache()
	{
		lock (_simplePointTemplateCacheLock)
		{
			_simplePointTemplateCache.Clear();
			_cachedPreviewPointSymbol = null;
			_cachedPreviewLineSymbol = null;
			_cachedPreviewPolygonSymbol = null;
		}
	}

	private static TemplateConfig GetLoadedTemplateConfigOrThrow()
	{
		TemplateConfig templates = AddinConfiguration.Templates;
		if (templates == null)
		{
			throw new InvalidOperationException("Template configuration is not loaded.");
		}
		templates.SimpleTemplates ??= new List<SimpleTemplate>();
		templates.GroupTemplates ??= new List<GroupTemplate>();
		return templates;
	}

	public static object GetObjectValue(object obj)
	{
		if (obj is not JsonElement jsonElement)
		{
			return obj;
		}
		return jsonElement.ValueKind switch
		{
			JsonValueKind.Number => jsonElement.TryGetInt64(out var value) ? ((double)value) : jsonElement.GetDouble(),
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			JsonValueKind.Null => null,
			_ => jsonElement.ToString(),
		};
	}

	public static async Task<GeometryType> GetTemplateGeometryTypeAsync(DisplayTemplate template)
	{
		TemplateConfig templates = GetLoadedTemplateConfigOrThrow();
		string templateName = template?.Name ?? AddinConfiguration.SelectedTemplate?.Name;
		if (string.IsNullOrWhiteSpace(templateName))
		{
			return (GeometryType)0;
		}
		if (template?.IsGroupChild ?? false)
		{
			SimpleTemplateReference childTemplateRef = TemplateCache.GetGroupChildReference(template);
			SimpleTemplate childTemplate = TemplateCache.GetSimpleTemplate(childTemplateRef);
			if (childTemplateRef == null || childTemplate == null)
			{
				throw new InvalidOperationException("Template part '" + templateName + "' was not found.");
			}
			if (TemplateCache.GetContainedPlacement(template) != null && HasConfiguredPlacementGeometry(childTemplateRef))
				return GeometryTypeHelper.PointGeometryType;
			GeometryType configuredChildSketchType = GetConfiguredSketchGeometryType(childTemplateRef);
			if (childTemplateRef.SketchType != null)
			{
				return configuredChildSketchType;
			}
			if (childTemplateRef.Polygon != null)
			{
				return (GeometryType)513;
			}
			return await GetSimpleTemplateGeometryTypeAsync(childTemplate);
		}
		SimpleTemplate simpleTemplate = templates.SimpleTemplates.FirstOrDefault((SimpleTemplate n) => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
		if (simpleTemplate != null)
		{
			return await GetSimpleTemplateGeometryTypeAsync(simpleTemplate);
		}
		GroupTemplate groupTemplate = templates.GroupTemplates.FirstOrDefault((GroupTemplate n) => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
		SimpleTemplateReference simpleTemplateRef = groupTemplate?.SimpleTemplates?.FirstOrDefault((SimpleTemplateReference n) => n.FeatureId == 1);
		if (simpleTemplateRef == null)
		{
			throw new InvalidOperationException("Template '" + templateName + "' does not have a sketch feature.");
		}
		GeometryType configuredSketchType = GetConfiguredSketchGeometryType(simpleTemplateRef);
		if (simpleTemplateRef.SketchType != null)
		{
			return configuredSketchType;
		}
		if (HasConfiguredPlacementGeometry(groupTemplate))
		{
			return (GeometryType)513;
		}
		SimpleTemplate referencedTemplate = TemplateCache.GetSimpleTemplate(simpleTemplateRef);
		return (referencedTemplate != null) ? (await GetSimpleTemplateGeometryTypeAsync(referencedTemplate)) : configuredSketchType;
	}

	private static GeometryType GetConfiguredSketchGeometryType(SimpleTemplateReference simpleTemplateRef)
	{
		return simpleTemplateRef?.SketchType?.ToUpperInvariant() switch
		{
			"LINE" => GeometryTypeHelper.PolylineGeometryType,
			"POLYGON" => GeometryTypeHelper.PolygonGeometryType,
			_ => GeometryTypeHelper.PointGeometryType
		};
	}

	private static bool HasConfiguredPlacementGeometry(GroupTemplate groupTemplate)
	{
		return groupTemplate != null && groupTemplate.SimpleTemplates?.Any((SimpleTemplateReference n) => n.Location != null || n.Line != null || n.Polygon != null) == true;
	}

	private static bool HasConfiguredPlacementGeometry(SimpleTemplateReference templateRef)
	{
		return templateRef?.Location != null || templateRef?.Line != null || templateRef?.Polygon != null;
	}

	private static async Task<GeometryType> GetSimpleTemplateGeometryTypeAsync(SimpleTemplate simpleTemplate)
	{
		if (simpleTemplate == null || !IsFeatureLayerTemplate(simpleTemplate))
		{
			return (GeometryType)0;
		}
		FeatureLayer layer = await MapMemberLookupService.GetFeatureLayerByNameAsync(simpleTemplate.SubtypeLayer, simpleTemplate.GroupLayer);
		if (layer == null)
		{
			throw new InvalidOperationException($"Layer '{simpleTemplate.GroupLayer}/{simpleTemplate.SubtypeLayer}' was not found for template '{simpleTemplate.Name}'.");
		}
		return await QueuedTask.Run<GeometryType>((Func<GeometryType>)delegate
		{
			return GetFeatureLayerShapeType(layer);
		}, TaskCreationOptions.None);
	}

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

	public static async Task<bool> CreateFeatures(Geometry sketchGeometry, double rotationDegrees = 0.0, MapPoint splitPointOverride = null, LineTerminalSelection lineTerminals = null)
	{
		// Placement is staged: validate the request, build one edit operation,
		// execute it, then run associations and post-placement enhancements.
		if (sketchGeometry == null)
		{
			EditorDockpaneViewModel.SetPlacementStatus("Ready. Please select a template to place.");
			DialogService.Show("Click the map or finish the sketch to place the template.", "Template Editor");
			return false;
		}
		TemplateConfig templates = GetLoadedTemplateConfigOrThrow();
		DisplayTemplate selectedTemplate = AddinConfiguration.SelectedTemplate;
		string templateName = selectedTemplate?.Name;
		if (string.IsNullOrWhiteSpace(templateName))
		{
			EditorDockpaneViewModel.SetPlacementStatus("Ready. Please select a template to place.");
			DialogService.Show("Choose a template before placing features.", "Template Editor");
			return false;
		}
		PlacementAttributeOverrideService.BeginPlacement(selectedTemplate);
		bool committed = false;
		MapView placementView = MapView.Active;
		void MarkCommitted() => committed = true;
		try
		{
			EditorDockpaneViewModel.SetPlacementStatus("Preparing " + selectedTemplate.DisplayName + ": checking the target version and placement options...");
			string defaultVersionMessage = await GetDefaultVersionPlacementBlockMessageAsync(selectedTemplate);
			if (defaultVersionMessage != null)
			{
				EditorDockpaneViewModel.SetPlacementStatus("Blocked: switch from DEFAULT to a named version before placing.");
				DialogService.Show(defaultVersionMessage, "Placement Blocked");
				return false;
			}
			var containedPlacement = TemplateCache.GetContainedPlacement(selectedTemplate);
			if (selectedTemplate.IsGroupChild && containedPlacement == null)
			{
				return await CreateGroupChildFeature(selectedTemplate, sketchGeometry, rotationDegrees, splitPointOverride, lineTerminals, MarkCommitted, placementView);
			}
			bool isSimpleTemplate = containedPlacement == null &&
				templates.SimpleTemplates.Any((SimpleTemplate n) => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
			if (isSimpleTemplate)
			{
				SimpleTemplate simpleTemplate = templates.SimpleTemplates.FirstOrDefault((SimpleTemplate n) => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
				if (!IsStructureJunctionObjectTemplate(simpleTemplate) && !IsFeatureLayerTemplate(simpleTemplate) && !ConfirmCreateNonSpatialTemplate(simpleTemplate))
				{
					return false;
				}
			}
			long buildTiming = PlacementTiming.Start();
			PlacementBuildResult placement = await BuildPlacementOperationAsync(containedPlacement == null ? templateName : selectedTemplate.ParentTemplateName,
				sketchGeometry, isSimpleTemplate, PlacementOptions.Full, rotationDegrees, splitPointOverride, lineTerminals, containedPlacement: containedPlacement);
			PlacementTiming.Record("Placement: build edits", buildTiming, placement.FeatureInfos.Count);
			EditorDockpaneViewModel.SetPlacementStatus("Creating " + selectedTemplate.DisplayName + ": adding features, rows, and configured attributes...");
			long createTiming = PlacementTiming.Start();
			string errorMessage = await ExecutePlacementOperationAsync(placement.Operation, placement.UpdateSelection, placementView);
			PlacementTiming.Record("Placement: execute feature and row edits", createTiming);
			if (errorMessage == null)
			{
				MarkCommitted();
				await PopulateFeatureInfoDetailsAsync(placement.FeatureInfos);
				ConfiguredAssociationResult associationResult = ConfiguredAssociationResult.Empty;
				if (placement.ApplyConfiguredAssociations)
				{
					EditorDockpaneViewModel.SetPlacementStatus("Associating " + selectedTemplate.DisplayName + ": creating " + placement.ConfiguredAssociations.Count + " configured association(s)...");
					long associationTiming = PlacementTiming.Start();
					associationResult = await ExecuteConfiguredAssociationsAsync(placement, placementView);
					PlacementTiming.Record("Placement: configured associations including review", associationTiming, associationResult.AttemptedCount);
				}
				EditorDockpaneViewModel.SetPlacementStatus("Finishing " + selectedTemplate.DisplayName + ": checking split and containment options...");
				PlacementEnhancementResult enhancements = await FinalizePlacementAsync(placement.CreatedFeatures, applyPostPlacementEnhancements: true, associationResult.CreatedPairs);
				enhancements.Include(placement.InlineActions);
				bool hasWarnings = associationResult.HasFailures || enhancements.HasFailures || PlacementAttributeOverrideService.HasPlacementWarnings();
				EditorDockpaneViewModel.PostPlacementSummary(BuildPlacementSummary(selectedTemplate.CardTitle, selectedTemplate.Description, placement, associationResult, enhancements), AppendPlacementWarnings(BuildPlacementSummaryDetails(associationResult, enhancements)), hasWarnings);
				return true;
			}
			EditorDockpaneViewModel.SetPlacementStatus("Placement failed. Choose a fallback option or cancel.");
			return ReferenceEquals(placementView, MapView.Active) &&
				await TryPlaceWithFallbacksAsync(selectedTemplate, sketchGeometry, isSimpleTemplate, errorMessage, rotationDegrees, lineTerminals, containedPlacement, MarkCommitted, placementView);
		}
		catch (OperationCanceledException) when (!committed)
		{
			EditorDockpaneViewModel.SetPlacementStatus("Ready. Please select a template to place.");
			return false;
		}
		catch (Exception ex2)
		{
			LogService.LogException("CreateFeatures failed.", ex2);
			if (committed)
			{
				EditorDockpaneViewModel.PostPlacementSummary("Features or rows were created.", "A follow-up action did not finish. Review the edits before placing again.\n\n" + ex2.Message, warning: true);
				return true;
			}
			EditorDockpaneViewModel.SetPlacementStatus("Placement failed. See message for details.");
			DialogService.ShowError("Template placement failed. Correct the issue before trying again.\n\n" + ex2.Message, "Template Editor");
			return false;
		}
		finally
		{
			PlacementAttributeOverrideService.EndPlacementAttempt(committed);
			EditorDockpaneViewModel.RefreshSettingsStatus();
		}
	}

	private static async Task<string> GetDefaultVersionPlacementBlockMessageAsync(DisplayTemplate selectedTemplate)
	{
		TemplateEditorSettings settings = AddinConfiguration.Settings;
		if (settings == null || !settings.PreventDefaultVersionPlacement || selectedTemplate == null)
		{
			return null;
		}
		List<string> defaultVersionTargets = await QueuedTask.Run<List<string>>((Func<List<string>>)(() => GetDefaultVersionPlacementTargets(selectedTemplate)), TaskCreationOptions.None);
		if (defaultVersionTargets.Count == 0)
		{
			return null;
		}
		string targets = string.Join("\n", from target in defaultVersionTargets.Distinct<string>(StringComparer.OrdinalIgnoreCase).OrderBy<string, string>((string target) => target, StringComparer.OrdinalIgnoreCase)
										   select "- " + target);
		return "Switch to a named version to place this template.\n\nTargets connected to DEFAULT\n" + targets;
	}

	private static List<string> GetDefaultVersionPlacementTargets(DisplayTemplate selectedTemplate)
	{
		return (from mapMember in GetPlacementTargetMapMembers(selectedTemplate)
				where IsDefaultVersionConnection(mapMember)
				select mapMember.Name into name
				where !string.IsNullOrWhiteSpace(name)
				select name).ToList();
	}

	private static IEnumerable<MapMember> GetPlacementTargetMapMembers(DisplayTemplate selectedTemplate)
	{
		foreach (SimpleTemplate template in UniquePlacementTargets(GetPlacementTargetTemplates(selectedTemplate)))
		{
			MapMember mapMember = GetMapMemberForTemplate(template);
			if (mapMember != null)
			{
				yield return mapMember;
			}
		}
	}

	private static IEnumerable<SimpleTemplate> UniquePlacementTargets(IEnumerable<SimpleTemplate> templates) =>
		templates.Where(template => template != null)
			.GroupBy(template => template.GroupLayer ?? "", StringComparer.OrdinalIgnoreCase)
			.SelectMany(group => group.DistinctBy(template => template.SubtypeLayer, StringComparer.OrdinalIgnoreCase));

	private static IEnumerable<SimpleTemplate> GetPlacementTargetTemplates(DisplayTemplate selectedTemplate)
	{
		if (TemplateCache.GetContainedPlacement(selectedTemplate) is { } containedPlacement)
		{
			foreach (var part in containedPlacement.Parts)
				yield return TemplateCache.GetSimpleTemplate(part);
			yield break;
		}
		if (selectedTemplate?.IsGroupChild ?? false)
		{
			yield return TemplateCache.GetSimpleTemplate(TemplateCache.GetGroupChildReference(selectedTemplate));
			yield break;
		}
		SimpleTemplate simpleTemplate = TemplateCache.GetSimpleTemplate(selectedTemplate?.Name);
		if (simpleTemplate != null)
		{
			yield return simpleTemplate;
			yield break;
		}
		IEnumerable<SimpleTemplateReference> enumerable = TemplateCache.GetGroupTemplate(selectedTemplate?.Name)?.SimpleTemplates;
		foreach (SimpleTemplateReference templateRef in enumerable ?? Enumerable.Empty<SimpleTemplateReference>())
		{
			yield return TemplateCache.GetSimpleTemplate(templateRef);
		}
	}

	private static bool IsDefaultVersionConnection(MapMember mapMember)
	{
		if (mapMember == null)
		{
			return false;
		}
		try
		{
			return GetConnectionVersionNames(mapMember.GetDataConnection()).Any(IsDefaultVersionName);
		}
		catch (Exception exception)
		{
			LogService.LogException("Could not inspect connection version information for map member '" + mapMember.Name + "'.", exception);
			return false;
		}
	}

	private static IEnumerable<string> GetConnectionVersionNames(object value)
	{
		return GetConnectionVersionNames(value, new HashSet<object>(ReferenceEqualityComparer.Instance));
	}

	private static IEnumerable<string> GetConnectionVersionNames(object value, HashSet<object> visited)
	{
		if (value == null || value is string || !visited.Add(value))
		{
			yield break;
		}
		Type type = value.GetType();
		PropertyInfo[] properties = type.GetProperties();
		foreach (PropertyInfo property in properties)
		{
			if (!property.CanRead || property.GetIndexParameters().Length != 0)
			{
				continue;
			}
			object propertyValue;
			try
			{
				propertyValue = property.GetValue(value);
			}
			catch (Exception ex)
			{
				LogService.LogException(exception: ex, context: $"Could not inspect connection property '{property.Name}' on type '{type.FullName}'.");
				continue;
			}
			if (propertyValue is string text)
			{
				if (string.Equals(property.Name, "GdbVersion", StringComparison.OrdinalIgnoreCase))
				{
					yield return text;
				}
				if (string.Equals(property.Name, "WorkspaceConnectionString", StringComparison.OrdinalIgnoreCase))
				{
					string version = GetVersionFromConnectionString(text);
					if (!string.IsNullOrWhiteSpace(version))
					{
						yield return version;
					}
				}
				continue;
			}
			IEnumerable enumerable = propertyValue as IEnumerable;
			if (enumerable != null && !(propertyValue is string))
			{
				foreach (object item in enumerable)
				{
					foreach (string connectionVersionName in GetConnectionVersionNames(item, visited))
					{
						yield return connectionVersionName;
					}
				}
			}
			else
			{
				if (propertyValue == null || !(propertyValue.GetType().Namespace?.StartsWith("ArcGIS.Core.CIM", StringComparison.Ordinal) ?? false))
				{
					continue;
				}
				foreach (string connectionVersionName2 in GetConnectionVersionNames(propertyValue, visited))
				{
					yield return connectionVersionName2;
				}
			}
		}
	}

	private static string GetVersionFromConnectionString(string connectionString)
	{
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			return null;
		}
		string[] array = connectionString.Split(';');
		foreach (string text in array)
		{
			string[] array2 = text.Split(new char[1] { '=' }, 2);
			if (array2.Length == 2 && string.Equals(array2[0].Trim(), "VERSION", StringComparison.OrdinalIgnoreCase))
			{
				return array2[1].Trim();
			}
		}
		return null;
	}

	private static bool IsDefaultVersionName(string versionName)
	{
		if (string.IsNullOrWhiteSpace(versionName))
		{
			return false;
		}
		string text = versionName.Trim();
		return string.Equals(text, "DEFAULT", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "SDE.DEFAULT", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".DEFAULT", StringComparison.OrdinalIgnoreCase);
	}

	private static async Task<bool> CreateGroupChildFeature(DisplayTemplate childTemplate, Geometry sketchGeometry, double rotationDegrees, MapPoint splitPointOverride, LineTerminalSelection lineTerminals, Action markCommitted, MapView expectedView)
	{
		GetLoadedTemplateConfigOrThrow();
		SimpleTemplateReference childTemplateRef = TemplateCache.GetGroupChildReference(childTemplate);
		SimpleTemplate template = TemplateCache.GetSimpleTemplate(childTemplateRef);
		if (childTemplateRef == null || template == null)
		{
			throw new InvalidOperationException("Template part '" + childTemplate?.DisplayName + "' was not found.");
		}
		EditorDockpaneViewModel.SetPlacementStatus("Creating " + childTemplate.DisplayName + ": adding the selected template part...");
		EditOperation operation = new EditOperation
		{
			Name = "Create template part",
			ProgressMessage = "Creating template part...",
			ShowProgressor = true,
			SelectNewFeatures = true
		};
		List<PlacedFeatureContext> createdFeatures = new List<PlacedFeatureContext>();
		PlacementEnhancementResult inlineActions = new PlacementEnhancementResult();
		Geometry featureGeometry = CreateGeometryForSingleGroupPart(childTemplateRef, sketchGeometry, rotationDegrees);
		Action updateSelection = null;
		if (IsStructureJunctionObjectTemplate(template))
		{
			updateSelection = await CreateSJOAttachmentsForPoles(template, featureGeometry, operation, PlacementOptions.Full, inlineActions.RecordAssociation, inlineActions.RecordNonSpatialRow);
		}
		else if (!IsFeatureLayerTemplate(template))
		{
			await CreateTableRowWithAutoAssociationAsync(template, featureGeometry, operation, PlacementOptions.Full, childTemplate.ParentTemplateName, childTemplate.FeatureId, inlineActions.RecordAssociation, inlineActions.RecordNonSpatialRow);
		}
		else
		{
			TryTrackPlacedFeature(createdFeatures, template, featureGeometry, await CreateFeatureOrRowFromSimpleTemplate(template, featureGeometry, operation, includeDefaultAttributes: true, rotationDegrees, childTemplate.ParentTemplateName, childTemplate.FeatureId, lineTerminals), IsPlacementEnhancementCandidate(childTemplateRef), splitPointOverride);
		}
		string errorMessage = await ExecutePlacementOperationAsync(operation, updateSelection, expectedView);
		if (errorMessage != null)
		{
			EditorDockpaneViewModel.SetPlacementStatus("Template part placement failed. See message for details.");
			DialogService.ShowError("Template part placement failed.\n\n" + CleanErrorMessage(errorMessage), "Template Editor");
			return false;
		}
		markCommitted();
		EditorDockpaneViewModel.SetPlacementStatus("Finishing " + childTemplate.DisplayName + ": checking split and containment options...");
		PlacementEnhancementResult enhancements = await FinalizePlacementAsync(createdFeatures, applyPostPlacementEnhancements: true);
		enhancements.Include(inlineActions);
		bool hasWarnings = enhancements.HasFailures || PlacementAttributeOverrideService.HasPlacementWarnings();
		string childSummary = BuildPlacementHeading(childTemplate.CardTitle, childTemplate.Description);
		if (inlineActions.NonSpatialRowCount > 0)
			childSummary += $"\nCreated {inlineActions.NonSpatialRowCount} non-spatial {(inlineActions.NonSpatialRowCount == 1 ? "row" : "rows")}.";
		else if (createdFeatures.Count > 0)
			childSummary += $"\nCreated {createdFeatures.Count} {(createdFeatures.Count == 1 ? "feature" : "features")}.";
		EditorDockpaneViewModel.PostPlacementSummary(AppendEnhancementSummary(childSummary, enhancements), AppendPlacementWarnings(BuildPlacementSummaryDetails(null, enhancements)), hasWarnings);
		return true;
	}

	private static async Task<bool> TryPlaceWithFallbacksAsync(DisplayTemplate selectedTemplate, Geometry sketchGeometry, bool isSimpleTemplate, string originalErrorMessage, double rotationDegrees, LineTerminalSelection lineTerminals, ContainedTemplatePlacement containedPlacement, Action markCommitted, MapView expectedView)
	{
		string templateName = selectedTemplate.Name;
		string groupName = containedPlacement == null ? templateName : selectedTemplate.ParentTemplateName;
		// Fallbacks let the user keep the core feature placement when optional
		// configured associations or defaults are what caused ArcGIS to reject it.
		if (DialogService.Show(CleanErrorMessage(originalErrorMessage), "Placement Failed", new DialogButtonChoice("Retry without associations", MessageBoxResult.Yes, isPrimary: true), new DialogButtonChoice("Cancel", MessageBoxResult.No, isPrimary: false, isCancel: true)) == MessageBoxResult.Yes)
		{
			EditorDockpaneViewModel.SetPlacementStatus("Retrying " + templateName + ": placing without configured associations...");
			PlacementBuildResult placementWithoutAssociations = await BuildPlacementOperationAsync(groupName, sketchGeometry, isSimpleTemplate, PlacementOptions.WithoutAssociations, rotationDegrees, lineTerminals: lineTerminals, containedPlacement: containedPlacement);
			string associationFallbackError = await ExecutePlacementOperationAsync(placementWithoutAssociations.Operation, expectedView: expectedView);
			if (associationFallbackError == null)
			{
				markCommitted();
				await PopulateFeatureInfoDetailsAsync(placementWithoutAssociations.FeatureInfos);
				await FinalizePlacementAsync(placementWithoutAssociations.CreatedFeatures, applyPostPlacementEnhancements: false);
				EditorDockpaneViewModel.PostPlacementSummary(BuildPlacementSummary(AddinConfiguration.SelectedTemplate?.CardTitle ?? templateName, AddinConfiguration.SelectedTemplate?.Description, placementWithoutAssociations, enhancements: placementWithoutAssociations.InlineActions), AppendPlacementWarnings("Placed without configured associations."), warning: true);
				return true;
			}
			originalErrorMessage = associationFallbackError;
		}
		if (DialogService.Show("Retry with subtype and required attributes only.\n\n" + CleanErrorMessage(originalErrorMessage), "Placement Still Failed", new DialogButtonChoice("Retry with required fields", MessageBoxResult.Yes, isPrimary: true), new DialogButtonChoice("Cancel", MessageBoxResult.No, isPrimary: false, isCancel: true)) == MessageBoxResult.Yes)
		{
			EditorDockpaneViewModel.SetPlacementStatus("Retrying " + templateName + ": placing with only subtype and required attributes...");
			PlacementBuildResult minimalPlacement = await BuildPlacementOperationAsync(groupName, sketchGeometry, isSimpleTemplate, PlacementOptions.MinimalAttributes, rotationDegrees, lineTerminals: lineTerminals, containedPlacement: containedPlacement);
			string minimalError = await ExecutePlacementOperationAsync(minimalPlacement.Operation, expectedView: expectedView);
			if (minimalError == null)
			{
				markCommitted();
				await PopulateFeatureInfoDetailsAsync(minimalPlacement.FeatureInfos);
				await FinalizePlacementAsync(minimalPlacement.CreatedFeatures, applyPostPlacementEnhancements: false);
				EditorDockpaneViewModel.PostPlacementSummary(BuildPlacementSummary(AddinConfiguration.SelectedTemplate?.CardTitle ?? templateName, AddinConfiguration.SelectedTemplate?.Description, minimalPlacement, enhancements: minimalPlacement.InlineActions), AppendPlacementWarnings("Used only subtype and required attributes; no configured associations."), warning: true);
				return true;
			}
			originalErrorMessage = minimalError;
		}
		EditorDockpaneViewModel.SetPlacementStatus("Placement failed. See message for details.");
		DialogService.ShowError("Template placement failed.\n\n" + CleanErrorMessage(originalErrorMessage), "Template Editor");
		return false;
	}

	private static string BuildPlacementSummary(string templateName, string description, PlacementBuildResult placement, ConfiguredAssociationResult associationResult = null, PlacementEnhancementResult enhancements = null)
	{
		int featureCount = placement?.FeatureInfos?.Count(info => info.IsSpatialFeature) ?? 0;
		int rowCount = (placement?.FeatureInfos?.Count(info => !info.IsSpatialFeature) ?? 0) + (placement?.InlineActions?.NonSpatialRowCount ?? 0);
		if (placement?.FeatureInfos?.Count == 0)
			featureCount = placement.CreatedFeatures?.Count ?? 0;
		int associationCount = associationResult?.CreatedCount ?? 0;
		List<string> created = new List<string>();
		if (featureCount > 0)
			created.Add($"{featureCount} {(featureCount == 1 ? "feature" : "features")}");
		if (rowCount > 0)
			created.Add($"{rowCount} non-spatial {(rowCount == 1 ? "row" : "rows")}");
		if (associationCount > 0 && placement?.ApplyConfiguredAssociations == true)
			created.Add($"{associationCount} configured {(associationCount == 1 ? "association" : "associations")}");
		string heading = BuildPlacementHeading(templateName, description);
		string summary = created.Count == 0 ? heading : heading + "\nCreated " + string.Join(", ", created) + ".";
		return AppendEnhancementSummary(summary, enhancements);
	}

	private static string BuildPlacementHeading(string templateName, string description) =>
		"Placed Template: " + templateName +
		(string.IsNullOrWhiteSpace(description) ? string.Empty : "\n" + description.Trim().TrimEnd('.'));

	private static string AppendEnhancementSummary(string summary, PlacementEnhancementResult enhancements)
	{
		if (enhancements == null || (enhancements.SplitCount == 0 && enhancements.AssociationCount == 0))
			return summary;
		List<string> actions = new List<string>();
		if (enhancements.SplitCount > 0)
			actions.Add($"split {enhancements.SplitCount} {(enhancements.SplitCount == 1 ? "line" : "lines")}");
		foreach (var association in enhancements.Associations.OrderBy(pair => (int)pair.Key))
		{
			string type = (int)association.Key switch
			{
				1 => "junction connectivity",
				2 => "containment",
				3 => "structural attachment",
				4 => "from-side connectivity",
				5 => "midspan connectivity",
				6 => "to-side connectivity",
				_ => "additional"
			};
			actions.Add($"created {association.Value} {type} {(association.Value == 1 ? "association" : "associations")}");
		}
		return summary + "\nOther actions\n" + string.Join("\n", actions.Select(action => "\u2022 " + action));
	}

	private static string BuildPlacementSummaryDetails(ConfiguredAssociationResult associationResult, PlacementEnhancementResult enhancements = null)
	{
		List<string> details = new List<string>();
		if (associationResult?.HasFailures == true)
			details.Add($"{associationResult.FailedCount} configured association(s) could not be created. Review the diagnostics and verify the placed template before continuing.");
		if (enhancements?.HasFailures == true)
			details.Add("Some post-placement actions failed or were skipped. Review the diagnostics.");
		return details.Count == 0 ? null : string.Join("\n", details);
	}

	private static string AppendPlacementWarnings(string details)
	{
		string text = PlacementAttributeOverrideService.ConsumePlacementWarnings();
		if (string.IsNullOrWhiteSpace(text))
		{
			return details;
		}
		return string.IsNullOrWhiteSpace(details) ? text : (details + "\n" + text);
	}

	internal static async Task<PlacementTestResult> TestPlacementAsync(PlacementTestCase test, Func<GeometryType, Geometry> testSketch,
		MapView testMap, string testWorkspace)
	{
		bool created = false;
		string stage = "Test targets";
		try
		{
			var targets = test.Targets.ToArray();
			if (targets.Length == 0 || targets.Any(part => part == null))
				throw new InvalidOperationException("One or more template parts cannot be resolved.");

			stage = "Generate sketch";
			bool isSimple = test.Group == null;
			var root = test.Group?.SimpleTemplates.FirstOrDefault(part => part.FeatureId == 1);
			var type = root?.SketchType != null ? GetConfiguredSketchGeometryType(root)
				: HasConfiguredPlacementGeometry(test.Group) || HasConfiguredSimpleGeometry(test.Simple) ? GeometryTypeHelper.PointGeometryType
				: await GetSimpleTemplateGeometryTypeAsync(isSimple ? test.Simple : test.Definitions.GetValueOrDefault(root));
			var sketch = testSketch(type);
			stage = "Build edits";
			var placement = await BuildPlacementOperationAsync(test.Name, sketch, isSimple,
				PlacementOptions.Full, 0, testCase: test, testWorkspace: testWorkspace);
			stage = "Create features and rows";
			string error = await ExecutePlacementOperationAsync(placement.Operation, expectedView: testMap,
				verifyTargets: () => placement.FeatureInfos.ForEach(info => VerifyTestTarget(info.MapMember, testWorkspace)));
			if (!placement.Operation.IsSucceeded)
				return new PlacementTestResult(test.Name, "Failed", stage + ": " + CleanErrorMessage(error));

			created = true;
			int features = targets.Count(IsFeatureLayerTemplate);
			string counts = $"{features} features, {targets.Length - features} table rows.";
			stage = "Configured associations";
			if (placement.ApplyConfiguredAssociations && placement.ConfiguredAssociations.Count > 0)
			{
				if (!ReferenceEquals(testMap, MapView.Active)) throw new InvalidOperationException("The active test map changed.");
				await PopulateFeatureInfoDetailsAsync(placement.FeatureInfos);
				var result = new ConfiguredAssociationResult { AttemptedCount = placement.ConfiguredAssociations.Count };
				await ExecuteConfiguredAssociationsWithDiagnosticsAsync(placement, result, testMap, testWorkspace: testWorkspace);
				counts += $" {result.CreatedCount}/{result.AttemptedCount} configured associations created.";
				if (result.HasFailures)
					return new PlacementTestResult(test.Name, "Partially placed", counts + "\n" + string.Join("\n", result.Failures));
			}
			return new PlacementTestResult(test.Name, "Placed", counts);
		}
		catch (Exception exception)
		{
			LogService.LogException($"Placement test failed for '{test.Name}' during {stage}.", exception);
			return new PlacementTestResult(test.Name, created ? "Partially placed" : "Failed", stage + ": " + exception.Message);
		}
	}

	private static async Task<PlacementBuildResult> BuildPlacementOperationAsync(string templateName, Geometry sketchGeometry, bool isSimpleTemplate, PlacementOptions options, double rotationDegrees, MapPoint splitPointOverride = null, LineTerminalSelection lineTerminals = null, ContainedTemplatePlacement containedPlacement = null, PlacementTestCase testCase = null, string testWorkspace = null)
	{
		// Build first, execute later. The returned feature info tokens are resolved
		// after execution and then used to create utility-network associations.
		EditOperation operation = new EditOperation
		{
			Name = testCase != null ? "Test placement: " + templateName : options.OperationName,
			ProgressMessage = "Placing template features...",
			ShowProgressor = testCase == null,
			SelectNewFeatures = testCase == null
		};
		List<PlacedFeatureContext> createdFeatures = new List<PlacedFeatureContext>();
		List<FeatureInfo> featureInfos = new List<FeatureInfo>();
		List<AssociationObject> configuredAssociations = new List<AssociationObject>();
		PlacementEnhancementResult inlineActions = new PlacementEnhancementResult();
		Action updateSelection = null;
		if (!isSimpleTemplate)
		{
			await BuildGroupPlacementOperationAsync(templateName, sketchGeometry, operation, createdFeatures, featureInfos, configuredAssociations, options, rotationDegrees, splitPointOverride, lineTerminals, containedPlacement, testCase, testWorkspace);
		}
		else
		{
			SimpleTemplate template = testCase?.Simple ?? GetLoadedTemplateConfigOrThrow().SimpleTemplates.FirstOrDefault(n => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
			if (template == null)
			{
				throw new InvalidOperationException("Simple template '" + templateName + "' was not found.");
			}
			if (testCase != null)
			{
				var info = new FeatureInfo { Template = template };
				await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes,
					testWorkspace: testWorkspace, recordTarget: member => info.MapMember = member);
				featureInfos.Add(info);
			}
			else if (IsStructureJunctionObjectTemplate(template))
			{
				updateSelection = await CreateSJOAttachmentsForPoles(template, sketchGeometry, operation, options, inlineActions.RecordAssociation, inlineActions.RecordNonSpatialRow);
			}
			else if (!IsFeatureLayerTemplate(template))
			{
				await CreateTableRowWithAutoAssociationAsync(template, sketchGeometry, operation, options, onAssociationQueued: inlineActions.RecordAssociation, onRowQueued: inlineActions.RecordNonSpatialRow);
			}
			else
			{
				TryTrackPlacedFeature(createdFeatures, template, sketchGeometry, await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes, rotationDegrees, lineTerminals: lineTerminals), allowPlacementEnhancements: true, splitPointOverride);
			}
		}
		return new PlacementBuildResult
		{
			Operation = operation,
			UpdateSelection = updateSelection,
			CreatedFeatures = createdFeatures,
			FeatureInfos = featureInfos,
			ConfiguredAssociations = configuredAssociations,
			InlineActions = inlineActions,
			ApplyConfiguredAssociations = (!isSimpleTemplate && options.IncludeConfiguredAssociations)
		};
	}

	private static async Task BuildGroupPlacementOperationAsync(string templateName, Geometry sketchGeometry, EditOperation operation, List<PlacedFeatureContext> createdFeatures, List<FeatureInfo> featureTokens, List<AssociationObject> configuredAssociations, PlacementOptions options, double rotationDegrees, MapPoint splitPointOverride, LineTerminalSelection lineTerminals, ContainedTemplatePlacement containedPlacement, PlacementTestCase testCase, string testWorkspace)
	{
		GroupTemplate groupTemplate = testCase?.Group ?? GetLoadedTemplateConfigOrThrow().GroupTemplates.FirstOrDefault(n => string.Equals(n.Name, templateName, StringComparison.OrdinalIgnoreCase));
		if (groupTemplate == null)
		{
			throw new InvalidOperationException("Group template '" + templateName + "' was not found.");
		}
		MapPoint branchAnchor = containedPlacement == null ? null : sketchGeometry as MapPoint ?? (sketchGeometry as Multipart)?.Points.FirstOrDefault();
		int anchorPartId = containedPlacement?.Root.FeatureId ?? 1;
		foreach (SimpleTemplateReference simpleTemplateRef in containedPlacement?.Parts ?? groupTemplate.SimpleTemplates)
		{
			// FeatureId is the bridge between each generated row/feature and the
			// association definitions in the group template JSON.
			SimpleTemplate template = testCase == null ? TemplateCache.GetSimpleTemplate(simpleTemplateRef) : testCase.Definitions.GetValueOrDefault(simpleTemplateRef);
			if (template == null)
			{
				throw new InvalidOperationException($"Group template '{groupTemplate.Name}' references missing simple template '{simpleTemplateRef.Name}'.");
			}
			Geometry featureGeometry;
			RowToken token;
			var info = new FeatureInfo { FeatureId = simpleTemplateRef.FeatureId, Template = template, IsSpatialFeature = IsFeatureLayerTemplate(template) };
			try
			{
				bool hasConfiguredGeometry = HasConfiguredPlacementGeometry(simpleTemplateRef);
				if (containedPlacement != null && hasConfiguredGeometry)
					featureGeometry = CreateGeometryForTemplate(simpleTemplateRef, branchAnchor, rotationDegrees, containedPlacement.Origin);
				else if (containedPlacement != null && branchAnchor != null && sketchGeometry is not MapPoint &&
					simpleTemplateRef.FeatureId != anchorPartId && GeometryTypeHelper.IsPoint(await GetSimpleTemplateGeometryTypeAsync(template)))
					featureGeometry = branchAnchor;
				else
					featureGeometry = CreateGeometryForTemplate(simpleTemplateRef, sketchGeometry, rotationDegrees);
				token = await CreateFeatureOrRowFromSimpleTemplate(template, featureGeometry, operation, options.IncludeDefaultAttributes,
					rotationDegrees, groupTemplate.Name, simpleTemplateRef.FeatureId,
					simpleTemplateRef.FeatureId == anchorPartId && ReferenceEquals(featureGeometry, sketchGeometry) ? lineTerminals : null,
					testWorkspace, member => info.MapMember = member);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				throw new InvalidOperationException($"Part {simpleTemplateRef.FeatureId} ({template.Name}): {exception.Message}", exception);
			}
			TryTrackPlacedFeature(createdFeatures, template, featureGeometry, token, IsPlacementEnhancementCandidate(simpleTemplateRef), splitPointOverride);
			info.Token = token;
			info.Geometry = featureGeometry;
			featureTokens.Add(info);
		}
		if (options.IncludeConfiguredAssociations)
		{
			configuredAssociations.AddRange(containedPlacement?.Associations ?? groupTemplate.Associations ?? new List<AssociationObject>());
		}
	}

	private static Task<string> ExecutePlacementOperationAsync(EditOperation operation, Action updateSelection = null, MapView expectedView = null, Action verifyTargets = null)
	{
		return QueuedTask.Run(() =>
		{
			if (expectedView != null && !ReferenceEquals(expectedView, MapView.Active)) return "The active map changed.";
			verifyTargets?.Invoke();
			if (!operation.Execute() || !operation.IsSucceeded)
				return CleanErrorMessage(operation.ErrorMessage);

			try
			{
				updateSelection?.Invoke();
			}
			catch (Exception exception)
			{
				LogService.LogException("The SJO attachment was created, but selection could not be updated.", exception);
			}
			return null;
		});
	}

	private static async Task<PlacementEnhancementResult> FinalizePlacementAsync(List<PlacedFeatureContext> createdFeatures, bool applyPostPlacementEnhancements, IReadOnlyList<ExistingAssociationPair> configuredAssociationPairs = null)
	{
		await PopulatePlacedFeatureDetails(createdFeatures);
		if (applyPostPlacementEnhancements)
		{
			return await PlacementEnhancementService.ApplyPostPlacementEnhancementsAsync(createdFeatures, configuredAssociationPairs);
		}
		return new PlacementEnhancementResult();
	}

	private static bool TryBuildConfiguredAssociationPair(AssociationObject association, FeatureInfo fromInfo, FeatureInfo toInfo, out ExistingAssociationPair pair, out string failure)
	{
		pair = null;
		failure = null;
		if (fromInfo == null || toInfo == null)
		{
			failure = $"Feature {association.FromFeatureId} -> {association.ToFeatureId}: missing feature id.";
			return false;
		}
		AssociationType? associationType = GetAssociationType(association.Type);
		if (!associationType.HasValue)
		{
			failure = FormatAssociationLabel(association, fromInfo, toInfo) + ": Unsupported association type '" + association.Type + "'.";
			return false;
		}
		if (fromInfo.MapMember == null || toInfo.MapMember == null || fromInfo.ObjectID <= 0 || toInfo.ObjectID <= 0)
		{
			failure = FormatAssociationLabel(association, fromInfo, toInfo) + ": missing created feature or row identity.";
			return false;
		}
		pair = new ExistingAssociationPair
		{
			AssociationType = associationType.Value,
			FirstMember = fromInfo.MapMember,
			FirstObjectID = fromInfo.ObjectID,
			SecondMember = toInfo.MapMember,
			SecondObjectID = toInfo.ObjectID
		};
		return true;
	}

	private static AssociationType? GetAssociationType(string associationType)
	{
		if (string.IsNullOrWhiteSpace(associationType))
		{
			return null;
		}
		return associationType.ToUpperInvariant() switch
		{
			"CONTAINMENT" => (AssociationType)2,
			"ATTACHMENT" => (AssociationType)3,
			"JUNCTIONJUNCTIONCONNECTIVITY" => (AssociationType)1,
			"JUNCTIONEDGEOBJECTCONNECTIVITYFROMSIDE" => (AssociationType)4,
			"JUNCTIONEDGEOBJECTCONNECTIVITYTOSIDE" => (AssociationType)6,
			"JUNCTIONEDGEOBJECTCONNECTIVITYMIDSPAN" => (AssociationType)5,
			_ => null,
		};
	}

	private static Task PopulateFeatureInfoDetailsAsync(List<FeatureInfo> featureInfos)
	{
		if (featureInfos == null || featureInfos.Count == 0)
		{
			return Task.CompletedTask;
		}
		foreach (FeatureInfo featureInfo in featureInfos)
		{
			featureInfo.ObjectID = featureInfo.Token.ObjectID.GetValueOrDefault();
		}
		return Task.CompletedTask;
	}

	private static MapMember GetMapMemberForTemplate(SimpleTemplate template)
	{
		if (template == null)
		{
			return null;
		}
		if (IsFeatureLayerTemplate(template))
		{
			return (MapMember)(object)MapMemberLookupService.GetFeatureLayerByName(template.SubtypeLayer, template.GroupLayer);
		}
		return (MapMember)(object)MapMemberLookupService.GetTableByName(template.SubtypeLayer, template.GroupLayer);
	}

	private static async Task<ConfiguredAssociationResult> ExecuteConfiguredAssociationsAsync(PlacementBuildResult placement, MapView expectedView)
	{
		ConfiguredAssociationResult result = new ConfiguredAssociationResult
		{
			AttemptedCount = (placement?.ConfiguredAssociations?.Count).GetValueOrDefault()
		};
		if (placement?.ConfiguredAssociations == null || placement.ConfiguredAssociations.Count == 0)
		{
			return result;
		}
		if (!string.Equals(AddinConfiguration.Settings?.ConfiguredAssociationPlacementMode, "Debug", StringComparison.OrdinalIgnoreCase))
			await ExecuteConfiguredAssociationsFastAsync(placement, result, expectedView);
		else
			await ExecuteConfiguredAssociationsWithDiagnosticsAsync(placement, result, expectedView);
		if (!result.HasFailures) return result;
		string details = string.Join("\n", result.Failures.Take(8));
		if (result.Retryable.Count == 0 || !ReferenceEquals(expectedView, MapView.Active))
		{
			DialogService.Show("Features and rows were created. Review these associations:\n\n" + details, "Association Failures");
			return result;
		}
		if (DialogService.Show("Features and rows were created. You can retry the failed associations on those same rows.\n\n" + details,
			"Association Failures", new DialogButtonChoice("Retry failed associations", MessageBoxResult.Yes, isPrimary: true),
			new DialogButtonChoice("Keep placed features", MessageBoxResult.No, isPrimary: false, isCancel: true)) != MessageBoxResult.Yes)
			return result;
		var retry = new ConfiguredAssociationResult { AttemptedCount = result.Retryable.Count };
		await ExecuteConfiguredAssociationsWithDiagnosticsAsync(placement, retry, expectedView, result.Retryable);
		result.CreatedPairs.AddRange(retry.CreatedPairs);
		result.Failures.Clear();
		result.Failures.AddRange(result.Unresolved);
		result.Failures.AddRange(retry.Failures);
		if (result.HasFailures && result.Failures.Count > 0)
			DialogService.Show("Review the remaining associations on the placed features.\n\n" + string.Join("\n", result.Failures.Take(8)), "Association Retry");
		return result;
	}

	private static async Task ExecuteConfiguredAssociationsFastAsync(PlacementBuildResult placement, ConfiguredAssociationResult result, MapView expectedView)
	{
		// Fast mode batches valid associations into one edit operation. If the batch
		// fails, Debug mode can isolate the individual association that failed.
		var queued = new List<(AssociationObject Link, ExistingAssociationPair Pair)>();
		Dictionary<int, FeatureInfo> featureInfoById = new Dictionary<int, FeatureInfo>(placement.FeatureInfos.Count);
		foreach (FeatureInfo info in placement.FeatureInfos)
		{
			if (!featureInfoById.ContainsKey(info.FeatureId))
			{
				featureInfoById[info.FeatureId] = info;
			}
		}
		string errorMessage = await QueuedTask.Run<string>((Func<string>)delegate
		{
			if (!ReferenceEquals(expectedView, MapView.Active)) return "The active map changed.";
			EditOperation val = new EditOperation
			{
				Name = "Create template associations",
				ProgressMessage = "Creating template associations...",
				ShowProgressor = true
			};
			foreach (AssociationObject configuredAssociation in placement.ConfiguredAssociations)
			{
				featureInfoById.TryGetValue(configuredAssociation.FromFeatureId, out var value);
				featureInfoById.TryGetValue(configuredAssociation.ToFeatureId, out var value2);
				if (!TryBuildConfiguredAssociationPair(configuredAssociation, value, value2, out var pair, out var failure))
				{
					result.Failures.Add(failure);
					result.Unresolved.Add(failure);
				}
				else
				{
					AssociationDescription val2 = CreateAssociationDescription(configuredAssociation, value, value2);
					val.Create(val2);
					queued.Add((configuredAssociation, pair));
				}
			}
			return val.IsEmpty || (val.Execute() && val.IsSucceeded) ? null : CleanErrorMessage(val.ErrorMessage);
		}, TaskCreationOptions.None);
		if (errorMessage != null)
		{
			result.Failures.Add("Batch association operation: " + CleanErrorMessage(errorMessage));
			result.Retryable.AddRange(queued.Select(item => item.Link));
		}
		else
		{
			result.CreatedPairs.AddRange(queued.Select(item => item.Pair));
		}
	}

	private static async Task ExecuteConfiguredAssociationsWithDiagnosticsAsync(PlacementBuildResult placement, ConfiguredAssociationResult result, MapView expectedView, IEnumerable<AssociationObject> associations = null, string testWorkspace = null)
	{
		// Debug mode runs associations one at a time so diagnostics can name the
		// exact from/to FeatureId pair ArcGIS rejected.
		Dictionary<int, FeatureInfo> featureInfoById = new Dictionary<int, FeatureInfo>(placement.FeatureInfos.Count);
		foreach (FeatureInfo info in placement.FeatureInfos)
		{
			if (!featureInfoById.ContainsKey(info.FeatureId))
			{
				featureInfoById[info.FeatureId] = info;
			}
		}
		foreach (AssociationObject association in associations ?? placement.ConfiguredAssociations)
		{
			featureInfoById.TryGetValue(association.FromFeatureId, out var fromInfo);
			featureInfoById.TryGetValue(association.ToFeatureId, out var toInfo);
			if (!TryBuildConfiguredAssociationPair(association, fromInfo, toInfo, out var pair, out var failure))
			{
				result.Failures.Add(failure);
				result.Unresolved.Add(failure);
				continue;
			}
			string errorMessage = await ExecuteSingleConfiguredAssociationAsync(association, fromInfo, toInfo, expectedView, testWorkspace);
			if (errorMessage != null)
			{
				result.Failures.Add(FormatAssociationLabel(association, fromInfo, toInfo) + ": " + CleanErrorMessage(errorMessage));
				result.Retryable.Add(association);
			}
			else
			{
				result.CreatedPairs.Add(pair);
			}
			fromInfo = null;
			toInfo = null;
			pair = null;
			failure = null;
		}
	}

	private static async Task<string> ExecuteSingleConfiguredAssociationAsync(AssociationObject association, FeatureInfo fromInfo, FeatureInfo toInfo, MapView expectedView, string testWorkspace)
	{
		return await QueuedTask.Run<string>((Func<string>)delegate
		{
			if (expectedView != null && !ReferenceEquals(expectedView, MapView.Active)) return "The active map changed.";
			if (testWorkspace != null)
			{
				VerifyTestTarget(fromInfo.MapMember, testWorkspace);
				VerifyTestTarget(toInfo.MapMember, testWorkspace);
			}
			AssociationDescription val = CreateAssociationDescription(association, fromInfo, toInfo);
			if (val == null)
			{
				return "Unsupported association type '" + association.Type + "'.";
			}
			EditOperation val2 = new EditOperation
			{
				Name = "Create template association",
				ProgressMessage = "Creating template association...",
				ShowProgressor = false
			};
			val2.Create(val);
			return (val2.Execute() && val2.IsSucceeded) ? null : CleanErrorMessage(val2.ErrorMessage);
		}, TaskCreationOptions.None);
	}

	private static string FormatAssociationLabel(AssociationObject association, FeatureInfo fromInfo, FeatureInfo toInfo)
	{
		return $"{association.Type} {fromInfo.FeatureId} ({fromInfo.Template?.Name}) -> {toInfo.FeatureId} ({toInfo.Template?.Name})";
	}

	private static string CleanErrorMessage(string errorMessage)
	{
		return string.IsNullOrWhiteSpace(errorMessage) ? "No error details were returned by ArcGIS Pro." : errorMessage;
	}

	private static void TryTrackPlacedFeature(List<PlacedFeatureContext> createdFeatures, SimpleTemplate template, Geometry geometry, RowToken token, bool allowPlacementEnhancements = true, MapPoint splitPointOverride = null)
	{
		if (createdFeatures != null && template != null && geometry != null && token != null && !string.IsNullOrWhiteSpace(template.GroupLayer) && AddinConfiguration.GroupFeatureLayerNames.Contains(template.GroupLayer.ToUpperInvariant()))
		{
			createdFeatures.Add(new PlacedFeatureContext
			{
				Template = template,
				Geometry = geometry,
				Token = token,
				AllowPlacementEnhancements = allowPlacementEnhancements,
				SplitPointOverride = splitPointOverride
			});
		}
	}

	private static bool IsPlacementEnhancementCandidate(SimpleTemplateReference templateRef)
	{
		if (templateRef == null)
		{
			return true;
		}
		if (templateRef.Line != null)
		{
			TemplateEditorSettings settings = AddinConfiguration.Settings;
			if (settings == null || !settings.EnableConfiguredLinePartSplits)
			{
				return false;
			}
		}
		if (templateRef.Polygon != null)
		{
			return false;
		}
		return true;
	}

	private static bool IsFeatureLayerTemplate(SimpleTemplate template)
	{
		return template != null && !string.IsNullOrWhiteSpace(template.GroupLayer) && AddinConfiguration.GroupFeatureLayerNames.Contains(template.GroupLayer.ToUpperInvariant());
	}

	private static bool IsStructureJunctionObjectTemplate(SimpleTemplate template)
	{
		if (template == null)
		{
			return false;
		}
		Dictionary<string, object> dictionary = template.DefaultFieldValues ?? new Dictionary<string, object>();
		string a = (dictionary.TryGetValue("ASSETGROUP", out var value) ? Convert.ToString(GetObjectValue(value), CultureInfo.InvariantCulture) : null);
		string a2 = (dictionary.TryGetValue("ASSETTYPE", out var value2) ? Convert.ToString(GetObjectValue(value2), CultureInfo.InvariantCulture) : null);
		return IsStructureJunctionObjectName(template.GroupLayer) || IsStructureJunctionObjectName(template.SubtypeLayer) || IsStructureJunctionObjectName(template.Name) || (string.Equals(a, "Framing", StringComparison.OrdinalIgnoreCase) && string.Equals(a2, "Framing", StringComparison.OrdinalIgnoreCase)) || (string.Equals(a, "Pole Link", StringComparison.OrdinalIgnoreCase) && string.Equals(a2, "Pole Link", StringComparison.OrdinalIgnoreCase));
	}

	private static bool IsStructureJunctionObjectName(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		string text = value.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);
		return text.IndexOf("StructureJunctionObject", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("SJO", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	private static async Task PopulatePlacedFeatureDetails(List<PlacedFeatureContext> createdFeatures)
	{
		if (createdFeatures == null || createdFeatures.Count == 0)
		{
			return;
		}
		await QueuedTask.Run(() =>
		{
			var layers = new Dictionary<(string Group, string Subtype), FeatureLayer>();
			foreach (PlacedFeatureContext feature in createdFeatures)
			{
				var key = (feature.Template.GroupLayer, feature.Template.SubtypeLayer);
				if (!layers.TryGetValue(key, out FeatureLayer layer))
				{
					layer = MapMemberLookupService.GetFeatureLayerByName(key.SubtypeLayer, key.GroupLayer);
					layers.Add(key, layer);
				}
				feature.Layer = layer;
				feature.ObjectID = feature.Token.ObjectID.GetValueOrDefault();
			}
			foreach (var layerGroup in createdFeatures.Where(feature => feature.Layer != null && feature.ObjectID > 0).GroupBy(feature => feature.Layer.URI))
			{
				var layer = layerGroup.First().Layer;
				var featuresById = layerGroup.ToLookup(feature => feature.ObjectID);
				using var definition = layer.GetFeatureClass();
				using var schema = definition.GetDefinition();
				var filter = new QueryFilter
				{
					ObjectIDs = featuresById.Select(group => group.Key).ToArray(),
					SubFields = schema.GetObjectIDField() + "," + schema.GetShapeField()
				};
				using var cursor = layer.Search(filter);
				while (cursor.MoveNext())
				{
					using var row = (Feature)cursor.Current;
					var geometry = row.GetShape();
					foreach (PlacedFeatureContext feature in featuresById[row.GetObjectID()])
						feature.Geometry = geometry;
				}
			}
		});
	}

	private static async Task CreateTableRowWithAutoAssociationAsync(SimpleTemplate template, Geometry sketchGeometry, EditOperation operation, PlacementOptions options, string parentTemplateName = null, int featureId = 0, Action<AssociationType> onAssociationQueued = null, Action onRowQueued = null)
	{
		operation.SelectNewFeatures = false;
		if (!options.IncludeConfiguredAssociations)
		{
			if (!ConfirmCreateNonSpatialWithoutAssociations(template))
			{
				throw new OperationCanceledException();
			}
			await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes, 0.0, parentTemplateName, featureId);
			onRowQueued?.Invoke();
			return;
		}
		List<(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup)> selectedCandidates = await GetSelectedFeaturesForTableAssociationAsync();
		if (selectedCandidates.Count == 0)
		{
			if (!ConfirmCreateNonSpatialWithoutAssociations(template))
			{
				throw new OperationCanceledException();
			}
			await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes, 0.0, parentTemplateName, featureId);
			onRowQueued?.Invoke();
			return;
		}
		List<((FeatureLayer Layer, long ObjectID, string Label, string OwningGroup) Candidate, List<(AssociationObject Rule, bool IsReversed)> Rules)> candidatesWithRules = (from c in selectedCandidates
																																											  select (Candidate: c, Rules: FindGroupTemplateAssociations(template, ((MapMember)c.Layer).Name, c.OwningGroup)) into c
																																											  where c.Rules.Count > 0
																																											  select c).ToList();
		if (candidatesWithRules.Count == 0)
		{
			if (!ConfirmCreateNonSpatialWithoutAssociations(template))
			{
				throw new OperationCanceledException();
			}
			await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes, 0.0, parentTemplateName, featureId);
			onRowQueued?.Invoke();
			return;
		}
		var view = MapView.Active;
		string associationSummary = await QueuedTask.Run(() => string.Join("\n", candidatesWithRules.Select(pair =>
			pair.Candidate.Label + ":\n" + BuildTableAssociationSummary(pair.Candidate.Layer, pair.Candidate.ObjectID, pair.Rules, view))));
		if (!ReferenceEquals(view, MapView.Active))
			throw new OperationCanceledException();

		bool? createAssociations = PlacementMapPrompt.UseMap && view != null
			? await PlacementMapPrompt.ChooseActionAsync(view, "Create Associations", associationSummary, "Create Associations", "Skip Associations")
			: await PlacementEnhancementService.ShowConfirmationAsync(associationSummary, "Create Associations", "Create Associations", "Skip Associations");
		if (createAssociations == null || !ReferenceEquals(view, MapView.Active) ||
			(createAssociations == false && !ConfirmCreateNonSpatialWithoutAssociations(template)))
		{
			throw new OperationCanceledException();
		}
		RowToken rowToken = await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes, 0.0, parentTemplateName, featureId);
		onRowQueued?.Invoke();
		if (createAssociations == false)
		{
			return;
		}
		RowHandle rowHandle = new RowHandle(rowToken);
		foreach (var item in candidatesWithRules)
		{
			(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup) candidate = item.Candidate;
			List<(AssociationObject Rule, bool IsReversed)> rules = item.Rules;
			RowHandle selectedHandle = new RowHandle((MapMember)candidate.Layer, candidate.ObjectID);
			foreach (var item2 in rules)
			{
				AssociationObject rule = item2.Rule;
				bool isReversed = item2.IsReversed;
				AssociationDescription assocDesc = CreateTableAssociationDescription(rule, isReversed, selectedHandle, rowHandle);
				if (assocDesc != null)
				{
					operation.Create(assocDesc);
					AssociationType? type = GetAssociationType(rule.Type);
					if (type.HasValue) onAssociationQueued?.Invoke(type.Value);
				}
			}
		}
	}

	private static bool ConfirmCreateNonSpatialWithoutAssociations(SimpleTemplate template)
	{
		MessageBoxResult messageBoxResult = DialogService.Show(template?.Name + "\n\nCreate this record without associations?", "Create Non-Spatial Record", new DialogButtonChoice("Create Without Associations", MessageBoxResult.Yes, isPrimary: true), new DialogButtonChoice("Cancel", MessageBoxResult.No, isPrimary: false, isCancel: true));
		return messageBoxResult == MessageBoxResult.Yes;
	}

	private static bool ConfirmCreateNonSpatialTemplate(SimpleTemplate template)
	{
		MessageBoxResult messageBoxResult = DialogService.Show(template?.Name, "Create Non-Spatial Record", new DialogButtonChoice("Create record", MessageBoxResult.Yes, isPrimary: true), new DialogButtonChoice("Cancel", MessageBoxResult.No, isPrimary: false, isCancel: true));
		return messageBoxResult == MessageBoxResult.Yes;
	}

	private static List<(AssociationObject Rule, bool IsReversed)> FindGroupTemplateAssociations(SimpleTemplate tableTemplate, string selectedLayerName, string selectedOwningGroup)
	{
		IEnumerable<GroupTemplate> groupTemplates = AddinConfiguration.Templates.GroupTemplates;
		foreach (GroupTemplate item in groupTemplates ?? Enumerable.Empty<GroupTemplate>())
		{
			SimpleTemplateReference simpleTemplateReference = item.SimpleTemplates?.FirstOrDefault((SimpleTemplateReference r) => ReferenceEquals(TemplateCache.GetSimpleTemplate(r), tableTemplate));
			if (simpleTemplateReference == null)
			{
				continue;
			}
			List<(AssociationObject Rule, bool IsReversed, int SpatialFeatureId)> list = new List<(AssociationObject Rule, bool IsReversed, int SpatialFeatureId)>();
			IEnumerable<AssociationObject> associations = item.Associations;
			foreach (AssociationObject item2 in associations ?? Enumerable.Empty<AssociationObject>())
			{
				if (item2.ToFeatureId == simpleTemplateReference.FeatureId)
				{
					list.Add((item2, false, item2.FromFeatureId));
				}
				else if (item2.FromFeatureId == simpleTemplateReference.FeatureId)
				{
					list.Add((item2, true, item2.ToFeatureId));
				}
			}
			if (list.Count == 0)
			{
				continue;
			}
			foreach (int spatialFeatureId in list.Select<(AssociationObject, bool, int), int>(((AssociationObject Rule, bool IsReversed, int SpatialFeatureId) a) => a.SpatialFeatureId).Distinct())
			{
				SimpleTemplateReference spatialRef = item.SimpleTemplates?.FirstOrDefault((SimpleTemplateReference r) => r.FeatureId == spatialFeatureId);
				if (spatialRef == null)
				{
					continue;
				}
				SimpleTemplate simpleTemplate = TemplateCache.GetSimpleTemplate(spatialRef);
				if (simpleTemplate == null || !IsFeatureLayerTemplate(simpleTemplate))
				{
					continue;
				}
				bool flag = string.Equals(selectedOwningGroup, simpleTemplate.GroupLayer, StringComparison.OrdinalIgnoreCase);
				bool flag2 = ((simpleTemplate.SubtypeLayer != null) ? string.Equals(selectedLayerName, simpleTemplate.SubtypeLayer, StringComparison.OrdinalIgnoreCase) : string.Equals(selectedLayerName, simpleTemplate.GroupLayer, StringComparison.OrdinalIgnoreCase));
				if (flag && flag2)
				{
					List<(AssociationObject, bool)> list2 = (from a in list
															 where a.SpatialFeatureId == spatialFeatureId
															 select (Rule: a.Rule, IsReversed: a.IsReversed)).ToList();
					if (list2.Count > 0)
					{
						return list2;
					}
				}
			}
		}
		return new List<(AssociationObject, bool)>();
	}

	private static AssociationDescription CreateTableAssociationDescription(AssociationObject assoc, bool isReversed, RowHandle selectedHandle, RowHandle rowHandle)
	{
		RowHandle fromHandle = isReversed ? rowHandle : selectedHandle;
		RowHandle toHandle = isReversed ? selectedHandle : rowHandle;
		int terminalId = GetSelectedTerminalId(assoc, isReversed);
		return assoc.Type?.ToUpperInvariant() switch
		{
			"CONTAINMENT" => new AssociationDescription((AssociationType)2, fromHandle, toHandle, isReversed),
			"ATTACHMENT" => new AssociationDescription((AssociationType)3, fromHandle, toHandle),
			"JUNCTIONJUNCTIONCONNECTIVITY" => terminalId > 0
				? new AssociationDescription((AssociationType)1, fromHandle, terminalId, toHandle)
				: new AssociationDescription((AssociationType)1, fromHandle, toHandle),
			_ => null,
		};
	}

	private static string BuildTableAssociationSummary(FeatureLayer layer, long objectId, List<(AssociationObject Rule, bool IsReversed)> rules, MapView view)
	{
		var terminals = rules.Any(match => IsJunctionConnectivity(match.Rule) && GetSelectedTerminalId(match.Rule, match.IsReversed) > 0)
			? GetAssociationTerminals(layer, objectId, view)
			: Array.Empty<Terminal>();
		IEnumerable<string> values = rules.Select(ruleMatch =>
		{
			int terminalId = GetSelectedTerminalId(ruleMatch.Rule, ruleMatch.IsReversed);
			string terminalName = terminals.FirstOrDefault(terminal => terminal.ID == terminalId)?.Name;
			return ruleMatch.Rule.Type?.ToUpperInvariant() switch
			{
				"CONTAINMENT" => "  • Containment",
				"ATTACHMENT" => "  • Structural Attachment",
				"JUNCTIONJUNCTIONCONNECTIVITY" => terminalId > 0
					? $"  • JJC ({(string.IsNullOrWhiteSpace(terminalName) ? $"terminal {terminalId}" : terminalName)})"
					: "  • JJC",
				_ => "  • " + ruleMatch.Rule.Type,
			};
		});
		return string.Join("\n", values);
	}

	private static bool IsJunctionConnectivity(AssociationObject rule) =>
		string.Equals(rule.Type, "JUNCTIONJUNCTIONCONNECTIVITY", StringComparison.OrdinalIgnoreCase);

	private static int GetSelectedTerminalId(AssociationObject rule, bool isReversed) =>
		isReversed ? rule.ToTerminal : rule.FromTerminal;

	private static IReadOnlyList<Terminal> GetAssociationTerminals(FeatureLayer layer, long objectId, MapView view)
	{
		try
		{
			using var cursor = layer.Search(new QueryFilter { ObjectIDs = new[] { objectId } });
			if (!cursor.MoveNext())
				return Array.Empty<Terminal>();

			using var row = cursor.Current;
			var networkLayers = view?.Map.GetLayersAsFlattenedList().OfType<UtilityNetworkLayer>() ?? Enumerable.Empty<UtilityNetworkLayer>();
			foreach (var source in networkLayers.Prepend<Layer>(layer))
			{
				try
				{
					using var network = AssociationRuleJsonRegenerator.TryGetUtilityNetwork(source);
					var terminals = network?.CreateElement(row)?.AssetType?.GetTerminalConfiguration()?.Terminals;
					if (terminals?.Count > 0)
						return terminals;
				}
				catch (Exception exception)
				{
					LogService.LogException($"Could not resolve terminals for {layer.Name} (OID {objectId}) through {source.Name}.", exception);
				}
			}
		}
		catch (Exception exception)
		{
			LogService.LogException($"Could not read {layer.Name} (OID {objectId}) for the association summary.", exception);
		}
		return Array.Empty<Terminal>();
	}

	private static async Task<List<(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup)>> GetSelectedFeaturesForTableAssociationAsync()
	{
		return await QueuedTask.Run<List<(FeatureLayer, long, string, string)>>((Func<List<(FeatureLayer, long, string, string)>>)delegate
		{
			List<(FeatureLayer, long, string, string)> list = new List<(FeatureLayer, long, string, string)>();
			if (MapView.Active == null)
			{
				return list;
			}
			IEnumerable<string> groupFeatureLayerNames = AddinConfiguration.GroupFeatureLayerNames;
			HashSet<string> hashSet = new HashSet<string>(groupFeatureLayerNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
			foreach (FeatureLayer item in MapView.Active.Map.GetLayersAsFlattenedList().OfType<FeatureLayer>())
			{
				string owningGroupName = MapMemberLookupService.GetOwningGroupName(item);
				if (hashSet.Contains(((MapMember)item).Name.ToUpperInvariant()) || (!string.IsNullOrWhiteSpace(owningGroupName) && hashSet.Contains(owningGroupName.ToUpperInvariant())))
				{
					string value = ((string.IsNullOrWhiteSpace(owningGroupName) || owningGroupName.Equals(((MapMember)item).Name, StringComparison.OrdinalIgnoreCase)) ? ((MapMember)item).Name : (owningGroupName + "/" + ((MapMember)item).Name));
					foreach (long objectID in ((BasicFeatureLayer)item).GetSelection().GetObjectIDs())
					{
						list.Add((item, objectID, $"{value} (OID {objectID})", owningGroupName));
					}
				}
			}
			return list;
		}, TaskCreationOptions.None);
	}

	private static async Task<Action> CreateSJOAttachmentsForPoles(SimpleTemplate template, Geometry sketchGeometry, EditOperation operation, PlacementOptions options, Action<AssociationType> onAssociationQueued = null, Action onRowQueued = null)
	{
		operation.SelectNewFeatures = false;
		if (options.IncludeConfiguredAssociations)
		{
			var view = MapView.Active;
			var poles = await GetSelectedPoleCandidatesForSjoAsync();
			if (poles.Count > 0)
			{
				const string title = "Attach SJO to Poles";
				const string attachLabel = "Attach to poles";
				const string standaloneLabel = "Create SJO only";
				string message = $"{poles.Count} selected {(poles.Count == 1 ? "pole" : "poles")}.";
				bool? attach = PlacementMapPrompt.UseMap && view != null
					? await PlacementMapPrompt.ChooseActionAsync(view, title, message, attachLabel, standaloneLabel)
					: await PlacementEnhancementService.ShowConfirmationAsync(message, title, attachLabel, standaloneLabel);
				if (attach == null || !ReferenceEquals(view, MapView.Active))
					throw new OperationCanceledException();

				if (attach == true)
				{
					var member = GetMapMemberForTemplate(template) as IDisplayTable;
					var tokens = new List<RowToken>(poles.Count);
					foreach (var pole in poles)
					{
						var token = await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes);
						onRowQueued?.Invoke();
						operation.Create(new AssociationDescription((AssociationType)3, new RowHandle(pole.Layer, pole.ObjectID), new RowHandle(token)));
						onAssociationQueued?.Invoke((AssociationType)3);
						tokens.Add(token);
					}

					return () =>
					{
						foreach (var layer in poles.GroupBy(pole => pole.Layer))
						{
							using var selectedPoles = layer.Key.Select(
								new QueryFilter { ObjectIDs = layer.Select(pole => pole.ObjectID).ToArray() }, SelectionCombinationMethod.Add);
						}

						var objectIds = tokens.Select(token => token.ObjectID).OfType<long>().ToArray();
						if (member != null && objectIds.Length > 0)
						{
							using var selectedRows = member.Select(new QueryFilter { ObjectIDs = objectIds }, SelectionCombinationMethod.Add);
						}
					};
				}
			}
			else
			{
				DialogService.Show($"{template?.Name}\n\nNo poles are selected. The SJO will be created without an attachment.", "No Poles Selected");
			}
		}

		await CreateFeatureOrRowFromSimpleTemplate(template, sketchGeometry, operation, options.IncludeDefaultAttributes);
		onRowQueued?.Invoke();
		return null;
	}

	private static async Task<List<(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup)>> GetSelectedPoleCandidatesForSjoAsync()
	{
		List<(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup)> poles = new List<(FeatureLayer, long, string, string)>();
		FeatureLayer poleLayer = MapMemberLookupService.GetFeatureLayerByName("Pole", "StructureJunction");
		if (poleLayer != null)
		{
			List<long> selectedPoleOids = null;
			await QueuedTask.Run((Action)delegate
			{
				selectedPoleOids = ((BasicFeatureLayer)poleLayer).GetSelection().GetObjectIDs().ToList();
			}, TaskCreationOptions.None);
			foreach (long objectId in selectedPoleOids)
			{
				poles.Add((poleLayer, objectId, $"StructureJunction/Pole (OID {objectId})", "StructureJunction"));
			}
			if (poles.Count > 0)
			{
				return poles;
			}
		}
		foreach (var item in await GetSelectedFeatureCandidatesAsync())
		{
			FeatureLayer layer = item.Item1;
			long objectId2 = item.Item2;
			string label = item.Item3;
			string owningGroup = item.Item4;
			bool flag = IsStructureJunctionPoleLayer(layer, owningGroup);
			bool flag2 = flag;
			if (!flag2)
			{
				flag2 = await IsSupportedPoleAssetTypeAsync(layer, objectId2);
			}
			if (flag2)
			{
				poles.Add((layer, objectId2, label, owningGroup));
			}
		}
		return poles;
	}

	private static async Task<List<(FeatureLayer Layer, long ObjectID, string Label, string OwningGroup)>> GetSelectedFeatureCandidatesAsync()
	{
		return await QueuedTask.Run<List<(FeatureLayer, long, string, string)>>((Func<List<(FeatureLayer, long, string, string)>>)delegate
		{
			List<(FeatureLayer, long, string, string)> list = new List<(FeatureLayer, long, string, string)>();
			if (MapView.Active == null)
			{
				return list;
			}
			foreach (FeatureLayer item in MapView.Active.Map.GetLayersAsFlattenedList().OfType<FeatureLayer>())
			{
				List<long> list2 = ((BasicFeatureLayer)item).GetSelection().GetObjectIDs().ToList();
				if (list2.Count != 0)
				{
					string owningGroupName = MapMemberLookupService.GetOwningGroupName(item);
					string value = ((string.IsNullOrWhiteSpace(owningGroupName) || owningGroupName.Equals(((MapMember)item).Name, StringComparison.OrdinalIgnoreCase)) ? ((MapMember)item).Name : (owningGroupName + "/" + ((MapMember)item).Name));
					foreach (long item2 in list2)
					{
						list.Add((item, item2, $"{value} (OID {item2})", owningGroupName));
					}
				}
			}
			return list;
		}, TaskCreationOptions.None);
	}

	private static bool IsStructureJunctionPoleLayer(FeatureLayer layer, string owningGroup)
	{
		if (layer == null)
		{
			return false;
		}
		return string.Equals(owningGroup, "StructureJunction", StringComparison.OrdinalIgnoreCase) && (((MapMember)layer).Name.IndexOf("Pole", StringComparison.OrdinalIgnoreCase) >= 0 || ((MapMember)layer).Name.IndexOf("StructureJunction", StringComparison.OrdinalIgnoreCase) >= 0);
	}

	private static async Task<bool> IsSupportedPoleAssetTypeAsync(FeatureLayer layer, long objectId)
	{
		int assetType = 0;
		try
		{
			Inspector inspector = new Inspector();
			await QueuedTask.Run((Action)delegate
			{
				inspector.Load((MapMember)layer, objectId);
				assetType = Convert.ToInt32(inspector["ASSETTYPE"], CultureInfo.InvariantCulture);
			}, TaskCreationOptions.None);
		}
		catch (Exception ex)
		{
			LogService.LogException($"Could not inspect ASSETTYPE for pole candidate OID {objectId} on layer '{layer?.Name}'.", ex);
			return false;
		}
		return assetType == 791 || assetType == 793 || assetType == 795 || assetType == 796;
	}

	private static Geometry CreateGeometryForTemplate(SimpleTemplateReference template, Geometry sketchGeometry, double rotationDegrees = 0.0, (double X, double Y) origin = default)
	{
		if (template.Location != null)
		{
			MapPoint anchorPoint = (MapPoint)sketchGeometry;
			return (Geometry)CreateMapPoint(anchorPoint, template.Location, rotationDegrees, origin);
		}
		if (template.Line != null)
		{
			MapPoint anchorPoint2 = (MapPoint)sketchGeometry;
			List<MapPoint> list = template.Line.Select((List<double> n) => CreateMapPoint(anchorPoint2, n, rotationDegrees, origin)).ToList();
			return (Geometry)PolylineBuilderEx.CreatePolyline((IEnumerable<MapPoint>)list, ((Geometry)anchorPoint2).SpatialReference);
		}
		if (template.Polygon != null)
		{
			MapPoint anchorPoint3 = (MapPoint)sketchGeometry;
			List<MapPoint> list2 = template.Polygon.Select((List<double> n) => CreateMapPoint(anchorPoint3, n, rotationDegrees, origin)).ToList();
			return (Geometry)PolygonBuilderEx.CreatePolygon((IEnumerable<MapPoint>)list2, ((Geometry)anchorPoint3).SpatialReference);
		}
		return sketchGeometry;
	}

	private static Geometry CreateGeometryForSingleGroupPart(SimpleTemplateReference template, Geometry sketchGeometry, double rotationDegrees = 0.0)
	{
		if (template?.Polygon != null)
		{
			return CreateGeometryForTemplate(template, sketchGeometry, rotationDegrees);
		}
		return sketchGeometry;
	}

	internal static List<PreviewOverlayGraphic> CreatePreviewGraphics(MapPoint anchorPoint, double rotationDegrees = 0.0, bool primaryPartOnly = false)
	{
		DisplayTemplate selectedTemplate = AddinConfiguration.SelectedTemplate;
		string text = selectedTemplate?.Name;
		if (anchorPoint == null || string.IsNullOrWhiteSpace(text))
		{
			return new List<PreviewOverlayGraphic>();
		}
		if (_cachedPreviewPointSymbol == null)
		{
			_cachedPreviewPointSymbol = CreatePreviewPointSymbol();
			CIMColor previewFill = CreatePreviewColor(AddinConfiguration.Settings?.PreviewFillColorHex, "#DE7BCF", 70);
			CIMColor previewOutline = CreatePreviewColor(AddinConfiguration.Settings?.PreviewOutlineColorHex, "#0085CA", 70);
			_cachedPreviewLineSymbol = SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructLineSymbol(previewFill, 2.0, (SimpleLineStyle)1));
			_cachedPreviewPolygonSymbol = SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)SymbolFactory.Instance.ConstructPolygonSymbol(CreatePreviewColor(AddinConfiguration.Settings?.PreviewFillColorHex, "#DE7BCF", 18), (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(previewOutline, 2.0, (SimpleLineStyle)1)));
		}
		List<PreviewOverlayGraphic> list = new List<PreviewOverlayGraphic>();
		if (TemplateCache.GetContainedPlacement(selectedTemplate) is { } containedPlacement)
		{
			foreach (var part in primaryPartOnly ? new[] { containedPlacement.Root } : containedPlacement.Parts)
			{
				var definition = TemplateCache.GetSimpleTemplate(part);
				if (!IsFeatureLayerTemplate(definition)) continue;
				Geometry geometry = null;
				if (HasConfiguredPlacementGeometry(part))
					geometry = CreateGeometryForTemplate(part, anchorPoint, rotationDegrees, containedPlacement.Origin);
				else if (HasConfiguredSimpleGeometry(definition) || IsSimplePointTemplate(definition))
					geometry = anchorPoint;
				if (geometry is MapPoint point && HasConfiguredSimpleGeometry(definition))
					geometry = CreateGeometryForSimpleTemplate(definition, point, rotationDegrees);
				AddPreviewGraphic(list, geometry, _cachedPreviewPointSymbol, _cachedPreviewLineSymbol, _cachedPreviewPolygonSymbol);
			}
			return list;
		}
		if (selectedTemplate.IsGroupChild)
		{
			SimpleTemplateReference groupChildReference = TemplateCache.GetGroupChildReference(selectedTemplate);
			SimpleTemplate simpleTemplate = TemplateCache.GetSimpleTemplate(groupChildReference);
			if (groupChildReference == null || simpleTemplate == null || !IsFeatureLayerTemplate(simpleTemplate))
			{
				return list;
			}
			AddPreviewGraphicForTemplateReference(list, groupChildReference, simpleTemplate, anchorPoint, rotationDegrees, _cachedPreviewPointSymbol, _cachedPreviewLineSymbol, _cachedPreviewPolygonSymbol, useAllConfiguredGeometry: false);
			return list;
		}
		GroupTemplate groupTemplate = TemplateCache.GetGroupTemplate(text);
		if (groupTemplate?.SimpleTemplates == null)
		{
			SimpleTemplate simpleTemplate2 = TemplateCache.GetSimpleTemplate(text);
			if (HasConfiguredSimpleGeometry(simpleTemplate2))
			{
				Geometry geometry = CreateGeometryForSimpleTemplate(simpleTemplate2, anchorPoint, rotationDegrees);
				AddPreviewGraphic(list, geometry, _cachedPreviewPointSymbol, _cachedPreviewLineSymbol, _cachedPreviewPolygonSymbol);
			}
			else if (IsSimplePointTemplate(simpleTemplate2))
			{
				list.Add(new PreviewOverlayGraphic((Geometry)(object)anchorPoint, _cachedPreviewPointSymbol));
			}
			return list;
		}
		if (!HasConfiguredPlacementGeometry(groupTemplate))
		{
			return list;
		}
		IEnumerable<SimpleTemplateReference> enumerable = groupTemplate.SimpleTemplates;
		if (primaryPartOnly)
		{
			SimpleTemplateReference simpleTemplateReference = groupTemplate.SimpleTemplates.FirstOrDefault((SimpleTemplateReference templateRef) => templateRef.FeatureId == 1) ?? groupTemplate.SimpleTemplates.FirstOrDefault();
			IEnumerable<SimpleTemplateReference> enumerable3;
			if (simpleTemplateReference != null)
			{
				IEnumerable<SimpleTemplateReference> enumerable2 = new SimpleTemplateReference[1] { simpleTemplateReference };
				enumerable3 = enumerable2;
			}
			else
			{
				enumerable3 = Enumerable.Empty<SimpleTemplateReference>();
			}
			enumerable = enumerable3;
		}
		foreach (SimpleTemplateReference item in enumerable)
		{
			SimpleTemplate simpleTemplate3 = TemplateCache.GetSimpleTemplate(item);
			if (IsFeatureLayerTemplate(simpleTemplate3))
			{
				AddPreviewGraphicForTemplateReference(list, item, simpleTemplate3, anchorPoint, rotationDegrees, _cachedPreviewPointSymbol, _cachedPreviewLineSymbol, _cachedPreviewPolygonSymbol, useAllConfiguredGeometry: true);
			}
		}
		return list;
	}

	private static void AddPreviewGraphicForTemplateReference(List<PreviewOverlayGraphic> graphics, SimpleTemplateReference templateRef, SimpleTemplate template, MapPoint anchorPoint, double rotationDegrees, CIMSymbolReference pointSymbol, CIMSymbolReference lineSymbol, CIMSymbolReference polygonSymbol, bool useAllConfiguredGeometry)
	{
		if (templateRef != null && template != null)
		{
			if (useAllConfiguredGeometry && (templateRef.Location != null || templateRef.Line != null || templateRef.Polygon != null))
			{
				Geometry geometry = CreateGeometryForTemplate(templateRef, (Geometry)anchorPoint, rotationDegrees);
				AddPreviewGraphic(graphics, geometry, pointSymbol, lineSymbol, polygonSymbol);
			}
			else if (!useAllConfiguredGeometry && templateRef.Polygon != null)
			{
				Geometry geometry2 = CreateGeometryForTemplate(templateRef, (Geometry)anchorPoint, rotationDegrees);
				AddPreviewGraphic(graphics, geometry2, pointSymbol, lineSymbol, polygonSymbol);
			}
			else if (IsSimplePointTemplate(template))
			{
				graphics.Add(new PreviewOverlayGraphic((Geometry)(object)anchorPoint, pointSymbol));
			}
		}
	}

	private static bool HasConfiguredSimpleGeometry(SimpleTemplate template)
	{
		return IsFeatureLayerTemplate(template) && template.Geometry != null && template.Geometry.Count >= 3;
	}

	private static Geometry CreateGeometryForSimpleTemplate(SimpleTemplate template, MapPoint anchorPoint, double rotationDegrees)
	{
		List<MapPoint> list = template.Geometry.Select((List<double> n) => CreateMapPoint(anchorPoint, n, rotationDegrees)).ToList();
		return (Geometry)PolygonBuilderEx.CreatePolygon((IEnumerable<MapPoint>)list, ((Geometry)anchorPoint).SpatialReference);
	}

	private static void AddPreviewGraphic(List<PreviewOverlayGraphic> graphics, Geometry geometry, CIMSymbolReference pointSymbol, CIMSymbolReference lineSymbol, CIMSymbolReference polygonSymbol)
	{
		MapPoint val = (MapPoint)(object)((geometry is MapPoint) ? geometry : null);
		if (val != null)
		{
			graphics.Add(new PreviewOverlayGraphic((Geometry)(object)val, pointSymbol));
			return;
		}
		Polyline val2 = (Polyline)(object)((geometry is Polyline) ? geometry : null);
		if (val2 != null)
		{
			graphics.Add(new PreviewOverlayGraphic((Geometry)(object)val2, lineSymbol));
			return;
		}
		Polygon val3 = (Polygon)(object)((geometry is Polygon) ? geometry : null);
		if (val3 != null)
		{
			graphics.Add(new PreviewOverlayGraphic((Geometry)(object)val3, polygonSymbol));
		}
	}

	private static CIMSymbolReference CreatePreviewPointSymbol()
	{
		CIMColor val = CreatePreviewColor(AddinConfiguration.Settings?.PreviewFillColorHex, "#DE7BCF", 70);
		CIMColor val2 = CreatePreviewColor(AddinConfiguration.Settings?.PreviewOutlineColorHex, "#0085CA", 70);
		CIMPolygonSymbol symbol = SymbolFactory.Instance.ConstructPolygonSymbol(val, (SimpleFillStyle)0, SymbolFactory.Instance.ConstructStroke(val2, 1.5, (SimpleLineStyle)0));
		CIMPointSymbol val3 = SymbolFactory.Instance.ConstructPointSymbol(val, 9.0, (SimpleMarkerStyle)0);
		CIMSymbolLayer[] array = ((CIMMultiLayerSymbol)val3).SymbolLayers ?? Array.Empty<CIMSymbolLayer>();
		foreach (CIMSymbolLayer val4 in array)
		{
			CIMVectorMarker val5 = (CIMVectorMarker)(object)((val4 is CIMVectorMarker) ? val4 : null);
			if (val5 != null && val5.MarkerGraphics != null)
			{
				CIMMarkerGraphic[] markerGraphics = val5.MarkerGraphics;
				foreach (CIMMarkerGraphic val6 in markerGraphics)
				{
					val6.Symbol = (CIMSymbol)(object)symbol;
				}
			}
		}
		return SymbolExtensionMethods.MakeSymbolReference((CIMSymbol)(object)val3);
	}

	private static CIMColor CreatePreviewColor(string hexColor, string fallback, double alpha)
	{
		string color = string.IsNullOrWhiteSpace(hexColor) ? fallback : hexColor.Trim();
		color = color.TrimStart('#');
		return ColorFactory.Instance.CreateRGBColor(
			Convert.ToInt32(color.Substring(0, 2), 16),
			Convert.ToInt32(color.Substring(2, 2), 16),
			Convert.ToInt32(color.Substring(4, 2), 16), alpha);
	}

	private static bool IsSimplePointTemplate(SimpleTemplate template)
	{
		if (!IsFeatureLayerTemplate(template))
		{
			return false;
		}
		string key = template.Name ?? string.Empty;
		lock (_simplePointTemplateCacheLock)
		{
			if (_simplePointTemplateCache.TryGetValue(key, out var value))
			{
				return value;
			}
		}
		FeatureLayer featureLayerByName = MapMemberLookupService.GetFeatureLayerByName(template.SubtypeLayer, template.GroupLayer);
		if (featureLayerByName == null)
		{
			return false;
		}
		bool flag = GeometryTypeHelper.IsPoint(GetFeatureLayerShapeType(featureLayerByName));
		lock (_simplePointTemplateCacheLock)
		{
			_simplePointTemplateCache[key] = flag;
		}
		return flag;
	}

	private static MapPoint CreateMapPoint(MapPoint anchorPoint, List<double> templatePoint, double rotationDegrees = 0.0, (double X, double Y) origin = default)
	{
		if (anchorPoint == null || templatePoint == null || templatePoint.Count < 2)
		{
			throw new InvalidOperationException("Template geometry points must include X and Y offsets.");
		}
		double xOffset = templatePoint[0] - origin.X;
		double yOffset = templatePoint[1] - origin.Y;
		ApplyMirrorMode(ref xOffset, ref yOffset);
		if (Math.Abs(rotationDegrees) > 0.0001)
		{
			double num = rotationDegrees * Math.PI / 180.0;
			double num2 = Math.Cos(num);
			double num3 = Math.Sin(num);
			double num4 = xOffset * num2 - yOffset * num3;
			double num5 = xOffset * num3 + yOffset * num2;
			xOffset = num4;
			yOffset = num5;
		}
		return MapPointBuilderEx.CreateMapPoint(anchorPoint.X + xOffset, anchorPoint.Y + yOffset, ((Geometry)anchorPoint).SpatialReference);
	}

	private static void ApplyMirrorMode(ref double xOffset, ref double yOffset)
	{
		switch (AddinConfiguration.PlacementMirrorMode)
		{
			case PlacementMirrorMode.Horizontal:
				xOffset = 0.0 - xOffset;
				break;
			case PlacementMirrorMode.Vertical:
				yOffset = 0.0 - yOffset;
				break;
			case PlacementMirrorMode.Both:
				xOffset = 0.0 - xOffset;
				yOffset = 0.0 - yOffset;
				break;
		}
	}

	private static AssociationDescription CreateAssociationDescription(AssociationObject association, FeatureInfo fromInfo, FeatureInfo toInfo)
	{
		RowHandle val = CreateRowHandle(fromInfo);
		RowHandle val2 = CreateRowHandle(toInfo);
		AssociationDescription result = null;
		switch (association.Type.ToUpper())
		{
			case "CONTAINMENT":
				result = new AssociationDescription((AssociationType)2, val, val2, toInfo.IsSpatialFeature);
				break;
			case "ATTACHMENT":
				result = new AssociationDescription((AssociationType)3, val, val2);
				break;
			case "JUNCTIONJUNCTIONCONNECTIVITY":
				result = ((association.FromTerminal == 0) ? new AssociationDescription((AssociationType)1, val, val2) : new AssociationDescription((AssociationType)1, val, (long)association.FromTerminal, val2));
				break;
			case "JUNCTIONEDGEOBJECTCONNECTIVITYFROMSIDE":
				result = new AssociationDescription((AssociationType)4, val, val2);
				break;
			case "JUNCTIONEDGEOBJECTCONNECTIVITYTOSIDE":
				result = new AssociationDescription((AssociationType)6, val, val2);
				break;
			case "JUNCTIONEDGEOBJECTCONNECTIVITYMIDSPAN":
				result = new AssociationDescription((AssociationType)5, val, val2);
				break;
		}
		return result;
	}

	private static RowHandle CreateRowHandle(FeatureInfo featureInfo)
	{
		if (featureInfo.MapMember != null && featureInfo.ObjectID > 0)
		{
			return new RowHandle(featureInfo.MapMember, featureInfo.ObjectID);
		}
		return new RowHandle(featureInfo.Token);
	}

	private static async Task<RowToken> CreateFeatureOrRowFromSimpleTemplate(SimpleTemplate template, Geometry geometry, EditOperation operation, bool includeDefaultAttributes, double rotationDegrees = 0.0, string parentTemplateName = null, int featureId = 0, LineTerminalSelection lineTerminals = null, string testWorkspace = null, Action<MapMember> recordTarget = null)
	{
		if (template == null)
		{
			throw new InvalidOperationException("Template configuration references a missing simple template.");
		}
		string placementPartKey = PlacementAttributeOverrideService.BuildPlacementPartKey(template, parentTemplateName, featureId);
		RowToken token;
		if (AddinConfiguration.GroupFeatureLayerNames.Contains(template.GroupLayer.ToUpperInvariant()))
		{
			FeatureLayer layer = await MapMemberLookupService.GetFeatureLayerByNameAsync(template.SubtypeLayer, template.GroupLayer);
			if (layer == null)
			{
				throw new InvalidOperationException($"Layer '{template.GroupLayer}/{template.SubtypeLayer}' was not found for template '{template.Name}'.");
			}
			if (testWorkspace != null) await QueuedTask.Run(() => VerifyTestTarget(layer, testWorkspace));
			recordTarget?.Invoke(layer);
			token = await CreateFeature(layer, geometry, template, operation, includeDefaultAttributes, rotationDegrees, placementPartKey, lineTerminals);
		}
		else
		{
			StandaloneTable table = await MapMemberLookupService.GetTableByNameAsync(template.SubtypeLayer, template.GroupLayer);
			if (table == null)
			{
				throw new InvalidOperationException($"Table '{template.GroupLayer}/{template.SubtypeLayer}' was not found for template '{template.Name}'.");
			}
			if (testWorkspace != null) await QueuedTask.Run(() => VerifyTestTarget(table, testWorkspace));
			recordTarget?.Invoke(table);
			token = await CreateTableRow(table, template, operation, includeDefaultAttributes, placementPartKey);
		}
		return token;
	}

	private static void VerifyTestTarget(MapMember member, string testWorkspace)
	{
		Uri target = member?.GetPath();
		if (target?.IsFile != true || !PlacementTestCase.IsInWorkspace(target.LocalPath, testWorkspace))
			throw new InvalidOperationException($"'{member?.Name ?? "Unknown target"}' is outside the selected test geodatabase.");
	}

	private static async Task<RowToken> CreateFeature(FeatureLayer layer, Geometry geometry, SimpleTemplate template, EditOperation operation, bool includeDefaultAttributes, double rotationDegrees = 0.0, string placementPartKey = null, LineTerminalSelection lineTerminals = null)
	{
		if (template.Geometry != null && geometry is not Polygon)
		{
			var anchorPoint = (MapPoint)geometry;
			List<MapPoint> points = template.Geometry.Select((List<double> n) => CreateMapPoint(anchorPoint, n, rotationDegrees)).ToList();
			geometry = (Geometry)PolygonBuilderEx.CreatePolygon((IEnumerable<MapPoint>)points, ((Geometry)anchorPoint).SpatialReference);
		}
		var attributes = await BuildPlacementAttributesAsync(layer, template, includeDefaultAttributes, placementPartKey, rotationDegrees, geometry);
		if (geometry is Polyline && lineTerminals != null)
		{
			if (lineTerminals.FromTerminalId.HasValue)
			{
				attributes["FROMDEVICETERMINAL"] = lineTerminals.FromTerminalId.Value;
			}
			if (lineTerminals.ToTerminalId.HasValue)
			{
				attributes["TODEVICETERMINAL"] = lineTerminals.ToTerminalId.Value;
			}
		}
		return operation.Create((MapMember)layer, attributes);
	}

	private static async Task<RowToken> CreateTableRow(StandaloneTable table, SimpleTemplate template, EditOperation operation, bool includeDefaultAttributes, string placementPartKey = null)
	{
		var attributes = await BuildPlacementAttributesAsync(table, template, includeDefaultAttributes, placementPartKey);
		return operation.Create((MapMember)table, attributes);
	}

	private static Task<Dictionary<string, object>> BuildPlacementAttributesAsync(IDisplayTable target, SimpleTemplate template,
		bool includeDefaultAttributes, string placementPartKey, double rotationDegrees = 0.0, Geometry geometry = null)
	{
		return QueuedTask.Run(() =>
		{
			// Subtype domain lookup depends on the open dataset and definition.
			using var dataset = target is FeatureLayer layer ? layer.GetFeatureClass() : target.GetTable();
			using var definition = dataset.GetDefinition();
			var defaultValues = template.DefaultFieldValues ?? new Dictionary<string, object>();
			string subtypeField = definition.GetSubtypeField();
			IReadOnlyList<Subtype> subtypes = Array.Empty<Subtype>();
			try
			{
				Subtype subtype = null;
				if (!string.IsNullOrEmpty(subtypeField))
				{
					if (!defaultValues.TryGetValue(subtypeField, out var value))
						throw new InvalidOperationException($"Template '{template.Name}' is missing subtype field '{subtypeField}'.");
					string description = Convert.ToString(GetObjectValue(value), CultureInfo.InvariantCulture);
					subtypes = definition.GetSubtypes();
					subtype = subtypes.FirstOrDefault(candidate => candidate.GetName() == description);
				}

				var fields = definition.GetFields().ToList();
				var effectiveValues = PlacementAttributeOverrideService.ApplyOverridesOnMct(template, defaultValues, subtype, fields, placementPartKey);
				var attributes = new Dictionary<string, object>();
				if (target is FeatureLayer)
					attributes["SHAPE"] = geometry;
				foreach (string fieldName in GetAttributeFieldsToApply(effectiveValues, subtypeField, includeDefaultAttributes, fields, rotationDegrees))
				{
					attributes[fieldName] = GetDatabaseFieldValueFromConfigValue(effectiveValues, subtype, fields, fieldName, rotationDegrees);
				}
				return attributes;
			}
			finally
			{
				foreach (Subtype subtype in subtypes)
					subtype.Dispose();
			}
		});
	}

	private static IEnumerable<string> GetAttributeFieldsToApply(Dictionary<string, object> defaultFieldValues, string subtypeField, bool includeDefaultAttributes, List<Field> fields = null, double rotationDegrees = 0.0)
	{
		IEnumerable<string> enumerable = (includeDefaultAttributes ? defaultFieldValues.Keys : ((!string.IsNullOrWhiteSpace(subtypeField)) ? defaultFieldValues.Keys.Where((string fieldName) => string.Equals(fieldName, subtypeField, StringComparison.OrdinalIgnoreCase)) : Enumerable.Empty<string>()));
		if (!ShouldApplySymbolRotation(rotationDegrees))
		{
			return enumerable;
		}
		IEnumerable<string> second = from field in fields ?? new List<Field>()
									 where IsSymbolRotationField((field != null) ? field.Name : null)
									 select field.Name;
		return from fieldName in enumerable.Concat(second)
			   group fieldName by NormalizeFieldIdentifier(fieldName) into @group
			   select @group.First();
	}

	private static object GetDatabaseFieldValueFromConfigValue(Dictionary<string, object> defaultFieldValues, Subtype subtype, List<Field> fields, string fieldName, double rotationDegrees = 0.0)
	{
		bool hasConfiguredFieldValue = defaultFieldValues.TryGetValue(fieldName, out var rawConfigFieldValue);
		Field field = fields.FirstOrDefault(candidate => string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase));
		if (field == null)
			throw new InvalidOperationException($"Field '{fieldName}' was not found.");

		object value = GetSymbolRotationFieldValue(ReadConfiguredFieldValue(rawConfigFieldValue), hasConfiguredFieldValue, field, fieldName, rotationDegrees);
		Domain domain = field.GetDomain(subtype) ?? (subtype == null ? null : field.GetDomain(null));
		return ConvertDatabaseFieldValue(field, subtype, domain, value);
	}

	private static object ReadConfiguredFieldValue(object value) =>
		value is JsonElement { ValueKind: JsonValueKind.Number } number ? number.GetRawText() : GetObjectValue(value);

	private static object ConvertDatabaseFieldValue(Field field, Subtype subtype, Domain domain, object value) =>
		domain is CodedValueDomain ? GetCodedDomainValue(domain, value) : ConvertValueToFieldType(field, value, subtype);

	private static object GetSymbolRotationFieldValue(object configFieldValue, bool hasConfiguredFieldValue, Field field, string configFieldName, double rotationDegrees)
	{
		if (!ShouldApplySymbolRotation(rotationDegrees))
		{
			return configFieldValue;
		}
		if (!IsSymbolRotationField((field != null) ? field.Name : null) && !IsSymbolRotationField(configFieldName))
		{
			return configFieldValue;
		}
		bool flag = !hasConfiguredFieldValue || IsBlankValue(configFieldValue);
		double? num = (flag ? new double?(GetDefaultSymbolRotationWhenMissing()) : TryGetDouble(configFieldValue));
		if (!num.HasValue)
		{
			return configFieldValue;
		}
		double num2 = ApplyMirrorModeToSymbolRotation(num.Value);
		double num3 = NormalizeSymbolRotation(num2 + rotationDegrees);
		string value = (flag ? "default missing-field value" : "template value");
		LogService.Write($"Adjusted symbol rotation field '{configFieldName}' from {num.Value:0.######} ({value}) to {num3:0.######} (placement rotation {rotationDegrees:0.######}, mirror {AddinConfiguration.PlacementMirrorMode}).");
		return FormatSymbolRotationFieldValue(num3, configFieldValue, field);
	}

	private static object ConvertValueToFieldType(Field field, object value, Subtype subtype)
	{
		value = GetObjectValue(value);
		if (value == null)
		{
			return null;
		}
		string text = value as string;
		if (((int)field.FieldType == 1 || (int)field.FieldType == 0 || (int)field.FieldType == 13) && !string.IsNullOrWhiteSpace(text) && subtype != null && string.Equals(text.Trim(), subtype.GetName(), StringComparison.OrdinalIgnoreCase))
		{
			object value2 = subtype.GetCode();
			if ((int)field.FieldType == 13)
			{
				return Convert.ToInt64(value2, CultureInfo.InvariantCulture);
			}
			return Convert.ToInt32(value2, CultureInfo.InvariantCulture);
		}
		string input = Convert.ToString(value, CultureInfo.InvariantCulture);
		return field.FieldType switch
		{
			FieldType.SmallInteger => short.Parse(input, CultureInfo.InvariantCulture),
			FieldType.Integer => int.Parse(input, CultureInfo.InvariantCulture),
			FieldType.BigInteger => long.Parse(input, CultureInfo.InvariantCulture),
			FieldType.Single => float.Parse(input, CultureInfo.InvariantCulture),
			FieldType.Double => double.Parse(input, CultureInfo.InvariantCulture),
			FieldType.Date when value is string => DateTime.Parse(input, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
			FieldType.DateOnly when value is string => DateOnly.Parse(input, CultureInfo.InvariantCulture),
			FieldType.TimeOnly when value is string => TimeOnly.Parse(input, CultureInfo.InvariantCulture),
			FieldType.TimestampOffset when value is string => DateTimeOffset.Parse(input, CultureInfo.InvariantCulture),
			FieldType.GUID when value is string => Guid.Parse(input),
			_ => value
		};
	}

	private static bool IsSymbolRotationField(string fieldName)
	{
		if (string.IsNullOrWhiteSpace(fieldName))
		{
			return false;
		}
		string normalizedFieldName = NormalizeFieldIdentifier(fieldName);
		List<string> list = AddinConfiguration.Settings?.SymbolRotationFieldNames;
		IEnumerable<string> enumerable2;
		if (list == null || list.Count <= 0)
		{
			IEnumerable<string> enumerable = new string[4] { "ROTATION", "SYMBOLROTATION", "SYMBOL_ROTATION", "ANGLE" };
			enumerable2 = enumerable;
		}
		else
		{
			IEnumerable<string> enumerable = list;
			enumerable2 = enumerable;
		}
		IEnumerable<string> source = enumerable2;
		return source.Any((string rotationFieldName) => string.Equals(rotationFieldName, fieldName, StringComparison.OrdinalIgnoreCase) || string.Equals(NormalizeFieldIdentifier(rotationFieldName), normalizedFieldName, StringComparison.OrdinalIgnoreCase));
	}

	private static bool ShouldApplySymbolRotation(double rotationDegrees)
	{
		return Math.Abs(rotationDegrees) > 0.0001 || AddinConfiguration.PlacementMirrorMode != PlacementMirrorMode.None;
	}

	private static bool IsBlankValue(object value)
	{
		return value == null || (value is string value2 && string.IsNullOrWhiteSpace(value2));
	}

	private static double GetDefaultSymbolRotationWhenMissing()
	{
		return AddinConfiguration.Settings?.DefaultSymbolRotationWhenMissing ?? 90.0;
	}

	private static string NormalizeFieldIdentifier(string fieldName)
	{
		return new string((fieldName ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
	}

	private static double? TryGetDouble(object value)
	{
		value = GetObjectValue(value);
		if (value == null)
		{
			return 0.0;
		}
		object obj = value;
		object obj2 = obj;
		if (!(obj2 is double value2))
		{
			if (!(obj2 is float num))
			{
				if (!(obj2 is decimal num2))
				{
					if (!(obj2 is int num3))
					{
						if (!(obj2 is long num4))
						{
							if (!(obj2 is short num5))
							{
								if (!(obj2 is byte b))
								{
									if (obj2 is string text)
									{
										if (string.IsNullOrWhiteSpace(text))
										{
											return 0.0;
										}
										if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
										{
											return result;
										}
										if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var result2))
										{
											return result2;
										}
									}
									return null;
								}
								return (int)b;
							}
							return num5;
						}
						return num4;
					}
					return num3;
				}
				return (double)num2;
			}
			return num;
		}
		return value2;
	}

	private static double NormalizeSymbolRotation(double degrees)
	{
		degrees %= 360.0;
		if (degrees < 0.0)
		{
			degrees += 360.0;
		}
		return degrees;
	}

	private static double ApplyMirrorModeToSymbolRotation(double degrees)
	{
		return AddinConfiguration.PlacementMirrorMode switch
		{
			PlacementMirrorMode.Horizontal => 180.0 - degrees,
			PlacementMirrorMode.Vertical => 0.0 - degrees,
			PlacementMirrorMode.Both => degrees + 180.0,
			_ => degrees,
		};
	}

	private static object FormatSymbolRotationFieldValue(double degrees, object templateValue, Field field)
	{
		if (templateValue is string)
		{
			return degrees.ToString("0.######", CultureInfo.InvariantCulture);
		}
		if ((int)field.FieldType == 13 || (int)field.FieldType == 1 || (int)field.FieldType == 0)
		{
			return Convert.ToInt32(Math.Round(degrees, MidpointRounding.AwayFromZero));
		}
		if ((int)field.FieldType == 2 || (int)field.FieldType == 3)
		{
			return degrees;
		}
		return degrees.ToString("0.######", CultureInfo.InvariantCulture);
	}

	private static object GetCodedDomainValue(Domain domain, object configFieldValue)
	{
		if (configFieldValue == null)
		{
			return null;
		}
		if (domain is not CodedValueDomain codedDomain)
		{
			return configFieldValue;
		}
		string description = configFieldValue.ToString();
		return ResolveCodedDomainDescription(codedDomain, description) ?? codedDomain.GetCodedValue(description);
	}

	internal sealed record ConfigurationValidationReport(IReadOnlyList<string> Errors,
		IReadOnlyList<string> MapIssues, IReadOnlyList<string> RuntimeValues,
		IReadOnlyList<string> CatalogNotes, IReadOnlyList<string> NotChecked)
	{
		internal IReadOnlyList<ConfigurationHealthFinding> HealthFindings { get; init; } = Array.Empty<ConfigurationHealthFinding>();
		internal bool HasDetails => Errors.Count + MapIssues.Count + RuntimeValues.Count + CatalogNotes.Count + NotChecked.Count > 0;
		internal string Summary => Errors.Count + MapIssues.Count == 0
			? (HasDetails ? "No configuration errors or map compatibility issues found. See validation details for advisories." : "Configuration validation passed.")
			: $"Validation found {Errors.Count} configuration errors and {MapIssues.Count} map compatibility issues.";

		internal IEnumerable<(string Title, IReadOnlyList<string> Items)> Sections
		{
			get
			{
				if (Errors.Count > 0) yield return ("Configuration errors", Errors);
				if (MapIssues.Count > 0) yield return ("Map compatibility", MapIssues);
				if (RuntimeValues.Count > 0) yield return ("Values to verify at placement", RuntimeValues);
				if (CatalogNotes.Count > 0) yield return ("Association rule catalog advisories", CatalogNotes);
				if (NotChecked.Count > 0) yield return ("Not checked", NotChecked);
			}
		}

		internal string CopyText => string.Join("\n\n", new[] { Summary }.Concat(Sections.Select(section =>
			section.Title + "\n" + string.Join("\n\n", section.Items.Select(item => "• " + item.Replace("\n", "\n  "))))));
	}

	internal static async Task<ConfigurationValidationReport> ValidateConfigurationAsync(TemplateConfig proposedConfig = null)
	{
		TemplateConfig config = proposedConfig ?? GetLoadedTemplateConfigOrThrow();
		MapView view = MapView.Active;
		var health = new List<ConfigurationHealthFinding>(TemplateStructureHealth.Check(config));
		void Health(string check, string message, SimpleTemplate simple = null, GroupTemplate group = null) => health.Add(new("Warning", check, message, simple != null ? "Simple" : group != null ? "Group" : "Library", simple != null ? config.SimpleTemplates.IndexOf(simple) : group != null ? config.GroupTemplates.IndexOf(group) : -1));
		var errors = new List<string>();
		var groups = config.GroupTemplates;
		var definitions = config.SimpleTemplates;
		var groupParts = ValidateTemplateStructure(definitions, groups, errors);
		var associations = new List<(GroupTemplate Group, AssociationObject Association, SimpleTemplate From, SimpleTemplate To)>();
		foreach (GroupTemplate group in groups.Where(group => group?.SimpleTemplates != null))
		{
			var parts = group.SimpleTemplates.Where(part => part != null).ToLookup(part => part.FeatureId);
			foreach (var duplicate in parts.Where(part => part.Count() > 1))
				errors.Add($"Group '{group.Name}' repeats part ID {duplicate.Key}.");
			if (!parts.Contains(1))
				errors.Add($"Group '{group.Name}' needs part ID 1 for the placement sketch.");

			foreach (AssociationObject association in group.Associations ?? Enumerable.Empty<AssociationObject>())
			{
				if (association == null)
				{
					errors.Add($"Group '{group.Name}' contains an empty association entry.");
					continue;
				}
				string label = $"Group '{group.Name}', association {association.FromFeatureId} to {association.ToFeatureId}";
				SimpleTemplateReference from = parts[association.FromFeatureId].FirstOrDefault();
				SimpleTemplateReference to = parts[association.ToFeatureId].FirstOrDefault();
				if (from == null || to == null)
					errors.Add($"{label}: references a part ID that does not exist.");
				else if (GetAssociationType(association.Type) == null)
					errors.Add($"{label}: unsupported association type '{association.Type}'.");
				else if (groupParts.TryGetValue(from, out var fromTemplate) && groupParts.TryGetValue(to, out var toTemplate))
					associations.Add((group, association, fromTemplate, toTemplate));
			}
		}

		var mapIssues = new List<string>();
		var runtimeValues = new List<(string Field, string Target, int Count)>();
		var catalogNotes = new List<string>();
		var skipped = new List<string>();
		var eligible = definitions.Where(template => template != null).GroupBy(template =>
			(template.GroupLayer ?? string.Empty, template.SubtypeLayer ?? string.Empty));
		foreach (var target in eligible.Where(target => string.IsNullOrWhiteSpace(target.Key.Item1)))
			errors.Add($"Missing GroupLayer ({DescribeTemplates(target)}).");

		if (view == null)
			skipped.Add("Map targets, geometry, fields, and association rules. Open a map to check compatibility.");
		else
		{
			var ruleCatalog = associations.Count > 0 ? AssociationRuleCatalog.Current : null;
			bool mapChanged = false;
			await QueuedTask.Run(() =>
			{
				var schemas = new Dictionary<SimpleTemplate, (GeometryType Shape, FeatureLayerInfo RuleInfo)>();
				foreach (var target in eligible.Where(target => !string.IsNullOrWhiteSpace(target.Key.Item1)))
				{
					if (!ReferenceEquals(view, MapView.Active))
					{
						mapChanged = true;
						return;
					}

					string label = string.Join(" / ", new[] { target.Key.Item1, target.Key.Item2 }.Where(name => !string.IsNullOrWhiteSpace(name)));
					try
					{
						MapMember member = GetMapMemberForTemplate(target.First());
						if (member == null)
						{
							mapIssues.Add($"Target '{label}' is missing from the active map ({DescribeTemplates(target)}).");
							foreach (var template in target) Health("Missing map target", "Target '" + label + "' is missing from the active map.", template);
							skipped.Add($"Field and geometry checks for '{label}'.");
							continue;
						}
						using Table table = member is FeatureLayer layer ? layer.GetFeatureClass() : ((StandaloneTable)member).GetTable();
						using TableDefinition definition = table.GetDefinition();
						var fields = definition.GetFields().ToList();
						var subtypes = definition.GetSubtypes().ToList();
						try
						{
							var shape = definition is FeatureClassDefinition featureClass ? featureClass.GetShapeType() : (GeometryType)0;
							string subtypeField = definition.GetSubtypeField();
							var targetFindings = new List<(string Message, SimpleTemplate Template)>();
							var fieldsWithoutDefaults = new List<string>();
							foreach (SimpleTemplate template in target)
							{
								var info = ValidateTemplateValues(template, fields, subtypes, subtypeField, targetFindings, fieldsWithoutDefaults);
								schemas[template] = (shape, info);
							}
							foreach (var finding in targetFindings) Health("Default value / field", finding.Message, finding.Template);
							foreach (var finding in targetFindings.GroupBy(item => item.Message))
								mapIssues.Add($"{label}: {finding.Key} ({DescribeTemplates(finding.Select(item => item.Template))}).");
							foreach (var field in fieldsWithoutDefaults.GroupBy(name => name, StringComparer.OrdinalIgnoreCase))
								runtimeValues.Add((field.Key, label, field.Count()));
						}
						finally
						{
							foreach (var field in fields) field.Dispose();
							foreach (var subtype in subtypes) subtype.Dispose();
						}
					}
					catch (Exception exception)
					{
						LogService.LogException($"Could not validate target '{label}'.", exception);
						skipped.Add($"Could not inspect the schema of '{label}'. See the Template Editor log.");
					}
				}

				foreach (GroupTemplate group in groups.Where(group => group?.SimpleTemplates != null))
				{
					foreach (var part in group.SimpleTemplates)
					{
						if (part != null && groupParts.TryGetValue(part, out var template) && schemas.TryGetValue(template, out var schema))
						{
							string error = ValidateGeometry(group, part, schema.Shape);
							if (error != null)
								{ mapIssues.Add(error); Health("Geometry compatibility", error, group: group); }
						}
					}
				}

				if (associations.Count > 0 && (ruleCatalog == null || !ruleCatalog.IsAvailable || !ruleCatalog.HasRules))
					skipped.Add("Association rule compatibility. Load a rule catalog for this network.");
				else
				{
					int uncheckedAssociations = 0;
					foreach (var (group, association, from, to) in associations)
					{
						if (!schemas.TryGetValue(from, out var source) || source.RuleInfo == null ||
							!schemas.TryGetValue(to, out var target) || target.RuleInfo == null)
						{
							uncheckedAssociations++;
							continue;
						}
						if (!ruleCatalog.Allows(GetAssociationType(association.Type).Value, source.RuleInfo, target.RuleInfo))
						{
							Health("Association rule", association.Type + " " + association.FromFeatureId + " to " + association.ToFeatureId + ": no matching rule in the loaded catalog.", group: group);
							catalogNotes.Add($"Group '{group.Name}', {association.Type} {association.FromFeatureId} to {association.ToFeatureId}: " +
								$"no matching rule in the loaded catalog.\nFrom: {DescribeRuleEndpoint(source.RuleInfo)}\nTo: {DescribeRuleEndpoint(target.RuleInfo)}");
						}
					}
					if (uncheckedAssociations > 0)
						skipped.Add($"{uncheckedAssociations} association rule checks lacked resolved asset types or targets.");
				}
			});

			if (mapChanged || !ReferenceEquals(view, MapView.Active))
			{
				health.RemoveAll(item => item.Severity != "Error");
				mapIssues.Clear();
				runtimeValues.Clear();
				catalogNotes.Clear();
				skipped.Clear();
				skipped.Add("Map compatibility. The active map view changed during validation. Run validation again.");
			}
		}
		var runtimeNotes = runtimeValues.GroupBy(item => item.Field, StringComparer.OrdinalIgnoreCase)
			.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
			.Select(group =>
			{
				int definitionsWithoutDefaults = group.Sum(item => item.Count);
				int targetCount = group.Count();
				string definitionsLabel = definitionsWithoutDefaults == 1 ? "definition" : "definitions";
				string targetsLabel = targetCount == 1 ? "target" : "targets";
				return $"{group.Key}: no template or subtype default in {definitionsWithoutDefaults} {definitionsLabel} " +
					$"across {targetCount} {targetsLabel}.\n{string.Join("\n", group.Select(item => $"{item.Target} ({item.Count})"))}";
			})
			.ToList();
		if (runtimeNotes.Count > 0)
			runtimeNotes.Insert(0, "Validation checks stored defaults. Placement overrides or attribute rules can supply these values.");
		if (catalogNotes.Count > 0)
			catalogNotes.Insert(0, "These matches use configured asset types and the saved catalog. The active network decides whether the association can be created. If needed, regenerate the catalog from the active map.");
		foreach (string note in runtimeNotes) health.Add(new("Information", "Placement values", note));
		foreach (string note in skipped.Distinct()) health.Add(new("Not checked", "Coverage", note));
		return new ConfigurationValidationReport(errors, mapIssues, runtimeNotes, catalogNotes, skipped) { HealthFindings = health };
	}

	private static string DescribeRuleEndpoint(FeatureLayerInfo endpoint) =>
		$"{endpoint.TableName} / {endpoint.AssetGroup} / {endpoint.AssetType}";

	private static string DescribeTemplates(IEnumerable<SimpleTemplate> templates)
	{
		string[] names = templates.Select(template => template.Name ?? "(unnamed)").Distinct().ToArray();
		return names.Length <= 4 ? string.Join(", ", names) :
			$"{string.Join(", ", names.Take(4))}, and {names.Length - 4} more";
	}

	internal static async Task<string> CheckPlacementTargetsAsync(DisplayTemplate template)
	{
		if (template?.IsRetired == true) return "This template is retired. Restore it from the template library before placing.";
		var templates = GetPlacementTargetTemplates(template).ToList();
		if (templates.Count == 0 || templates.Any(part => part == null))
			return "Some template parts could not be resolved. Ask an administrator to check the library.";
		MapView view = MapView.Active;
		if (view == null)
			return "Open a map before placing a template.";

		string message = await QueuedTask.Run(() =>
		{
			if (!ReferenceEquals(view, MapView.Active))
				return "The active map changed. Select the template again.";

			var blocked = new List<string>();
			foreach (SimpleTemplate part in UniquePlacementTargets(templates))
			{
				var member = GetMapMemberForTemplate(part);
				if (member == null)
					blocked.Add($"'{part.Name}' needs a map target for {($"{part.GroupLayer} / {part.SubtypeLayer}").TrimEnd(' ', '/')}.");
				else if ((member is FeatureLayer layer && !layer.IsEditable) ||
					(member is StandaloneTable table && !table.CanEditData()))
					blocked.Add($"'{part.Name}' needs an editable target. '{member.Name}' is read-only.");
				else if (AddinConfiguration.Settings?.PreventDefaultVersionPlacement == true && IsDefaultVersionConnection(member))
					blocked.Add($"Switch to a named version: {member.Name}");
			}
			return blocked.Count == 0 ? null : string.Join("\n", blocked.Distinct(StringComparer.OrdinalIgnoreCase));
		});
		return ReferenceEquals(view, MapView.Active) ? message : "The active map changed. Select the template again.";
	}

	internal static Dictionary<SimpleTemplateReference, SimpleTemplate> ValidateTemplateStructure(IReadOnlyList<SimpleTemplate> simpleTemplates, IReadOnlyList<GroupTemplate> groupTemplates, List<string> errors)
	{
		foreach (SimpleTemplate template in simpleTemplates)
		{
			if (template == null)
			{
				errors.Add("Template configuration contains a null simple template.");
			}
			else if (string.IsNullOrWhiteSpace(template.Name))
			{
				errors.Add("Template configuration contains a simple template without a Name.");
			}
		}
		foreach (GroupTemplate groupTemplate in groupTemplates)
		{
			if (groupTemplate == null)
			{
				errors.Add("Template configuration contains a null group template.");
				continue;
			}
			if (string.IsNullOrWhiteSpace(groupTemplate.Name))
			{
				errors.Add("Template configuration contains a group template without a Name.");
			}
			if (groupTemplate.SimpleTemplates == null || groupTemplate.SimpleTemplates.Count == 0)
			{
				errors.Add("Group template '" + (groupTemplate.Name ?? "(unnamed)") + "' does not contain any simple templates.");
				continue;
			}
			if (groupTemplate.SimpleTemplates.Any((SimpleTemplateReference reference) => reference == null || string.IsNullOrWhiteSpace(reference.Name)))
			{
				errors.Add("Group template '" + (groupTemplate.Name ?? "(unnamed)") + "' contains a simple template reference without a Name.");
			}
		}
		foreach (IGrouping<string, GroupTemplate> duplicate2 in groupTemplates.Where((GroupTemplate template) => !string.IsNullOrWhiteSpace(template?.Name)).GroupBy((GroupTemplate template) => template.Name, StringComparer.OrdinalIgnoreCase).Where((IGrouping<string, GroupTemplate> group) => group.Count() > 1))
		{
			errors.Add("Template configuration contains duplicate group template name '" + duplicate2.Key + "'.");
		}

		var groupParts = TemplateCache.ResolveGroupParts(simpleTemplates, groupTemplates);
		foreach (GroupTemplate group in groupTemplates.Where(group => group?.SimpleTemplates != null))
		{
			var unresolved = group.SimpleTemplates
				.Where(reference => !string.IsNullOrWhiteSpace(reference?.Name) && !groupParts.ContainsKey(reference))
				.Select(reference => $"'{reference.Name}' (part {reference.FeatureId})")
				.ToList();
			if (unresolved.Count > 0)
				errors.Add($"Group template '{group.Name}' has unresolved simple template references: {string.Join(", ", unresolved)}.");
		}
		return groupParts;
	}

	private static FeatureLayerInfo ValidateTemplateValues(SimpleTemplate template, List<Field> fields, List<Subtype> subtypes,
		string subtypeField, List<(string Message, SimpleTemplate Template)> findings, List<string> fieldsWithoutDefaults)
	{
		var values = new Dictionary<string, object>(template.DefaultFieldValues ?? new(), StringComparer.OrdinalIgnoreCase);
		Subtype subtype = null;
		if (!string.IsNullOrWhiteSpace(subtypeField))
		{
			values.TryGetValue(subtypeField, out object value);
			string name = Convert.ToString(GetObjectValue(value), CultureInfo.InvariantCulture);
			subtype = subtypes.FirstOrDefault(candidate => candidate.GetName() == name);
			if (subtype == null)
				findings.Add(($"{subtypeField}: expected a configured subtype name, found '{name}'.", template));
		}

		foreach (var pair in values)
		{
			Field field = fields.FirstOrDefault(candidate => string.Equals(candidate.Name, pair.Key, StringComparison.OrdinalIgnoreCase));
			if (field == null)
			{
				findings.Add(($"Field '{pair.Key}' is absent.", template));
				continue;
			}
			if (string.Equals(pair.Key, subtypeField, StringComparison.OrdinalIgnoreCase))
				continue;

			try
			{
				object raw = ReadConfiguredFieldValue(pair.Value);
				var domain = field.GetDomain(subtype) ?? (subtype == null ? null : field.GetDomain(null));
				object converted = ConvertDatabaseFieldValue(field, subtype, domain, raw);
				if (converted == null && !field.IsNullable && field.IsEditable)
					findings.Add(($"{field.Name}: configured value resolves to null for a required field.", template));
				else if (raw != null && converted == null && domain is CodedValueDomain)
					findings.Add(($"{field.Name}: '{raw}' is not a valid coded value.", template));
				else if (converted != null && domain is RangeDomain range &&
					IsOutsideRange(converted, range.GetMinValue(), range.GetMaxValue()))
					findings.Add(($"{field.Name}: '{raw}' is outside its allowed range.", template));
			}
			catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException or InvalidCastException)
			{
				findings.Add(($"{field.Name}: '{pair.Value}' cannot be written as {field.FieldType}.", template));
			}
		}

		if (subtype != null || string.IsNullOrWhiteSpace(subtypeField))
		{
			foreach (Field field in fields.Where(field => field.IsEditable && !field.IsNullable &&
				field.FieldType is not (FieldType.OID or FieldType.Geometry or FieldType.GlobalID) &&
				!values.ContainsKey(field.Name)))
			{
				if (field.GetDefaultValue(subtype) is null or DBNull)
					fieldsWithoutDefaults.Add(field.Name);
			}
		}

		return subtype != null && values.TryGetValue("ASSETTYPE", out object assetType) &&
			GetObjectValue(assetType) is string assetTypeName && !string.IsNullOrWhiteSpace(assetTypeName)
			? new FeatureLayerInfo { TableName = template.GroupLayer, AssetGroup = subtype.GetName(), AssetType = assetTypeName }
			: null;
	}

	private static bool IsOutsideRange(object value, object minimum, object maximum)
	{
		if (value is DateTime or DateOnly or TimeOnly or DateTimeOffset)
			return value is IComparable comparable && minimum?.GetType() == value.GetType() && maximum?.GetType() == value.GetType()
				&& (comparable.CompareTo(minimum) < 0 || comparable.CompareTo(maximum) > 0);
		double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
		return number < Convert.ToDouble(minimum, CultureInfo.InvariantCulture) ||
			number > Convert.ToDouble(maximum, CultureInfo.InvariantCulture);
	}

	private static object ResolveCodedDomainDescription(CodedValueDomain domain, string description)
	{
		if (string.IsNullOrWhiteSpace(description))
		{
			return null;
		}

		var pairs = domain.GetCodedValuePairs();
		foreach (var pair in pairs)
		{
			if (string.Equals(pair.Value, description, StringComparison.Ordinal))
			{
				return pair.Key;
			}
		}

		string trimmed = description.Trim();
		bool isVoltage = TryParseKilovolts(trimmed, out decimal voltage);
		object matchingCode = null;
		foreach (var pair in pairs)
		{
			string candidate = pair.Value?.Trim();
			if (!string.Equals(candidate, trimmed, StringComparison.OrdinalIgnoreCase) &&
				!(isVoltage && TryParseKilovolts(candidate, out decimal candidateVoltage) && candidateVoltage == voltage))
			{
				continue;
			}

			if (matchingCode != null)
			{
				return null;
			}
			matchingCode = pair.Key;
		}
		return matchingCode;
	}

	private static bool TryParseKilovolts(string description, out decimal value)
	{
		value = 0;
		return description != null && description.EndsWith("kV", StringComparison.OrdinalIgnoreCase) &&
			decimal.TryParse(description.AsSpan(0, description.Length - 2).Trim(),
				NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
	}

	private static string ValidateGeometry(GroupTemplate groupTemplate, SimpleTemplateReference templateRef, GeometryType geometryType)
	{
		string error = null;
		if ((int)geometryType != 0)
		{
			if (templateRef.SketchType != null)
			{
				string sketchType = templateRef.SketchType.ToUpper();
				if (sketchType != "LINE" && sketchType != "POLYGON")
				{
					error = $"Group template {groupTemplate.Name} has invalid sketchType property for simple template {templateRef.Name}.";
				}
			}
			else if (GeometryTypeHelper.IsPoint(geometryType))
			{
				if (templateRef.Location == null)
				{
					error = $"Group template {groupTemplate.Name} has invalid Location property for simple template {templateRef.Name}.";
				}
			}
			else if (GeometryTypeHelper.IsPolyline(geometryType))
			{
				if (templateRef.Line == null)
				{
					error = $"Group template/simple template {groupTemplate.Name}/{templateRef.Name} has invalid Line property.";
				}
				else if (templateRef.Line.Count < 2)
				{
					error = $"Group template/simple template {groupTemplate.Name}/{templateRef.Name} has invalid number of points for the Line.";
				}
			}
			else if (GeometryTypeHelper.IsPolygon(geometryType))
			{
				if (templateRef.Polygon == null)
				{
					error = $"Group template {groupTemplate.Name} has invalid Polygon property for simple template {templateRef.Name}.";
				}
				else if (templateRef.Polygon.Count < 3)
				{
					error = $"Group template/simple template {groupTemplate.Name}/{templateRef.Name} has invalid number of points for the Polygon.";
				}
			}
		}
		return error;
	}
}
