using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ProWindow = ArcGIS.Desktop.Framework.Controls.ProWindow;

namespace TemplateEditor.Administration;

internal sealed class ReleaseHistoryWindow : ProWindow
{
    public ReleaseHistoryWindow(Window owner, string production, IReadOnlyList<WorkingRelease> releases,
        Func<WorkingRelease, Window, Task<bool>> publish, Func<WorkingRelease, Task<string>> reconcile,
        IReadOnlyList<WorkingLibraryRevision> revisions, Func<WorkingLibraryRevision, Window, Task<bool>> restore, bool writable, string namedDraft = null)
    {
        Owner = owner;
        Title = "Administration - Library History";
        AdministrationWindowPlacement.Attach(this, owner, 900, 600);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush");
        SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");

        var root = new DockPanel { Margin = new Thickness(12) };
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        var close = MakeButton("Close");
        close.IsCancel = true;
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        if (!writable)
            footer.Children.Add(Message("Check out the working library to restore or publish."));
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var panel = MakePanel();
        root.Children.Add(panel);
        Content = root;

        var current = revisions.FirstOrDefault(revision => revision.IsCurrent);
        var recorded = releases.FirstOrDefault(release => release.IsCurrent);
        var destination = string.IsNullOrWhiteSpace(production)
            ? "Choose a production JSON destination in Template Settings before publishing."
            : "Production file  " + production;

        var timeline = revisions.Select(revision => new HistoryRow(revision, null))
            .Concat(releases.Select(release => new HistoryRow(null, release)))
            .OrderByDescending(row => row.Timestamp)
            .ThenByDescending(row => row.Release != null)
            .ToArray();
        var rows = MakeRows(timeline, ("Date and time (local)", "Date", 1.8), ("Event", "Event", 1.45), ("Name or change", "Caption", 3.2));
        System.Windows.Automation.AutomationProperties.SetName(rows, "Library history timeline");
        var detail = MakeDetails();
        System.Windows.Automation.AutomationProperties.SetName(detail, "Selected history details");
        var publishButton = MakeButton("Publish current working copy...");
        var restoreButton = MakeButton("Restore working copy...");
        var republishButton = MakeButton("Republish selected release...");
        var recoverButton = MakeButton("Check publish status");
        var header = new StackPanel();
        header.Children.Add(Message(current == null ? "No working save recorded" : $"{(namedDraft == null ? "Working copy" : "Draft " + namedDraft)}  |  Revision {current.Commit}  |  {current.Saved}"));
        header.Children.Add(Message(recorded == null ? "No publication recorded" : $"Last recorded for editors  |  {recorded.Version}  |  {recorded.Created}"));
        var path = Message(destination);
        path.ToolTip = destination;
        path.TextWrapping = TextWrapping.NoWrap;
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(path);
        publishButton.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(publishButton);
        AddPanelContents(panel, header, rows, detail, restoreButton, republishButton, recoverButton);

        bool hasProduction = !string.IsNullOrWhiteSpace(production);
        bool interrupted = releases.Any(item => item.NeedsReconciliation);
        publishButton.IsEnabled = writable && hasProduction && !interrupted && namedDraft == null;
        if (namedDraft != null)
            header.Children.Add(Message("Check in this draft, then publish from a shared checkout."));
        else if (interrupted)
            header.Children.Add(Message("An interrupted publish needs attention. Select it and choose Check publish status."));
        void UpdateSelection()
        {
            var row = rows.SelectedItem as HistoryRow;
            restoreButton.Visibility = row?.Revision is { IsCurrent: false } ? Visibility.Visible : Visibility.Collapsed;
            restoreButton.IsEnabled = writable;
            republishButton.Visibility = row?.Release is { CanRollback: true, IsCurrent: false } ? Visibility.Visible : Visibility.Collapsed;
            republishButton.IsEnabled = publishButton.IsEnabled;
            recoverButton.Visibility = row?.Release?.NeedsReconciliation == true ? Visibility.Visible : Visibility.Collapsed;
            recoverButton.IsEnabled = writable && hasProduction && namedDraft == null;
            detail.Text = row?.Details ?? "Select a saved revision or release.";
        }
        rows.SelectionChanged += (_, _) => UpdateSelection();
        rows.SelectedItem = timeline.FirstOrDefault(row => row.Release?.NeedsReconciliation == true)
            ?? timeline.FirstOrDefault();
        UpdateSelection();

        publishButton.Click += async (_, _) => await Run(() => publish(null, this));
        restoreButton.Click += async (_, _) =>
        {
            if (rows.SelectedItem is HistoryRow { Revision: { IsCurrent: false } selected })
                await Run(() => restore(selected, this));
        };
        republishButton.Click += async (_, _) =>
        {
            if (rows.SelectedItem is HistoryRow { Release: { CanRollback: true, IsCurrent: false } selected })
                await Run(() => publish(selected, this));
        };
        recoverButton.Click += async (_, _) =>
        {
            if (rows.SelectedItem is HistoryRow { Release: { NeedsReconciliation: true } selected })
                await Run(async () =>
                {
                    DialogService.Show(await reconcile(selected), "Publish status");
                    return true;
                });
        };

        async Task Run(Func<Task<bool>> action)
        {
            IsEnabled = false;
            try { if (await action()) DialogResult = true; }
            catch (Exception exception)
            {
                LogService.LogException("Library history action failed.", exception);
                DialogService.Show(exception.Message, "Library History");
            }
            finally { IsEnabled = true; }
        }
    }

