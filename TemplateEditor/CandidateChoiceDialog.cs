using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TemplateEditor;

internal sealed class CandidateChoiceDialog : ArcGIS.Desktop.Framework.Controls.ProWindow
{
	private static Brush WindowBackgroundBrush => DialogAppearance.Background;

	private static Brush SurfaceBrush => DialogAppearance.InputBackground;

	private static Brush PrimaryTextBrush => DialogAppearance.Foreground;

	private static Brush ControlBorderBrush => DialogAppearance.ControlBorder;

	public CandidateChoiceResult Result { get; private set; } = CandidateChoiceResult.Skip;

	public int SelectedIndex { get; private set; } = -1;

	public CandidateChoiceDialog(string title, string prompt, IReadOnlyList<string> candidateLabels, Action<int> selectionChanged = null, string confirmLabel = "Select")
	{
		base.Title = title;
		base.Width = 560.0;
		base.SizeToContent = SizeToContent.Height;
		base.WindowStartupLocation = WindowStartupLocation.Manual;
		base.ResizeMode = ResizeMode.NoResize;
		base.Topmost = true;
		base.Background = WindowBackgroundBrush;
		base.Foreground = PrimaryTextBrush;
		base.FontFamily = new FontFamily("Segoe UI");
		base.FontSize = 12.0;
		base.Content = BuildContent(prompt, candidateLabels, selectionChanged, confirmLabel);
		base.Loaded += delegate
		{
			WindowPlacementHelper.PositionAwayFromMapCenter(this);
		};
	}

	private UIElement BuildContent(string prompt, IReadOnlyList<string> candidateLabels, Action<int> selectionChanged, string confirmLabel)
	{
		StackPanel stackPanel = new StackPanel
		{
			Margin = new Thickness(DialogAppearance.PlacementInset),
			Background = WindowBackgroundBrush
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = prompt,
			TextWrapping = TextWrapping.Wrap,
			Foreground = PrimaryTextBrush
		});
		ListBox candidates = new ListBox
		{
			BorderBrush = ControlBorderBrush,
			Background = SurfaceBrush,
			Margin = new Thickness(0.0, 12.0, 0.0, 0.0),
			MaxHeight = 260.0,
			Foreground = PrimaryTextBrush
		};
		PlacementMapPrompt.ConfigureChoiceList(candidates);
		foreach (string item in candidateLabels ?? Array.Empty<string>())
		{
			candidates.Items.Add(item);
		}
		if (candidates.Items.Count > 0)
		{
			candidates.SelectedIndex = 0;
			SelectedIndex = 0;
		}
		candidates.SelectionChanged += delegate
		{
			SelectedIndex = candidates.SelectedIndex;
			if (SelectedIndex >= 0)
			{
				selectionChanged?.Invoke(SelectedIndex);
			}
		};
		stackPanel.Children.Add(candidates);
		stackPanel.Children.Add(DialogAppearance.CreatePlacementActions("Cancel", (_, _) => Close(), confirmLabel, (_, _) =>
		{
			if (SelectedIndex >= 0)
			{
				Result = CandidateChoiceResult.UseCandidate;
				Close();
			}
		}, dialogKeyboardActions: true));
		return stackPanel;
	}
}
