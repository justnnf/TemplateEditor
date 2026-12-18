using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace TemplateEditor.Administration;

internal sealed class TemplateCaptureSettingsControl : UserControl
{
	private sealed record CapturedField(string Name, string Label);

	public TemplateCaptureSettingsControl(TemplateEditorSettings settings)
	{
		var included = (settings.TemplateCaptureFieldNames ?? TemplateDefaultFields.Initial())
			.Where(name => !TemplateDefaultFields.IsAutomaticCaptureField(name)).ToList();
		var mapFields = new Dictionary<string, TemplateFieldSchema>(StringComparer.OrdinalIgnoreCase);
		bool loaded = false;

		var root = new DockPanel { Margin = new Thickness(10) };
		var header = new StackPanel();
		DockPanel.SetDock(header, Dock.Top);
		root.Children.Add(header);
		var note = new TextBlock
		{
			Text = "Choose the fields to include when capturing a template. Asset Group and Asset Type are included automatically when available. Other fields can still be added in Default Attributes.",
			TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
		};
		note.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
		header.Children.Add(note);

		var search = new TextBox { MinHeight = 26, Margin = new Thickness(0, 0, 0, 6) };
		header.Children.Add(new Label { Content = "_Search by field name or alias", Target = search, Padding = new Thickness(0, 0, 0, 4) });
		header.Children.Add(search);

		var available = new ComboBox { DisplayMemberPath = nameof(TemplateFieldSchema.DisplayName), MaxDropDownHeight = 260, MinHeight = 28 };
		AutomationProperties.SetName(available, "Available map fields");
		var add = ActionButton("_Add", "Add selected field to capture defaults", "GenericAddGreen16");
		var reload = ActionButton("_Refresh Map Fields", "Refresh available fields from the active map", "GenericRefresh16");
		var pickerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
		foreach (var button in new[] { reload, add })
		{
			button.Margin = new Thickness(6, 0, 0, 0);
			DockPanel.SetDock(button, Dock.Right);
			pickerRow.Children.Add(button);
		}
		pickerRow.Children.Add(available);
		header.Children.Add(pickerRow);

		var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
		status.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
		header.Children.Add(status);

		var saved = new ListBox { DisplayMemberPath = nameof(CapturedField.Label), SelectionMode = SelectionMode.Extended };
		saved.SetResourceReference(Control.BackgroundProperty, "Esri_ControlBackgroundBrush");
		saved.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		saved.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		AutomationProperties.SetName(saved, "Fields captured by default");
		var remove = ActionButton("_Remove", "Remove selected capture defaults", "GenericDeleteRed16");
		var listHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
		DockPanel.SetDock(remove, Dock.Right);
		listHeader.Children.Add(remove);
		listHeader.Children.Add(new Label { Content = "Fields captured by _default", Target = saved, Padding = new Thickness(0) });
		header.Children.Add(listHeader);
		root.Children.Add(saved);
		Content = root;

		void UpdatePicker()
		{
			var selectedNames = included.ToHashSet(StringComparer.OrdinalIgnoreCase);
			available.ItemsSource = mapFields.Values
				.Where(field => !selectedNames.Contains(field.Name) && CapturedTemplatePart.MatchesFieldSearch(field, search.Text)).ToArray();
			available.IsEnabled = available.HasItems && reload.IsEnabled;
			add.IsEnabled = available.SelectedItem is TemplateFieldSchema && available.IsEnabled;
		}

		void UpdateSavedList()
		{
			saved.ItemsSource = included.Select(name => new CapturedField(name,
				mapFields.TryGetValue(name, out var field) ? field.DisplayName : name)).ToArray();
			remove.IsEnabled = saved.SelectedItems.Count > 0;
		}

		void UpdateSettings()
		{
			settings.TemplateCaptureFieldNames = included.ToList();
			UpdateSavedList();
			UpdatePicker();
		}

		async Task LoadMapFieldsAsync()
		{
			if (!reload.IsEnabled) return;
			reload.IsEnabled = false;
			available.IsEnabled = add.IsEnabled = false;
			status.Text = "Loading fields from the active map…";
			mapFields.Clear();
			try
			{
				var result = await TemplateAttributeSchemaService.ListMapFieldsAsync();
				foreach (var field in result.Fields.Where(field => !TemplateDefaultFields.IsAutomaticCaptureField(field.Name)))
					mapFields.Add(field.Name, field);
				status.Text = mapFields.Count == 0 ? "No optional capture fields were found." : $"{mapFields.Count} optional capture fields found.";
				if (result.UnavailableTables > 0) status.Text += $" Unable to read fields from {result.UnavailableTables} map layer or table entries.";
			}
			catch (Exception exception) { status.Text = exception.Message; }
			finally
			{
				reload.IsEnabled = true;
				UpdateSavedList();
				UpdatePicker();
			}
		}

		add.Click += (_, _) =>
		{
			if (available.SelectedItem is not TemplateFieldSchema field || included.Contains(field.Name, StringComparer.OrdinalIgnoreCase)) return;
			included.Add(field.Name);
			UpdateSettings();
			saved.SelectedIndex = included.Count - 1;
			saved.ScrollIntoView(saved.SelectedItem);
		};
		remove.Click += (_, _) =>
		{
			var names = saved.SelectedItems.Cast<CapturedField>().Select(field => field.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
			included.RemoveAll(names.Contains);
			UpdateSettings();
		};
		saved.SelectionChanged += (_, _) => remove.IsEnabled = saved.SelectedItems.Count > 0;
		available.SelectionChanged += (_, _) => add.IsEnabled = available.IsEnabled && available.SelectedItem is TemplateFieldSchema;
		search.TextChanged += (_, _) => UpdatePicker();
		search.PreviewKeyDown += (_, args) =>
		{
			if (args.Key != Key.Down || !available.IsEnabled) return;
			available.Focus();
			available.IsDropDownOpen = true;
			args.Handled = true;
		};
		reload.Click += async (_, _) => await LoadMapFieldsAsync();
		Loaded += async (_, _) =>
		{
			if (loaded) return;
			loaded = true;
			await LoadMapFieldsAsync();
		};
		UpdateSavedList();
		UpdatePicker();
	}

	private static Button ActionButton(string text, string automationName, string iconKey)
	{
		var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
		icon.SetResourceReference(Image.SourceProperty, iconKey);
		var content = new StackPanel { Orientation = Orientation.Horizontal };
		content.Children.Add(icon);
		content.Children.Add(new AccessText { Text = text, VerticalAlignment = VerticalAlignment.Center });
		var button = new Button { Content = content, Padding = new Thickness(10, 4, 10, 4), MinWidth = 76, MinHeight = 28 };
		button.SetResourceReference(StyleProperty, "Esri_Button");
		AutomationProperties.SetName(button, automationName);
		return button;
	}
}
