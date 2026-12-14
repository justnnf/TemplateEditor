using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TemplateEditor.Administration;

internal static class AdministrationWindowPlacement
{
	public static void Attach(Window window, Window owner, double width, double height)
	{
		window.WindowStartupLocation = WindowStartupLocation.Manual;
		bool fitting = false;
		void Fit(bool initial)
		{
			if (fitting || window.WindowState != WindowState.Normal) return;
			fitting = true;
			try
			{
				var pixels = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(initial ? owner : window).Handle).WorkingArea;
				var transform = PresentationSource.FromVisual(initial ? owner : window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
				var origin = transform.Transform(new Point(pixels.Left, pixels.Top)); var size = transform.Transform(new Vector(pixels.Width, pixels.Height));
				var bounds = TemplateEditorLayout.Fit(origin.X, origin.Y, size.X, size.Y, initial ? width : window.Width, initial ? height : window.Height, initial ? null : window.Left, initial ? null : window.Top);
				window.MinWidth = Math.Min(420, bounds.MaxWidth); window.MinHeight = Math.Min(300, bounds.MaxHeight);
				window.MaxWidth = bounds.MaxWidth; window.MaxHeight = bounds.MaxHeight;
				window.Width = bounds.Width; window.Height = bounds.Height; window.Left = bounds.Left; window.Top = bounds.Top;
			}
			finally { fitting = false; }
		}
		window.SourceInitialized += (_, _) => Fit(true);
		window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(new Action(() => Fit(false)), DispatcherPriority.Loaded);
		window.StateChanged += (_, _) => { if (window.WindowState == WindowState.Normal) window.Dispatcher.BeginInvoke(new Action(() => Fit(false)), DispatcherPriority.Loaded); };
	}
}
