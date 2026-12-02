using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace TemplateEditor;

internal sealed class AppearanceOptionsPage : TemplateOptionsPage
{
	private string _maxRecentText;

	public string MaxRecentText
	{
		get => _maxRecentText;
		set
		{
			if (SetProperty(ref _maxRecentText, value, () => MaxRecentText)) MarkChanged();
		}
	}

	protected override void LoadDraft() => MaxRecentText = Draft.MaxRecentTemplates.ToString(CultureInfo.CurrentCulture);

	protected override bool HasChanges() =>
		MaxRecentText != Original.MaxRecentTemplates.ToString(CultureInfo.CurrentCulture) ||
		Draft.UseCompactDockpaneLayout != Original.UseCompactDockpaneLayout ||
		Draft.UseSidebarDockpaneLayout != Original.UseSidebarDockpaneLayout ||
		Draft.PlacementPromptPosition != Original.PlacementPromptPosition ||
		Draft.HighlightSplitCandidates != Original.HighlightSplitCandidates ||
		Draft.HighlightAssociationCandidates != Original.HighlightAssociationCandidates ||
		Draft.ShowAutomaticStepDiagnostics != Original.ShowAutomaticStepDiagnostics ||
		Draft.HintSourceColorHex != Original.HintSourceColorHex ||
		Draft.HintAssociationTargetColorHex != Original.HintAssociationTargetColorHex ||
		Draft.HintSplitCandidateColorHex != Original.HintSplitCandidateColorHex ||
		Draft.PreviewFillColorHex != Original.PreviewFillColorHex ||
		Draft.PreviewOutlineColorHex != Original.PreviewOutlineColorHex;

	protected override void ValidateDraft()
	{
		if (!int.TryParse(MaxRecentText, NumberStyles.Integer, CultureInfo.CurrentCulture, out int count) || count < 1 || count > 50)
		{
			SetValidation("Maximum recent templates must be a whole number from 1 to 50.");
			return;
		}
		foreach (string color in new[] { Draft.HintSourceColorHex, Draft.HintAssociationTargetColorHex,
			Draft.HintSplitCandidateColorHex, Draft.PreviewFillColorHex, Draft.PreviewOutlineColorHex })
		{
			if (!IsHexColor(color))
			{
				SetValidation("Enter each color as #RRGGBB, or use Choose.");
				return;
			}
		}
		SetValidation(null);
	}

	internal static bool IsHexColor(string text) => text?.Length == 7 && text[0] == '#' &&
		text.Skip(1).All(Uri.IsHexDigit);

	protected override void ApplyDraft(TemplateEditorSettings current)
	{
		current.UseCompactDockpaneLayout = Draft.UseCompactDockpaneLayout;
		current.UseSidebarDockpaneLayout = Draft.UseSidebarDockpaneLayout;
		current.MaxRecentTemplates = int.Parse(MaxRecentText, CultureInfo.CurrentCulture);
		current.PlacementPromptPosition = Draft.PlacementPromptPosition;
		current.HighlightSplitCandidates = Draft.HighlightSplitCandidates;
		current.HighlightAssociationCandidates = Draft.HighlightAssociationCandidates;
		current.ShowAutomaticStepDiagnostics = Draft.ShowAutomaticStepDiagnostics;
		current.HintSourceColorHex = Draft.HintSourceColorHex;
		current.HintAssociationTargetColorHex = Draft.HintAssociationTargetColorHex;
		current.HintSplitCandidateColorHex = Draft.HintSplitCandidateColorHex;
		current.PreviewFillColorHex = Draft.PreviewFillColorHex;
		current.PreviewOutlineColorHex = Draft.PreviewOutlineColorHex;
	}
}

public partial class AppearanceOptionsView : UserControl
{
	public AppearanceOptionsView()
	{
		InitializeComponent();
		AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Changed()));
		AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Changed()));
		AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Changed()));
		Loaded += (_, _) => UpdateSwatches();
	}

	private void Changed()
	{
		UpdateSwatches();
		Dispatcher.BeginInvoke(DispatcherPriority.DataBind,
			new Action(() => (DataContext as AppearanceOptionsPage)?.MarkChanged()));
	}

	private void UpdateSwatches()
	{
		UpdateSwatch(SourceColor, SourceSwatch);
		UpdateSwatch(AssociationColor, AssociationSwatch);
		UpdateSwatch(SplitColor, SplitSwatch);
		UpdateSwatch(PreviewFillColor, PreviewFillSwatch);
		UpdateSwatch(PreviewOutlineColor, PreviewOutlineSwatch);
	}

	private static void UpdateSwatch(TextBox editor, Button swatch)
	{
		if (editor == null || swatch == null) return;
		swatch.Background = AppearanceOptionsPage.IsHexColor(editor.Text)
			? new SolidColorBrush((Color)ColorConverter.ConvertFromString(editor.Text))
			: Brushes.Transparent;
	}

	private void ChooseColor(object sender, RoutedEventArgs e)
	{
		if (sender is not Button button || button.Tag is not string name || FindName(name) is not TextBox editor) return;
		using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
		if (AppearanceOptionsPage.IsHexColor(editor.Text))
		{
			Color color = (Color)ColorConverter.ConvertFromString(editor.Text);
			picker.Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
		}
		if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
			editor.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
	}
}
