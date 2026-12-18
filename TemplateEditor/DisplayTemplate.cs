using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

public class DisplayTemplate
{
	public TemplatePlacementKind PlacementKind { get; set; }

	public string Name { get; set; }

	public string TemplateType { get; set; }

	public string Status { get; set; } = "Active";
	public string PublicationStatus => TemplatePublicationStatus.Caption(Status);
	public string PublicationStatusDetail => TemplatePublicationStatus.Detail(Status);

	public string Description { get; set; }

	public List<DisplayTemplateChild> ChildTemplates { get; set; } = new List<DisplayTemplateChild>();

	public bool HasChildTemplates => ChildTemplates != null && ChildTemplates.Count > 0;

	public bool ShowsMatchingChildren { get; set; }

	public bool CanToggleGroup => HasChildTemplates && !ShowsMatchingChildren;

	public bool IsExpanded { get; set; }

	public bool IsGroupChild { get; set; }

	public bool IsFlatListItem { get; set; }

	public bool IsTypeHeader { get; set; }

	public bool IsTypeGroupItem { get; set; }

	public int TypeGroupCount { get; set; }

	public int IndentLevel => IsTypeHeader ? 0 : IsTypeGroupItem ? (IsGroupChild ? 2 : 1) : (IsIndentedChild ? 1 : 0);

	public string TypeGroupCaption => $"{Name} ({TypeGroupCount:N0})";

	public bool IsIndentedChild => IsGroupChild && !IsFlatListItem;

	public string ParentTemplateName { get; set; }

	public string ParentLibraryTemplateId { get; set; }

	public int FeatureId { get; set; }

	public string SketchType { get; set; }

	public string DisplayName => (IsIndentedChild && FeatureId > 0) ? $"{FeatureId}. {Name}" : Name;

	public string CardTitle => !HasChildTemplates && !IsGroupChild ? DisplayName?.Split('|')[0].Trim() : DisplayName;

	public string PlacementIconKey => TemplatePlacementKinds.IconKey(PlacementKind, HasChildTemplates);

	public TemplatePlacementContents PlacementContents => HasChildTemplates ? TemplatePlacementKinds.CombineContents(ChildTemplates.Select(child => child.PlacementKind)) : TemplatePlacementKinds.Contents(PlacementKind);

	public string PlacementCaption => TemplatePlacementKinds.ContentsCaption(PlacementContents) + (HasChildTemplates ? " (group)" : "") + (HasChildTemplates ? Environment.NewLine + string.Join(", ", ChildTemplates.GroupBy(child => child.PlacementKind).Select(group => group.Count() + " " + TemplatePlacementKinds.Caption(group.Key).ToLowerInvariant())) : "");

	public string LibraryTemplateId { get; set; }
	public string RetirementId { get; set; }
	public string LibraryStatus { get; set; }
	public string LibraryStatusDetail { get; set; }
	public string LibraryStateCaption => LibraryStatus == "Active" ? "Published" : LibraryStatus;
	public bool HasLibraryStatus => !string.IsNullOrEmpty(LibraryStatus);
	public bool IsRetired => LibraryStatus == "Retired";
	public bool CanPlace => !IsRetired && !IsTypeHeader;

	internal bool PlacePartOnly { get; private set; }

	internal DisplayTemplate WithoutContents()
	{
		var selection = (DisplayTemplate)MemberwiseClone();
		selection.PlacePartOnly = true;
		return selection;
	}

	public string FullDetails => string.Join(Environment.NewLine, new[] { DisplayName, TemplateType, Description, PlacementCaption, PublicationStatusDetail, LibraryStatusDetail }.Where(text => !string.IsNullOrWhiteSpace(text)));

	public bool IsChildOf(DisplayTemplate parent) => IsGroupChild && parent != null &&
		IsRetired == parent.IsRetired && string.Equals(ParentTemplateName, parent.Name, StringComparison.OrdinalIgnoreCase) &&
		(string.IsNullOrEmpty(ParentLibraryTemplateId) || ParentLibraryTemplateId == parent.LibraryTemplateId);

	public string UniqueKey => IsRetired ? $"retired|{RetirementId}|{LibraryTemplateId}|{(IsGroupChild ? FeatureId : 0)}" : IsTypeHeader ? $"type|{Name}" : (IsGroupChild && !string.IsNullOrEmpty(ParentTemplateName)) ? $"{ParentTemplateName}|{FeatureId}|{Name}" : (Name ?? string.Empty);
}
