using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor;

internal sealed record AssetSearchField(string Label, string FieldName, bool Contains);

internal sealed class TemplateEditorSettings
{
	public List<string> TemplateCaptureFieldNames { get; set; } = TemplateDefaultFields.Initial();
	public int CaptureDefaultsRevision { get; set; }

	public string TemplateConfigFilePath { get; set; }
	public string WorkingLibraryFilePath { get; set; }

	public bool ValidateConfig { get; set; }

	public string TemplateStatusFilter { get; set; } = "All statuses";

	public bool FloatFindAssetInMap { get; set; }

	public List<AssetSearchField> FindAssetFields { get; set; } = DefaultFindAssetFields();

	internal static List<AssetSearchField> DefaultFindAssetFields() => new()
	{
		new("Facility ID", "facilityid", false),
		new("Switch Number", "assetid", true),
		new("Site ID", "SITE_ID", false),
		new("Global ID", "GLOBALID", false)
	};

	public string FindAssetMapPosition { get; set; } = "TopRight";

	public string PlacementPromptPosition { get; set; } = "BottomCenter";

	public bool PreventDefaultVersionPlacement { get; set; }

	public List<string> IgnoredLineTerminalNames { get; set; } = new List<string> { "Single Terminal" };

	public List<string> AllowedLineTerminalNames { get; set; } = new List<string>();

	public bool EnableLineSplitPrompts { get; set; } = true;

	public bool EnablePointPlacementSplitPrompt { get; set; } = true;

	public bool EnableLineEndpointSplitPrompt { get; set; } = true;

	public bool EnableParallelCopyPrompt { get; set; } = true;

	public bool EnableSplitAtLineStartPoint { get; set; } = true;

	public bool EnableSplitAtLineEndPoint { get; set; } = true;

	public bool EnableConfiguredLinePartSplits { get; set; } = true;

	public bool SuppressDuplicateSplitPrompts { get; set; } = true;

	public bool SplitOnlyInteriorCandidates { get; set; } = true;

	public int MaxSplitCandidatesToReview { get; set; } = 20;

	public string SplitPromptMode { get; set; } = "AlwaysAsk";

	public double SplitSearchDistance { get; set; } = 0.25;

	public List<string> SplitPointPlacementGroups { get; set; } = new List<string> { "ELECTRICDEVICE", "ELECTRICJUNCTION" };

	public List<string> SplitLinePlacementGroups { get; set; } = new List<string> { "ELECTRICLINE" };

	public List<string> SplitTargetLineGroups { get; set; } = new List<string> { "ELECTRICLINE" };

	public List<string> SplitTargetLayerNames { get; set; } = new List<string>();

	public List<string> SplitIncludedAssetGroups { get; set; } = new List<string> { "ElectricLine: Overhead Primary", "ElectricLine: Underground Primary" };

	public bool EnableMultiSegmentParallelCopy { get; set; } = true;

	public bool RequireConnectedParallelCopySpan { get; set; } = true;

	public double ParallelCopyEndpointMatchTolerance { get; set; } = 0.001;

	public double DefaultParallelCopyOffsetDistance { get; set; } = 1.0;

	public bool DefaultParallelCopyLeftSide { get; set; } = true;

	public bool RememberLastParallelCopyOptions { get; set; } = true;

	public bool AutoCreateParallelCopyWhenSelectedLineExists { get; set; }

	public bool EnableAssociationPrompts { get; set; } = true;

	public bool EnableStructuralAttachmentPrompts { get; set; } = true;

	public bool EnableContainmentPointPrompts { get; set; } = true;

	public bool EnableContainmentBoundaryPrompts { get; set; } = true;

	public bool EnableJunctionJunctionConnectivityPrompts { get; set; } = true;

	public bool EnableLineAssociationPrompts { get; set; }

	public bool EnableLineStructuralAttachmentPrompts { get; set; }

	public bool EnableLineContainmentPointPrompts { get; set; }

	public bool EnableLineContainmentBoundaryPrompts { get; set; } = true;

	public string AssociationPromptMode { get; set; } = "AlwaysAsk";

	public string ConfiguredAssociationPlacementMode { get; set; } = "Fast";

	public bool StopAfterFirstSuccessfulAssociation { get; set; } = true;

	public bool HighlightAssociationCandidates { get; set; } = true;

