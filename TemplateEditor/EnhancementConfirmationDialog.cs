using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TemplateEditor;

internal sealed class EnhancementConfirmationDialog : ArcGIS.Desktop.Framework.Controls.ProWindow
{
	public bool Accepted { get; private set; }
	private readonly string _message;

	private readonly string _confirmLabel;

	private readonly string _cancelLabel;

	private static Brush WindowBackgroundBrush => DialogAppearance.Background;

	private static Brush PrimaryTextBrush => DialogAppearance.Foreground;

	public EnhancementConfirmationDialog(string title, string message)
		: this(title, message, "Yes", "No")
	{
	}

	public EnhancementConfirmationDialog(string title, string message, string confirmLabel, string cancelLabel)
	{
		_message = message;
		_confirmLabel = (string.IsNullOrWhiteSpace(confirmLabel) ? "Yes" : confirmLabel);
		_cancelLabel = (string.IsNullOrWhiteSpace(cancelLabel) ? "No" : cancelLabel);
		base.Title = title;
		base.Width = 360.0;
		base.SizeToContent = SizeToContent.Height;
		base.WindowStartupLocation = WindowStartupLocation.Manual;
		base.ResizeMode = ResizeMode.NoResize;
		base.Topmost = true;
		base.Background = WindowBackgroundBrush;
		base.Foreground = PrimaryTextBrush;
		base.FontFamily = new FontFamily("Segoe UI");
		base.FontSize = 12.0;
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
		var details = new ScrollViewer
		{
			MaxHeight = 260,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Focusable = false,
			Content = new TextBlock
			{
				Text = _message,
				TextWrapping = TextWrapping.Wrap,
				Foreground = PrimaryTextBrush
			}
		};
		System.Windows.Automation.AutomationProperties.SetName(details, "Prompt details");
		details.ScrollChanged += (_, _) => details.Focusable = details.ScrollableHeight > 0;
		stackPanel.Children.Add(details);
		stackPanel.Children.Add(DialogAppearance.CreatePlacementActions(_cancelLabel, (_, _) => Close(), _confirmLabel, (_, _) =>
		{
			Accepted = true;
			Close();
		}, dialogKeyboardActions: true));
		return stackPanel;
	}
}
