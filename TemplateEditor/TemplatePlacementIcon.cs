using System;
using System.Windows;
using System.Windows.Media;

namespace TemplateEditor;

/// <summary>Theme-aware vector silhouettes; record membership is independent of geometry.</summary>
public sealed class TemplatePlacementIcon : FrameworkElement
{
    public static readonly DependencyProperty ContentsProperty = DependencyProperty.Register(nameof(Contents), typeof(TemplatePlacementContents), typeof(TemplatePlacementIcon), new FrameworkPropertyMetadata(TemplatePlacementContents.Unknown, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsGroupProperty = DependencyProperty.Register(nameof(IsGroup), typeof(bool), typeof(TemplatePlacementIcon), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GeometryBrushProperty = DependencyProperty.Register(nameof(GeometryBrush), typeof(Brush), typeof(TemplatePlacementIcon), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty DetailBrushProperty = DependencyProperty.Register(nameof(DetailBrush), typeof(Brush), typeof(TemplatePlacementIcon), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public TemplatePlacementContents Contents { get => (TemplatePlacementContents)GetValue(ContentsProperty); set => SetValue(ContentsProperty, value); }
    public bool IsGroup { get => (bool)GetValue(IsGroupProperty); set => SetValue(IsGroupProperty, value); }
    public Brush GeometryBrush { get => (Brush)GetValue(GeometryBrushProperty); set => SetValue(GeometryBrushProperty, value); }
    public Brush DetailBrush { get => (Brush)GetValue(DetailBrushProperty); set => SetValue(DetailBrushProperty, value); }
    public TemplatePlacementIcon()
    {
        IsHitTestVisible = false;
        SetResourceReference(GeometryBrushProperty, "Esri_TextCaptionActiveBrush");
        SetResourceReference(DetailBrushProperty, "Esri_TextControlBrush");
        SnapsToDevicePixels = true;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double size = Math.Min(ActualWidth, ActualHeight); if (size <= 0) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(size / 24, size / 24));
        var detail = new Pen(DetailBrush, 0.9); var geometry = new Pen(GeometryBrush, 1.6);
        if (IsGroup) dc.DrawRoundedRectangle(null, detail, new Rect(1.5, 1.5, 19, 19), 1.4, 1.4);
        var spatial = Contents & (TemplatePlacementContents.Points | TemplatePlacementContents.Lines | TemplatePlacementContents.Polygons);
        int count = (spatial.HasFlag(TemplatePlacementContents.Points) ? 1 : 0) + (spatial.HasFlag(TemplatePlacementContents.Lines) ? 1 : 0) + (spatial.HasFlag(TemplatePlacementContents.Polygons) ? 1 : 0);
        void Shape(TemplatePlacementContents type, double x, double y, double scale)
        {
            dc.PushTransform(new TranslateTransform(x, y)); dc.PushTransform(new ScaleTransform(scale, scale));
            if (type == TemplatePlacementContents.Points) { dc.DrawEllipse(GeometryBrush, null, new Point(4, 4), 2, 2); dc.DrawEllipse(GeometryBrush, null, new Point(11, 11), 2, 2); }
            else
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    if (type == TemplatePlacementContents.Lines) { ctx.BeginFigure(new Point(1, 12), false, false); ctx.PolyLineTo(new[] { new Point(5, 4), new Point(10, 9), new Point(14, 1) }, true, false); }
                    else { ctx.BeginFigure(new Point(2, 12), false, true); ctx.PolyLineTo(new[] { new Point(4, 2), new Point(14, 4), new Point(12, 14) }, true, false); }
                }
                dc.DrawGeometry(null, geometry, path);
            }
            dc.Pop(); dc.Pop();
        }
        if (count == 1) Shape(spatial, 4, 4, 1.05);
        else
        {
            int index = 0;
            foreach (var type in new[] { TemplatePlacementContents.Points, TemplatePlacementContents.Lines, TemplatePlacementContents.Polygons })
                if (spatial.HasFlag(type)) { Shape(type, index == 1 ? 10 : 2, index == 2 || count == 2 && index == 1 ? 10 : 2, 0.65); index++; }
        }
        if (Contents.HasFlag(TemplatePlacementContents.Records))
        {
            double x = count > 0 ? 14 : 5, y = count > 0 ? 15 : 6;
            // Opaque backing keeps the grid legible over a spatial silhouette.
            var background = TryFindResource("Esri_DockPaneClientAreaBackgroundBrush") as Brush ?? Brushes.Transparent;
            dc.DrawRectangle(background, detail, new Rect(x, y, 9, 7.5));
            for (int row = 1; row <= 2; row++) dc.DrawLine(detail, new Point(x, y + row * 2.5), new Point(x + 9, y + row * 2.5));
            dc.DrawLine(detail, new Point(x + 3, y), new Point(x + 3, y + 7.5));
        }
        if (Contents.HasFlag(TemplatePlacementContents.Unknown) || Contents == TemplatePlacementContents.None)
            for (int index = 0; index < 3; index++) dc.DrawEllipse(DetailBrush, null, new Point(6 + index * 4, 12), 0.8, 0.8);
        dc.Pop(); dc.Pop();
    }
}
