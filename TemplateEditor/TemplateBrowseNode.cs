using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace TemplateEditor;

public sealed class TemplateBrowseNode : INotifyPropertyChanged
{
	private bool _isExpanded;
	private bool _isSelected;
	private readonly Action<TemplateBrowseNode, bool> _expansionChanged;

	public string Label { get; }
	public string Title => IsFolder ? Label : Template?.CardTitle ?? Label;
	public string DescriptionText => Template?.Description ?? string.Empty;
	public string PathKey { get; }
	public DisplayTemplate Template { get; }
	public string IconKey => IsFolder ? (IsExpanded ? "FolderOpenState16" : "Folder16") : Template?.PlacementIconKey;
	public ImageSource Icon => TemplateBrowseIcons.ForNode(IsFolder, IsExpanded, Template);
	public List<TemplateBrowseNode> Children { get; } = new();
	public string Details => IsFolder ? $"{Label} {CountText}" :
		Template?.FullDetails ?? Title;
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
		bool expanded, bool selected, Action<TemplateBrowseNode, bool> expansionChanged)
	{
		Label = label;
		PathKey = pathKey;
		Template = template;
		_isExpanded = expanded;
		_isSelected = selected;
		_expansionChanged = expansionChanged;
	}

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
