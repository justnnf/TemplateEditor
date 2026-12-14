using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TemplateEditor.Administration;

internal sealed class TemplateCategoryRow : INotifyPropertyChanged
{
	public TemplateLibraryEntry Entry { get; }
	private readonly TemplateCategoryRow _definition;
	public List<TemplateCategoryRow> Children { get; } = new();
	public bool IsPart => _definition != null;
	public bool HasChildren => Children.Count > 0;
	public string Name => IsPart ? $"Part {FeatureId}: {Entry.Name}" : Entry.Name;
	public int FeatureId { get; }
	public System.Windows.Thickness Indent => new(IsPart ? 20 : 0, 0, 0, 0);
	private bool _isExpanded;
	public bool IsExpanded { get => _isExpanded; set { if (_isExpanded == value) return; _isExpanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); } }
	private bool _matchesFilter = true;
	public bool MatchesFilter { get => _matchesFilter; set { if (_matchesFilter == value) return; _matchesFilter = value; PropertyChanged?.Invoke(this, new(nameof(MatchesFilter))); } }
	public string Kind => Entry.Kind;
	public string Category => Entry.Category;
	public string Status => TemplatePublicationStatus.Caption(Entry.Status);
	public string StatusDetail => TemplatePublicationStatus.Detail(Entry.Status);
	public string Usage => Entry.Usage;
	private bool _isChecked;
	public bool IsChecked { get => _definition?.IsChecked ?? _isChecked; set { if (_definition != null) { _definition.IsChecked = value; return; } if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); } }
	public event PropertyChangedEventHandler PropertyChanged;
	public TemplateCategoryRow(TemplateLibraryEntry entry) => Entry = entry;
	public TemplateCategoryRow(TemplateCategoryRow definition, int featureId)
	{
		Entry = definition.Entry; _definition = definition; FeatureId = featureId;
		definition.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(IsChecked)) PropertyChanged?.Invoke(this, args); };
	}
}

internal sealed record TemplateCategoryFilter(string Caption, string Value);

