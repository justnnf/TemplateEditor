using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TemplateEditor.Administration;

internal sealed class TemplateCompositionPreview : Control
{
	public static readonly DependencyProperty DraftProperty = DependencyProperty.Register(nameof(Draft), typeof(TemplateCompositionViewModel), typeof(TemplateCompositionPreview), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnDraftChanged));
	public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(TemplateCompositionPreview), new FrameworkPropertyMetadata(SystemColors.HighlightBrush, FrameworkPropertyMetadataOptions.AffectsRender));
	private readonly List<(Point Position, CapturedTemplatePart Part)> _labels = new();
	private readonly TemplatePreviewViewport _viewport = new();
	private Point _modelCenter;
	private double _fitScale = 1;
	private Point? _pressed;
	private Point _last;
	private bool _dragging;
	private CapturedTemplatePart _firstPart;
	private int _partCount = -1;
	private Point ScreenCenter => new(ActualWidth / 2, ActualHeight / 2);
	internal double Zoom => _viewport.Zoom;
	internal IReadOnlyList<Point> LabelPositions => _labels.Select(item => item.Position).ToArray();
	public TemplateCompositionViewModel Draft { get => (TemplateCompositionViewModel)GetValue(DraftProperty); set => SetValue(DraftProperty, value); }
	public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

	public TemplateCompositionPreview()
	{
		Focusable = true;
		ClipToBounds = true;
		SetResourceReference(BackgroundProperty, "Esri_ControlBackgroundBrush");
		SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
		SetResourceReference(BorderBrushProperty, "Esri_BorderBrush");
		SetResourceReference(AccentProperty, "Esri_TextCaptionActiveBrush");
		Loaded += (_, _) => { if (Draft != null) { Draft.PropertyChanged -= OnDraftUpdated; Draft.PropertyChanged += OnDraftUpdated; } };
		Unloaded += (_, _) => { if (Draft != null) Draft.PropertyChanged -= OnDraftUpdated; };
	}

	private static void OnDraftChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
	{
		var control = (TemplateCompositionPreview)sender;
		if (args.OldValue is TemplateCompositionViewModel previous) previous.PropertyChanged -= control.OnDraftUpdated;
		if (args.NewValue is TemplateCompositionViewModel next) next.PropertyChanged += control.OnDraftUpdated;
		control._firstPart = control.Draft?.Parts.FirstOrDefault(); control._partCount = control.Draft?.Parts.Count ?? 0;
		control._viewport.Fit();
	}
	private void OnDraftUpdated(object sender, PropertyChangedEventArgs args)
	{
		var first = Draft?.Parts.FirstOrDefault(); int count = Draft?.Parts.Count ?? 0;
		if (first != _firstPart || count != _partCount) { _viewport.Fit(); _firstPart = first; _partCount = count; }
		InvalidateVisual();
	}

	protected override void OnRender(DrawingContext drawing)
	{
		base.OnRender(drawing);
		Brush background = Background ?? SystemColors.WindowBrush;
		Brush foreground = Foreground ?? SystemColors.WindowTextBrush;
		drawing.DrawRectangle(background, new Pen(BorderBrush ?? SystemColors.ControlDarkBrush, 1), new Rect(RenderSize));
		_labels.Clear();
		if (Draft == null || ActualWidth < 40 || ActualHeight < 40) return;
		if (!Draft.Parts.Any(part => part.Coordinates.Count > 0))
		{
			drawing.DrawText(Text(Draft.IsEditing ? "Geometry follows the placement sketch." : "Capture selected features to preview the template.", foreground), new Point(16, 16));
			return;
		}
		if (Draft.IsFreeDraw)
			drawing.DrawText(Text("Source sample only. Draw new geometry when placing.", foreground), new Point(12, 10));
		var vertices = Draft.Parts.SelectMany(part => part.Coordinates).Append(Draft.OriginCoordinates).ToArray();
		if (vertices.Length == 0) return;
		double minX = vertices.Min(point => point[0]), maxX = vertices.Max(point => point[0]);
		double minY = vertices.Min(point => point[1]), maxY = vertices.Max(point => point[1]);
		_fitScale = Math.Max(0.01, Math.Min(Math.Max(20, ActualWidth - 80) / Math.Max(maxX - minX, 1), Math.Max(20, ActualHeight - 80) / Math.Max(maxY - minY, 1)));
		_modelCenter = new Point((minX + maxX) / 2, (minY + maxY) / 2);
		Point Project(double[] point) => _viewport.Project(new Point(point[0], point[1]), _modelCenter, ScreenCenter, _fitScale);
		foreach (CapturedTemplatePart part in Draft.Parts.Where(part => part.IsSpatial).OrderBy(part => part.GeometryKind == "Polygon" ? 0 : part.GeometryKind == "Line" ? 1 : 2))
		{
			Point[] points = part.Coordinates.Select(Project).ToArray();
			if (points.Length == 0) continue;
			bool selected = part == Draft.SelectedPart;
			var pen = new Pen(selected ? Accent : foreground, selected ? 3 : 1.5);
			if (part.GeometryKind == "Point") drawing.DrawEllipse(background, pen, points[0], 5, 5);
			else
			{
				var geometry = new StreamGeometry();
				using (StreamGeometryContext context = geometry.Open())
				{
					context.BeginFigure(points[0], part.GeometryKind == "Polygon", part.GeometryKind == "Polygon");
					context.PolyLineTo(points.Skip(1).ToArray(), true, false);
				}
				Brush fill = Accent.Clone();
				fill.Opacity = 0.12;
				drawing.DrawGeometry(part.GeometryKind == "Polygon" ? fill : null, pen, geometry);
			}
			Point label = part.GeometryKind == "Point" ? points[0] : Project(part.Anchor);
			_labels.Add((label, part));
		}
		// Reserve separate screen cells for nearby labels, not only exactly coincident ones.
		var anchors = _labels.OrderBy(item => item.Part.Order).ToArray(); _labels.Clear();
		var occupied = new HashSet<(int X, int Y)>();
		Point gridOrigin = ScreenCenter + _viewport.Pan;
		foreach (var item in anchors)
		{
			if (!new Rect(RenderSize).Contains(item.Position)) continue;
			int x = (int)Math.Round((item.Position.X - gridOrigin.X) / 30), y = (int)Math.Round((item.Position.Y - gridOrigin.Y) / 30);
			Point? free = null;
			for (int radius = 0; radius <= 24 && free == null; radius++)
				for (int dx = -radius; dx <= radius && free == null; dx++)
					for (int dy = -radius; dy <= radius; dy++)
					{
						if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius) continue;
						var cell = (X: x + dx, Y: y + dy); Point candidate = gridOrigin + new Vector(cell.X * 30, cell.Y * 30);
						if (candidate.X < 15 || candidate.Y < 15 || candidate.X > ActualWidth - 15 || candidate.Y > ActualHeight - 15 || occupied.Contains(cell)) continue;
						occupied.Add(cell); free = candidate; break;
					}
			if (free.HasValue) _labels.Add((free.Value, item.Part));
		}
		var selectedAnchor = anchors.FirstOrDefault(item => item.Part == Draft.SelectedPart);
		if (selectedAnchor.Part != null && new Rect(RenderSize).Contains(selectedAnchor.Position) && _labels.Count > 0 && !_labels.Any(item => item.Part == selectedAnchor.Part))
		{
			int replace = _labels.Count - 1; _labels[replace] = (_labels[replace].Position, selectedAnchor.Part);
		}
		foreach (var label in _labels.OrderBy(item => item.Part == Draft.SelectedPart ? 1 : 0))
		{
			var anchor = anchors.First(item => item.Part == label.Part).Position;
			bool selected = label.Part == Draft.SelectedPart;
			var leader = (selected ? Accent : foreground).Clone(); leader.Opacity = selected ? 0.9 : 0.35;
			drawing.DrawLine(new Pen(leader, 1), anchor, label.Position);
			drawing.DrawEllipse(background, new Pen(selected ? Accent : foreground, selected ? 3 : 1), label.Position, 12, 12);
			if (selected) { var tint = Accent.Clone(); tint.Opacity = 0.22; drawing.DrawEllipse(tint, null, label.Position, 12, 12); }
			var text = Text(label.Part.Order.ToString(CultureInfo.InvariantCulture), foreground); if (selected) text.SetFontWeight(FontWeights.SemiBold);
			drawing.DrawText(text, label.Position - new Vector(text.Width / 2, text.Height / 2));
		}
		if (!Draft.IsFreeDraw)
		{
		Point origin = Project(Draft.OriginCoordinates);
		var originPen = new Pen(Accent, 2);
		drawing.DrawLine(originPen, origin - new Vector(9, 0), origin + new Vector(9, 0));
		drawing.DrawLine(originPen, origin - new Vector(0, 9), origin + new Vector(0, 9));
		}
		if (_labels.Count < anchors.Count(item => new Rect(RenderSize).Contains(item.Position))) drawing.DrawText(Text("Select a part in the list and use Zoom to Selected for more detail.", foreground), new Point(8, 8));
	}
	public void FitAll() { _viewport.Fit(); InvalidateVisual(); }
	public void ZoomBy(double factor) { _viewport.ZoomAt(ScreenCenter, ScreenCenter, factor); InvalidateVisual(); }
	public void FocusSelected()
	{
		var part = Draft?.SelectedPart; if (part == null || part.Coordinates.Count == 0) return;
		double zoom = part.Coordinates.Count == 1 ? Math.Max(_viewport.Zoom, 4) : Math.Min(Math.Max(20, ActualWidth - 100) / Math.Max(0.25, part.Coordinates.Max(point => point[0]) - part.Coordinates.Min(point => point[0])), Math.Max(20, ActualHeight - 100) / Math.Max(0.25, part.Coordinates.Max(point => point[1]) - part.Coordinates.Min(point => point[1]))) / _fitScale;
		Point center = new((part.Coordinates.Min(point => point[0]) + part.Coordinates.Max(point => point[0])) / 2, (part.Coordinates.Min(point => point[1]) + part.Coordinates.Max(point => point[1])) / 2);
		_viewport.Focus(center, _modelCenter, _fitScale, zoom); InvalidateVisual();
	}

	private FormattedText Text(string text, Brush brush) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

	protected override void OnMouseLeftButtonDown(MouseButtonEventArgs args)
	{
		base.OnMouseLeftButtonDown(args);
		Focus();
		_pressed = _last = args.GetPosition(this); _dragging = false; CaptureMouse(); args.Handled = true;
	}
	protected override void OnMouseMove(MouseEventArgs args)
	{
		base.OnMouseMove(args); var point = args.GetPosition(this);
		if (_pressed.HasValue)
		{
			if ((point - _pressed.Value).Length > SystemParameters.MinimumHorizontalDragDistance) _dragging = true;
			if (_dragging) { _viewport.Move(point - _last); Cursor = Cursors.SizeAll; InvalidateVisual(); }
			_last = point; args.Handled = true;
		}
		else
		{
			var closest = _labels.OrderBy(item => (item.Position - point).Length).FirstOrDefault();
			ToolTip = closest.Part != null && (closest.Position - point).Length < 16 ? closest.Part.Order + ": " + closest.Part.Label : "Scroll to zoom. Drag to pan. Home fits all; F zooms to the selected part. Control and arrow keys pan.";
		}
	}
	protected override void OnMouseLeftButtonUp(MouseButtonEventArgs args)
	{
		base.OnMouseLeftButtonUp(args);
		if (!_pressed.HasValue) return;
		if (!_dragging)
		{
			var point = args.GetPosition(this); var closest = _labels.OrderBy(item => (item.Position - point).Length).FirstOrDefault();
			if (closest.Part != null && (closest.Position - point).Length <= 16) Draft.SelectedPart = closest.Part;
		}
		ReleaseMouseCapture(); args.Handled = true;
	}
	protected override void OnLostMouseCapture(MouseEventArgs args) { base.OnLostMouseCapture(args); _pressed = null; _dragging = false; Cursor = Cursors.Arrow; }
	protected override void OnMouseWheel(MouseWheelEventArgs args)
	{
		base.OnMouseWheel(args); _viewport.ZoomAt(args.GetPosition(this), ScreenCenter, Math.Pow(1.2, args.Delta / 120d)); InvalidateVisual(); args.Handled = true;
	}

	protected override void OnKeyDown(KeyEventArgs args)
	{
		base.OnKeyDown(args);
		if (Draft == null || Draft.Parts.Count == 0) return;
		if (args.Key == Key.Home) { FitAll(); args.Handled = true; return; }
		if (args.Key == Key.F) { FocusSelected(); args.Handled = true; return; }
		if (args.Key is Key.Add or Key.OemPlus) { ZoomBy(1.25); args.Handled = true; return; }
		if (args.Key is Key.Subtract or Key.OemMinus) { ZoomBy(0.8); args.Handled = true; return; }
		if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && args.Key is Key.Left or Key.Right or Key.Up or Key.Down)
		{
			_viewport.Move(new Vector(args.Key == Key.Left ? 40 : args.Key == Key.Right ? -40 : 0, args.Key == Key.Up ? 40 : args.Key == Key.Down ? -40 : 0)); InvalidateVisual(); args.Handled = true; return;
		}
		int index = Draft.Parts.IndexOf(Draft.SelectedPart);
		if (args.Key is Key.Left or Key.Up) { Draft.SelectedPart = Draft.Parts[Math.Max(0, index - 1)]; args.Handled = true; }
		if (args.Key is Key.Right or Key.Down) { Draft.SelectedPart = Draft.Parts[Math.Min(Draft.Parts.Count - 1, index + 1)]; args.Handled = true; }
		if (args.Key == Key.Enter) { Draft.SetOrigin(Draft.SelectedPart); args.Handled = true; }
	}
}
