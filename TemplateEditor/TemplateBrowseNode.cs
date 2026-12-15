using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace TemplateEditor;

public sealed class TemplateBrowseNode : INotifyPropertyChanged
{
	private bool _isExpanded;
	private bool _isSelected;
	private readonly Action<TemplateBrowseNode, bool> _expansionChanged;

	public string Label { get; }
	public string Title { get; }
	public string MetadataText { get; }
	public string DescriptionText { get; }
	public string PublicationBadge { get; }
	public string LibraryBadge { get; }
	public bool HasMetadata => !string.IsNullOrEmpty(MetadataText);
	public bool HasDescription => !string.IsNullOrEmpty(DescriptionText);
	public bool HasStatusBadges => !string.IsNullOrEmpty(PublicationBadge) || !string.IsNullOrEmpty(LibraryBadge);
	public string PathKey { get; }
	public DisplayTemplate Template { get; }
	public string IconKey => IsFolder ? (IsExpanded ? "FolderOpenState16" : "Folder16") : Template?.PlacementIconKey;
	public ImageSource Icon => TemplateBrowseIcons.ForNode(IsFolder, IsExpanded, Template);
	public List<TemplateBrowseNode> Children { get; } = new();
	public string Details => IsFolder ? $"{Label} {CountText}" : string.Join(Environment.NewLine, new[]
	{
		Title, MetadataText,
		Template.IsGroupChild && !Template.IsFlatListItem ? CleanName(Template.ParentTemplateName) : null,
		CleanName(Template.TemplateType), Template.Description, Template.PlacementCaption,
		Template.PublicationStatusDetail, Template.LibraryStatusDetail ?? Template.LibraryStateCaption
	}.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.OrdinalIgnoreCase));
	public bool IsFolder => Template == null;
	public int TemplateCount { get; set; }
	public string CountText => IsFolder ? $"({TemplateCount:N0})" : string.Empty;

	public bool IsExpanded
	{
		get => _isExpanded;
		set
		{
			if (_isExpanded == value) return;
			_isExpanded = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconKey)));
			_expansionChanged?.Invoke(this, value);
		}
	}

	public bool IsSelected
	{
		get => _isSelected;
		set
		{
			if (_isSelected == value) return;
			_isSelected = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
		}
	}

	public TemplateBrowseNode(string label, string pathKey, DisplayTemplate template,
		bool expanded, bool selected, Action<TemplateBrowseNode, bool> expansionChanged, DisplayTemplate parent = null,
		DisplayTemplate container = null, int containedCount = 0)
	{
		Label = label;
		PathKey = pathKey;
		Template = template;
		var (title, metadata) = template == null ? (label, string.Empty) : FormatCard(template, label);
		Title = title;
		if (containedCount > 0)
			metadata = Join(new[] { metadata, $"Contains {containedCount}" }.Where(text => !string.IsNullOrEmpty(text)));
		MetadataText = metadata;
		if (template != null)
		{
			DescriptionText = SameText(template.Description, parent?.Description) ? string.Empty : template.Description?.Trim();
			var statusParent = container ?? parent;
			PublicationBadge = SameText(template.PublicationStatus, statusParent?.PublicationStatus) ? null : template.PublicationStatus;
			LibraryBadge = SameText(template.LibraryStateCaption, statusParent?.LibraryStateCaption) ? null : template.LibraryStateCaption;
		}
		_isExpanded = expanded;
		_isSelected = selected;
		_expansionChanged = expansionChanged;
	}

	internal static List<TemplateBrowseNode> BuildParts(DisplayTemplate group, Predicate<DisplayTemplateChild> matches,
		Func<string, bool, bool> isExpanded, string selectedKey, Action<TemplateBrowseNode, bool> expansionChanged)
	{
		if (!group.HasChildTemplates) return new();
		var byContainer = group.ChildTemplates.OrderBy(part => part.FeatureId).ToLookup(part => part.ContainerFeatureId);
		return BuildBranch(null, null);

		List<TemplateBrowseNode> BuildBranch(int? containerId, DisplayTemplate container)
		{
			var nodes = new List<TemplateBrowseNode>();
			foreach (var child in byContainer[containerId])
			{
				var part = child.ToBrowseTemplate(group);
				var children = BuildBranch(child.FeatureId, part);
				if (matches != null && children.Count == 0 && !matches(child)) continue;
				string key = "part:" + part.UniqueKey;
				var node = new TemplateBrowseNode(part.DisplayName, key, part,
					isExpanded(key, matches != null && children.Count > 0),
					string.Equals(part.UniqueKey, selectedKey, StringComparison.OrdinalIgnoreCase), expansionChanged,
					group, container, byContainer[child.FeatureId].Count());
				node.Children.AddRange(children);
				nodes.Add(node);
			}
			return nodes;
		}
	}

	private static (string Title, string Metadata) FormatCard(DisplayTemplate template, string label)
	{
		var parts = Segments(template.Name);
		if (template.HasChildTemplates && !template.IsGroupChild) return (parts.Length == 0 ? CleanName(label) : Join(parts), string.Empty);

		string title = parts.FirstOrDefault() ?? CleanName(label);
		IEnumerable<string> metadata = parts.Skip(1).Reverse();
		if (template.IsGroupChild)
		{
			// Only interpret a segmented part name when it starts with its group name.
			if (parts.Length >= 3 && SameText(parts[0], template.ParentTemplateName))
			{
				title = parts[^1];
				metadata = parts.Skip(1).Take(parts.Length - 2).Reverse();
			}
			if (template.IsFlatListItem) metadata = Segments(template.ParentTemplateName).Concat(metadata);
		}
		string secondary = Join(metadata.Where(part => !SameText(part, title)));
		if (template.IsGroupChild && template.FeatureId > 0) title = $"{template.FeatureId}. {title}";
		return (title, secondary);
	}

	private static bool SameText(string left, string right) =>
		string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
	private static string[] Segments(string text) => text?.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
	private static string Join(IEnumerable<string> parts) => string.Join(" · ", parts.Distinct(StringComparer.OrdinalIgnoreCase));
	private static string CleanName(string text) => Join(Segments(text));

	public event PropertyChangedEventHandler PropertyChanged;
}

internal static class TemplateBrowseIcons
{
	public static ImageSource ForNode(bool isFolder, bool expanded, DisplayTemplate template)
	{
		string key = isFolder ? (expanded ? "FolderOpenState16" : "Folder16")
			: TemplatePlacementKinds.IconKey(template?.PlacementKind ?? TemplatePlacementKind.Unknown, template?.HasChildTemplates == true);
		return Application.Current?.TryFindResource(key) as ImageSource;
	}
}
