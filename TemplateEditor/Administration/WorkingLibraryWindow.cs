using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class WorkingLibrarySettingsControl : UserControl
{
    public WorkingLibrarySettingsControl(TemplateEditorSettings settings)
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Select a portable SQLite working library. Local snapshots support browsing; checkout enables administration. Leave this blank to use the existing automatic local library.", TextWrapping = TextWrapping.Wrap });
        var path = new TextBox { Text = settings.WorkingLibraryFilePath ?? "", Margin = new Thickness(0, 4, 0, 8) };
        panel.Children.Add(new Label { Content = "Working library _file", Target = path }); panel.Children.Add(path);
        AutomationProperties.SetName(path, "Working library file"); path.TextChanged += (_, _) => settings.WorkingLibraryFilePath = string.IsNullOrWhiteSpace(path.Text) ? null : path.Text.Trim();
        var actions = new WrapPanel();
        Button Add(string text) { var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 5, 10, 5) }; button.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(button); return button; }
        Add("Browse...").Click += (_, _) => { var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Select working library", Filter = "SQLite library (*.sqlite;*.db)|*.sqlite;*.db", CheckFileExists = true }; if (dialog.ShowDialog(Window.GetWindow(this)) == true) path.Text = dialog.FileName; };
        Add("Use automatic local library").Click += (_, _) => path.Text = "";
        panel.Children.Add(actions);
        panel.Children.Add(new TextBlock { Text = "Save Settings, then open Templates > Working Library to check out, resume, refresh, check in, or save a library copy. To create a new portable library, use Save library copy or Import JSON there.\n\nThe production JSON destination is separate, in General. Check-in saves the shared database; Publish explicitly updates production. Selecting or copying a library never publishes it.", TextWrapping = TextWrapping.Wrap });
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

internal sealed class WorkingLibraryWindow : ProWindow
{
    public WorkingLibraryWindow(Window owner, string paths, Func<Task<string>> status, Func<string, Task> execute, Func<string, bool> canExecute = null)
    {
        Owner = owner; Title = "Administration - Working Library";
        AdministrationWindowPlacement.Attach(this, owner, 760, 480);
        SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var master = new TextBlock { Text = paths.Split('\n')[0], TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = paths.Split('\n')[0], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        heading.Children.Add(master);
        var details = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, MinHeight = 44, Text = "Loading library status..." };
        AutomationProperties.SetName(details, "Checkout and recovery status"); heading.Children.Add(details);
        var locations = new TextBox { Text = paths, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetName(locations, "Working and production library locations");
        var locationDetails = new Expander { Header = "Library locations", Content = locations, Margin = new Thickness(0, 4, 0, 0) };
        locationDetails.SetResourceReference(StyleProperty, "Esri_ExpanderBorderless"); heading.Children.Add(locationDetails);
        var body = new StackPanel(); body.Children.Add(heading);
        var actions = new StackPanel();
        body.Children.Add(actions);
        var actionScroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(actionScroll);
        var closeRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var commands = new System.Collections.Generic.List<(Button Button, string Command)>();
        var sections = new System.Collections.Generic.List<System.Windows.Controls.Primitives.UniformGrid>();
        double collapsedHeight = 0, expandedHeight = 0;
        int layoutRequest = 0;
        void UpdateActions() { foreach (var item in commands) { try { item.Button.IsEnabled = canExecute?.Invoke(item.Command) ?? true; } catch { item.Button.IsEnabled = false; } } }
        void Reflow()
        {
            double width = actionScroll.ActualWidth > 0 ? actionScroll.ActualWidth : Width - 24;
            foreach (var section in sections) section.Columns = width < 700 ? 2 : 4;
        }
        async Task Run(string command)
        {
            if (!actions.IsEnabled) return;
            actions.IsEnabled = false; closeRow.IsEnabled = false;
            try { if (command != null) await execute(command); details.Text = await status(); }
            catch (Exception exception) { details.Text = exception.Message + "\n\nLocal checkout data is retained after failures. Use Resume checkout or Save recovery and release as appropriate."; }
            finally { actions.IsEnabled = true; closeRow.IsEnabled = true; UpdateActions(); FitContent(); }
        }
        Button CreateButton(string label, string name, string icon, string tip)
        {
            var image = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) }; image.SetResourceReference(Image.SourceProperty, icon);
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(image); content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = content, Height = 32, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 8, 8), ToolTip = tip, VerticalContentAlignment = VerticalAlignment.Center };
            button.SetResourceReference(StyleProperty, "Esri_Button"); AutomationProperties.SetName(button, name); ToolTipService.SetShowOnDisabled(button, true); return button;
        }
        void Section(string title, string explanation, params (string Label, string Name, string Command, string Icon, string Tip)[] items)
        {
            var content = new StackPanel { Margin = new Thickness(8, 4, 0, 0) };
            if (explanation != null)
            {
                var hint = new TextBlock { Text = explanation, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 8) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush"); content.Children.Add(hint);
            }
            var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 }; sections.Add(row); content.Children.Add(row);
            foreach (var item in items)
            {
                var button = CreateButton(item.Label, item.Name, item.Icon, item.Tip); button.Click += async (_, _) => await Run(item.Command); row.Children.Add(button); commands.Add((button, item.Command));
            }
            var section = new StackPanel();
            section.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 4) }); section.Children.Add(content);
            var group = new Border { Child = section, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(4, 8, 0, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) };
            group.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush"); actions.Children.Add(group);
        }
        Section("Checkout", null,
            ("Check out", "Check out", "checkout", "GeodatabaseBeingEdited16", "Retrieve the latest shared library and check it out for local editing."),
            ("Resume checkout", "Resume checkout", "resume", "GenericHistory16", "Resume a retained local checkout if the shared baseline is unchanged."),
            ("Check in", "Check in", "checkin", "GenericSave16", "Save local revisions and release history to the shared library. This does not publish production JSON."),
            ("Refresh snapshot", "Refresh snapshot", "refresh", "GenericRefresh16", "Retrieve the latest shared library for read-only browsing."));
        Section("Library files", null,
            ("Save library copy...", "Save library copy...", "copy", "EditCopy16", "Save a new portable copy containing all templates and history."),
            ("Import JSON...", "Import JSON...", "import", "GenericImport16", "Create a new working library from a JSON config and its retirement archives."));
        Section("Recovery", "Preserve a separate recovery copy before releasing a retained checkout.",
            ("Save and release...", "Save recovery and release...", "recover", "GenericSaveAs16", "Save a recovery copy and release the checkout. Local edits are preserved in the new file."));
        var refresh = CreateButton("Refresh status", "Refresh status", "GenericRefresh16", "Check checkout availability without changing the local snapshot.");
        refresh.Width = 140; refresh.Margin = new Thickness(0, 0, 8, 0); refresh.Click += async (_, _) => await Run(null);
        var close = CreateButton("Close", "Close", "GenericCancel16", "Close this window."); close.Width = 140; close.Margin = new Thickness(); close.IsCancel = true;
        closeRow.Children.Add(refresh); closeRow.Children.Add(close); Grid.SetRow(closeRow, 1); root.Children.Add(closeRow);
        void FitContent(double? preferredHeight = null, bool resetScroll = false)
        {
            int request = ++layoutRequest;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (request != layoutRequest || WindowState != WindowState.Normal) return;
                // Wait for the expander and status text to finish their layout before
                // measuring. The old expanded extent must not drive collapsed sizing.
                root.UpdateLayout(); Reflow(); actionScroll.UpdateLayout();
                double currentHeight = double.IsFinite(Height) ? Height : 480;
                double width = Math.Max(1, actionScroll.ActualWidth - SystemParameters.VerticalScrollBarWidth);
                body.Measure(new Size(width, double.PositiveInfinity));
                double chrome = ActualHeight > 0 ? Math.Max(0, ActualHeight - root.ActualHeight) : root.Margin.Top + root.Margin.Bottom;
                double target = Math.Ceiling(body.DesiredSize.Height + closeRow.DesiredSize.Height + chrome) + 2;
                double limit = double.IsFinite(MaxHeight) ? MaxHeight : SystemParameters.WorkArea.Height;
                Height = Math.Min(limit, Math.Max(preferredHeight ?? currentHeight, target));
                if (locationDetails.IsExpanded) expandedHeight = Height;
                var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
                var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
                double screenTop = transform.Transform(new Point(screen.Left, screen.Top)).Y;
                double screenBottom = transform.Transform(new Point(screen.Right, screen.Bottom)).Y;
                if (double.IsFinite(Top)) Top = Math.Max(screenTop, Math.Min(Top, screenBottom - Height));
                if (resetScroll) actionScroll.ScrollToHome();
                actionScroll.InvalidateMeasure();
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        locationDetails.Expanded += (_, _) =>
        {
            collapsedHeight = double.IsFinite(Height) ? Height : 480;
            FitContent(resetScroll: true);
        };
        locationDetails.Collapsed += (_, _) =>
        {
            // Preserve a manual resize, but never shrink below the space required
            // by the current status and controls. Status can change during checkout.
            bool autoSized = collapsedHeight > 0 && Math.Abs(Height - expandedHeight) < 1;
            FitContent(autoSized ? collapsedHeight : null, resetScroll: true);
        };
        Content = root; UpdateActions(); actionScroll.SizeChanged += (_, _) => Reflow(); Loaded += async (_, _) => { Reflow(); await Run(null); };
        // Async file transfers must finish before the operation window is closed.
        Closing += (_, args) => { if (!actions.IsEnabled) args.Cancel = true; };
    }
}
