using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

public class DisplayTemplate
{
	public string Name { get; set; }

	public string TemplateType { get; set; }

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

	public int FeatureId { get; set; }

	public string SketchType { get; set; }

	public string DisplayName => (IsIndentedChild && FeatureId > 0) ? $"{FeatureId}. {Name}" : Name;

	public string CardTitle => !HasChildTemplates && !IsGroupChild ? DisplayName?.Split('|')[0].Trim() : DisplayName;

	public string FullDetails => string.Join(Environment.NewLine, new[] { DisplayName, TemplateType, Description }.Where(text => !string.IsNullOrWhiteSpace(text)));

	public string UniqueKey => IsTypeHeader ? $"type|{Name}" : (IsGroupChild && !string.IsNullOrEmpty(ParentTemplateName)) ? $"{ParentTemplateName}|{FeatureId}|{Name}" : (Name ?? string.Empty);
}
