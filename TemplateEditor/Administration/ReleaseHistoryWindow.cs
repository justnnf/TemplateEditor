using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class ReleaseHistoryWindow : ProWindow
{
    public ReleaseHistoryWindow(Window owner, string production, System.Collections.Generic.IReadOnlyList<WorkingRelease> releases,
        Func<WorkingRelease, Window, Task<bool>> publish, Func<WorkingRelease, Task<string>> reconcile)
    {
        Owner = owner; Title = "Administration - Releases";
        AdministrationWindowPlacement.Attach(this, owner, 900, 600);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush");
        SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var grid = new Grid { Margin = new Thickness(12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(90) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var intro = new TextBlock { Text = "Production: " + production + "\nPublish a reviewed working snapshot. Rollback publishes a previous release and preserves current working edits.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        grid.Children.Add(intro);
        var rows = new DataGrid { ItemsSource = releases, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column };
        rows.SetResourceReference(StyleProperty, "Esri_DataGrid");
        foreach (var column in new[] { ("Release", "Version", 2d), ("Action", "Kind", 1d), ("Status", "State", 1d), ("Current", "Current", 0.7), ("Created", "Created", 1.3) })
            rows.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2), Width = new DataGridLength(column.Item3, DataGridLengthUnitType.Star) });
        Grid.SetRow(rows, 1); grid.Children.Add(rows);
        var details = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 8) };
        Grid.SetRow(details, 2); grid.Children.Add(details);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button Button(string text) { var button = new Button { Content = text, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(4) }; button.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(button); return button; }
        var newRelease = Button("Publish release..."); var rollback = Button("Review rollback..."); var recover = Button("Reconcile status"); var close = Button("Close"); close.IsCancel = true;
        void Refresh() { var item = rows.SelectedItem as WorkingRelease; rollback.IsEnabled = item?.CanRollback == true; recover.IsEnabled = item?.NeedsReconciliation == true; details.Text = item == null ? "Choose a release to see its notes and content fingerprint. Current identifies the last recorded production release." : item.Notes + "\nSHA256: " + item.Hash + (item.Error == null ? "" : "\n" + item.Error) + (item.NeedsReconciliation ? "\nThis attempt needs reconciliation. Reconciliation only records status; it does not write production." : ""); }
        rows.SelectionChanged += (_, _) => Refresh(); Refresh();
        async Task Run(Func<Task<bool>> action) { IsEnabled = false; try { if (await action()) DialogResult = true; } catch (Exception exception) { LogService.LogException("Template release action failed.", exception); DialogService.Show(exception.Message, "Template Releases"); } finally { IsEnabled = true; } }
        newRelease.Click += async (_, _) => await Run(() => publish(null, this));
        rollback.Click += async (_, _) => { if (rows.SelectedItem is WorkingRelease release) await Run(() => publish(release, this)); };
        recover.Click += async (_, _) => { if (rows.SelectedItem is WorkingRelease release) await Run(async () => { DialogService.Show(await reconcile(release), "Release Status"); return true; }); };
        Grid.SetRow(actions, 3); grid.Children.Add(actions); Content = grid;
    }
}

internal sealed class ReleaseDetailsWindow : ProWindow
{
    public string ReleaseName => _name.Text;
    public string Notes => _notes.Text;
    private readonly TextBox _name = new();
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public Task<PublicationPlan> PreparePublicationAsync(SqliteWorkingLibrary library, string rollbackReleaseId = null)
    {
        VerifyAccess();
        // TextBox values belong to the UI thread, even after ShowDialog has returned.
        // Only immutable input values may cross into the background database work.
        string name = ReleaseName;
        string notes = Notes;
        return Task.Run(() => library.PreparePublication(name, notes, rollbackReleaseId));
    }
    public ReleaseDetailsWindow(Window owner, string name, string explanation)
    {
        Owner = owner; Title = "Administration - Prepare release";
        AdministrationWindowPlacement.Attach(this, owner, 600, 380);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var grid = new Grid { Margin = new Thickness(12) };
        for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Add(UIElement element, int row) { Grid.SetRow(element, row); grid.Children.Add(element); }
        Add(new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }, 0);
        Add(new Label { Content = "Release _name or version", Target = _name }, 1); _name.Text = name; Add(_name, 2);
        Add(new Label { Content = "Release _notes", Target = _notes }, 3); Add(_notes, 4);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        var review = new Button { Content = "Review changes", IsDefault = true, Padding = new Thickness(10, 5, 10, 5) };
        foreach (var button in new[] { cancel, review }) { button.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(button); }
        review.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(_name.Text)) DialogResult = true; else _name.Focus(); };
        Add(actions, 5); Content = grid; Loaded += (_, _) => _name.Focus();
    }
}