internal sealed class TemplateCategoryViewModel : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler PropertyChanged;
	public IReadOnlyList<TemplateCategoryRow> Rows { get; }
	private readonly IReadOnlyList<TemplateCategoryRow> _roots;
	public string SourceLabel { get; }
	public string[] Categories { get; }
	public IReadOnlyList<TemplateCategoryFilter> CategoryFilters { get; }
	private string _search = "", _kind = "All", _target = "";
	private TemplateCategoryFilter _category;
	private bool _selecting;
	public string Search { get => _search; set { _search = value ?? ""; FilterChanged(); } }
	public string Kind { get => _kind; set { _kind = value; FilterChanged(); } }
	public string[] Kinds { get; } = new[] { "All", "Group", "Simple" };
	public TemplateCategoryFilter CategoryFilter { get => _category; set { _category = value; FilterChanged(); Changed(nameof(CanSelectCategory)); } }
	private string _action = "Category", _targetStatus, _statusFilter = "All statuses";
	public string[] ChangeActions { get; } = new[] { "Category", "Template status", "Default attributes" };
	public string ChangeAction { get => _action; set { if (_action == value) return; _action = value; Changed(); Changed(nameof(IsStatusAction)); Changed(nameof(IsCategoryAction)); Changed(nameof(IsAttributeAction)); Changed(nameof(SelectionStatus)); } }
	public bool IsStatusAction => ChangeAction == "Template status";
	public bool IsCategoryAction => ChangeAction == "Category";
	public bool IsAttributeAction => ChangeAction == "Default attributes";
	private TemplateBulkAttributeViewModel _bulk;
	public TemplateBulkAttributeViewModel Bulk { get => _bulk; set { _bulk = value; Changed(); } }
	public string[] StatusChoices { get; } = new[] { "Active", "Obsolete" };
	public string TargetStatus { get => _targetStatus; set { _targetStatus = value; Changed(); } }
	public string[] StatusFilters { get; } = new[] { "All statuses", "Active", "Obsolete", "Unknown" };
	public string StatusFilter { get => _statusFilter; set { _statusFilter = value; FilterChanged(); } }
	public string TargetCategory { get => _target; set { _target = value; Changed(); } }
	private bool Matches(TemplateCategoryRow row) => (_statusFilter == "All statuses" || row.Status == _statusFilter) && (_kind == "All" || row.Kind == _kind) && (_category?.Value == null || string.Equals(row.Category.Trim(), _category.Value, StringComparison.OrdinalIgnoreCase)) && (row.Entry.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) || row.Usage.Contains(_search, StringComparison.OrdinalIgnoreCase));
	public IEnumerable<TemplateCategoryRow> VisibleRows
	{
		get
		{
			bool filtering = _statusFilter != "All statuses" || _kind != "All" || _category?.Value != null || _search.Length > 0;
			foreach (var row in _roots)
			{
				row.MatchesFilter = Matches(row);
				var children = row.Children.Where(Matches).ToArray();
				if (!row.MatchesFilter && (!filtering || children.Length == 0)) continue;
				yield return row;
				if (row.IsExpanded || filtering && !row.MatchesFilter)
					foreach (var child in children) { child.MatchesFilter = true; yield return child; }
			}
		}
	}

	public IEnumerable<TemplateLibraryEntry> CheckedEntries => Rows.Where(row => row.IsChecked).Select(row => row.Entry);
	public bool CanSelectCategory => _category?.Value != null;
	public string SelectionStatus
	{
		get
		{
			int count = Rows.Count(row => row.IsChecked), hidden = count - VisibleRows.Where(row => row.IsChecked).Select(row => row.Entry.Pointer).Distinct().Count();
			return $"{count} checked entries ({hidden} not currently shown). " + (IsAttributeAction ? "For default attributes, checked groups include their resolved parts. Shared definitions are edited once and affect every referencing group. Load checked fields after changing the selection." : "Expand groups to select parts. Checking a group does not check its parts. Shared definitions affect every group using them.");
		}
	}
	public TemplateCategoryViewModel(TemplateConfigDocument document)
	{
		SourceLabel = document.WorkingDatabasePath ?? document.SourcePath;
		Rows = TemplateLibraryMaintenance.Catalog(document).OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Kind).ThenBy(entry => entry.Index).Select(entry => new TemplateCategoryRow(entry)).ToArray();
		var config = document.ReadConfig();
		var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		var byPointer = Rows.ToDictionary(row => row.Entry.Pointer);
		var used = new HashSet<int>();
		foreach (var row in Rows.Where(row => row.Kind == "Group"))
		{
			foreach (var reference in config.GroupTemplates[row.Entry.Index].SimpleTemplates ?? new())
				if (reference != null && resolved.TryGetValue(reference, out var definition))
				{
					int index = config.SimpleTemplates.IndexOf(definition); used.Add(index);
					if (byPointer.TryGetValue($"/SimpleTemplates/{index}", out var child)) row.Children.Add(new(child, reference.FeatureId));
				}
			row.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(TemplateCategoryRow.IsExpanded)) FilterChanged(); };
		}
		_roots = Rows.Where(row => row.Kind == "Group" || !used.Contains(row.Entry.Index)).ToArray();
		Categories = Rows.Select(row => row.Category.Trim()).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
		CategoryFilters = new[] { new TemplateCategoryFilter("All categories", null), new TemplateCategoryFilter("Uncategorized (empty)", "") }.Concat(Categories.Select(value => new TemplateCategoryFilter(value, value))).ToArray(); _category = CategoryFilters[0];
		foreach (var row in Rows) row.PropertyChanged += (_, args) => { if (!_selecting && args.PropertyName == nameof(TemplateCategoryRow.IsChecked)) { Bulk = null; Changed(nameof(SelectionStatus)); } };
	}
	private void SetChecks(Action change) { _selecting = true; try { change(); } finally { _selecting = false; Bulk = null; Changed(nameof(SelectionStatus)); } }
	public void SelectVisible() => SetChecks(() => { foreach (var row in VisibleRows.Where(row => row.MatchesFilter)) row.IsChecked = true; });
	public void ClearSelection() => SetChecks(() => { foreach (var row in Rows) row.IsChecked = false; });
	public void SelectWholeCategory()
	{
		if (!CanSelectCategory) throw new ArgumentException("Filter to a category first.");
		SetChecks(() => { foreach (var row in Rows) row.IsChecked = string.Equals(row.Category.Trim(), _category.Value, StringComparison.OrdinalIgnoreCase); });
	}
	private void FilterChanged() { Changed(nameof(VisibleRows)); Changed(nameof(SelectionStatus)); }
	private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
