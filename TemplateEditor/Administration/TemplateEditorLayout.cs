using System;

namespace TemplateEditor.Administration;

internal sealed record TemplateEditorBounds(double Left, double Top, double Width, double Height, double MaxWidth, double MaxHeight);

internal static class TemplateEditorLayout
{
	// Inputs are WPF DIPs after converting the monitor's pixel working area.
	public static TemplateEditorBounds Fit(double workLeft, double workTop, double workWidth, double workHeight, double desiredWidth, double desiredHeight, double? left = null, double? top = null)
	{
		double margin = Math.Min(12, Math.Max(0, Math.Min(workWidth, workHeight) / 10));
		double availableWidth = Math.Max(1, workWidth - margin * 2), availableHeight = Math.Max(1, workHeight - margin * 2);
		double width = Math.Min(desiredWidth, availableWidth), height = Math.Min(desiredHeight, availableHeight);
		double minimumLeft = workLeft + margin, minimumTop = workTop + margin;
		return new TemplateEditorBounds(Math.Clamp(left ?? minimumLeft + (availableWidth - width) / 2, minimumLeft, minimumLeft + availableWidth - width),
			Math.Clamp(top ?? minimumTop + (availableHeight - height) / 2, minimumTop, minimumTop + availableHeight - height), width, height, availableWidth, availableHeight);
	}
}
