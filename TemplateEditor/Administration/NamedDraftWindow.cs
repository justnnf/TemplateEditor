using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using ProWindow = ArcGIS.Desktop.Framework.Controls.ProWindow;

namespace TemplateEditor.Administration;

internal sealed class NamedDraftWindow : ProWindow
{
    public NamedDraftWindow(Window owner, NamedDraftWorkspace workspace, Func<Window, bool, Task<string>> checkIn, Action refreshLibrary)
    {
        Owner = owner;
        Title = "Administration - Named Drafts";
        AdministrationWindowPlacement.Attach(this, owner, 740, 480);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush");
        SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var root = new DockPanel { Margin = new Thickness(12) };
        var intro = new TextBlock { Text = "Drafts are saved on this computer. Open a draft to edit templates or resume later. Check in to review and send changes to the shared working library.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(intro, Dock.Top);
        root.Children.Add(intro);
        var active = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(active, Dock.Top);
        root.Children.Add(active);
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var createRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        footer.Children.Add(createRow);
        var create = Button("Create and open draft");
        DockPanel.SetDock(create, Dock.Right);
        createRow.Children.Add(create);
        var name = new TextBox { MaxLength = 80, Margin = new Thickness(4), VerticalContentAlignment = VerticalAlignment.Center };
        createRow.Children.Add(new Label { Content = "New draft _name", Target = name, VerticalAlignment = VerticalAlignment.Center });
        createRow.Children.Add(name);
        var keep = new CheckBox { Content = "Keep the draft open after check-in", IsChecked = true, Margin = new Thickness(4, 6, 0, 0) };
        footer.Children.Add(keep);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        footer.Children.Add(actions);
        var open = Button("Open draft");
        var remove = Button("Remove draft...");
        remove.ToolTip = "Remove the selected draft from this computer. Close it first if it is open.";
        ToolTipService.SetShowOnDisabled(remove, true);
        var pause = Button("Keep draft and return to shared");
        var review = Button("Review check-in...");
        var close = Button("Close");
        close.IsCancel = true;
        foreach (Button button in new[] { open, remove, pause, review, close }) actions.Children.Add(button);
        var drafts = Grid();
        AutomationProperties.SetName(drafts, "Named drafts on this computer");
        drafts.Columns.Add(new DataGridTextColumn { Header = "Draft", Binding = new Binding(nameof(NamedDraft.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        drafts.Columns.Add(new DataGridTextColumn { Header = "Shared revision", Binding = new Binding(nameof(NamedDraft.BaseCommit)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        drafts.Columns.Add(new DataGridTextColumn { Header = "Last synced", Binding = new Binding(nameof(NamedDraft.Updated)), Width = new DataGridLength(1.25, DataGridLengthUnitType.Star) });
        root.Children.Add(drafts);
        Content = root;

        bool busy = false;
        void UpdateActions()
        {
            bool hasCheckout = workspace.HasCheckout;
            active.Text = workspace.Active != null ? "Open draft  |  " + workspace.Active.Name : hasCheckout
                ? "Shared checkout retained. Check it in from Working Library or move its saved edits into a named draft."
                : "Viewing shared working library";
            active.TextWrapping = TextWrapping.Wrap;
            create.Content = hasCheckout ? "Convert checkout to draft..." : "Create and open draft";
            create.IsEnabled = !busy && !string.IsNullOrWhiteSpace(name.Text);
            bool closedDraftSelected = !busy && drafts.SelectedItem is NamedDraft selected && selected.Id != workspace.Active?.Id;
            open.IsEnabled = closedDraftSelected && !hasCheckout;
            remove.IsEnabled = closedDraftSelected;
            pause.IsEnabled = review.IsEnabled = keep.IsEnabled = !busy && workspace.Active != null;
            close.IsEnabled = !busy;
        }
        async Task Run(Func<Task<string>> action)
        {
            if (busy) return;
            busy = true;
            status.Text = "Working...";
            UpdateActions();
            try
            {
                status.Text = await action();
                refreshLibrary();
                var selected = (drafts.SelectedItem as NamedDraft)?.Id;
                var items = await Task.Run(workspace.List);
                drafts.ItemsSource = items;
                drafts.SelectedItem = items.FirstOrDefault(item => item.Id == (workspace.Active?.Id ?? selected));
            }
            catch (Exception exception)
            {
                LogService.LogException("Named draft action failed.", exception);
                status.Text = exception.Message;
            }
            finally { busy = false; UpdateActions(); }
        }
        name.TextChanged += (_, _) => UpdateActions();
        drafts.SelectionChanged += (_, _) => UpdateActions();
        create.Click += async (_, _) =>
        {
            string input = name.Text;
            bool fromCheckout = workspace.HasCheckout;
            if (fromCheckout && DialogService.Show($"Move your saved checkout edits into '{input.Trim()}'? This releases the shared checkout and opens the named draft. Check in from Named Drafts when you are ready to share the edits.",
                "Convert shared checkout", new DialogButtonChoice("Cancel", MessageBoxResult.Cancel, isPrimary: true, isCancel: true),
                new DialogButtonChoice("Create draft", MessageBoxResult.Yes)) != MessageBoxResult.Yes) return;
            await Run(async () =>
            {
                await Task.Run(() => workspace.Create(input, fromCheckout));
                name.Clear();
                return fromCheckout ? "Draft opened with your saved checkout edits. The shared checkout was released." : "Draft opened. Edit templates from the library.";
            });
        };
        open.Click += async (_, _) =>
        {
            if (drafts.SelectedItem is NamedDraft selected)
                await Run(async () => { await Task.Run(() => workspace.Open(selected.Id)); return "Draft opened. Edit templates from the library."; });
        };
        remove.Click += async (_, _) =>
        {
            if (busy || drafts.SelectedItem is not NamedDraft selected || selected.Id == workspace.Active?.Id) return;
            var choice = DialogService.Show($"Remove '{selected.Name}' from this computer? Any edits that haven't been checked in will be discarded. Shared saves and published releases stay available.",
                "Remove named draft", new DialogButtonChoice("Cancel", MessageBoxResult.Cancel, isPrimary: true, isCancel: true),
                new DialogButtonChoice("Remove draft", MessageBoxResult.Yes));
            if (choice != MessageBoxResult.Yes) return;
            await Run(async () => await Task.Run(() => workspace.Remove(selected))
                ? $"Draft '{selected.Name}' removed."
                : $"Draft '{selected.Name}' was removed from the list. Some local files could not be deleted. See the Template Editor log.");
        };
        pause.Click += async (_, _) => await Run(() => { workspace.Dispose(); return Task.FromResult("Draft kept for later."); });
        review.Click += async (_, _) =>
        {
            bool keepEditing = keep.IsChecked == true;
            await Run(() => checkIn(this, keepEditing));
        };
        Closing += (_, args) => { if (busy) args.Cancel = true; };
        Loaded += async (_, _) => await Run(() => Task.FromResult(""));
        UpdateActions();
    }

    internal static Button Button(string label)
    {
        var button = new Button { Content = label, MinHeight = 30, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(4) };
        button.SetResourceReference(StyleProperty, "Esri_Button");
        return button;
    }
    internal static DataGrid Grid()
    {
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
            CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
        grid.SetResourceReference(StyleProperty, "Esri_DataGrid");
        return grid;
    }
}

internal sealed class DraftConflictWindow : ProWindow
{
    public Dictionary<string, DraftResolution> Choices { get; } = new();

    public DraftConflictWindow(Window owner, IReadOnlyList<DraftConflict> conflicts)
    {
        Owner = owner;
        Title = "Administration - Resolve Draft Conflicts";
        AdministrationWindowPlacement.Attach(this, owner, 900, 590);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush");
        SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var root = new System.Windows.Controls.Grid { Margin = new Thickness(12) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(2, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        void Add(UIElement element, int row) { System.Windows.Controls.Grid.SetRow(element, row); root.Children.Add(element); }
        Add(new TextBlock { Text = "Both copies changed these templates. Compare the original, shared and draft values, then choose which copy to keep for each template.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) }, 0);
        var rows = NamedDraftWindow.Grid();
        rows.Columns.Add(new DataGridTextColumn { Header = "Template", Binding = new Binding(nameof(DraftConflict.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        rows.Columns.Add(new DataGridTextColumn { Header = "Kind", Binding = new Binding(nameof(DraftConflict.Kind)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var resolution = new DataGridTextColumn { Header = "Keep", Width = new DataGridLength(1, DataGridLengthUnitType.Star) };
        rows.Columns.Add(resolution);
        // Populate view rows separately so the resolution label can refresh without moving selection.
        var display = conflicts.Select(item => new ChoiceRow(item)).ToArray();
        rows.ItemsSource = display;
        resolution.Binding = new Binding(nameof(ChoiceRow.Resolution));
        Add(rows, 1);

        var comparison = new System.Windows.Controls.Grid { Margin = new Thickness(0, 8, 0, 4) };
        TextBox Column(string caption)
        {
            int index = comparison.ColumnDefinitions.Count;
            comparison.ColumnDefinitions.Add(new ColumnDefinition());
            var panel = new DockPanel { Margin = new Thickness(0, 0, 6, 0) };
            var label = new TextBlock { Text = caption, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(label, Dock.Top);
            panel.Children.Add(label);
            var text = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(text, caption);
            panel.Children.Add(text);
            System.Windows.Controls.Grid.SetColumn(panel, index);
            comparison.Children.Add(panel);
            return text;
        }
        var original = Column("Original save");
        var shared = Column("Shared copy");
        var draft = Column("Your draft");
        Add(comparison, 2);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var chooseShared = NamedDraftWindow.Button("Keep shared copy");
        var chooseDraft = NamedDraftWindow.Button("Use draft copy");
        var cancel = NamedDraftWindow.Button("Cancel");
        cancel.IsCancel = true;
        var accept = NamedDraftWindow.Button("Review merged changes...");
        foreach (Button button in new[] { chooseShared, chooseDraft, cancel, accept }) footer.Children.Add(button);
        Add(footer, 3);
        void Select(DraftResolution choice)
        {
            if (rows.SelectedItem is not ChoiceRow selected) return;
            Choices[selected.Item.Id] = choice;
            selected.Set(choice);
            accept.IsEnabled = Choices.Count == conflicts.Count;
            int next = Array.FindIndex(display, item => !Choices.ContainsKey(item.Item.Id));
            if (next >= 0) { rows.SelectedIndex = next; rows.ScrollIntoView(rows.SelectedItem); }
        }
        rows.SelectionChanged += (_, _) =>
        {
            var selected = (rows.SelectedItem as ChoiceRow)?.Item;
            original.Text = selected?.Baseline ?? "";
            shared.Text = selected?.Shared ?? "";
            draft.Text = selected?.Draft ?? "";
            chooseShared.IsEnabled = chooseDraft.IsEnabled = selected != null;
        };
        rows.SelectedIndex = 0;
        accept.IsEnabled = false;
        chooseShared.Click += (_, _) => Select(DraftResolution.Shared);
        chooseDraft.Click += (_, _) => Select(DraftResolution.Draft);
        accept.Click += (_, _) => DialogResult = true;
        Content = root;
    }

    private sealed class ChoiceRow : System.ComponentModel.INotifyPropertyChanged
    {
        public DraftConflict Item { get; }
        public string Name => Item.Name;
        public string Kind => Item.Kind;
        public string Resolution { get; private set; } = "Choose a copy";
        public ChoiceRow(DraftConflict item) => Item = item;
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        public void Set(DraftResolution resolution)
        {
            Resolution = resolution == DraftResolution.Shared ? "Shared" : "Draft";
            PropertyChanged?.Invoke(this, new(nameof(Resolution)));
        }
    }
}
