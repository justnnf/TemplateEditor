using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace TemplateEditor.Administration;

internal sealed class TemplateCaptureSettingsControl : UserControl
{
	private sealed class Choice
	{
		private bool _included;
		public string Name { get; init; }
		public string Label { get; set; }
		public Action Changed { get; init; }
		public bool Included { get => _included; set { _included = value; Changed?.Invoke(); } }
	}
	public TemplateCaptureSettingsControl(TemplateEditorSettings settings)
	{
		var rows = new ObservableCollection<Choice>();
		void SaveChoices() => settings.TemplateCaptureFieldNames = rows.Where(row => row.Included).Select(row => row.Name).ToList();
		foreach (string name in settings.TemplateCaptureFieldNames ?? TemplateDefaultFields.Initial()) rows.Add(new Choice { Name = name, Label = name, Included = true, Changed = SaveChoices });
		var view = CollectionViewSource.GetDefaultView(rows);
		var root = new Grid { Margin = new Thickness(10) };
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition());
		var note = new TextBlock { Text = "Administration capture defaults\nChecked fields are included initially when capturing map features. These are preferences, not an allowed-field list: other editable fields can be added in Default Attributes. Asset group/type are always captured when available.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
		root.Children.Add(note);
		var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
		Grid.SetRow(actions, 1); root.Children.Add(actions);
		var search = new TextBox { Width = 200, Margin = new Thickness(0, 0, 8, 4), ToolTip = "Search field names and aliases" };
		AutomationProperties.SetName(search, "Search capture fields");
		search.TextChanged += (_, _) => view.Refresh();
		view.Filter = item => item is Choice row && (row.Name.Contains(search.Text, StringComparison.OrdinalIgnoreCase) || row.Label.Contains(search.Text, StringComparison.OrdinalIgnoreCase));
		actions.Children.Add(search);
		var load = new Button { Content = "Browse map fields", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 8, 4) };
		load.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(load);
		var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
		actions.Children.Add(status);
		var grid = new DataGrid { ItemsSource = view, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
		grid.SetResourceReference(StyleProperty, "Esri_DataGrid");
		grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Capture", Binding = new Binding(nameof(Choice.Included)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 70 });
		grid.Columns.Add(new DataGridTextColumn { Header = "Field / alias", Binding = new Binding(nameof(Choice.Label)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
		AutomationProperties.SetName(grid, "Default capture fields");
		Grid.SetRow(grid, 2); root.Children.Add(grid); Content = root;
		load.Click += async (_, _) =>
		{
			load.IsEnabled = false;
			try
			{
				var fields = await TemplateAttributeSchemaService.ListMapFieldsAsync();
				foreach (var field in fields)
				{
					var existing = rows.FirstOrDefault(row => string.Equals(row.Name, field.Name, StringComparison.OrdinalIgnoreCase));
					if (existing != null) existing.Label = field.DisplayName;
					else rows.Add(new Choice { Name = field.Name, Label = field.DisplayName, Changed = SaveChoices });
				}
				view.Refresh(); status.Text = $"{fields.Count} eligible map fields.";
			}
			catch (Exception exception) { status.Text = exception.Message; }
			finally { load.IsEnabled = true; }
		};
	}
}
