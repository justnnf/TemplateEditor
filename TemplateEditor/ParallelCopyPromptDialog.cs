using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor;

internal sealed class ParallelCopyPromptDialog : ArcGIS.Desktop.Framework.Controls.ProWindow
{
	private readonly TextBox _offsetTextBox;

	private readonly RadioButton _leftRadioButton;

	private IDisposable _previewOverlay;

	private int _previewVersion;

	private Action<bool> _completeInMap;

	public double OffsetDistance { get; private set; }

	public bool LeftSide => _leftRadioButton.IsChecked == true;

	private ParallelCopyPromptDialog(double defaultOffsetDistance, bool defaultLeftSide, Action<bool> completeInMap = null)
	{
		_completeInMap = completeInMap;
		base.Title = "Parallel Copy";
		base.Width = 304;
		base.SizeToContent = SizeToContent.Height;
		base.ResizeMode = ResizeMode.NoResize;
		base.WindowStartupLocation = WindowStartupLocation.Manual;
		var panel = new StackPanel { Margin = new Thickness(DialogAppearance.PlacementInset) };
		var distanceRow = new DockPanel();
		var distanceLabel = new Label
		{
			Content = "_Offset (m)",
			VerticalAlignment = VerticalAlignment.Center,
			Padding = new Thickness(0, 0, 8, 0)
		};
		_offsetTextBox = new TextBox
		{
			Text = defaultOffsetDistance.ToString("0.###", CultureInfo.CurrentCulture),
			MinHeight = 28,
			VerticalContentAlignment = VerticalAlignment.Center,
			Padding = new Thickness(6, 3, 6, 3)
		};
		distanceLabel.Target = _offsetTextBox;
		AutomationProperties.SetLabeledBy(_offsetTextBox, distanceLabel);
		distanceRow.Children.Add(distanceLabel);
		distanceRow.Children.Add(_offsetTextBox);
		panel.Children.Add(distanceRow);

		var sideOptions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
		var sideLabel = new TextBlock
		{
			Text = "Side", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
		};
		AutomationProperties.SetLabeledBy(sideOptions, sideLabel);
		_leftRadioButton = new RadioButton { Content = "Left", IsChecked = defaultLeftSide, Margin = new Thickness(0, 0, 12, 0) };
		var rightRadioButton = new RadioButton { Content = "Right", IsChecked = !defaultLeftSide };
		sideLabel.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
		_leftRadioButton.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		rightRadioButton.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		sideOptions.Children.Add(sideLabel);
		sideOptions.Children.Add(_leftRadioButton);
		sideOptions.Children.Add(rightRadioButton);
		panel.Children.Add(sideOptions);
		_offsetTextBox.TextChanged += (_, _) => QueuePreviewRefresh();
		_leftRadioButton.Checked += (_, _) => QueuePreviewRefresh();
		rightRadioButton.Checked += (_, _) => QueuePreviewRefresh();

		var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, DialogAppearance.PlacementInset, 0, 0) };
		var draw = DialogAppearance.CreatePlacementButton("Draw instead", (_, _) => Complete(false));
		var create = DialogAppearance.CreatePlacementButton("Create", OnCreateClicked);
		draw.IsCancel = create.IsDefault = completeInMap == null;
		draw.Margin = new Thickness(0, 0, DialogAppearance.PlacementActionGap / 2, 0);
		create.Margin = new Thickness(DialogAppearance.PlacementActionGap / 2, 0, 0, 0);
		create.SetResourceReference(Control.BorderBrushProperty, "Esri_TextCaptionActiveBrush");
		actions.Children.Add(draw);
		actions.Children.Add(create);
		panel.Children.Add(actions);
		base.Content = panel;
		base.Loaded += delegate
		{
			WindowPlacementHelper.PositionAwayFromMapCenter(this);
			QueuePreviewRefresh();
		};
		base.Closed += delegate
		{
			StopPreview();
		};
	}

	public static ParallelCopyPromptDialog ShowPrompt(double defaultOffsetDistance, bool defaultLeftSide)
	{
		ParallelCopyPromptDialog parallelCopyPromptDialog = new ParallelCopyPromptDialog(defaultOffsetDistance, defaultLeftSide);
		Window window = Application.Current?.MainWindow;
		if (window != null)
		{
			parallelCopyPromptDialog.Owner = window;
		}
		return (parallelCopyPromptDialog.ShowDialog() == true) ? parallelCopyPromptDialog : null;
	}

	public static async Task<ParallelCopyPromptDialog> ShowInMapAsync(MapView map, double distance, bool leftSide)
	{
		ParallelCopyPromptDialog dialog = null;
		try
		{
			bool accepted = await PlacementMapPrompt.ShowAsync(map, "Parallel Copy", finish =>
			{
				dialog = new ParallelCopyPromptDialog(distance, leftSide, finish);
				var content = (FrameworkElement)dialog.Content;
				dialog.Content = null;
				content.Margin = new Thickness(0);
				content.Loaded += (_, _) => dialog.QueuePreviewRefresh();
				return content;
			});
			return accepted ? dialog : null;
		}
		finally
		{
			if (dialog != null)
			{
				dialog.StopPreview();
				dialog._completeInMap = null;
				dialog.Close();
			}
		}
	}

	private void Complete(bool accepted)
	{
		if (_completeInMap != null)
			_completeInMap(accepted);
		else
			DialogResult = accepted;
	}

	private void StopPreview()
	{
		_previewVersion++;
		ClearPreviewOverlay();
	}

	private void OnCreateClicked(object sender, RoutedEventArgs e)
	{
		if (!TryParsePositiveDistance(_offsetTextBox.Text, out var distance))
		{
			DialogService.Show("Enter a distance greater than 0 m.", "Template Editor");
			return;
		}
		OffsetDistance = distance;
		ClearPreviewOverlay();
		Complete(true);
	}

	private void QueuePreviewRefresh()
	{
		// RefreshPreviewAsync handles preview failures internally; the version
		// prevents an older request from replacing a newer overlay.
		_ = RefreshPreviewAsync(++_previewVersion);
	}

	private async Task RefreshPreviewAsync(int previewVersion)
	{
		if (!TryParsePositiveDistance(_offsetTextBox?.Text, out var offsetDistance))
		{
			ClearPreviewOverlay();
			return;
		}
		try
		{
			IDisposable previewOverlay = await ParallelCopyService.CreatePreviewOverlayAsync(offsetDistance, LeftSide);
			if (previewVersion != _previewVersion)
			{
				previewOverlay?.Dispose();
				return;
			}
			ClearPreviewOverlay();
			_previewOverlay = previewOverlay;
		}
		catch (Exception exception)
		{
			LogService.LogException("Parallel copy preview overlay update failed.", exception);
			if (previewVersion == _previewVersion)
			{
				ClearPreviewOverlay();
			}
		}
	}

	private void ClearPreviewOverlay()
	{
		_previewOverlay?.Dispose();
		_previewOverlay = null;
	}

	private static bool TryParsePositiveDistance(string text, out double distance)
	{
		return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out distance) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out distance)) && distance > 0.0;
	}
}