	public bool HighlightSplitCandidates { get; set; } = true;

	public bool ShowAutomaticStepDiagnostics { get; set; } = true;

	public bool UseCompactDockpaneLayout { get; set; }

	public bool UseSidebarDockpaneLayout { get; set; } = true;


	public bool EnableContinuousPlacementMode { get; set; }

	public List<string> SymbolRotationFieldNames { get; set; } = new List<string> { "ROTATION", "SYMBOLROTATION", "SYMBOL_ROTATION", "ANGLE" };

	public double DefaultSymbolRotationWhenMissing { get; set; } = 90.0;

	public string HintSourceColorHex { get; set; } = "#00FF50";

	public string HintAssociationTargetColorHex { get; set; } = "#FF0000";

	public string HintSplitCandidateColorHex { get; set; } = "#FF0000";

	public string PreviewFillColorHex { get; set; } = "#DE7BCF";

	public string PreviewOutlineColorHex { get; set; } = "#0085CA";

	public List<PlacementAttributeOverrideDefinition> AttributeOverrideDefinitions { get; set; } = new List<PlacementAttributeOverrideDefinition>
	{
		new PlacementAttributeOverrideDefinition
		{
			FieldName = "ownedby",
			Label = "Owned By",
			DomainName = "FAI_Asset_Owner"
		},
		new PlacementAttributeOverrideDefinition
		{
			FieldName = "maintby",
			Label = "FAI Operated?",
			DomainName = "FAI_Yes_No_Text"
		}
	};

	public List<string> PlacementOverrideExcludedFieldNames { get; set; } = new List<string>();

	public string AssociationRulesJsonPath { get; set; }

	public List<string> FavouriteTemplateKeys { get; set; } = new List<string>();

	public int MaxRecentTemplates { get; set; } = 15;

	public List<string> RecentTemplateKeys { get; set; } = new List<string>();

	public List<string> RecentTemplateSearches { get; set; } = new List<string>();

	public List<PlacementAttributeOverrideValue> SessionAttributeOverrides { get; set; } = new List<PlacementAttributeOverrideValue>();

	public double AssociationSearchDistance { get; set; } = 1.0;

	public double StructuralAttachmentSearchDistance { get; set; } = 1.0;

	public double JunctionJunctionConnectivitySearchDistance { get; set; } = 1.0;

	public double ContainmentPointSearchDistance { get; set; } = 1.0;

	public double ContainmentBoundarySearchDistance { get; set; } = 1.0;

	public List<string> AssociationPlacementGroups { get; set; } = new List<string> { "ELECTRICDEVICE", "ELECTRICJUNCTION", "ELECTRICLINE" };

	public List<string> StructuralAttachmentTargetGroups { get; set; } = new List<string> { "STRUCTUREJUNCTION" };

	public List<string> StructuralAttachmentTargetLayerNames { get; set; } = new List<string> { "POLE" };

	public List<string> JunctionJunctionConnectivityTargetGroups { get; set; } = new List<string> { "ELECTRICDEVICE", "ELECTRICJUNCTION" };

	public List<string> JunctionJunctionConnectivityTargetLayerNames { get; set; } = new List<string>();

	public List<string> ContainmentPointTargetGroups { get; set; } = new List<string> { "STRUCTUREJUNCTION" };

	public List<string> ContainmentPointTargetLayerNames { get; set; } = new List<string>();

	public List<string> ContainmentBoundaryTargetGroups { get; set; } = new List<string> { "STRUCTUREBOUNDARY", "STRUCTURELINE" };

	public List<string> ContainmentBoundaryTargetLayerNames { get; set; } = new List<string> { "CUBICLE", "FACILITY BOUNDARY", "FOUNDATION BOUNDARY", "TRENCH", "CONDUIT" };

	public TemplateEditorSettings Clone()
	{
		TemplateEditorSettings templateEditorSettings = JsonSerializer.Deserialize<TemplateEditorSettings>(JsonSerializer.Serialize(this)) ?? new TemplateEditorSettings();
		templateEditorSettings.Normalize();
		return templateEditorSettings;
	}

