using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ArcGIS.Desktop.Framework;

namespace TemplateEditor;

public partial class TemplateBrowseTreeView : UserControl
{
	internal TreeView Tree => BrowseTree;

	public TemplateBrowseTreeView()
	{
		InitializeComponent();
		if (SystemParameters.HighContrast || FrameworkApplication.ApplicationTheme == ApplicationTheme.HighContrast)
		{
			Resources["BrowseSelectionBrush"] = SystemColors.HighlightBrush;
			Resources["BrowseHoverBrush"] = SystemColors.HighlightBrush;
		}
		else if ((int)FrameworkApplication.ApplicationTheme == 1)
		{
			Resources["BrowseSelectionBrush"] = new SolidColorBrush(Color.FromArgb(208, 49, 92, 135));
			Resources["BrowseHoverBrush"] = new SolidColorBrush(Color.FromArgb(136, 49, 92, 135));
		}
	}

	private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
	{
		if (DataContext is not EditorDockpaneViewModel viewModel || e.NewValue is not TemplateBrowseNode node) return;
		if (node.Template != null)
		{
			if (!string.Equals(viewModel.SelectedTemplate?.UniqueKey, node.Template.UniqueKey, System.StringComparison.OrdinalIgnoreCase))
				viewModel.SelectedTemplate = node.Template;
		}
		else
			viewModel.DeactivateTemplateCommand.Execute(null);
	}

	private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (DataContext is not EditorDockpaneViewModel viewModel || BrowseTree.SelectedItem is not TemplateBrowseNode selected || selected.Template == null)
			return;
		DependencyObject current = e.OriginalSource as DependencyObject;
		while (current != null && current is not TreeViewItem)
		{
			if (current is ToggleButton) return;
			current = VisualTreeHelper.GetParent(current);
		}
		if (current is TreeViewItem { DataContext: TemplateBrowseNode clicked } && ReferenceEquals(clicked, selected))
			viewModel.ActivateSelectedTemplateCommand.Execute(clicked.Template);
	}

	private void OnPreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Escape && DataContext is EditorDockpaneViewModel activeViewModel)
		{
			activeViewModel.DeactivateTemplateCommand.Execute(null);
			e.Handled = true;
			return;
		}
		if (e.Key != Key.Enter || BrowseTree.SelectedItem is not TemplateBrowseNode node) return;
		if (node.Template == null)
			node.IsExpanded = !node.IsExpanded;
		else if (DataContext is EditorDockpaneViewModel viewModel)
			viewModel.ActivateSelectedTemplateCommand.Execute(node.Template);
		e.Handled = true;
	}
}
