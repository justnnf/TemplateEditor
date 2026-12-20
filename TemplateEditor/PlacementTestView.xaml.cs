using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor;

internal sealed record PlacementTestResult(string Template, string Status, string Details);

public partial class PlacementTestView : UserControl
{
	private bool _stopRequested;

	public PlacementTestView()
	{
		InitializeComponent();
#if !TEMPLATE_ADMINISTRATION
		ChangedOnly.IsChecked = false;
		ChangedOnly.Visibility = Visibility.Collapsed;
#endif
	}

	private void BrowseWorkspaceClicked(object sender, RoutedEventArgs args)
	{
		using var dialog = new System.Windows.Forms.FolderBrowserDialog
		{
			Description = "Select the disposable test file geodatabase",
			ShowNewFolderButton = false
		};
		if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Workspace.Text = dialog.SelectedPath;
	}

	private async void RunClicked(object sender, RoutedEventArgs e)
	{
		if (!TryReadDistance(Spacing, out double spacing) || !TryReadDistance(LineLength, out double lineLength))
			return;

		var view = MapView.Active;
		if (view == null)
		{
			Report.Text = "Open a development map before running the test.";
			CopyButton.IsEnabled = false;
			return;
		}
		string workspace = Workspace.Text.Trim();
		if (!string.Equals(Path.GetExtension(Path.TrimEndingDirectorySeparator(workspace)), ".gdb", StringComparison.OrdinalIgnoreCase) ||
			!Directory.Exists(workspace))
		{
			Report.Text = "Choose the disposable .gdb used by your test map.";
			return;
		}
		bool changedOnly = ChangedOnly.IsChecked == true;

		string mapName = view.Map.Name;
		var window = Window.GetWindow(this);
		_stopRequested = false;
		CancelEventHandler preventClose = (_, args) =>
		{
			args.Cancel = true;
			RequestStop();
		};
		window.Closing += preventClose;
		RunButton.IsEnabled = false;
		Spacing.IsEnabled = false;
		LineLength.IsEnabled = false;
		Workspace.IsEnabled = ChangedOnly.IsEnabled = false;
		StopButton.IsEnabled = true;
		StopButton.Focus();
		CopyButton.IsEnabled = false;
		Report.Text = "Preparing placement test...";
		var results = new List<PlacementTestResult>();
		string stopped = null;
		int total = 0;
		string scope = "All templates";
		try
		{
			IReadOnlyList<PlacementTestCase> templates;
#if TEMPLATE_ADMINISTRATION
			string path = AddinConfiguration.TemplateConfigFilePath;
			(templates, scope) = await Task.Run(() =>
			{
				var library = Administration.TemplateWorkingLibrary.Open(path);
				var working = library.ReadDocument();
				string source = $"Working revision {working.WorkingState.CommitId}";
				if (!changedOnly) return (PlacementTestCase.FromConfig(working.ReadConfig()), "All templates in " + source);
				var baseline = library.ReadPublishedBaseline();
				return (Administration.PublicationSummaries.ChangedPlacementTests(baseline, working), source + " compared with the recorded production release");
			});
#else
			var config = AddinConfiguration.Templates ?? throw new InvalidOperationException("Load the template configuration first.");
			templates = PlacementTestCase.FromConfig(config);
#endif
			total = templates.Count;
			if (total == 0)
			{
				stopped = changedOnly ? "No added or changed templates to place." : "The configuration contains no templates to place.";
				return;
			}

			var origin = view.Extent?.Center;
			if (origin?.SpatialReference?.IsProjected != true || origin.SpatialReference.Unit is not LinearUnit unit)
				throw new InvalidOperationException("Use a projected map with linear units to place the test grid.");

			double step = unit.ConvertFromMeters(spacing);
			double length = unit.ConvertFromMeters(lineLength);
			int columns = (int)Math.Ceiling(Math.Sqrt(total));
			for (int i = 0; i < total; i++)
			{
				await Dispatcher.Yield(DispatcherPriority.Background);
				if (_stopRequested)
				{
					stopped = "Stopped by user. Completed edits remain unsaved.";
					break;
				}

				if (!ReferenceEquals(view, MapView.Active))
					throw new InvalidOperationException("The active map changed. The remaining templates were skipped.");

				var template = templates[i];
				Report.Text = $"Testing {i + 1} of {total}: {template.Name}";
				double x = origin.X + i % columns * step;
				double y = origin.Y - i / columns * step;
				results.Add(await CommonFunctions.TestPlacementAsync(template,
					type => CreateSketch(origin.SpatialReference, type, x, y, length, step / 2), view, workspace));
			}
		}
		catch (Exception exception)
		{
			stopped = exception.Message;
		}
		finally
		{
			Report.Text = FormatReport(mapName, scope, spacing, lineLength, total, results, stopped);
			CopyButton.IsEnabled = true;
			RunButton.IsEnabled = true;
			Spacing.IsEnabled = true;
			LineLength.IsEnabled = true;
			Workspace.IsEnabled = ChangedOnly.IsEnabled = true;
			StopButton.IsEnabled = false;
			window.Closing -= preventClose;
			CopyButton.Focus();
		}
	}

