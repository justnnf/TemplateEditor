using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TemplateEditor;

internal sealed class LineSplitChoiceDialog : ArcGIS.Desktop.Framework.Controls.ProWindow
{
	public bool Accepted { get; private set; }
	private readonly CheckBox _startCheckBox;

	private readonly CheckBox _endCheckBox;

	private static Brush WindowBackgroundBrush => DialogAppearance.Background;

	private static Brush SurfaceBrush => DialogAppearance.InputBackground;

	private static Brush PrimaryTextBrush => DialogAppearance.Foreground;

	public bool SplitAtStart => _startCheckBox != null && _startCheckBox.IsChecked == true;

	public bool SplitAtEnd => _endCheckBox != null && _endCheckBox.IsChecked == true;

	public LineSplitChoiceDialog(IEnumerable<string> options)
	{
		List<string> list = options?.ToList() ?? new List<string>();
		base.Title = "Split Existing Lines";
		base.Width = 380.0;
		base.SizeToContent = SizeToContent.Height;
		base.WindowStartupLocation = WindowStartupLocation.Manual;
		base.ResizeMode = ResizeMode.NoResize;
		base.Topmost = true;
		base.Background = WindowBackgroundBrush;
		base.Foreground = PrimaryTextBrush;
		base.FontFamily = new FontFamily("Segoe UI");
		base.FontSize = 12.0;
		_startCheckBox = (list.Contains("Start") ? new CheckBox
		{
			Content = "Start point",
			IsChecked = true,
			Margin = new Thickness(0.0, 8.0, 0.0, 0.0),
			Foreground = PrimaryTextBrush
		} : null);
		_endCheckBox = (list.Contains("End") ? new CheckBox
		{
			Content = "End point",
			IsChecked = true,
			Margin = new Thickness(0.0, 8.0, 0.0, 0.0),
			Foreground = PrimaryTextBrush
		} : null);
		base.Content = BuildContent();
		base.Loaded += delegate
		{
			WindowPlacementHelper.PositionAwayFromMapCenter(this);
		};
	}

	private UIElement BuildContent()
	{
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(DialogAppearance.PlacementInset),
			Background = WindowBackgroundBrush
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = "Choose where to split the existing lines.",
			TextWrapping = TextWrapping.Wrap,
			Foreground = PrimaryTextBrush,
			MaxWidth = 340.0
		});
		if (_startCheckBox != null)
		{
			stackPanel.Children.Add(_startCheckBox);
		}
		if (_endCheckBox != null)
		{
			stackPanel.Children.Add(_endCheckBox);
		}
		stackPanel.Children.Add(DialogAppearance.CreatePlacementActions("Skip", (_, _) => Close(), "Split", (_, _) =>
		{
			Accepted = SplitAtStart || SplitAtEnd;
			Close();
		}, dialogKeyboardActions: true));
		return stackPanel;
	}
}
