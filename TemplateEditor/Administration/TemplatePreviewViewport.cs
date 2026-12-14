using System;
using System.Windows;

namespace TemplateEditor.Administration;

// A screen-space camera. Navigation never changes the template's coordinates.
internal sealed class TemplatePreviewViewport
{
    public double Zoom { get; private set; } = 1;
    public Vector Pan { get; private set; }
    public void Fit() { Zoom = 1; Pan = new Vector(); }
    public void Move(Vector delta) => Pan += delta;
    public Point Project(Point world, Point modelCenter, Point screenCenter, double fitScale) => screenCenter + Pan + new Vector((world.X - modelCenter.X) * fitScale * Zoom, -(world.Y - modelCenter.Y) * fitScale * Zoom);
    public void ZoomAt(Point anchor, Point screenCenter, double factor)
    {
        double next = Math.Clamp(Zoom * factor, 0.25, 256), ratio = next / Zoom;
        Pan = (anchor - screenCenter) - ((anchor - screenCenter) - Pan) * ratio; Zoom = next;
    }
    public void Focus(Point world, Point modelCenter, double fitScale, double zoom)
    {
        Zoom = Math.Clamp(zoom, 0.25, 256);
        Pan = new Vector(-(world.X - modelCenter.X) * fitScale * Zoom, (world.Y - modelCenter.Y) * fitScale * Zoom);
    }
}
