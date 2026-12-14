using System.Windows;
using System.Windows.Controls;

namespace TemplateEditor;

/// <summary>Bind an Esri resource key while retaining native light/dark theme updates.</summary>
public sealed class TemplateResourceImage : Image
{
    public static readonly DependencyProperty ResourceKeyProperty = DependencyProperty.Register(nameof(ResourceKey), typeof(string), typeof(TemplateResourceImage), new PropertyMetadata(null, Changed));
    public string ResourceKey { get => (string)GetValue(ResourceKeyProperty); set => SetValue(ResourceKeyProperty, value); }
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var image = (TemplateResourceImage)sender;
        if (args.NewValue is string key && key.Length > 0) image.SetResourceReference(SourceProperty, key);
        else image.ClearValue(SourceProperty);
    }
}