    private sealed record HistoryRow(WorkingLibraryRevision Revision, WorkingRelease Release)
    {
        public DateTimeOffset Timestamp => DateTimeOffset.Parse(Revision?.SavedUtc ?? Release?.CompletedUtc ?? Release.CreatedUtc);
        public string Date => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string Event => Revision != null
            ? Revision.Note.StartsWith("Restore working copy from revision ", StringComparison.Ordinal) ? "Working restore" : "Working save"
            : Release.State switch
            {
                "Prepared" => "Publish interrupted",
                "Published" => Release.RollbackOf == null ? "Published" : "Republished",
                "Baseline" => "Imported baseline",
                "Conflict" => "Publish conflict",
                _ => "Publish failed"
            };
        public string Caption => Revision != null ? $"Revision {Revision.Commit}  |  {Revision.Note}" : Release.Version;
        public string Details => Revision != null
            ? $"{Caption}\nSaved {Date} by {Revision.Author}. {Revision.Status}."
            : string.Join("\n", new[] { Release.DisplayStatus, Release.Notes, Release.Error,
                Release.NeedsReconciliation ? "Check whether the attempt reached the production file." : null }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
    }

    private static Grid MakePanel()
    {
        var panel = new Grid { Margin = new Thickness(8) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(76) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        return panel;
    }

    private static TextBlock Message(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

    private static TextBox MakeDetails() => new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Margin = new Thickness(0, 6, 0, 6)
    };

    private static Button MakeButton(string text)
    {
        var button = new Button { Content = text, MinHeight = 28, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4) };
        button.SetResourceReference(StyleProperty, "Esri_Button");
        return button;
    }

    private static DataGrid MakeRows(System.Collections.IEnumerable items, params (string Label, string Property, double Width)[] columns)
    {
        var rows = new DataGrid
        {
            ItemsSource = items, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column
        };
        rows.SetResourceReference(StyleProperty, "Esri_DataGrid");
        foreach (var (label, property, width) in columns)
            rows.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(property), Width = new DataGridLength(width, DataGridLengthUnitType.Star) });
        return rows;
    }

    private static void AddPanelContents(Grid panel, FrameworkElement intro, DataGrid rows, TextBox details, params Button[] buttons)
    {
        panel.Children.Add(intro);
        Grid.SetRow(rows, 1);
        panel.Children.Add(rows);
        Grid.SetRow(details, 2);
        panel.Children.Add(details);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var button in buttons) actions.Children.Add(button);
        Grid.SetRow(actions, 3);
        panel.Children.Add(actions);
    }
}

internal sealed class ReleaseDetailsWindow : ProWindow
{
    public string ReleaseName => _name.Text;
    public string Notes => _notes.Text;
    private readonly TextBox _name = new();
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public ReleaseDetailsWindow(Window owner, string name, string explanation, string suggestedNotes = "")
    {
        Owner = owner; Title = "Administration - Prepare publication";
        AdministrationWindowPlacement.Attach(this, owner, 600, 380);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var grid = new Grid { Margin = new Thickness(12) };
        for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Add(UIElement element, int row) { Grid.SetRow(element, row); grid.Children.Add(element); }
        Add(new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) }, 0);
        Add(new Label { Content = "Release _name", Target = _name }, 1); _name.Text = name; Add(_name, 2);
        Add(new Label { Content = "Release _notes (editable summary)", Target = _notes }, 3); _notes.Text = suggestedNotes; Add(_notes, 4);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 5, 10, 5) };
        var review = new Button { Content = "Review changes", IsDefault = true, Padding = new Thickness(10, 5, 10, 5) };
        foreach (var button in new[] { cancel, review }) { button.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(button); }
        review.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(_name.Text)) DialogResult = true; else _name.Focus(); };
        Add(actions, 5); Content = grid; Loaded += (_, _) => _name.Focus();
    }
}
