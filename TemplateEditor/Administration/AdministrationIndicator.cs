using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TemplateEditor.Administration;

internal sealed class AdministrationIndicator : UserControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(nameof(Status), typeof(string), typeof(AdministrationIndicator), new PropertyMetadata("Working library", StatusChanged));
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    private readonly TextBlock _status;
    private readonly Image _icon;

    public AdministrationIndicator()
    {
        var row = new Grid { MinHeight = 20 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock { Text = "Admin", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
        var badge = new Border { Child = label, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Border.BorderBrushProperty, "Esri_TextCaptionActiveBrush"); row.Children.Add(badge);
        var state = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        _icon = new Image { Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_icon, Dock.Left); state.Children.Add(_icon);
        _status = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush"); state.Children.Add(_status);
        Grid.SetColumn(state, 1); row.Children.Add(state); Content = row;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        UpdateStatus();
    }
    private static void StatusChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) => ((AdministrationIndicator)target).UpdateStatus();
    private void UpdateStatus()
    {
        if (_status == null) return;
        string text = string.IsNullOrWhiteSpace(Status) ? "Working library" : Status;
        _status.Text = text;
		_icon.SetResourceReference(Image.SourceProperty, text switch { "Checked out" => "GeodatabaseBeingEdited16", "Read-only snapshot" => "GenericLockNoColor16", "Recovery retained" => "GenericHistory16", "Library unavailable" => "GenericWarning16", _ => "Geodatabase16" });
        ToolTip = "Administration edition - " + text + ". Open Working Library from the menu to manage checkout. Check-in and publishing are separate actions.";
        AutomationProperties.SetName(this, "Administration edition, " + text);
    }
}
