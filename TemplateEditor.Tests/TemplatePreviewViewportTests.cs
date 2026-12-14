using System.Windows;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplatePreviewViewportTests
{
    [Fact]
    public void CursorAnchoredZoomKeepsTheSameWorldLocationUnderThePointer()
    {
        var view = new TemplatePreviewViewport(); var model = new Point(4, 8); var center = new Point(300, 200); var world = new Point(11, 3);
        view.Move(new Vector(42, -18)); var anchor = view.Project(world, model, center, 12);
        view.ZoomAt(anchor, center, 3); var after = view.Project(world, model, center, 12);
        Assert.Equal(anchor.X, after.X, 8); Assert.Equal(anchor.Y, after.Y, 8); Assert.Equal(3, view.Zoom);
    }
    [Fact]
    public void FocusAndFitAffectOnlyTheCameraAndZoomRemainsBounded()
    {
        var view = new TemplatePreviewViewport(); var model = new Point(1, 1); var selected = new Point(10, 3); var center = new Point(200, 100);
        view.Focus(selected, model, 5, 10); Assert.Equal(center, view.Project(selected, model, center, 5));
        view.ZoomAt(center, center, 100000); Assert.Equal(256, view.Zoom);
        view.ZoomAt(center, center, 0.000001); Assert.Equal(0.25, view.Zoom);
        view.Fit(); Assert.Equal(1, view.Zoom); Assert.Equal(new Vector(), view.Pan);
        Assert.Equal(new Point(10, 3), selected);
    }
}
