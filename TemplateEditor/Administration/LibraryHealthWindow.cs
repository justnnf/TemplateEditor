using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Automation;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class LibraryHealthWindow : ProWindow
{
    public bool RefreshRequested { get; private set; }
    public DisplayTemplate SelectedTarget { get; private set; }
    public LibraryHealthWindow(Window owner, LibraryHealthReport report, bool canEdit)
    {
        Owner = owner; Title = "Administration - Library health";
        AdministrationWindowPlacement.Attach(this, owner, 1060, 700);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var root = new Grid { Margin = new Thickness(12) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(110), GridLength.Auto }) root.RowDefinitions.Add(new() { Height = height });
        root.Children.Add(new TextBlock { Text = report.Caption + "\n" + report.Coverage, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var filters = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); filters.ColumnDefinitions.Add(new() { Width = new GridLength(150) }); filters.ColumnDefinitions.Add(new() { Width = new GridLength(150) });
        var search = new TextBox { Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search templates, checks or finding details" }; AutomationProperties.SetName(search, "Search health findings");
        var severity = new ComboBox { ItemsSource = new[] { "All severities", "Error", "Warning", "Information", "Not checked" }, SelectedIndex = 0, Margin = new Thickness(0, 0, 8, 0) }; AutomationProperties.SetName(severity, "Finding severity");
        var state = new ComboBox { ItemsSource = new[] { "Current findings", "All findings", "New", "Existing", "Resolved", "Not compared" }, SelectedIndex = 0 }; AutomationProperties.SetName(state, "Change since last release");
        void FilterControl(Control control, string caption, int column)
        {
            var panel = new StackPanel(); panel.Children.Add(new Label { Content = caption, Target = control, Padding = new Thickness(0, 0, 0, 4) }); panel.Children.Add(control); Grid.SetColumn(panel, column); filters.Children.Add(panel);
        }
        FilterControl(search, "_Search findings", 0); FilterControl(severity, "S_everity", 1); FilterControl(state, "Since last _release", 2); Grid.SetRow(filters, 1); root.Children.Add(filters);
        var rows = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single };
        rows.SetResourceReference(StyleProperty, "Esri_DataGrid"); AutomationProperties.SetName(rows, "Library health findings");
        foreach (var col in new[] { ("Severity", "Severity", .65), ("Since release", "State", .8), ("Kind", "Kind", .55), ("Template", "Name", 1.5), ("Check", "Check", 1d), ("Finding", "Message", 2.5) })
            rows.Columns.Add(new DataGridTextColumn { Header = col.Item1, Binding = new Binding(col.Item2), Width = new DataGridLength(col.Item3, DataGridLengthUnitType.Star) });
        Grid.SetRow(rows, 2); root.Children.Add(rows);
        var detail = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 8) }; AutomationProperties.SetName(detail, "Selected finding details"); Grid.SetRow(detail, 3); root.Children.Add(detail);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button Action(string caption, string icon)
        {
            var image = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) }; image.SetResourceReference(Image.SourceProperty, icon);
            var body = new StackPanel { Orientation = Orientation.Horizontal }; body.Children.Add(image); body.Children.Add(new AccessText { Text = caption });
            var button = new Button { Content = body, MinWidth = 140, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0) }; button.SetResourceReference(StyleProperty, "Esri_Button"); AutomationProperties.SetName(button, caption.Replace("_", "")); actions.Children.Add(button); return button;
        }
        var open = Action("_Open template", "EditingOrganizeTemplates16"); var refresh = Action("_Refresh", "GenericRefresh16"); var close = Action("_Close", "GenericCancel16"); close.IsCancel = true;
        void Filter() { string text = search.Text ?? ""; rows.ItemsSource = report.Items.Where(item => (severity.SelectedIndex == 0 || item.Severity == (string)severity.SelectedItem) && (state.SelectedIndex == 1 || state.SelectedIndex == 0 && item.State != "Resolved" || item.State == (string)state.SelectedItem) && (item.Name + " " + item.Check + " " + item.Message).Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray(); }
        rows.SelectionChanged += (_, _) => { var item = rows.SelectedItem as LibraryHealthItem; open.IsEnabled = canEdit && item?.Target != null; detail.Text = item == null ? "Choose a finding to read its details. Map warnings describe the active map, not every deployment environment." : item.Name + " / " + item.State + "\n" + item.Message + (item.Target == null ? "\nThis finding has no unambiguous editable target. Use the library maintenance or source configuration tools as appropriate." : canEdit ? "\nOpen template edits the current working definition. Refresh this report after saving." : "\nCheck out the working library before editing."); };
        search.TextChanged += (_, _) => Filter(); severity.SelectionChanged += (_, _) => Filter(); state.SelectionChanged += (_, _) => Filter();
        open.IsEnabled = false; open.Click += (_, _) => { SelectedTarget = ((LibraryHealthItem)rows.SelectedItem).Target; DialogResult = true; }; refresh.Click += (_, _) => { RefreshRequested = true; DialogResult = true; };
        Filter(); detail.Text = report.Items.Count == 0 ? "No health findings. Refresh after changing templates or the active map." : "Choose a finding to read its details. Map warnings describe the active map, not every deployment environment.";
        Grid.SetRow(actions, 4); root.Children.Add(actions); Content = root;
    }
}
