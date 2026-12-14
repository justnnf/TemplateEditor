using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class TemplateHistoryWindow : ProWindow
{
    private sealed record ComparisonChoice(string Label, TemplateHistoryEntry Entry);
    private readonly DataGrid _revisions = Grid("Template revisions");
    private readonly DataGrid _changes = Grid("Changes between template revisions");
    private readonly ComboBox _baseline = new() { DisplayMemberPath = "Label", MinHeight = 28 };
    private readonly TextBox _notes = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 64, Margin = new Thickness(0, 6, 0, 6) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint;
    private readonly TextBlock _templateName;
    private readonly Button _restore = Button("Review restore...", "Review restore revision", "GenericHistory16", 160);
    private readonly Button _refresh = Button("Refresh", "Refresh template history", "GenericRefresh16", 100);
    private readonly Func<Task<IReadOnlyList<TemplateHistoryEntry>>> _load;
    private readonly Func<TemplateHistoryEntry, TemplateHistoryEntry, Task<IReadOnlyList<TemplateValueChange>>> _compare;
    private readonly Func<TemplateHistoryEntry, Window, Task<bool>> _restoreRevision;
    private readonly Func<bool> _canEdit;
    private bool _busy, _selecting, _closed, _comparing;
    private int _comparisonVersion;
    public TemplateHistoryWindow(Window owner, string templateName, string kind, IReadOnlyList<TemplateHistoryEntry> entries,
        Func<Task<IReadOnlyList<TemplateHistoryEntry>>> load,
        Func<TemplateHistoryEntry, TemplateHistoryEntry, Task<IReadOnlyList<TemplateValueChange>>> compare,
        Func<TemplateHistoryEntry, Window, Task<bool>> restore, Func<bool> canEdit)
    {
        Owner = owner; Title = "Administration - Template history"; _load = load; _compare = compare; _restoreRevision = restore; _canEdit = canEdit;
        _status.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = _status });
        AdministrationWindowPlacement.Attach(this, owner, 1000, 700);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var root = new System.Windows.Controls.Grid { Margin = new Thickness(12) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(0.9, GridUnitType.Star), new GridLength(6), new GridLength(1.1, GridUnitType.Star), GridLength.Auto }) root.RowDefinitions.Add(new RowDefinition { Height = height });
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new AdministrationIndicator { Status = TemplateWorkingLibrary.StatusLabel, Margin = new Thickness(0, 0, 0, 6) });
        _templateName = new TextBlock { Text = templateName + " (" + kind + ")", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = templateName }; header.Children.Add(_templateName);
        var hint = _hint = new TextBlock { Text = "History begins at import. Group history includes its simple definitions. Restore creates a new working revision and does not publish production.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MaxHeight = 32, ToolTip = "Older retirement archives are available through Retired Templates. Missing dependencies must be restored there first." };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush"); header.Children.Add(hint); root.Children.Add(header);
        Columns(_revisions, ("Revision", "CommitId", 0.6), ("Changed", "Created", 1.2), ("By", "Author", 1), ("Action", "Change", 1.5), ("Name", "Name", 1.5), ("Status", "Status", 1));
        System.Windows.Controls.Grid.SetRow(_revisions, 1); root.Children.Add(_revisions);
        var divider = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = System.Windows.Media.Brushes.Transparent, Focusable = true };
        AutomationProperties.SetName(divider, "Resize history and change review"); System.Windows.Controls.Grid.SetRow(divider, 2); root.Children.Add(divider);
        var comparison = new System.Windows.Controls.Grid(); comparison.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); comparison.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); comparison.RowDefinitions.Add(new RowDefinition());
        var comparisonHeader = new DockPanel(); var label = new Label { Content = "_Compare against", Target = _baseline, Padding = new Thickness(0, 4, 8, 0) }; DockPanel.SetDock(label, Dock.Left); comparisonHeader.Children.Add(label); comparisonHeader.Children.Add(_baseline); AutomationProperties.SetName(_baseline, "Revision to compare against"); comparison.Children.Add(comparisonHeader);
        AutomationProperties.SetName(_notes, "Selected revision details"); System.Windows.Controls.Grid.SetRow(_notes, 1); comparison.Children.Add(_notes);
        Columns(_changes, ("Action", "Action", 0.6), ("Field / template", "Field", 1.8), ("Compared value", "Before", 1.4), ("Selected value", "After", 1.4));
        System.Windows.Controls.Grid.SetRow(_changes, 2); comparison.Children.Add(_changes); System.Windows.Controls.Grid.SetRow(comparison, 3); root.Children.Add(comparison);
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; footer.Children.Add(new ScrollViewer { Content = _status, MaxHeight = 46, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        _restore.ToolTip = "Review restoring this earlier revision. A portable library must be checked out. Shared-definition impacts are shown before saving.";
        var close = Button("Close", "Close template history", "GenericCancel16", 90); close.IsCancel = true; actions.Children.Add(_refresh); actions.Children.Add(_restore); actions.Children.Add(close); footer.Children.Add(actions); System.Windows.Controls.Grid.SetRow(footer, 4); root.Children.Add(footer); Content = root;
        _revisions.SelectionChanged += async (_, _) => { if (_selecting) return; SelectBaseline(); await CompareAsync(); };
        _baseline.SelectionChanged += async (_, _) => { if (!_selecting) await CompareAsync(); };
        _refresh.Click += async (_, _) => await RunAsync(async () => SetEntries(await _load()));
        _restore.Click += async (_, _) => { if (_revisions.SelectedItem is TemplateHistoryEntry entry) await RunAsync(async () => { if (await _restoreRevision(entry, this)) SetEntries(await _load()); }); };
        Closing += (_, args) => { if (_busy) args.Cancel = true; }; Closed += (_, _) => { _closed = true; _comparisonVersion++; };
        SetEntries(entries); SizeChanged += (_, _) => Reflow(); Loaded += async (_, _) => { Reflow(); await CompareAsync(); };
    }
    private void Reflow()
    {
        double height = ActualHeight > 0 ? ActualHeight : Height;
        _hint.Visibility = height < 500 ? Visibility.Collapsed : Visibility.Visible;
        _notes.Visibility = height < 420 ? Visibility.Collapsed : Visibility.Visible;
        _notes.MaxHeight = height < 500 ? 28 : 64;
        _status.TextWrapping = height < 500 ? TextWrapping.NoWrap : TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
    }
    private static DataGrid Grid(string name)
    {
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, EnableRowVirtualization = true };
        grid.SetResourceReference(StyleProperty, "Esri_DataGrid"); AutomationProperties.SetName(grid, name); return grid;
    }
    private static void Columns(DataGrid grid, params (string Header, string Property, double Width)[] columns)
    {
        foreach (var column in columns)
        {
            var text = new Style(typeof(TextBlock)); text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)); text.Setters.Add(new Setter(ToolTipProperty, new Binding(column.Property)));
            grid.Columns.Add(new DataGridTextColumn { Header = column.Header, Binding = new Binding(column.Property), ElementStyle = text, MinWidth = column.Property == "CommitId" ? 58 : column.Property == "Field" ? 150 : column.Property is "Before" or "After" ? 100 : 80, Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star) });
        }
    }
    private static Button Button(string label, string name, string icon, double width)
    {
        var image = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) }; image.SetResourceReference(Image.SourceProperty, icon);
        var content = new StackPanel { Orientation = Orientation.Horizontal }; content.Children.Add(image); content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, Width = width, Height = 32, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(4, 0, 0, 0) }; button.SetResourceReference(StyleProperty, "Esri_Button"); AutomationProperties.SetName(button, name); ToolTipService.SetShowOnDisabled(button, true); return button;
    }
    private void SetEntries(IReadOnlyList<TemplateHistoryEntry> entries)
    {
        var current = entries.FirstOrDefault(item => item.IsCurrent); if (current != null) { _templateName.Text = current.Name + " (" + current.Kind + ")"; _templateName.ToolTip = current.Name; }
        _selecting = true; _revisions.ItemsSource = entries; _baseline.ItemsSource = new[] { new ComparisonChoice("Current working version", null) }.Concat(entries.Select(item => new ComparisonChoice(item.Revision + " - " + item.Name, item))).ToArray();
        _revisions.SelectedIndex = entries.Count > 0 ? 0 : -1; _selecting = false; SelectBaseline(); _ = CompareAsync();
    }
    private void SelectBaseline()
    {
        _selecting = true;
        _baseline.SelectedIndex = _revisions.SelectedItem is TemplateHistoryEntry { IsCurrent: true } && _baseline.Items.Count > 2 ? 2 : 0;
        _selecting = false;
    }
    private void UpdateRestore()
    {
        bool canEdit; try { canEdit = _canEdit(); } catch { canEdit = false; }
        _restore.IsEnabled = !_busy && !_comparing && canEdit && _revisions.SelectedItem is TemplateHistoryEntry { CanRestore: true };
    }
    private async Task CompareAsync()
    {
        int version = ++_comparisonVersion;
        if (_revisions.SelectedItem is not TemplateHistoryEntry selected || _baseline.SelectedItem is not ComparisonChoice baseline) { _changes.ItemsSource = null; _comparing = false; UpdateRestore(); return; }
        _comparing = true; UpdateRestore(); _notes.Text = selected.Revision + " / " + selected.Created + " / " + selected.Author + "\n" + selected.Note; _baseline.ToolTip = _notes.Text;
        _status.Text = "Reading revision differences...";
        try
        {
            var changes = await _compare(selected, baseline.Entry);
            if (_closed || version != _comparisonVersion) return;
            _changes.ItemsSource = changes; _status.Text = changes.Count == 0 ? "No content differences between these versions." : changes.Count + " differences. Compared value is the baseline; Selected value is the chosen history row.";
        }
        catch (Exception exception) { if (!_closed && version == _comparisonVersion) { _changes.ItemsSource = null; _status.Text = exception.Message; } }
        finally { if (!_closed && version == _comparisonVersion) { _comparing = false; UpdateRestore(); } }
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return; _busy = true; _revisions.IsEnabled = _baseline.IsEnabled = _refresh.IsEnabled = false; UpdateRestore();
        try { await action(); }
        catch (Exception exception) { _status.Text = exception.Message; }
        finally { _busy = false; _revisions.IsEnabled = _baseline.IsEnabled = _refresh.IsEnabled = true; UpdateRestore(); }
    }
}
