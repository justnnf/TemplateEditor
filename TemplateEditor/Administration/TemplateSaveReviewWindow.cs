using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor.Administration;

internal sealed class TemplateSaveReviewWindow : ProWindow
{
	public TemplateSaveReviewWindow(Window owner, IReadOnlyList<TemplateValueChange> changes, string findings, bool canSave, string action = "Save changes", string title = "Administration - Review template changes", bool requireAcknowledgement = false)
	{
		Owner = owner; Title = title;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Width = Math.Max(360, Math.Min(960, owner.ActualWidth)); Height = Math.Max(300, Math.Min(640, owner.ActualHeight));
		MinWidth = Math.Min(420, Width); MinHeight = Math.Min(360, Height);
		MaxWidth = owner.MaxWidth; MaxHeight = owner.MaxHeight;
		AdministrationWindowPlacement.Attach(this, owner, Width, Height);
		SetResourceReference(BackgroundProperty, "Esri_DialogClientAreaBackgroundBrush");
		SetResourceReference(ForegroundProperty, "Esri_TextControlBrush");
		var grid = new Grid { Margin = new Thickness(12) };
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.RowDefinitions.Add(new RowDefinition());
		grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(110) });
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.Children.Add(new TextBlock { Text = $"{changes.Count} changes. Review the proposed values and validation findings before {(requireAcknowledgement ? "publishing" : "saving")}.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
		var rows = new DataGrid { ItemsSource = changes, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
		rows.SetResourceReference(StyleProperty, "Esri_DataGrid");
		foreach (var column in new[] { ("Action", "Action", 0.6), ("Field / template", "Field", 2d), ("Current", "Before", 1d), ("Proposed", "After", 1d) })
			rows.Columns.Add(new DataGridTextColumn { Header = column.Item1, Binding = new Binding(column.Item2), Width = new DataGridLength(column.Item3, DataGridLengthUnitType.Star) });
		Grid.SetRow(rows, 1); grid.Children.Add(rows);
		var details = new TextBox { Text = findings, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 8) };
		Grid.SetRow(details, 2); grid.Children.Add(details);
		var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		var back = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
		back.SetResourceReference(StyleProperty, "Esri_Button"); actions.Children.Add(back);
		var save = new Button { Content = action, IsEnabled = canSave && !requireAcknowledgement, IsDefault = !requireAcknowledgement, Padding = new Thickness(10, 5, 10, 5) };
		if (requireAcknowledgement)
		{
			var acknowledge = new CheckBox { Content = new TextBlock { Text = "I understand this replaces the production JSON used by editors.", TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 4, 0, 12) };
			acknowledge.Checked += (_, _) => save.IsEnabled = canSave;
			acknowledge.Unchecked += (_, _) => save.IsEnabled = false;
			Grid.SetRow(acknowledge, 3); grid.Children.Add(acknowledge);
		}
		save.SetResourceReference(StyleProperty, "Esri_Button"); save.Click += (_, _) => DialogResult = true; actions.Children.Add(save);
		Grid.SetRow(actions, 4); grid.Children.Add(actions); Content = grid;
	}
}
