using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Data;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor;

internal static class PlacementAttributeOverrideService
{
	private sealed class OverrideFieldSummary
	{
		public bool IsApplicable { get; set; }

		public string ConfiguredValueSummary { get; set; }

		public List<string> AvailableValues { get; set; } = new List<string>();

		public string FirstConfiguredValue { get; set; }
	}

	private sealed class FieldDomainSummary
	{
		public static FieldDomainSummary Empty { get; } = new FieldDomainSummary();

		public bool IsApplicable { get; set; }

		public List<string> AvailableValues { get; set; } = new List<string>();
	}

	private readonly struct OverrideValidationResult
	{
		public static OverrideValidationResult Invalid { get; } = new OverrideValidationResult(isValid: false, null);

		public bool IsValid { get; }

		public string ConfigValue { get; }

		public OverrideValidationResult(bool isValid, string configValue)
		{
			IsValid = isValid;
			ConfigValue = configValue;
		}
	}

	private static readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true,
		WriteIndented = true
	};

	private static readonly string FavouriteDirectoryPath = AddinConfiguration.UserDataDirectoryPath;

	private static readonly string FavouriteFilePath = Path.Combine(FavouriteDirectoryPath, "placement-override-favourites.json");

	private static readonly HashSet<string> SystemManagedFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"OBJECTID", "GLOBALID", "SHAPE", "SHAPE_LENGTH", "SHAPE_AREA", "ASSETGROUP", "ASSETTYPE",
		"CREATED_USER", "CREATED_DATE", "LAST_EDITED_USER", "LAST_EDITED_DATE"
	};

	private static readonly object _syncRoot = new object();

	private static List<PlacementAttributeOverrideDefinition> _definitions = new List<PlacementAttributeOverrideDefinition>();

	private static string _pendingPlacementTemplateKey;
	private static Dictionary<string, Dictionary<string, object>> _pendingPlacementValuesByPart;
	private static readonly AsyncLocal<Dictionary<string, Dictionary<string, object>>> _attemptPlacementValues = new();

	private static HashSet<string> _placementWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	public static IReadOnlyList<PlacementAttributeOverrideDefinition> Definitions => _definitions;

	public static void Initialize()
	{
		LoadDefinitions();
	}

	/// <summary>
	/// Discovers user-editable fields and domains from the layers referenced by the
	/// configured simple templates. SDK objects remain on the ArcGIS worker thread;
	/// only plain values are returned to the settings UI.
	/// </summary>
	public static Task<IReadOnlyList<PlacementAttributeFieldOption>> GetAvailableFieldOptionsAsync()
	{
		List<SimpleTemplate> templates = GetAllSimpleTemplates()
			.Where(template => template != null)
			.ToList();

		return QueuedTask.Run<IReadOnlyList<PlacementAttributeFieldOption>>(() =>
		{
			Dictionary<string, PlacementAttributeFieldOption> options = new Dictionary<string, PlacementAttributeFieldOption>(StringComparer.OrdinalIgnoreCase);
			foreach (SimpleTemplate template in templates)
			{
				MapMember target = GetMapMemberForTemplate(template);
				(TableDefinition Definition, Subtype Subtype) source = GetDefinitionAndSubtype(target, template);
				if (source.Definition == null)
				{
					continue;
				}

				foreach (Field field in source.Definition.GetFields() ?? new List<Field>())
				{
					if (string.IsNullOrWhiteSpace(field.Name) || SystemManagedFieldNames.Contains(field.Name))
					{
						continue;
					}

					if (!options.TryGetValue(field.Name, out PlacementAttributeFieldOption option))
					{
						option = new PlacementAttributeFieldOption
						{
							FieldName = field.Name,
							Alias = field.AliasName
						};
						options.Add(field.Name, option);
					}

					option.TargetCount++;
					string domainName = TryGetDomainName(field.GetDomain(source.Subtype) ?? field.GetDomain((Subtype)null));
					if (!string.IsNullOrWhiteSpace(domainName) && !option.DomainNames.Contains(domainName, StringComparer.OrdinalIgnoreCase))
					{
						option.DomainNames.Add(domainName);
					}
				}
			}

			foreach (PlacementAttributeFieldOption option in options.Values)
			{
				option.DomainNames.Sort(StringComparer.OrdinalIgnoreCase);
			}

			return options.Values
				.OrderByDescending(option => option.TargetCount)
				.ThenBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}, TaskCreationOptions.None);
	}

	public static List<PlacementAttributeOverrideValue> NormalizeOverrides(IEnumerable<PlacementAttributeOverrideValue> overrides)
	{
		return (overrides ?? Enumerable.Empty<PlacementAttributeOverrideValue>()).Where((PlacementAttributeOverrideValue value) => !string.IsNullOrWhiteSpace(value?.FieldName)).GroupBy<PlacementAttributeOverrideValue, string>((PlacementAttributeOverrideValue value) => NormalizeFieldName(value.FieldName), StringComparer.OrdinalIgnoreCase).Select(delegate (IGrouping<string, PlacementAttributeOverrideValue> group)
		{
			PlacementAttributeOverrideValue placementAttributeOverrideValue = group.Last();
			return new PlacementAttributeOverrideValue
			{
				FieldName = group.Key,
				Enabled = placementAttributeOverrideValue.Enabled,
				Value = (string.IsNullOrWhiteSpace(placementAttributeOverrideValue.Value) ? null : placementAttributeOverrideValue.Value.Trim())
			};
		})
			.OrderBy<PlacementAttributeOverrideValue, string>((PlacementAttributeOverrideValue value) => value.FieldName, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	public static bool HasSessionOverrides()
	{
		return GetEnabledOverrides(AddinConfiguration.Settings?.SessionAttributeOverrides).Any();
	}

	public static bool HasPendingPlacementOverrides()
	{
		lock (_syncRoot)
		{
			return _pendingPlacementValuesByPart?.Count > 0;
		}
	}

	public static string GetStatusLabel()
	{
		List<string> list = new List<string>();
		if (HasSessionOverrides())
		{
			list.Add("Session attrs on");
		}
		if (HasPendingPlacementOverrides())
		{
			list.Add(AddinConfiguration.Settings?.EnableContinuousPlacementMode == true ? "Continuous attrs on" : "Next-place attrs on");
		}
		return string.Join(" | ", list);
	}

	public static async Task<IReadOnlyList<PlacementAttributeOverrideEditorState>> BuildSessionEditorStatesAsync(
		IEnumerable<PlacementAttributeOverrideValue> selectedValues = null,
		IEnumerable<PlacementAttributeOverrideDefinition> definitions = null)
	{
		List<PlacementAttributeOverrideValue> selectedValues2 = NormalizeOverrides(selectedValues ?? AddinConfiguration.Settings?.SessionAttributeOverrides);
		return await BuildEditorStatesAsync(GetAllSimpleTemplates(), selectedValues2, definitions ?? _definitions, includeUnavailableDefinitions: true);
	}

	public static async Task<bool> ConfigurePlacementOverridesAsync(DisplayTemplate template)
	{
		if (template == null)
		{
			return false;
		}
		PlacementAttributeEditorModel editorModel = await BuildPlacementEditorModelAsync(template).ConfigureAwait(continueOnCapturedContext: true);
		if (editorModel == null || editorModel.Parts.Count == 0)
		{
			DialogService.Show("No placement targets were found for the selected template.", "Template Editor");
			return false;
		}
		if (editorModel.Parts.All(part => part.AttributeFields.Count == 0))
		{
			DialogService.Show("The placement targets have no visible, editable fields available for overrides.", "Template Editor");
			return false;
		}
		editorModel.Parts.RemoveAll(part => part.AttributeFields.Count == 0);
		PlacementAttributeOverrideWindow window = new PlacementAttributeOverrideWindow(editorModel)
		{
			Owner = Application.Current?.MainWindow
		};
		if (window.ShowDialog() != true)
		{
			return false;
		}
		lock (_syncRoot)
		{
			_pendingPlacementTemplateKey = template.UniqueKey;
			_pendingPlacementValuesByPart = BuildPendingPlacementValueMap(window.EditorModel);
		}
		return true;
	}

	public static IReadOnlyList<PlacementAttributeOverrideFavouriteSummary> GetPlacementFavourites(string templateKey)
	{
		string normalizedTemplateKey = NormalizeTemplateKey(templateKey);
		if (string.IsNullOrWhiteSpace(normalizedTemplateKey))
		{
			return new List<PlacementAttributeOverrideFavouriteSummary>();
		}
		PlacementAttributeOverrideFavouriteCatalog placementAttributeOverrideFavouriteCatalog = LoadFavouriteCatalog();
		return (from favourite in placementAttributeOverrideFavouriteCatalog.Favourites.Where((PlacementAttributeOverrideFavourite favourite) => string.Equals(NormalizeTemplateKey(favourite.TemplateKey), normalizedTemplateKey, StringComparison.OrdinalIgnoreCase)).OrderBy<PlacementAttributeOverrideFavourite, string>((PlacementAttributeOverrideFavourite favourite) => favourite.Name, StringComparer.OrdinalIgnoreCase)
				select new PlacementAttributeOverrideFavouriteSummary
				{
					Id = favourite.Id,
					Name = favourite.Name,
					TemplateKey = favourite.TemplateKey,
					TemplateDisplayName = favourite.TemplateDisplayName
				}).ToList();
	}

	public static void SavePlacementFavourite(PlacementAttributeEditorModel editorModel, string favouriteName)
	{
		if (editorModel == null)
		{
			throw new ArgumentNullException("editorModel");
		}
		string normalizedTemplateKey = NormalizeTemplateKey(editorModel.TemplateKey);
		string trimmedName = favouriteName?.Trim();
		if (string.IsNullOrWhiteSpace(normalizedTemplateKey))
		{
			throw new InvalidOperationException("The current placement template does not have a valid favourite key.");
		}
		if (string.IsNullOrWhiteSpace(trimmedName))
		{
			throw new InvalidOperationException("Enter a favourite name.");
		}
		PlacementAttributeOverrideFavouriteCatalog placementAttributeOverrideFavouriteCatalog = LoadFavouriteCatalog();
		PlacementAttributeOverrideFavourite placementAttributeOverrideFavourite = placementAttributeOverrideFavouriteCatalog.Favourites.FirstOrDefault((PlacementAttributeOverrideFavourite favourite) => string.Equals(NormalizeTemplateKey(favourite.TemplateKey), normalizedTemplateKey, StringComparison.OrdinalIgnoreCase) && string.Equals(favourite.Name, trimmedName, StringComparison.OrdinalIgnoreCase));
		string text = DateTime.UtcNow.ToString("o");
		if (placementAttributeOverrideFavourite == null)
		{
			placementAttributeOverrideFavourite = new PlacementAttributeOverrideFavourite
			{
				Id = Guid.NewGuid().ToString("N"),
				Name = trimmedName,
				TemplateKey = editorModel.TemplateKey,
				TemplateDisplayName = editorModel.TemplateDisplayName,
				CreatedUtc = text
			};
			placementAttributeOverrideFavouriteCatalog.Favourites.Add(placementAttributeOverrideFavourite);
		}
		placementAttributeOverrideFavourite.Name = trimmedName;
		placementAttributeOverrideFavourite.TemplateKey = editorModel.TemplateKey;
		placementAttributeOverrideFavourite.TemplateDisplayName = editorModel.TemplateDisplayName;
		placementAttributeOverrideFavourite.UpdatedUtc = text;
		placementAttributeOverrideFavourite.PartValues = BuildFavouritePartValueMap(editorModel);
		SaveFavouriteCatalog(placementAttributeOverrideFavouriteCatalog);
	}

	public static bool DeletePlacementFavourite(string templateKey, string favouriteId)
	{
		string normalizedTemplateKey = NormalizeTemplateKey(templateKey);
		if (string.IsNullOrWhiteSpace(normalizedTemplateKey) || string.IsNullOrWhiteSpace(favouriteId))
		{
			return false;
		}
		PlacementAttributeOverrideFavouriteCatalog placementAttributeOverrideFavouriteCatalog = LoadFavouriteCatalog();
		int num = placementAttributeOverrideFavouriteCatalog.Favourites.RemoveAll((PlacementAttributeOverrideFavourite favourite) => string.Equals(NormalizeTemplateKey(favourite.TemplateKey), normalizedTemplateKey, StringComparison.OrdinalIgnoreCase) && string.Equals(favourite.Id, favouriteId, StringComparison.OrdinalIgnoreCase));
		if (num <= 0)
		{
			return false;
		}
		SaveFavouriteCatalog(placementAttributeOverrideFavouriteCatalog);
		return true;
	}

	public static string ApplyFavouriteToEditorModel(PlacementAttributeEditorModel editorModel, string favouriteId)
	{
		if (editorModel == null || string.IsNullOrWhiteSpace(editorModel.TemplateKey) || string.IsNullOrWhiteSpace(favouriteId))
		{
			return "Choose a saved favourite first.";
		}
		PlacementAttributeOverrideFavourite placementAttributeOverrideFavourite = LoadFavouriteCatalog().Favourites.FirstOrDefault((PlacementAttributeOverrideFavourite candidate) => string.Equals(NormalizeTemplateKey(candidate.TemplateKey), NormalizeTemplateKey(editorModel.TemplateKey), StringComparison.OrdinalIgnoreCase) && string.Equals(candidate.Id, favouriteId, StringComparison.OrdinalIgnoreCase));
		if (placementAttributeOverrideFavourite == null)
		{
			return "The selected favourite could not be found.";
		}
		List<string> list = new List<string>();
		bool flag = false;
		IEnumerable<PlacementAttributeEditorPartState> parts = editorModel.Parts;
		foreach (PlacementAttributeEditorPartState item in parts ?? Enumerable.Empty<PlacementAttributeEditorPartState>())
		{
			if (!placementAttributeOverrideFavourite.PartValues.TryGetValue(item.PartKey ?? string.Empty, out var value) || value == null)
			{
				continue;
			}
			IEnumerable<PlacementAttributeEditorFieldState> attributeFields = item.AttributeFields;
			foreach (PlacementAttributeEditorFieldState item2 in attributeFields ?? Enumerable.Empty<PlacementAttributeEditorFieldState>())
			{
				if (!value.TryGetValue(NormalizeFieldName(item2.FieldName), out var value2) || string.IsNullOrWhiteSpace(value2))
				{
					continue;
				}
				if (item2.HasDomainValues)
				{
					List<string> availableValues = item2.AvailableValues;
					if (availableValues != null && availableValues.Count > 0 && !item2.AvailableValues.Contains<string>(value2 ?? string.Empty, StringComparer.OrdinalIgnoreCase))
					{
						list.Add($"Skipped {item2.Label ?? item2.FieldName} on {item.DisplayName} because '{value2}' is no longer valid.");
						continue;
					}
				}
				item2.CurrentValue = value2;
				item2.HasOverride = true;
				flag = true;
			}
		}
		if (!flag && list.Count == 0)
		{
			return "The selected favourite does not contain any values that apply to this template.";
		}
		return (list.Count == 0) ? null : string.Join(Environment.NewLine, list.Distinct<string>(StringComparer.OrdinalIgnoreCase));
	}

	public static void BeginPlacement(DisplayTemplate template)
	{
		lock (_syncRoot)
		{
			_placementWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			_attemptPlacementValues.Value = string.Equals(_pendingPlacementTemplateKey, template.UniqueKey, StringComparison.OrdinalIgnoreCase)
				? _pendingPlacementValuesByPart : null;
			if (_attemptPlacementValues.Value != null && AddinConfiguration.Settings?.EnableContinuousPlacementMode != true)
				ClearPendingPlacementOverridesCore();
		}
	}

	public static void EndPlacementAttempt()
	{
		_attemptPlacementValues.Value = null;
		ConsumePlacementWarnings();
	}

	public static string ConsumePlacementWarnings()
	{
		lock (_syncRoot)
		{
			string result = BuildWarningsText(_placementWarnings);
			_placementWarnings.Clear();
			return result;
		}
	}

	public static bool HasPlacementWarnings()
	{
		lock (_syncRoot)
		{
			return _placementWarnings.Count > 0;
		}
	}

	public static void ClearPendingPlacementOverridesUnlessSelected(DisplayTemplate template)
	{
		lock (_syncRoot)
		{
			if (template == null || !string.Equals(_pendingPlacementTemplateKey, template.UniqueKey, StringComparison.OrdinalIgnoreCase))
				ClearPendingPlacementOverridesCore();
		}
	}

	private static void ClearPendingPlacementOverridesCore()
	{
		_pendingPlacementTemplateKey = null;
		_pendingPlacementValuesByPart = null;
	}

	public static async Task<Dictionary<string, object>> ApplyOverridesAsync(SimpleTemplate template, Dictionary<string, object> defaultFieldValues, Subtype subtype, List<Field> fields, string placementPartKey = null)
	{
		Dictionary<string, object> effectiveValues = new Dictionary<string, object>(defaultFieldValues ?? new Dictionary<string, object>(), StringComparer.OrdinalIgnoreCase);
		if (template == null || fields == null || fields.Count == 0)
		{
			return effectiveValues;
		}
		foreach (var activeOverrideSelection in GetActiveOverrideSelections())
		{
			PlacementAttributeOverrideDefinition definition = activeOverrideSelection.Definition;
			PlacementAttributeOverrideValue value = activeOverrideSelection.Value;
			Field field = fields.FirstOrDefault((Field candidate) => string.Equals(candidate.Name, definition.FieldName, StringComparison.OrdinalIgnoreCase));
			if (field != null)
			{
				OverrideValidationResult validation = await ValidateOverrideAsync(definition, field, subtype, value.Value).ConfigureAwait(continueOnCapturedContext: false);
				if (!validation.IsValid)
				{
					RegisterPlacementWarning($"Skipped {definition.Label} override '{value.Value}' for {template.Name}.");
				}
				else
				{
					effectiveValues[field.Name] = validation.ConfigValue;
				}
			}
		}
		ApplyPendingPlacementValues(effectiveValues, placementPartKey);
		return effectiveValues;
	}

	private static void LoadDefinitions()
	{
		// Definitions now live in the normal user settings and are edited in the
		// Settings window. This removes the separate catalog file and its reload path.
		_definitions = (AddinConfiguration.Settings?.AttributeOverrideDefinitions ?? new List<PlacementAttributeOverrideDefinition>())
			.Where(definition => !string.IsNullOrWhiteSpace(definition?.FieldName))
			.Select(definition => new PlacementAttributeOverrideDefinition
			{
				FieldName = NormalizeFieldName(definition.FieldName),
				Label = string.IsNullOrWhiteSpace(definition.Label) ? NormalizeFieldName(definition.FieldName) : definition.Label.Trim(),
				DomainName = string.IsNullOrWhiteSpace(definition.DomainName) ? null : definition.DomainName.Trim()
			})
			.GroupBy(definition => definition.FieldName, StringComparer.OrdinalIgnoreCase)
			.Select(group => group.First())
			.ToList();
	}

	private static IEnumerable<SimpleTemplate> GetAllSimpleTemplates()
	{
		TemplateConfig templates = AddinConfiguration.Templates;
		if (templates != null && templates.SimpleTemplates?.Count > 0)
		{
			return AddinConfiguration.Templates.SimpleTemplates;
		}
		try
		{
			IEnumerable<SimpleTemplate> result;
			if (!AddinConfiguration.HasValidTemplateConfigPath())
			{
				result = Enumerable.Empty<SimpleTemplate>();
			}
			else
			{
				IEnumerable<SimpleTemplate> simpleTemplates = AddinConfiguration.LoadTemplateConfig().SimpleTemplates;
				result = simpleTemplates;
			}
			return result;
		}
		catch (Exception exception)
		{
			LogService.LogException("Could not load simple templates while resolving placement attribute overrides.", exception);
			return Enumerable.Empty<SimpleTemplate>();
		}
	}

	private static IEnumerable<SimpleTemplate> GetPlacementTargetTemplates(DisplayTemplate displayTemplate)
	{
		if (displayTemplate?.IsGroupChild ?? false)
		{
			SimpleTemplate childTemplate = TemplateCache.GetSimpleTemplate(TemplateCache.GetGroupTemplate(displayTemplate.ParentTemplateName)?.SimpleTemplates?.FirstOrDefault((SimpleTemplateReference reference) => reference.FeatureId == displayTemplate.FeatureId && string.Equals(reference.Name, displayTemplate.Name, StringComparison.OrdinalIgnoreCase)));
			if (childTemplate != null)
			{
				yield return childTemplate;
			}
			yield break;
		}
		SimpleTemplate simpleTemplate = TemplateCache.GetSimpleTemplate(displayTemplate?.Name);
		if (simpleTemplate != null)
		{
			yield return simpleTemplate;
			yield break;
		}
		IEnumerable<SimpleTemplateReference> enumerable = TemplateCache.GetGroupTemplate(displayTemplate?.Name)?.SimpleTemplates;
		foreach (SimpleTemplateReference templateReference in enumerable ?? Enumerable.Empty<SimpleTemplateReference>())
		{
			SimpleTemplate targetTemplate = TemplateCache.GetSimpleTemplate(templateReference);
			if (targetTemplate != null)
			{
				yield return targetTemplate;
			}
		}
	}

	public static string BuildPlacementPartKey(SimpleTemplate template, string parentTemplateName = null, int featureId = 0)
	{
		if (template == null)
		{
			return null;
		}
		return string.IsNullOrWhiteSpace(parentTemplateName) ? ("SIMPLE|" + template.Name) : ("GROUP|" + parentTemplateName + "|" + featureId + "|" + template.Name);
	}

	private static async Task<PlacementAttributeEditorModel> BuildPlacementEditorModelAsync(DisplayTemplate displayTemplate)
	{
		List<PlacementAttributeEditorPartState> parts = await BuildPlacementEditorPartsAsync(displayTemplate).ConfigureAwait(continueOnCapturedContext: false);
		if (parts.Count == 0)
		{
			return null;
		}
		PlacementAttributeEditorModel obj = new PlacementAttributeEditorModel
		{
			TemplateKey = displayTemplate.UniqueKey,
			TemplateDisplayName = displayTemplate.DisplayName
		};
		int isGroupTemplate;
		if (parts.Count <= 1)
		{
			if (!displayTemplate.IsGroupChild)
			{
				TemplateConfig templates = AddinConfiguration.Templates;
				isGroupTemplate = ((templates != null && templates.GroupTemplates?.Any((GroupTemplate group) => string.Equals(group.Name, displayTemplate.Name, StringComparison.OrdinalIgnoreCase)) == true) ? 1 : 0);
			}
			else
			{
				isGroupTemplate = 0;
			}
		}
		else
		{
			isGroupTemplate = 1;
		}
		obj.IsGroupTemplate = (byte)isGroupTemplate != 0;
		obj.Parts = parts;
		obj.AvailableFavourites = GetPlacementFavourites(displayTemplate.UniqueKey).ToList();
		return obj;
	}

	private static async Task<List<PlacementAttributeEditorPartState>> BuildPlacementEditorPartsAsync(DisplayTemplate displayTemplate)
	{
		List<PlacementAttributeEditorPartState> parts = new List<PlacementAttributeEditorPartState>();
		if (displayTemplate == null)
		{
			return parts;
		}
		if (displayTemplate.IsGroupChild)
		{
			SimpleTemplateReference childReference = (AddinConfiguration.Templates?.GroupTemplates?.FirstOrDefault((GroupTemplate group) => string.Equals(group.Name, displayTemplate.ParentTemplateName, StringComparison.OrdinalIgnoreCase)))?.SimpleTemplates?.FirstOrDefault((SimpleTemplateReference reference) => reference.FeatureId == displayTemplate.FeatureId && string.Equals(reference.Name, displayTemplate.Name, StringComparison.OrdinalIgnoreCase));
			SimpleTemplate childTemplate = AddinConfiguration.Templates?.SimpleTemplates?.FirstOrDefault((SimpleTemplate template) => string.Equals(template.Name, childReference?.Name, StringComparison.OrdinalIgnoreCase));
			if (childTemplate != null)
			{
				PlacementAttributeEditorPartState part = await BuildPlacementEditorPartAsync(childTemplate, BuildPlacementPartKey(childTemplate, displayTemplate.ParentTemplateName, displayTemplate.FeatureId), (displayTemplate.FeatureId > 0) ? $"{displayTemplate.FeatureId}. {childTemplate.Name}" : childTemplate.Name, childTemplate.TemplateType, displayTemplate.FeatureId).ConfigureAwait(continueOnCapturedContext: false);
				if (part != null)
				{
					parts.Add(part);
				}
			}
			return parts;
		}
		SimpleTemplate simpleTemplate = AddinConfiguration.Templates?.SimpleTemplates?.FirstOrDefault((SimpleTemplate template) => string.Equals(template.Name, displayTemplate.Name, StringComparison.OrdinalIgnoreCase));
		if (simpleTemplate != null)
		{
			PlacementAttributeEditorPartState simplePart = await BuildPlacementEditorPartAsync(simpleTemplate, BuildPlacementPartKey(simpleTemplate), simpleTemplate.Name, simpleTemplate.TemplateType, 0).ConfigureAwait(continueOnCapturedContext: false);
			if (simplePart != null)
			{
				parts.Add(simplePart);
			}
			return parts;
		}
		GroupTemplate groupTemplate = AddinConfiguration.Templates?.GroupTemplates?.FirstOrDefault((GroupTemplate template) => string.Equals(template.Name, displayTemplate.Name, StringComparison.OrdinalIgnoreCase));
		IEnumerable<SimpleTemplateReference> enumerable = groupTemplate?.SimpleTemplates;
		foreach (SimpleTemplateReference templateReference in enumerable ?? Enumerable.Empty<SimpleTemplateReference>())
		{
			SimpleTemplate targetTemplate = AddinConfiguration.Templates?.SimpleTemplates?.FirstOrDefault((SimpleTemplate template) => string.Equals(template.Name, templateReference.Name, StringComparison.OrdinalIgnoreCase));
			if (targetTemplate != null)
			{
				PlacementAttributeEditorPartState part2 = await BuildPlacementEditorPartAsync(targetTemplate, BuildPlacementPartKey(targetTemplate, groupTemplate.Name, templateReference.FeatureId), (templateReference.FeatureId > 0) ? $"{templateReference.FeatureId}. {targetTemplate.Name}" : targetTemplate.Name, targetTemplate.TemplateType, templateReference.FeatureId).ConfigureAwait(continueOnCapturedContext: false);
				if (part2 != null)
				{
					parts.Add(part2);
				}
			}
		}
		return parts;
	}

	private static async Task<PlacementAttributeEditorPartState> BuildPlacementEditorPartAsync(SimpleTemplate template, string partKey, string displayName, string detailText, int featureId)
	{
		if (template == null)
		{
			return null;
		}
		MapMember mapMember = GetMapMemberForTemplate(template);
		if (mapMember == null)
		{
			return null;
		}
		var (fieldStates, subtypeLabel, schemaDefaultLabel) = await BuildPlacementFieldStatesAsync(template, mapMember).ConfigureAwait(false);
		return new PlacementAttributeEditorPartState
		{
			PartKey = partKey,
			DisplayName = displayName,
			DetailText = detailText,
			SubtypeLabel = subtypeLabel,
			SchemaDefaultLabel = schemaDefaultLabel,
			FeatureId = featureId,
			Template = template,
			AttributeFields = fieldStates
		};
	}

	private static async Task<(List<PlacementAttributeEditorFieldState> Fields, string SubtypeLabel, string SchemaDefaultLabel)> BuildPlacementFieldStatesAsync(SimpleTemplate template, MapMember mapMember)
	{
		(TableDefinition Definition, Subtype Subtype) tuple = await QueuedTask.Run<(TableDefinition, Subtype)>((Func<(TableDefinition, Subtype)>)(() => GetDefinitionAndSubtype(mapMember, template)), TaskCreationOptions.None).ConfigureAwait(continueOnCapturedContext: false);
		TableDefinition definition = tuple.Definition;
		Subtype subtype = tuple.Subtype;
		(List<Field> Fields, List<FieldDescription> Descriptions) layerFields = await QueuedTask.Run<(List<Field>, List<FieldDescription>)>(delegate
		{
			return (((definition == null) ? null : definition.GetFields()?.ToList()) ?? new List<Field>(), GetFieldDescriptions(mapMember));
		}, TaskCreationOptions.None).ConfigureAwait(continueOnCapturedContext: false);
		List<Field> fields = layerFields.Fields;
		Dictionary<string, object> configuredValues = new Dictionary<string, object>(template.DefaultFieldValues ?? new Dictionary<string, object>(), StringComparer.OrdinalIgnoreCase);
		Dictionary<string, object> currentValues = await ApplySessionOverridesOnlyAsync(template, configuredValues, subtype, fields).ConfigureAwait(continueOnCapturedContext: false);
		return await QueuedTask.Run(() =>
		{
			List<PlacementAttributeEditorFieldState> list = new List<PlacementAttributeEditorFieldState>();
			HashSet<string> excludedFields = GetPlacementEditorExcludedFields(mapMember, definition);
			bool hasSubtypes = !string.IsNullOrWhiteSpace(definition?.GetSubtypeField());
			string subtypeLabel = hasSubtypes ? subtype?.GetName() ?? "Unavailable" : null;
			foreach (FieldDescription description in layerFields.Descriptions)
			{
				if (!description.IsVisible || description.IsReadOnly || excludedFields.Contains(description.Name))
					continue;

				Field field = fields.FirstOrDefault(candidate =>
					string.Equals(candidate.Name, description.Name, StringComparison.OrdinalIgnoreCase));
				if (field == null || !field.IsEditable ||
					field.FieldType is FieldType.OID or FieldType.GlobalID or FieldType.Geometry or FieldType.Blob or FieldType.Raster)
					continue;

				List<string> availableDomainValues = GetAvailableDomainValues(field, subtype);
				var domain = (field.GetDomain(subtype) ?? field.GetDomain(null)) as CodedValueDomain;
				var codedValues = domain?.GetCodedValuePairs();
				string FormatValue(object rawValue)
				{
					object value = CommonFunctions.GetObjectValue(rawValue);
					if (value is null or DBNull)
						return null;

					string text = value switch
					{
						DateTime date => date.ToString("O"),
						DateTimeOffset date => date.ToString("O"),
						DateOnly date => date.ToString("O"),
						TimeOnly time => time.ToString("O"),
						_ => Convert.ToString(value)
					};
					if (codedValues != null && !codedValues.Values.Contains(text, StringComparer.OrdinalIgnoreCase))
					{
						foreach (var pair in codedValues)
						{
							if (Equals(pair.Key, value) || string.Equals(Convert.ToString(pair.Key), text, StringComparison.Ordinal))
								return pair.Value;
						}
					}
					return text;
				}

				bool hasTemplateDefault = configuredValues.TryGetValue(field.Name, out var configured);
				bool canReadDefault = definition != null && (!hasSubtypes || subtype != null);
				string schemaDefault = canReadDefault ? FormatValue(field.GetDefaultValue(subtype)) : null;
				bool hasConfiguredOrSessionValue = currentValues.TryGetValue(field.Name, out var current);
				string inherited = hasConfiguredOrSessionValue ? FormatValue(current) : schemaDefault;
				if (string.Equals(schemaDefault?.Trim(), "Not Applicable", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(inherited?.Trim(), "Not Applicable", StringComparison.OrdinalIgnoreCase))
					continue;
				list.Add(new PlacementAttributeEditorFieldState
				{
					FieldName = field.Name,
					Label = string.IsNullOrWhiteSpace(description.Alias) ? field.AliasName : description.Alias,
					TemplateDefault = hasTemplateDefault ? FormatValue(configured) ?? "(Null)" : "Not set",
					SchemaDefault = canReadDefault ? schemaDefault ?? "No default" : "Unavailable",
					InheritedValue = inherited,
					HasConfiguredOrSessionValue = hasConfiguredOrSessionValue,
					CurrentValue = inherited,
					FieldType = field.FieldType,
					Precision = field.Precision,
					Length = field.Length,
					IsNullable = field.IsNullable,
					HasDomainValues = availableDomainValues.Count > 0,
					AvailableValues = availableDomainValues
				});
			}
			return (list, subtypeLabel, hasSubtypes ? "Subtype default" : "Table default");
		}, TaskCreationOptions.None).ConfigureAwait(false);
	}

	private static List<FieldDescription> GetFieldDescriptions(MapMember mapMember)
	{
		if (mapMember is FeatureLayer featureLayer)
		{
			return featureLayer.GetFieldDescriptions();
		}
		if (mapMember is StandaloneTable standaloneTable)
		{
			return standaloneTable.GetFieldDescriptions();
		}
		return new List<FieldDescription>();
	}

	private static HashSet<string> GetPlacementEditorExcludedFields(MapMember mapMember, TableDefinition definition)
	{
		var excluded = new HashSet<string>(SystemManagedFieldNames, StringComparer.OrdinalIgnoreCase);
		excluded.UnionWith(AddinConfiguration.Settings?.PlacementOverrideExcludedFieldNames ?? Enumerable.Empty<string>());

		CIMFieldDescription[] mapFields = mapMember switch
		{
			FeatureLayer layer => (layer.GetDefinition() as CIMBasicFeatureLayer)?.FeatureTable?.FieldDescriptions,
			StandaloneTable table => table.GetDefinition()?.FieldDescriptions,
			_ => null
		};
		foreach (CIMFieldDescription field in mapFields ?? Array.Empty<CIMFieldDescription>())
		{
			if (field.ReadOnly)
				excluded.Add(field.FieldName);
		}

		if (definition != null)
		{
			excluded.Add(definition.GetSubtypeField());
			if (definition.IsEditorTrackingEnabled())
			{
				excluded.Add(definition.GetCreatorField());
				excluded.Add(definition.GetCreatedAtField());
				excluded.Add(definition.GetEditorField());
				excluded.Add(definition.GetEditedAtField());
			}
		}
		if (definition is FeatureClassDefinition featureDefinition)
		{
			excluded.Add(featureDefinition.GetAreaField());
			excluded.Add(featureDefinition.GetLengthField());
		}
		return excluded;
	}

	private static async Task<IReadOnlyList<PlacementAttributeOverrideEditorState>> BuildEditorStatesAsync(IEnumerable<SimpleTemplate> templates, IEnumerable<PlacementAttributeOverrideValue> selectedValues, IEnumerable<PlacementAttributeOverrideDefinition> definitions, bool includeUnavailableDefinitions)
	{
		List<SimpleTemplate> templateList = (templates ?? Enumerable.Empty<SimpleTemplate>()).ToList();
		List<PlacementAttributeOverrideValue> selectedValueList = NormalizeOverrides(selectedValues);
		Dictionary<string, FieldDomainSummary> domainSummaryCache = new Dictionary<string, FieldDomainSummary>(StringComparer.OrdinalIgnoreCase);
		List<PlacementAttributeOverrideEditorState> states = new List<PlacementAttributeOverrideEditorState>();
		foreach (PlacementAttributeOverrideDefinition definition in definitions ?? Enumerable.Empty<PlacementAttributeOverrideDefinition>())
		{
			OverrideFieldSummary summary = await SummarizeFieldAsync(templateList, definition, domainSummaryCache).ConfigureAwait(continueOnCapturedContext: false);
			if (summary.IsApplicable || includeUnavailableDefinitions)
			{
				PlacementAttributeOverrideValue selected = selectedValueList.FirstOrDefault((PlacementAttributeOverrideValue value) => string.Equals(value.FieldName, definition.FieldName, StringComparison.OrdinalIgnoreCase));
				List<string> availableValues = summary.AvailableValues.OrderBy<string, string>((string value) => value, StringComparer.OrdinalIgnoreCase).ToList();
				string editorValue = (string.IsNullOrWhiteSpace(selected?.Value) ? (availableValues.FirstOrDefault() ?? summary.FirstConfiguredValue) : selected.Value);
				if (!string.IsNullOrWhiteSpace(editorValue) && availableValues.Count > 0 && !availableValues.Contains<string>(editorValue, StringComparer.OrdinalIgnoreCase))
				{
					availableValues.Insert(0, editorValue);
				}
				states.Add(new PlacementAttributeOverrideEditorState
				{
					Definition = definition,
					IsEnabled = (selected?.Enabled ?? false),
					Value = editorValue,
					ConfiguredValueSummary = (summary.IsApplicable ? summary.ConfiguredValueSummary : "Not currently found on the loaded template layers."),
					AvailableValues = availableValues
				});
			}
		}
		return states;
	}

	private static IReadOnlyList<PlacementAttributeOverrideEditorState> BuildLightweightEditorStates(IEnumerable<SimpleTemplate> templates, IEnumerable<PlacementAttributeOverrideValue> selectedValues, bool includeUnavailableDefinitions)
	{
		List<SimpleTemplate> list = (templates ?? Enumerable.Empty<SimpleTemplate>()).ToList();
		List<PlacementAttributeOverrideValue> source = NormalizeOverrides(selectedValues);
		List<PlacementAttributeOverrideEditorState> list2 = new List<PlacementAttributeOverrideEditorState>();
		foreach (PlacementAttributeOverrideDefinition definition in _definitions)
		{
			HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			bool flag = false;
			foreach (SimpleTemplate item in list)
			{
				Dictionary<string, object> dictionary = item.DefaultFieldValues ?? new Dictionary<string, object>();
				string text = FindConfiguredFieldName(dictionary.Keys, definition.FieldName);
				if (text != null)
				{
					flag = true;
					string text2 = Convert.ToString(CommonFunctions.GetObjectValue(dictionary[text]));
					if (!string.IsNullOrWhiteSpace(text2))
					{
						hashSet.Add(text2);
					}
				}
			}
			if (flag || includeUnavailableDefinitions)
			{
				PlacementAttributeOverrideValue placementAttributeOverrideValue = source.FirstOrDefault((PlacementAttributeOverrideValue value) => string.Equals(value.FieldName, definition.FieldName, StringComparison.OrdinalIgnoreCase));
				List<string> list3 = hashSet.OrderBy<string, string>((string value) => value, StringComparer.OrdinalIgnoreCase).ToList();
				string text3 = (string.IsNullOrWhiteSpace(placementAttributeOverrideValue?.Value) ? list3.FirstOrDefault() : placementAttributeOverrideValue.Value);
				if (!string.IsNullOrWhiteSpace(text3) && list3.Count > 0 && !list3.Contains<string>(text3, StringComparer.OrdinalIgnoreCase))
				{
					list3.Insert(0, text3);
				}
				string configuredValueSummary = hashSet.Count switch
				{
					0 => flag ? "Template default varies by template." : "Not currently found on the loaded template layers.",
					1 => "Template default: " + hashSet.First(),
					_ => "Template defaults: " + string.Join(", ", list3),
				};
				list2.Add(new PlacementAttributeOverrideEditorState
				{
					Definition = definition,
					IsEnabled = (placementAttributeOverrideValue?.Enabled ?? false),
					Value = text3,
					ConfiguredValueSummary = configuredValueSummary,
					AvailableValues = list3
				});
			}
		}
		return list2;
	}

	private static async Task<OverrideFieldSummary> SummarizeFieldAsync(IEnumerable<SimpleTemplate> templates, PlacementAttributeOverrideDefinition definition)
	{
		return await SummarizeFieldAsync(templates, definition, new Dictionary<string, FieldDomainSummary>(StringComparer.OrdinalIgnoreCase)).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static async Task<OverrideFieldSummary> SummarizeFieldAsync(IEnumerable<SimpleTemplate> templates, PlacementAttributeOverrideDefinition definition, Dictionary<string, FieldDomainSummary> domainSummaryCache)
	{
		HashSet<string> configuredValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		HashSet<string> availableValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		bool isApplicable = false;
		foreach (SimpleTemplate template in templates ?? Enumerable.Empty<SimpleTemplate>())
		{
			Dictionary<string, object> defaultFieldValues = template.DefaultFieldValues ?? new Dictionary<string, object>();
			string configuredFieldName = FindConfiguredFieldName(defaultFieldValues.Keys, definition.FieldName);
			if (configuredFieldName != null)
			{
				string configuredValue = Convert.ToString(CommonFunctions.GetObjectValue(defaultFieldValues[configuredFieldName]));
				if (!string.IsNullOrWhiteSpace(configuredValue))
				{
					configuredValues.Add(configuredValue);
				}
			}
			FieldDomainSummary domainSummary = await GetFieldDomainSummaryAsync(template, definition.FieldName, definition.DomainName, domainSummaryCache).ConfigureAwait(continueOnCapturedContext: false);
			if (!domainSummary.IsApplicable)
			{
				continue;
			}
			isApplicable = true;
			foreach (string value in domainSummary.AvailableValues)
			{
				availableValues.Add(value);
			}
		}
		string configuredValueSummary = configuredValues.Count switch
		{
			0 => isApplicable ? string.Empty : "Not currently found on the loaded template targets.",
			1 => "Template default: " + configuredValues.First(),
			_ => "Template defaults: " + string.Join(", ", configuredValues.OrderBy<string, string>((string result) => result, StringComparer.OrdinalIgnoreCase)),
		};
		return new OverrideFieldSummary
		{
			IsApplicable = isApplicable,
			ConfiguredValueSummary = configuredValueSummary,
			AvailableValues = availableValues.ToList(),
			FirstConfiguredValue = configuredValues.OrderBy<string, string>((string result) => result, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
		};
	}

	private static async Task<FieldDomainSummary> GetFieldDomainSummaryAsync(SimpleTemplate template, string fieldName, string expectedDomainName, Dictionary<string, FieldDomainSummary> cache)
	{
		string cacheKey = BuildFieldDomainSummaryCacheKey(template, fieldName, expectedDomainName);
		if (!string.IsNullOrWhiteSpace(cacheKey) && cache != null && cache.TryGetValue(cacheKey, out var cachedSummary))
		{
			return cachedSummary;
		}
		MapMember target = GetMapMemberForTemplate(template);
		if (target == null)
		{
			return CacheFieldDomainSummary(cache, cacheKey, FieldDomainSummary.Empty);
		}
		return CacheFieldDomainSummary(cache, cacheKey, await QueuedTask.Run<FieldDomainSummary>((Func<FieldDomainSummary>)delegate
		{
			(TableDefinition Definition, Subtype Subtype) definitionAndSubtype = GetDefinitionAndSubtype(target, template);
			TableDefinition item = definitionAndSubtype.Definition;
			Subtype item2 = definitionAndSubtype.Subtype;
			Field val = ((item == null) ? null : item.GetFields()?.FirstOrDefault((Field candidate) => string.Equals(candidate.Name, fieldName, StringComparison.OrdinalIgnoreCase)));
			if (val == null)
			{
				return FieldDomainSummary.Empty;
			}
			Domain val2 = val.GetDomain(item2) ?? val.GetDomain((Subtype)null);
			if (val2 == null)
			{
				return FieldDomainSummary.Empty;
			}
			string b = TryGetDomainName(val2);
			if (!string.IsNullOrWhiteSpace(expectedDomainName) && !string.Equals(expectedDomainName, b, StringComparison.OrdinalIgnoreCase))
			{
				return FieldDomainSummary.Empty;
			}
			CodedValueDomain val3 = (CodedValueDomain)(object)((val2 is CodedValueDomain) ? val2 : null);
			return (val3 != null) ? new FieldDomainSummary
			{
				IsApplicable = true,
				AvailableValues = (from value in val3.GetCodedValuePairs().Values
								   select Convert.ToString(value) into value
								   where !string.IsNullOrWhiteSpace(value)
								   select value).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToList()
			} : new FieldDomainSummary
			{
				IsApplicable = true
			};
		}, TaskCreationOptions.None).ConfigureAwait(continueOnCapturedContext: false));
	}

	private static async Task<OverrideValidationResult> ValidateOverrideAsync(PlacementAttributeOverrideDefinition definition, Field field, Subtype subtype, string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return OverrideValidationResult.Invalid;
		}
		return await QueuedTask.Run<OverrideValidationResult>((Func<OverrideValidationResult>)delegate
		{
			Domain val = field.GetDomain(subtype) ?? field.GetDomain((Subtype)null);
			if (val == null)
			{
				return new OverrideValidationResult(isValid: true, value.Trim());
			}
			string b = TryGetDomainName(val);
			if (!string.IsNullOrWhiteSpace(definition.DomainName) && !string.Equals(definition.DomainName, b, StringComparison.OrdinalIgnoreCase))
			{
				return OverrideValidationResult.Invalid;
			}
			CodedValueDomain val2 = (CodedValueDomain)(object)((val is CodedValueDomain) ? val : null);
			if (val2 != null)
			{
				string text = val2.GetCodedValuePairs().Values.Select((string candidate) => Convert.ToString(candidate)).FirstOrDefault((string candidate) => string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase));
				return string.IsNullOrWhiteSpace(text) ? OverrideValidationResult.Invalid : new OverrideValidationResult(isValid: true, text);
			}
			return new OverrideValidationResult(isValid: true, value.Trim());
		}, TaskCreationOptions.None).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static async Task<Dictionary<string, object>> ApplySessionOverridesOnlyAsync(SimpleTemplate template, Dictionary<string, object> defaultFieldValues, Subtype subtype, List<Field> fields)
	{
		Dictionary<string, object> effectiveValues = new Dictionary<string, object>(defaultFieldValues ?? new Dictionary<string, object>(), StringComparer.OrdinalIgnoreCase);
		if (template == null || fields == null || fields.Count == 0)
		{
			return effectiveValues;
		}
		foreach (var sessionOverrideSelection in GetSessionOverrideSelections())
		{
			PlacementAttributeOverrideDefinition definition = sessionOverrideSelection.Definition;
			PlacementAttributeOverrideValue value = sessionOverrideSelection.Value;
			Field field = fields.FirstOrDefault((Field candidate) => string.Equals(candidate.Name, definition.FieldName, StringComparison.OrdinalIgnoreCase));
			if (field != null)
			{
				OverrideValidationResult validation = await ValidateOverrideAsync(definition, field, subtype, value.Value).ConfigureAwait(continueOnCapturedContext: false);
				if (validation.IsValid)
				{
					effectiveValues[field.Name] = validation.ConfigValue;
				}
			}
		}
		return effectiveValues;
	}

	private static IEnumerable<(PlacementAttributeOverrideDefinition Definition, PlacementAttributeOverrideValue Value)> GetSessionOverrideSelections()
	{
		Dictionary<string, PlacementAttributeOverrideValue> valuesByField = GetEnabledOverrides(AddinConfiguration.Settings?.SessionAttributeOverrides).ToDictionary<PlacementAttributeOverrideValue, string>((PlacementAttributeOverrideValue placementAttributeOverrideValue) => NormalizeFieldName(placementAttributeOverrideValue.FieldName), StringComparer.OrdinalIgnoreCase);
		foreach (PlacementAttributeOverrideDefinition definition in _definitions)
		{
			if (valuesByField.TryGetValue(definition.FieldName, out var value))
			{
				yield return (Definition: definition, Value: value);
			}
			value = null;
		}
	}

	private static IEnumerable<(PlacementAttributeOverrideDefinition Definition, PlacementAttributeOverrideValue Value)> GetActiveOverrideSelections()
	{
		return GetSessionOverrideSelections();
	}

	private static IEnumerable<PlacementAttributeOverrideValue> GetEnabledOverrides(IEnumerable<PlacementAttributeOverrideValue> overrides)
	{
		return from value in NormalizeOverrides(overrides)
			   where value.Enabled && !string.IsNullOrWhiteSpace(value.Value)
			   select value;
	}

	private static MapMember GetMapMemberForTemplate(SimpleTemplate template)
	{
		if (template == null || string.IsNullOrWhiteSpace(template.GroupLayer))
		{
			return null;
		}
		string item = template.GroupLayer.ToUpperInvariant();
		if (AddinConfiguration.GroupFeatureLayerNames.Contains(item))
		{
			return (MapMember)(object)MapMemberLookupService.GetFeatureLayerByName(template.SubtypeLayer, template.GroupLayer);
		}
		return (MapMember)(object)MapMemberLookupService.GetTableByName(template.SubtypeLayer, template.GroupLayer);
	}

	private static (TableDefinition Definition, Subtype Subtype) GetDefinitionAndSubtype(MapMember mapMember, SimpleTemplate template)
	{
		if (mapMember == null)
		{
			return (Definition: null, Subtype: null);
		}
		FeatureLayer val = (FeatureLayer)(object)((mapMember is FeatureLayer) ? mapMember : null);
		TableDefinition definition;
		if (val != null)
		{
			definition = (TableDefinition)(object)val.GetFeatureClass().GetDefinition();
		}
		else
		{
			StandaloneTable val2 = (StandaloneTable)(object)((mapMember is StandaloneTable) ? mapMember : null);
			if (val2 == null)
			{
				return (Definition: null, Subtype: null);
			}
			definition = val2.GetTable().GetDefinition();
		}
		string subtypeField = definition.GetSubtypeField();
		if (string.IsNullOrWhiteSpace(subtypeField))
		{
			return (Definition: definition, Subtype: null);
		}
		Dictionary<string, object> dictionary = template.DefaultFieldValues ?? new Dictionary<string, object>();
		string text = FindConfiguredFieldName(dictionary.Keys, subtypeField);
		if (text == null)
		{
			return (Definition: definition, Subtype: null);
		}
		string subtypeName = Convert.ToString(CommonFunctions.GetObjectValue(dictionary[text]));
		Subtype item = definition.GetSubtypes().FirstOrDefault((Subtype candidate) => string.Equals(candidate.GetName(), subtypeName, StringComparison.OrdinalIgnoreCase));
		return (Definition: definition, Subtype: item);
	}

	private static string FindConfiguredFieldName(IEnumerable<string> fieldNames, string expectedFieldName)
	{
		return (fieldNames ?? Enumerable.Empty<string>()).FirstOrDefault((string fieldName) => string.Equals(fieldName, expectedFieldName, StringComparison.OrdinalIgnoreCase));
	}

	private static string NormalizeFieldName(string fieldName)
	{
		return (fieldName ?? string.Empty).Trim().ToUpperInvariant();
	}

	private static string NormalizeTemplateKey(string templateKey)
	{
		return (templateKey ?? string.Empty).Trim();
	}

	private static string TryGetDomainName(Domain domain)
	{
		try
		{
			return (domain != null) ? domain.GetName() : null;
		}
		catch (Exception exception)
		{
			LogService.LogException("Could not resolve domain name while evaluating placement attribute overrides.", exception);
			return null;
		}
	}

	private static List<string> GetAvailableDomainValues(Field field, Subtype subtype)
	{
		Domain val = ((field != null) ? field.GetDomain(subtype) : null) ?? ((field != null) ? field.GetDomain((Subtype)null) : null);
		CodedValueDomain val2 = (CodedValueDomain)(object)((val is CodedValueDomain) ? val : null);
		if (val2 == null)
		{
			return new List<string>();
		}
		return (from value in val2.GetCodedValuePairs().Values
				select Convert.ToString(value) into value
				where !string.IsNullOrWhiteSpace(value)
				select value).Distinct<string>(StringComparer.OrdinalIgnoreCase).OrderBy<string, string>((string value) => value, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private static Dictionary<string, Dictionary<string, string>> BuildFavouritePartValueMap(PlacementAttributeEditorModel editorModel)
	{
		Dictionary<string, Dictionary<string, string>> dictionary = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
		IEnumerable<PlacementAttributeEditorPartState> enumerable = editorModel?.Parts;
		foreach (PlacementAttributeEditorPartState item in enumerable ?? Enumerable.Empty<PlacementAttributeEditorPartState>())
		{
			Dictionary<string, string> dictionary2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			IEnumerable<PlacementAttributeEditorFieldState> attributeFields = item.AttributeFields;
			foreach (PlacementAttributeEditorFieldState item2 in attributeFields ?? Enumerable.Empty<PlacementAttributeEditorFieldState>())
			{
				if ((item2.HasOverride || item2.HasConfiguredOrSessionValue) && !string.IsNullOrWhiteSpace(item2.CurrentValue))
				{
					dictionary2[NormalizeFieldName(item2.FieldName)] = item2.CurrentValue.Trim();
				}
			}
			dictionary[item.PartKey ?? string.Empty] = dictionary2;
		}
		return dictionary;
	}

	private static PlacementAttributeOverrideFavouriteCatalog LoadFavouriteCatalog()
	{
		try
		{
			lock (_syncRoot)
			{
				if (!File.Exists(FavouriteFilePath))
				{
					return new PlacementAttributeOverrideFavouriteCatalog();
				}
				PlacementAttributeOverrideFavouriteCatalog placementAttributeOverrideFavouriteCatalog = JsonSerializer.Deserialize<PlacementAttributeOverrideFavouriteCatalog>(File.ReadAllText(FavouriteFilePath), _jsonOptions);
				if (placementAttributeOverrideFavouriteCatalog == null)
				{
					placementAttributeOverrideFavouriteCatalog = new PlacementAttributeOverrideFavouriteCatalog();
				}
				PlacementAttributeOverrideFavouriteCatalog placementAttributeOverrideFavouriteCatalog2 = placementAttributeOverrideFavouriteCatalog;
				if (placementAttributeOverrideFavouriteCatalog2.Favourites == null)
				{
					List<PlacementAttributeOverrideFavourite> list = (placementAttributeOverrideFavouriteCatalog2.Favourites = new List<PlacementAttributeOverrideFavourite>());
				}
				placementAttributeOverrideFavouriteCatalog.Favourites = placementAttributeOverrideFavouriteCatalog.Favourites.Where((PlacementAttributeOverrideFavourite favourite) => !string.IsNullOrWhiteSpace(favourite?.Id) && !string.IsNullOrWhiteSpace(favourite.TemplateKey)).ToList();
				return placementAttributeOverrideFavouriteCatalog;
			}
		}
		catch (Exception exception)
		{
			LogService.LogException("Placement override favourites could not be loaded.", exception);
			return new PlacementAttributeOverrideFavouriteCatalog();
		}
	}

	private static void SaveFavouriteCatalog(PlacementAttributeOverrideFavouriteCatalog catalog)
	{
		try
		{
			lock (_syncRoot)
			{
				Directory.CreateDirectory(FavouriteDirectoryPath);
				string contents = JsonSerializer.Serialize(catalog ?? new PlacementAttributeOverrideFavouriteCatalog(), _jsonOptions);
				AtomicFileService.WriteAllText(FavouriteFilePath, contents);
			}
		}
		catch (Exception ex)
		{
			LogService.LogException("Placement override favourites could not be saved.", ex);
			throw new InvalidOperationException("The placement override favourites file could not be saved.", ex);
		}
	}

	private static Dictionary<string, Dictionary<string, object>> BuildPendingPlacementValueMap(PlacementAttributeEditorModel editorModel)
	{
		Dictionary<string, Dictionary<string, object>> dictionary = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
		IEnumerable<PlacementAttributeEditorPartState> enumerable = editorModel?.Parts;
		foreach (PlacementAttributeEditorPartState item in enumerable ?? Enumerable.Empty<PlacementAttributeEditorPartState>())
		{
			Dictionary<string, object> dictionary2 = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
			IEnumerable<PlacementAttributeEditorFieldState> attributeFields = item.AttributeFields;
			foreach (PlacementAttributeEditorFieldState item2 in attributeFields ?? Enumerable.Empty<PlacementAttributeEditorFieldState>())
			{
				if (item2.HasOverride)
					dictionary2[item2.FieldName] = item2.GetOverrideValue();
			}
			if (dictionary2.Count > 0 && !string.IsNullOrWhiteSpace(item.PartKey))
			{
				dictionary[item.PartKey] = dictionary2;
			}
		}
		return dictionary;
	}

	private static void ApplyPendingPlacementValues(Dictionary<string, object> effectiveValues, string placementPartKey)
	{
		if (effectiveValues == null || string.IsNullOrWhiteSpace(placementPartKey))
		{
			return;
		}
		if (_attemptPlacementValues.Value?.TryGetValue(placementPartKey, out var values) == true)
		{
			foreach (var (fieldName, value) in values)
				effectiveValues[fieldName] = value;
		}
	}

	private static string BuildFieldDomainSummaryCacheKey(SimpleTemplate template, string fieldName, string expectedDomainName)
	{
		if (template == null || string.IsNullOrWhiteSpace(fieldName))
		{
			return null;
		}
		return string.Join("|", template.GroupLayer ?? string.Empty, template.SubtypeLayer ?? string.Empty, NormalizeFieldName(fieldName), (expectedDomainName ?? string.Empty).Trim());
	}

	private static FieldDomainSummary CacheFieldDomainSummary(Dictionary<string, FieldDomainSummary> cache, string cacheKey, FieldDomainSummary summary)
	{
		if (cache != null && !string.IsNullOrWhiteSpace(cacheKey))
		{
			cache[cacheKey] = summary ?? FieldDomainSummary.Empty;
		}
		return summary ?? FieldDomainSummary.Empty;
	}

	private static void RegisterPlacementWarning(string warning)
	{
		if (string.IsNullOrWhiteSpace(warning))
		{
			return;
		}
		lock (_syncRoot)
		{
			_placementWarnings.Add(warning.Trim());
		}
	}

	private static string BuildWarningsText(IEnumerable<string> warnings)
	{
		List<string> list = (warnings ?? Enumerable.Empty<string>()).Where((string warning) => !string.IsNullOrWhiteSpace(warning)).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToList();
		if (list.Count == 0)
		{
			return null;
		}
		return "Override notes:\n" + string.Join("\n", list.Select((string warning) => "- " + warning));
	}
}
