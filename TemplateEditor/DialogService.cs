using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using ArcGIS.Desktop.Framework.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using ArcGIS.Desktop.Framework;
using ProMessageBox = ArcGIS.Desktop.Framework.Dialogs.MessageBox;

namespace TemplateEditor;

internal static class DialogService
{
	public static MessageBoxResult Show(string message, string title)
	{
		return Show(message, title, MessageBoxButton.OK);
	}

	public static void ShowAsync(string message, string title, FeedbackSeverity? severity = null)
	{
		Application current = Application.Current;
		if (current == null)
		{
			return;
		}
		((DispatcherObject)current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
		{
			if (!severity.HasValue)
			{
				Show(message, title);
			}
			else
			{
				ShowToast(message, title, severity.Value);
			}
		}, Array.Empty<object>());
	}

	public static MessageBoxResult Show(string message, string title, FeedbackSeverity? severity)
	{
		ShowToast(message, title, severity.GetValueOrDefault());
		return MessageBoxResult.OK;
	}

	public static MessageBoxResult ShowError(string message, string title)
	{
		return ProMessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
	}

	public static MessageBoxResult Show(string message, string title, MessageBoxButton buttons)
	{
		return ProMessageBox.Show(message, title, buttons);
	}

	public static MessageBoxResult Show(string message, string title, params DialogButtonChoice[] choices)
	{
		return ShowPrompt(message, title, choices);
	}

	public static void ShowToast(string message, string title, FeedbackSeverity severity)
	{
		Application current = Application.Current;
		if (current != null)
		{
			((DispatcherObject)current).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				string notificationTitle = severity switch
				{
					FeedbackSeverity.Warning => title + " — Warning",
					FeedbackSeverity.Error => title + " — Error",
					_ => title
				};
				FrameworkApplication.AddNotification(new Notification
				{
					Title = notificationTitle,
					Message = message ?? string.Empty,
					ImageSource = CreateNotificationIcon(severity)
				});
			}, Array.Empty<object>());
		}
	}

	internal static void ShowConfigurationValidationReport(CommonFunctions.ConfigurationValidationReport report)
	{
		var window = new ProWindow
		{
			Title = "Template Configuration Validation",
			Owner = Application.Current?.MainWindow,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ShowInTaskbar = false,
			Width = 720,
			Height = report.HasDetails ? 540 : 220,
			MinWidth = 360,
			MinHeight = 220,
			FontFamily = new FontFamily("Segoe UI"),
			FontSize = 12
		};
		var panel = new DockPanel { Margin = new Thickness(DialogAppearance.PlacementInset) };
		var heading = new TextBlock
		{
			Text = report.Summary,
			TextWrapping = TextWrapping.Wrap,
			FontWeight = FontWeights.SemiBold,
			Margin = new Thickness(0, 0, 0, DialogAppearance.PlacementActionGap)
		};
		DockPanel.SetDock(heading, Dock.Top);
		panel.Children.Add(heading);
		var footer = new DockPanel { Margin = new Thickness(0, DialogAppearance.PlacementActionGap, 0, 0) };
		var close = DialogAppearance.CreatePlacementButton("Close", (_, _) => window.Close());
		close.IsCancel = true;
		close.MinWidth = 80;
		DockPanel.SetDock(close, Dock.Right);
		footer.Children.Add(close);

		var copy = DialogAppearance.CreatePlacementButton("Copy report", (sender, _) =>
		{
			try
			{
				Clipboard.SetText(report.CopyText);
				((TextBlock)((Button)sender).Content).Text = "Report copied";
			}
			catch (ExternalException)
			{
				Show("The clipboard is busy. Try copying the report again.", window.Title);
			}
		});
		copy.HorizontalAlignment = HorizontalAlignment.Left;
		footer.Children.Add(copy);
		DockPanel.SetDock(footer, Dock.Bottom);
		panel.Children.Add(footer);

		var document = new FlowDocument
		{
			PagePadding = new Thickness(4, 0, 12, 0),
			FontFamily = window.FontFamily,
			FontSize = window.FontSize,
			ColumnWidth = double.PositiveInfinity
		};
		document.SetResourceReference(FlowDocument.ForegroundProperty, "Esri_TextControlBrush");
		foreach (var (title, items) in report.Sections)
		{
			var sectionHeading = new Paragraph(new Run(title))
			{
				FontSize = 13,
				FontWeight = FontWeights.SemiBold,
				Margin = new Thickness(0, 12, 0, 6),
				KeepWithNext = true
			};
			AutomationProperties.SetHeadingLevel(sectionHeading, AutomationHeadingLevel.Level2);
			document.Blocks.Add(sectionHeading);
			var list = new System.Windows.Documents.List
			{
				MarkerStyle = TextMarkerStyle.Disc,
				Margin = new Thickness(0, 0, 0, 6),
				Padding = new Thickness(18, 0, 0, 0)
			};
			foreach (string item in items)
			{
				var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
				string[] lines = item.Split('\n');
				paragraph.Inlines.Add(new Run(lines[0]));
				foreach (string line in lines.AsSpan(1))
				{
					paragraph.Inlines.Add(new LineBreak());
					paragraph.Inlines.Add(new Run(line.TrimStart()));
				}
				list.ListItems.Add(new ListItem(paragraph));
			}
			document.Blocks.Add(list);
		}

		var details = new FlowDocumentScrollViewer
		{
			Document = document,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			IsToolBarVisible = false
		};
		AutomationProperties.SetName(details, "Validation details");
		panel.Children.Add(details);
		window.Content = panel;
		window.ShowDialog();
	}

	private static ImageSource CreateNotificationIcon(FeedbackSeverity severity)
	{
		string path = severity switch
		{
			FeedbackSeverity.Success => "M 3,16 L 12,25 L 29,7",
			FeedbackSeverity.Warning => "M 16,4 L 29,28 L 3,28 Z M 16,12 L 16,19 M 16,23 L 16,24",
			FeedbackSeverity.Error => "M 6,6 L 26,26 M 26,6 L 6,26",
			_ => null
		};
		if (path == null)
		{
			return null;
		}

		bool dark = FrameworkApplication.ApplicationTheme == ApplicationTheme.Dark;
		Brush brush = severity switch
		{
			FeedbackSeverity.Success => dark ? Brushes.LightGreen : Brushes.ForestGreen,
			FeedbackSeverity.Warning => dark ? Brushes.Gold : Brushes.DarkGoldenrod,
			_ => dark ? Brushes.LightCoral : Brushes.IndianRed
		};
		if (SystemParameters.HighContrast || FrameworkApplication.ApplicationTheme == ApplicationTheme.HighContrast)
		{
			brush = SystemColors.WindowTextBrush;
		}
		var pen = new Pen(brush, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
		var image = new DrawingImage(new GeometryDrawing(null, pen, Geometry.Parse(path)));
		image.Freeze();
		return image;
	}

	private static MessageBoxResult ShowPrompt(string message, string title, DialogButtonChoice[] choices)
	{
		Window window = Application.Current?.MainWindow;
		FeedbackPromptWindow feedbackPromptWindow = new FeedbackPromptWindow(message, title, choices);
		if (window != null)
		{
			feedbackPromptWindow.Owner = window;
		}
		return feedbackPromptWindow.ShowPrompt();
	}
}
