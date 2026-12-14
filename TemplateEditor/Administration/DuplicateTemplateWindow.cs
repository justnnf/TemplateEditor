using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class DuplicateTemplateWindow : ProWindow
{
	private bool _busy, _accepted;
	public DuplicateTemplateWindow(Window owner, TemplateLibraryEntry source, string[] categories, Func<string, string, Window, Task<bool>> duplicate)
	{
		Owner = owner; Title = "Administration - Duplicate template"; Width = 650; Height = 370;
		AdministrationWindowPlacement.Attach(this, owner, Width, Height);
		SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush"); SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
		var root = new Grid { Margin = new Thickness(12) }; root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		var fields = new StackPanel(); root.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		fields.Children.Add(new TextBlock { Text = source.Kind + " / " + source.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
		var name = new TextBox { Text = source.Name + " - Copy", Margin = new Thickness(0, 0, 0, 8) }; AutomationProperties.SetName(name, "New template name");
		fields.Children.Add(new Label { Content = "New template _name", Target = name, Padding = new Thickness(0, 0, 0, 4) }); fields.Children.Add(name);
		var category = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, ItemsSource = categories, Text = source.Category }; AutomationProperties.SetName(category, "Duplicate category");
		fields.Children.Add(new Label { Content = "_Category", Target = category, Padding = new Thickness(0, 0, 0, 4) }); fields.Children.Add(category);
		fields.Children.Add(new TextBlock { Text = source.Kind == "Group" ? "The group and its part definitions are copied independently. Original templates remain unchanged. Copied parts retain their source categories." : "Create an independent simple template. The source remains unchanged.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) });
		var status = new TextBlock { TextWrapping = TextWrapping.Wrap }; fields.Children.Add(status);
		var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
		var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) }; cancel.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(cancel);
		var review = new Button { Content = "Review duplicate…", IsDefault = true, Padding = new Thickness(10, 5, 10, 5) }; review.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(review);
		Grid.SetRow(actions, 1); root.Children.Add(actions); Content = root;
		review.Click += async (_, _) =>
		{
			if (_busy) return; _busy = true; status.Text = "Preparing duplicate and validation…"; IsEnabled = false;
			try { if (await duplicate(name.Text, category.Text, this)) { _accepted = true; DialogResult = true; } else status.Text = "Review cancelled. No changes were saved."; }
			catch (Exception exception) { status.Text = exception.Message; }
			finally { _busy = false; IsEnabled = true; }
		};
		Closing += (_, args) => { if (_busy && !_accepted) args.Cancel = true; };
	}
}