	private void StopClicked(object sender, RoutedEventArgs e) => RequestStop();

	private void RequestStop()
	{
		_stopRequested = true;
		StopButton.IsEnabled = false;
		Report.Text = "Stopping after the current template finishes...";
	}

	private bool TryReadDistance(TextBox input, out double distance)
	{
		if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out distance)
			&& double.IsFinite(distance) && distance > 0)
			return true;

		Report.Text = "Enter a distance greater than zero in metres.";
		CopyButton.IsEnabled = false;
		input.Focus();
		input.SelectAll();
		return false;
	}

	private static Geometry CreateSketch(SpatialReference spatialReference, GeometryType type, double x, double y,
		double lineLength, double polygonSize)
	{
		MapPoint Point(double px, double py) => MapPointBuilderEx.CreateMapPoint(px, py, spatialReference);
		var start = Point(x, y);
		return type switch
		{
			GeometryTypeHelper.PolylineGeometryType => PolylineBuilderEx.CreatePolyline(
				new[] { start, Point(x + lineLength, y) }, spatialReference),
			GeometryTypeHelper.PolygonGeometryType => PolygonBuilderEx.CreatePolygon(
				new[] { start, Point(x + polygonSize, y), Point(x + polygonSize, y - polygonSize), Point(x, y - polygonSize), start },
				spatialReference),
			GeometryTypeHelper.PointGeometryType or GeometryTypeHelper.TableGeometryType => start,
			_ => throw new InvalidOperationException($"No fallback sketch is available for {type}.")
		};
	}

	private static string FormatReport(string mapName, string scope, double spacing, double lineLength, int total,
		IReadOnlyList<PlacementTestResult> results, string stopped)
	{
		int placed = results.Count(result => result.Status == "Placed");
		int partial = results.Count(result => result.Status == "Partially placed");
		int failed = results.Count - placed - partial;
		var header = $"Placement test - {mapName}\n{scope}\nGrid spacing: {spacing:g} m | Fallback line: {lineLength:g} m\n" +
			$"{placed} placed, {partial} partially placed, {failed} failed, {total - results.Count} skipped";
		if (stopped != null)
			header += "\n" + stopped;

		return header + "\n\n" + string.Join("\n", results.OrderBy(result => result.Status == "Placed")
			.ThenBy(result => result.Status == "Partially placed")
			.Select(result => $"{result.Status} - {result.Template}" +
				(string.IsNullOrEmpty(result.Details) ? "" : "\n  " + result.Details)));
	}

	private void CopyClicked(object sender, RoutedEventArgs e)
	{
		try
		{
			Clipboard.SetText(Report.Text);
		}
		catch (System.Runtime.InteropServices.ExternalException exception)
		{
			DialogService.Show(exception.Message, "Copy placement test report");
		}
	}

	private void SaveReportClicked(object sender, RoutedEventArgs args)
	{
		var dialog = new Microsoft.Win32.SaveFileDialog
		{
			Title = "Save placement test report", FileName = "Placement test report.txt",
			Filter = "Text report (*.txt)|*.txt", DefaultExt = ".txt"
		};
		if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
		try
		{
			if (!string.Equals(Path.GetExtension(dialog.FileName), ".txt", StringComparison.OrdinalIgnoreCase))
				throw new IOException("Choose a .txt file for the test report.");
			File.WriteAllText(dialog.FileName, Report.Text);
		}
		catch (Exception exception) { DialogService.Show(exception.Message, "Save placement test report"); }
	}
}
