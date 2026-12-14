using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class RetiredTemplatesWindow : ProWindow
{
	private readonly DataGrid _templates;
	private readonly TextBox _search;
	private readonly CheckBox _showRestored;
	private readonly TextBlock _status;
	private readonly Button _restore;
	private readonly Button _refresh;
	private IReadOnlyList<RetiredTemplateEntry> _entries;
	private bool _busy;
	public RetiredTemplatesWindow(Window owner, string library, IReadOnlyList<RetiredTemplateEntry> entries, Func<RetiredTemplateEntry, Window, Task<bool>> restore)
	{
		Owner = owner; Title = "Administration - Retired templates"; Width = 900; Height = 580; MinWidth = 420; MinHeight = 300;
		AdministrationWindowPlacement.Attach(this, owner, Width, Height);
		SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
		_entries = entries;
		var root = new Grid { Margin = new Thickness(12) };
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		var header = new StackPanel(); root.Children.Add(header);
		header.Children.Add(new TextBlock { Text = "Working library for: " + library, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = library, Margin = new Thickness(0, 0, 0, 8) });
		var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) }; header.Children.Add(filters);
		_search = new TextBox { Width = 200, Margin = new Thickness(0, 0, 8, 4), ToolTip = "Search retired template names" };
		AutomationProperties.SetName(_search, "Search retired templates");
		filters.Children.Add(new Label { Content = "_Search", Target = _search, Padding = new Thickness(0, 4, 6, 0) }); filters.Children.Add(_search);
		_showRestored = new CheckBox { Content = "Show history", Margin = new Thickness(0, 4, 8, 4), ToolTip = "Include restored records and retirements that were not applied." }; filters.Children.Add(_showRestored);
		_refresh = Button("Refresh"); filters.Children.Add(_refresh);
		_templates = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column };
		_templates.SetResourceReference(StyleProperty, "Esri_DataGrid"); AutomationProperties.SetName(_templates, "Retired templates in the configured library");
		foreach (var column in new[] { ("Template", "Name", 2d), ("Kind", "Kind", 0.6), ("Retired", "Retired", 1d), ("Status", "Status", 1d) }) _templates.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2), Width = new DataGridLength(column.Item3, DataGridLengthUnitType.Star) });
		Grid.SetRow(_templates, 1); root.Children.Add(_templates);
		var footer = new Grid { Margin = new Thickness(0, 8, 0, 0) }; footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		_status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		footer.Children.Add(new ScrollViewer { Content = _status, MaxHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
		_restore = Button("Review restore…"); _restore.IsEnabled = false; actions.Children.Add(_restore);
		var close = Button("Close"); close.IsCancel = true; actions.Children.Add(close);
		Grid.SetRow(actions, 1); footer.Children.Add(actions); Grid.SetRow(footer, 2); root.Children.Add(footer); Content = root;
		_search.TextChanged += (_, _) => Filter(); _showRestored.Click += (_, _) => Filter(); _templates.SelectionChanged += (_, _) => UpdateRestore();
		_refresh.Click += async (_, _) => await RefreshAsync(library);
		_restore.Click += async (_, _) =>
		{
			if (_templates.SelectedItem is not RetiredTemplateEntry entry || _busy) return;
			SetBusy(true);
			try { if (await restore(entry, this)) { _entries = await Task.Run(() => TemplateRetirementStore.List(library)); Filter(); } }
			catch (Exception exception) { _status.Text = exception.Message; }
			finally { SetBusy(false); }
		};
		Closing += (_, args) => { if (_busy) args.Cancel = true; };
		Filter();
	}
	private static Button Button(string text)
	{
		var button = new Button { Content = text, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0) }; button.SetResourceReference(StyleProperty, "Esri_Button"); return button;
	}
	private void Filter()
	{
		var visible = _entries.Where(entry => (_showRestored.IsChecked == true || entry.CanRestore) && (entry.Name ?? "").Contains(_search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
		_templates.ItemsSource = visible; _status.Text = visible.Length == 0 ? "No matching retired templates. Retire an active template from its library context menu." : $"{visible.Length} retirement record{(visible.Length == 1 ? "" : "s")}. Restore preserves current library edits and checks shared dependencies and name conflicts.";
		UpdateRestore();
	}
	private void UpdateRestore() => _restore.IsEnabled = !_busy && _templates.SelectedItem is RetiredTemplateEntry { CanRestore: true };
	private void SetBusy(bool busy) { _busy = busy; _templates.IsEnabled = _refresh.IsEnabled = _search.IsEnabled = _showRestored.IsEnabled = !busy; UpdateRestore(); }
	private async Task RefreshAsync(string library)
	{
		SetBusy(true);
		try { _entries = await Task.Run(() => TemplateRetirementStore.List(library)); Filter(); }
		catch (Exception exception) { _status.Text = exception.Message; }
		finally { SetBusy(false); }
	}
}