	public void Normalize()
	{
		TemplateStatusFilter = NormalizeChoice(TemplateStatusFilter?.Trim(), "All statuses", "All statuses", "Active", "Obsolete");
		TemplateCaptureFieldNames = (TemplateCaptureFieldNames ?? TemplateDefaultFields.Initial()).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).Where(name => !TemplateDefaultFields.IsExcluded(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (CaptureDefaultsRevision < 1)
		{
			TemplateDefaultFields.UpgradeInitialCaptureFields(TemplateCaptureFieldNames);
			CaptureDefaultsRevision = 1;
		}
		SplitSearchDistance = Math.Max(0.0, SplitSearchDistance);
		AssociationSearchDistance = Math.Max(0.0, AssociationSearchDistance);
		StructuralAttachmentSearchDistance = Math.Max(0.0, StructuralAttachmentSearchDistance);
		JunctionJunctionConnectivitySearchDistance = Math.Max(0.0, JunctionJunctionConnectivitySearchDistance);
		ContainmentPointSearchDistance = Math.Max(0.0, ContainmentPointSearchDistance);
		ContainmentBoundarySearchDistance = Math.Max(0.0, ContainmentBoundarySearchDistance);
		ParallelCopyEndpointMatchTolerance = Math.Max(0.0, ParallelCopyEndpointMatchTolerance);
		DefaultParallelCopyOffsetDistance = Math.Max(0.001, DefaultParallelCopyOffsetDistance);
		MaxSplitCandidatesToReview = Math.Max(1, MaxSplitCandidatesToReview);
		AssociationRulesJsonPath = (string.IsNullOrWhiteSpace(AssociationRulesJsonPath) ? null : AssociationRulesJsonPath.Trim());
		FindAssetFields = (FindAssetFields ?? DefaultFindAssetFields())
			.Where(field => !string.IsNullOrWhiteSpace(field?.FieldName) && !string.IsNullOrWhiteSpace(field.Label))
			.Select(field => field with { Label = field.Label.Trim(), FieldName = field.FieldName.Trim() })
			.DistinctBy(field => field.FieldName, StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (FindAssetFields.Count == 0)
			FindAssetFields = DefaultFindAssetFields();

		FindAssetMapPosition = NormalizeChoice(FindAssetMapPosition, "TopRight",
			"TopLeft", "TopCenter", "TopRight", "BottomLeft", "BottomCenter", "BottomRight");
		PlacementPromptPosition = NormalizeChoice(PlacementPromptPosition, "BottomCenter",
			"TopLeft", "TopCenter", "TopRight", "BottomLeft", "BottomCenter", "BottomRight", "Window");
		SplitPromptMode = NormalizeChoice(SplitPromptMode, "AlwaysAsk", "AutoWhenOne", "Never");
		AssociationPromptMode = NormalizeChoice(AssociationPromptMode, "AlwaysAsk", "AutoWhenOne", "ReviewMultipleOnly", "Never");
		ConfiguredAssociationPlacementMode = NormalizeChoice(ConfiguredAssociationPlacementMode, "Fast", "Fast", "Debug");
		HintSourceColorHex = NormalizeHexColor(HintSourceColorHex, "#00FF50");
		HintAssociationTargetColorHex = NormalizeHexColor(HintAssociationTargetColorHex, "#FF0000");
		HintSplitCandidateColorHex = NormalizeHexColor(HintSplitCandidateColorHex, "#FF0000");
		PreviewFillColorHex = NormalizeHexColor(PreviewFillColorHex, "#DE7BCF");
		PreviewOutlineColorHex = NormalizeHexColor(PreviewOutlineColorHex, "#0085CA");
		AttributeOverrideDefinitions ??= new List<PlacementAttributeOverrideDefinition>();
		PlacementOverrideExcludedFieldNames = NormalizeGroupNames(PlacementOverrideExcludedFieldNames);
		SplitPointPlacementGroups = NormalizeGroupNames(SplitPointPlacementGroups);
		SplitLinePlacementGroups = NormalizeGroupNames(SplitLinePlacementGroups);
		SplitTargetLineGroups = NormalizeGroupNames(SplitTargetLineGroups);
		SplitTargetLayerNames = NormalizeGroupNames(SplitTargetLayerNames);
		SplitIncludedAssetGroups = NormalizeGroupNames(SplitIncludedAssetGroups);
		IgnoredLineTerminalNames = NormalizeGroupNames(IgnoredLineTerminalNames);
		AllowedLineTerminalNames = NormalizeGroupNames(AllowedLineTerminalNames);
		AssociationPlacementGroups = NormalizeGroupNames(AssociationPlacementGroups);
		StructuralAttachmentTargetGroups = NormalizeGroupNames(StructuralAttachmentTargetGroups);
		StructuralAttachmentTargetLayerNames = NormalizeGroupNames(StructuralAttachmentTargetLayerNames);
		JunctionJunctionConnectivityTargetGroups = NormalizeGroupNames(JunctionJunctionConnectivityTargetGroups);
		JunctionJunctionConnectivityTargetLayerNames = NormalizeGroupNames(JunctionJunctionConnectivityTargetLayerNames);
		ContainmentPointTargetGroups = NormalizeGroupNames(ContainmentPointTargetGroups);
		ContainmentPointTargetLayerNames = NormalizeGroupNames(ContainmentPointTargetLayerNames);
		ContainmentBoundaryTargetGroups = NormalizeGroupNames(ContainmentBoundaryTargetGroups);
		ContainmentBoundaryTargetLayerNames = NormalizeGroupNames(ContainmentBoundaryTargetLayerNames);
		SymbolRotationFieldNames = NormalizeGroupNames(SymbolRotationFieldNames);
		DefaultSymbolRotationWhenMissing = NormalizeRotationDegrees(DefaultSymbolRotationWhenMissing);
		MaxRecentTemplates = Math.Max(1, Math.Min(50, MaxRecentTemplates));
		FavouriteTemplateKeys ??= new List<string>();
		RecentTemplateKeys ??= new List<string>();
		RecentTemplateSearches = (RecentTemplateSearches ?? new List<string>())
			.Where(search => !string.IsNullOrWhiteSpace(search))
			.Select(search => search.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Take(10).ToList();
		SessionAttributeOverrides = PlacementAttributeOverrideService.NormalizeOverrides(SessionAttributeOverrides);
	}

	public static List<string> ParseGroupNames(string text)
	{
		return NormalizeGroupNames((text ?? string.Empty).Split(','));
	}

	public static string FormatGroupNames(IEnumerable<string> groupNames)
	{
		return string.Join(", ", NormalizeGroupNames(groupNames));
	}

	public bool IsSplitCandidateIncluded(string tableName, string assetGroup)
	{
		if (SplitIncludedAssetGroups == null || SplitIncludedAssetGroups.Count == 0)
		{
			return true;
		}
		if (string.IsNullOrWhiteSpace(assetGroup))
		{
			return false;
		}
		return SplitIncludedAssetGroups.Any(entry =>
		{
			int separator = entry.LastIndexOf(':');
			return separator < 0
				? string.Equals(entry.Trim(), assetGroup, StringComparison.OrdinalIgnoreCase)
				: string.Equals(entry.Substring(0, separator).Trim(), tableName, StringComparison.OrdinalIgnoreCase) &&
				  string.Equals(entry.Substring(separator + 1).Trim(), assetGroup, StringComparison.OrdinalIgnoreCase);
		});
	}

	private static List<string> NormalizeGroupNames(IEnumerable<string> groupNames)
	{
		return (from name in groupNames ?? Enumerable.Empty<string>()
				select (name ?? string.Empty).Trim() into name
				where !string.IsNullOrWhiteSpace(name)
				select name.ToUpperInvariant()).Distinct().ToList();
	}

	private static string NormalizeChoice(string value, string defaultValue, params string[] validValues)
	{
		return validValues.Contains<string>(value, StringComparer.OrdinalIgnoreCase) ? validValues.First((string validValue) => string.Equals(validValue, value, StringComparison.OrdinalIgnoreCase)) : defaultValue;
	}

	private static string NormalizeHexColor(string value, string fallback)
	{
		string text = (value ?? string.Empty).Trim();
		if (text.StartsWith("#", StringComparison.Ordinal))
		{
			text = text.Substring(1);
		}
		if (text.Length != 6 || text.Any((char c) => !Uri.IsHexDigit(c)))
		{
			return fallback;
		}
		return "#" + text.ToUpperInvariant();
	}

	private static double NormalizeRotationDegrees(double degrees)
	{
		degrees %= 360.0;
		return (degrees < 0.0) ? (degrees + 360.0) : degrees;
	}
}
