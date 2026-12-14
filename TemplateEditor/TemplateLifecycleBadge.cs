using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TemplateEditor;

/// <summary>Separate lifecycle identity from the placement silhouette. Text remains accessible in both themes.</summary>
public sealed class TemplateLifecycleBadge : UserControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(nameof(Status), typeof(string), typeof(TemplateLifecycleBadge), new PropertyMetadata(null, Changed));
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    private readonly Border _border;
    private readonly TextBlock _label;
    private readonly Path _symbol;
    public TemplateLifecycleBadge()
    {
        Focusable = false; IsTabStop = false;
        SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
        _label = new TextBlock { FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        _symbol = new Path { Width = 11, Height = 11, Stretch = Stretch.Uniform, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(_symbol); row.Children.Add(_label);
        _border = new Border { Child = row, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(5, 2, 6, 2) };
        Content = _border; Update();
    }
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((TemplateLifecycleBadge)sender).Update();
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args); if (args.Property == ForegroundProperty && _border != null) Update();
    }
    private void Update()
    {
        if (_border == null) return;
        Visibility = string.IsNullOrEmpty(Status) ? Visibility.Collapsed : Visibility.Visible;
        _label.Text = Status ?? ""; AutomationProperties.SetName(this, (Status ?? "") + " template status");
        bool dark = Foreground is SolidColorBrush text && text.Color.R + text.Color.G + text.Color.B > 384;
        Color color = (Color)ColorConverter.ConvertFromString(Status switch { "Active" or "Published" => dark ? "#8BC69A" : "#287840", "Working" => dark ? "#73BBEB" : "#146CA1", "Obsolete" => dark ? "#E8BA72" : "#8A5700", _ => dark ? "#BBBBBB" : "#616161" });
        Brush accent = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(color);
        _border.BorderBrush = accent;
        _border.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush : new SolidColorBrush(Color.FromArgb(22, color.R, color.G, color.B));
        _symbol.Stroke = accent;
        _symbol.Data = Geometry.Parse(Status switch { "Active" or "Published" => "M 1,6 L 4,9 L 10,2", "Working" => "M 1,10 L 3,7 L 8,2 L 10,4 L 5,9 Z M 7,3 L 9,5", "Obsolete" => "M 5,0 L 11,10 L 0,10 Z M 5,3 L 5,6 M 5,8 L 5,8.5", "Retired" => "M 1,4 L 10,4 L 10,10 L 1,10 Z M 0,1 L 11,1 L 11,4 L 0,4 Z M 4,6 L 7,6", _ => "M 5,1 L 5,7 M 5,9 L 5,10" });
    }
}
