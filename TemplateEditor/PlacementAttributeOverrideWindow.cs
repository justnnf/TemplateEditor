using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ArcGIS.Core.Data;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor;

internal sealed partial class PlacementAttributeOverrideWindow : ProWindow
{
	private static Brush SurfaceBackgroundBrush => Application.Current?.TryFindResource("Esri_ControlBackgroundBrush") as Brush ?? DialogAppearance.InputBackground;

	private static Brush PanelBorderBrush => Application.Current?.TryFindResource("Esri_BorderBrush") as Brush ?? DialogAppearance.SectionBorder;

	private static Brush TextBrush => Application.Current?.TryFindResource("Esri_TextControlBrush") as Brush ?? DialogAppearance.Foreground;

	private static Brush SecondaryTextBrush => Application.Current?.TryFindResource("Esri_TextStyleSubduedBrush") as Brush ?? DialogAppearance.SecondaryForeground;

	private readonly ComboBox _favouriteComboBox;

	private readonly Border _partEditorHost;

	private readonly ListBox _partListBox;

	private ScrollViewer _fieldScrollViewer;

	private readonly Dictionary<PlacementAttributeEditorFieldState, Control> _fieldEditors = new();

	private PlacementAttributeEditorPartState _selectedPart;

	public PlacementAttributeEditorModel EditorModel { get; }

	public PlacementAttributeOverrideWindow(PlacementAttributeEditorModel editorModel)
	{
		InitializeComponent();
		EditorModel = editorModel ?? new PlacementAttributeEditorModel();
		if (TryFindResource("Esri_Button") is Style buttonStyle)
		{
			Resources[typeof(Button)] = new Style(typeof(Button), buttonStyle);
		}
		base.Title = "Placement Attribute Overrides";
		ContentRendered += (_, _) => ApplyPopupOpacity();
		UseLayoutRounding = true;
		base.Width = 900.0;
		base.Height = 640.0;
		base.MinWidth = 720.0;
		base.MinHeight = 500.0;
		base.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		base.FontFamily = new FontFamily("Segoe UI");
		base.FontSize = 11.0;
		_partEditorHost = new Border
		{
			Background = SurfaceBackgroundBrush,
			BorderBrush = PanelBorderBrush,
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(5.0)
		};
		_partListBox = BuildPartListBox();
		_favouriteComboBox = BuildFavouriteComboBox();
		base.Content = BuildContent();
		SelectInitialPart();
		RefreshFavouriteChoices();
	}

	private void ApplyPopupOpacity()
	{
		if (SystemParameters.HighContrast)
			return;

		const double opacity = 0.88;
		if (AllowsTransparency)
		{
			Opacity = opacity;
			return;
		}

		const int extendedStyleIndex = -20;
		const int layeredWindowStyle = 0x00080000;
		const uint useAlpha = 2;
		nint handle = new WindowInteropHelper(this).Handle;
		int style = GetWindowLong(handle, extendedStyleIndex);
		SetWindowLong(handle, extendedStyleIndex, style | layeredWindowStyle);
		SetLayeredWindowAttributes(handle, 0, (byte)Math.Round(opacity * byte.MaxValue), useAlpha);
	}

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
	private static extern int GetWindowLong(nint window, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongW", ExactSpelling = true)]
	private static extern int SetWindowLong(nint window, int index, int value);

	[DllImport("user32.dll", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

	private UIElement BuildContent()
	{
		DockPanel dockPanel = new DockPanel();
		Border element = new Border
		{
			BorderBrush = PanelBorderBrush,
			BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0),
			Padding = new Thickness(DialogAppearance.PlacementInset, 8, DialogAppearance.PlacementInset, 8),
			Child = BuildFooter()
		};
		DockPanel.SetDock(element, Dock.Bottom);
		dockPanel.Children.Add(element);
		Grid grid = new Grid
		{
			Margin = new Thickness(DialogAppearance.PlacementInset)
		};
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = new GridLength(1.0, GridUnitType.Star)
		});
		TextBlock element2 = new TextBlock
		{
			Text = EditorModel.TemplateDisplayName,
			FontSize = 14.0,
			FontWeight = FontWeights.SemiBold,
			Foreground = TextBrush,
			Margin = new Thickness(0.0, 0.0, 0.0, 3.0)
		};
		grid.Children.Add(element2);
		TextBlock element3 = new TextBlock
		{
			Text = AddinConfiguration.Settings?.EnableContinuousPlacementMode == true
				? "Overrides apply to each continuous placement of this template."
				: "Overrides apply to the next placement.",
			Foreground = SecondaryTextBrush,
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0.0, 0.0, 0.0, 6.0),
			FontSize = 11
		};
		grid.Children.Add(element3);
		Grid.SetRow(element3, 1);
		Grid grid2 = new Grid();
		grid2.VerticalAlignment = VerticalAlignment.Stretch;
		const double dividerWidth = 10;
		const double minimumPartsWidth = 180;
		const double minimumEditorWidth = 450;
		bool hasPartsList = EditorModel.Parts.Count > 1;
		var partsColumn = new ColumnDefinition
		{
			Width = new GridLength(hasPartsList ? Math.Min(MeasurePartsWidth(), 245) : 0),
			MinWidth = hasPartsList ? minimumPartsWidth : 0
		};
		grid2.ColumnDefinitions.Add(partsColumn);
		grid2.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(hasPartsList ? dividerWidth : 0)
		});
		grid2.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1, GridUnitType.Star),
			MinWidth = hasPartsList ? minimumEditorWidth : 0
		});
		if (hasPartsList)
		{
			grid2.SizeChanged += (_, args) =>
				partsColumn.MaxWidth = Math.Max(minimumPartsWidth, args.NewSize.Width - dividerWidth - minimumEditorWidth);

			Grid grid3 = new Grid();
			grid3.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid3.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			grid3.Children.Add(new TextBlock
			{
				Text = "Placement Parts",
				Foreground = SecondaryTextBrush,
				Margin = new Thickness(2.0, 0.0, 0.0, 2.0),
				FontSize = 11,
				FontWeight = FontWeights.SemiBold
			});
			Border element4 = new Border
			{
				Background = SurfaceBackgroundBrush,
				BorderBrush = PanelBorderBrush,
				BorderThickness = new Thickness(1.0),
				Padding = new Thickness(2.0),
				Child = _partListBox
			};
			grid3.Children.Add(element4);
			Grid.SetRow(element4, 1);
			grid2.Children.Add(grid3);
			Grid.SetColumn(grid3, 0);

			var splitter = new GridSplitter
			{
				Width = 6,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Stretch,
				ResizeDirection = GridResizeDirection.Columns,
				ResizeBehavior = GridResizeBehavior.PreviousAndNext,
				ToolTip = "Drag to resize Placement Parts"
			};
			splitter.SetResourceReference(Control.BackgroundProperty, "Esri_BorderBrush");
			System.Windows.Automation.AutomationProperties.SetName(splitter, "Resize Placement Parts");
			Grid.SetColumn(splitter, 1);
			grid2.Children.Add(splitter);
		}
		grid2.Children.Add(_partEditorHost);
		Grid.SetColumn(_partEditorHost, 2);
		grid.Children.Add(grid2);
		Grid.SetRow(grid2, 2);
		dockPanel.Children.Add(grid);
		return dockPanel;
	}

	private double MeasurePartsWidth()
	{
		var available = new Size(double.PositiveInfinity, double.PositiveInfinity);
		double longest = 0;
		foreach (ListBoxItem item in _partListBox.Items)
		{
			item.Measure(available);
			longest = Math.Max(longest, item.DesiredSize.Width);
		}

		const double frameAndItemInsets = 14;
		return Math.Ceiling(longest + frameAndItemInsets + SystemParameters.VerticalScrollBarWidth);
	}

	private ListBox BuildPartListBox()
	{
		ListBox listBox = new ListBox
		{
			BorderThickness = new Thickness(0),
		};
		if (EditorModel.Parts.Count > 1)
		{
			foreach (PlacementAttributeEditorPartState part in EditorModel.Parts)
			{
				listBox.Items.Add(new ListBoxItem
				{
					Content = BuildPartListItem(part),
					HorizontalContentAlignment = HorizontalAlignment.Stretch,
					Tag = part
				});
			}
		}
		ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);
		ScrollViewer.SetVerticalScrollBarVisibility(listBox, ScrollBarVisibility.Auto);
		listBox.SelectionChanged += PartListBox_SelectionChanged;
		return listBox;
	}

	private ComboBox BuildFavouriteComboBox()
	{
		var favourites = new ComboBox
		{
			Width = 180,
			Height = 28,
			Margin = new Thickness(6.0, 0.0, 6.0, 0.0),
			MaxDropDownHeight = 260,
			IsTextSearchEnabled = true,
			DisplayMemberPath = "Name",
			SelectedValuePath = "Id"
		};
		TextSearch.SetTextPath(favourites, "Name");
		System.Windows.Automation.AutomationProperties.SetName(favourites, "Favourites");
		return favourites;
	}

	private static Border BuildPartListItem(PlacementAttributeEditorPartState part)
	{
		var row = new Border
		{
			BorderThickness = new Thickness(0, 0, 0, 1),
			Padding = new Thickness(6, 5, 6, 5),
			Child = new TextBlock
			{
				Text = part.DisplayName,
				FontWeight = FontWeights.SemiBold,
				TextWrapping = TextWrapping.Wrap,
				FontSize = 11
			}
		};
		row.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
		return row;
	}

	private void SelectInitialPart()
	{
		_selectedPart = EditorModel.Parts.FirstOrDefault();
		if (_partListBox.Items.Count > 0)
		{
			_partListBox.SelectedIndex = 0;
		}
		RefreshPartEditor();
	}

	private void PartListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_partListBox.SelectedItem is ListBoxItem { Tag: PlacementAttributeEditorPartState tag })
		{
			_selectedPart = tag;
			RefreshPartEditor();
		}
	}

	private void RefreshPartEditor()
	{
		if (_selectedPart == null)
		{
			_partEditorHost.Child = new TextBlock
			{
				Text = "No placement parts are available for editing.",
				Foreground = SecondaryTextBrush,
				TextWrapping = TextWrapping.Wrap
			};
			return;
		}
		Grid grid = new Grid();
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = new GridLength(1.0, GridUnitType.Star)
		});
		TextBlock element = new TextBlock
		{
			Text = EditorModel.IsGroupTemplate ? _selectedPart.DisplayName : null,
			Visibility = EditorModel.IsGroupTemplate ? Visibility.Visible : Visibility.Collapsed,
			FontSize = 11.0,
			FontWeight = FontWeights.SemiBold,
			Foreground = TextBrush,
			TextWrapping = TextWrapping.Wrap
		};
		grid.Children.Add(element);
		if (!string.IsNullOrWhiteSpace(_selectedPart.SubtypeLabel))
		{
			TextBlock element2 = new TextBlock
			{
				Text = "Subtype: " + _selectedPart.SubtypeLabel,
				Foreground = SecondaryTextBrush,
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(0.0, 1.0, 0.0, 2.0),
				FontSize = 11
			};
			grid.Children.Add(element2);
			Grid.SetRow(element2, 1);
		}
		_fieldEditors.Clear();
		var rows = new StackPanel();
		if (_selectedPart.AttributeFields.Count == 0)
		{
			rows.Children.Add(new TextBlock
			{
				Text = "No applicable editable fields.",
				Foreground = SecondaryTextBrush,
				Margin = new Thickness(6)
			});
		}
		else if (!EditorModel.IsGroupTemplate)
		{
			Grid headings = CreateFieldGrid();
			headings.Margin = new Thickness(10, 6, 10, 6);
			AddFieldText(headings, "Field", 0, TextBrush);
			AddFieldText(headings, "Template default", 1, TextBrush);
			AddFieldText(headings, _selectedPart.SchemaDefaultLabel, 2, TextBrush);
			AddFieldText(headings, "Placement value", 3, TextBrush);
			rows.Children.Add(headings);
		}

		foreach (var field in _selectedPart.AttributeFields)
			rows.Children.Add(BuildFieldRow(field));

		_fieldScrollViewer = new ScrollViewer
		{
			Content = rows,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Focusable = false
		};
		grid.Children.Add(_fieldScrollViewer);
		Grid.SetRow(_fieldScrollViewer, 2);
		_partEditorHost.Child = grid;
	}

	private Grid CreateFieldGrid()
	{
		var grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
		if (!EditorModel.IsGroupTemplate)
		{
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
		}
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.5, GridUnitType.Star), MinWidth = 160 });
		return grid;
	}

	private static TextBlock AddFieldText(Grid grid, string text, int column, Brush foreground)
	{
		var label = new TextBlock
		{
			Text = string.IsNullOrEmpty(text) ? "(Empty)" : text,
			TextWrapping = TextWrapping.Wrap,
			VerticalAlignment = VerticalAlignment.Center,
			Foreground = foreground,
			Margin = new Thickness(0, 0, 8, 0)
		};
		Grid.SetColumn(label, column);
		grid.Children.Add(label);
		return label;
	}

	private UIElement BuildFieldRow(PlacementAttributeEditorFieldState field)
	{
		Grid row = CreateFieldGrid();
		string name = string.IsNullOrWhiteSpace(field.Label) ? field.FieldName : field.Label;
		TextBlock label = AddFieldText(row, name, 0, TextBrush);
		label.FontWeight = FontWeights.SemiBold;
		label.ToolTip = field.FieldName;
		int editorColumn = EditorModel.IsGroupTemplate ? 1 : 3;

		if (EditorModel.IsGroupTemplate)
		{
			row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			label.Margin = new Thickness(0, 0, 12, 0);
			string schemaLabel = _selectedPart.SchemaDefaultLabel == "Subtype default" ? "Subtype" : "Table";
			var defaults = AddFieldText(row, $"Template: {field.TemplateDefault} · {schemaLabel}: {field.SchemaDefault}", 0, SecondaryTextBrush);
			defaults.Margin = new Thickness(0, 3, 12, 0);
			Grid.SetRow(defaults, 1);
		}
		else
		{
			AddFieldText(row, field.TemplateDefault, 1, SecondaryTextBrush);
			AddFieldText(row, field.SchemaDefault, 2, SecondaryTextBrush);
		}

		var clear = new Button
		{
			Content = "Clear",
			ToolTip = "Clear placement override",
			Visibility = field.HasOverride ? Visibility.Visible : Visibility.Collapsed,
			Padding = new Thickness(4, 0, 4, 0),
			Height = 28,
			Margin = new Thickness(6, 0, 0, 0),
			VerticalAlignment = VerticalAlignment.Center
		};
		System.Windows.Automation.AutomationProperties.SetName(clear, "Clear placement override for " + name);

		bool restoring = false;
		void Edit(string value)
		{
			if (restoring)
				return;
			field.CurrentValue = value;
			field.HasOverride = true;
			clear.Visibility = Visibility.Visible;
		}

		Control editor;
		Action restore;
		if (field.HasDomainValues)
		{
			var values = field.AvailableValues.ToList();
			foreach (string value in new[] { field.InheritedValue, field.CurrentValue })
			{
				if (!string.IsNullOrWhiteSpace(value) && !values.Contains(value, StringComparer.OrdinalIgnoreCase))
					values.Insert(0, value);
			}
			var comboBox = new ComboBox
			{
				ItemsSource = values,
				MaxDropDownHeight = 260,
				IsTextSearchEnabled = true
			};
			restore = () => comboBox.SelectedItem = values.FirstOrDefault(value =>
				string.Equals(value, field.CurrentValue, StringComparison.OrdinalIgnoreCase));
			restore();
			comboBox.SelectionChanged += (_, _) => Edit(comboBox.SelectedItem as string);
			AttachFieldEditorScrollProxy(comboBox);
			editor = comboBox;
		}
		else if (field.FieldType is FieldType.Date or FieldType.DateOnly or FieldType.TimeOnly or FieldType.TimestampOffset)
		{
			var picker = new DateTimePickerControl
			{
				Mode = field.FieldType switch
				{
					FieldType.DateOnly => DateTimeMode.DateOnly,
					FieldType.TimeOnly => DateTimeMode.TimeOnly,
					FieldType.TimestampOffset => DateTimeMode.DateTimeOffset,
					_ => field.Precision == 1 ? DateTimeMode.DateTimeMS : DateTimeMode.DateTime
				},
				IsNullAllowed = field.IsNullable || string.IsNullOrEmpty(field.InheritedValue),
				Padding = new Thickness(0)
			};
			restore = () => SetPickerValue(picker, field);
			restore();
			picker.SelectedDateChanged += (_, change) =>
			{
				if (picker.Mode == DateTimeMode.DateTimeOffset)
					Edit(change.DateTimeOffset?.ToString("O", CultureInfo.InvariantCulture));
				else if (picker.Mode == DateTimeMode.TimeOnly)
					Edit(change.DateTime?.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
				else if (picker.Mode == DateTimeMode.DateOnly)
					Edit(change.DateTime?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
				else
					Edit(change.DateTime?.ToString("O", CultureInfo.InvariantCulture));
			};
			editor = picker;
		}
		else
		{
			var textBox = new TextBox
			{
				Text = field.CurrentValue ?? string.Empty,
				MaxLength = field.FieldType == FieldType.String ? Math.Max(0, field.Length) : 0,
				VerticalContentAlignment = VerticalAlignment.Center
			};
			restore = () => textBox.Text = field.CurrentValue ?? string.Empty;
			textBox.TextChanged += (_, _) => Edit(textBox.Text);
			editor = textBox;
		}

		clear.Click += (_, _) =>
		{
			field.CurrentValue = field.InheritedValue;
			field.HasOverride = false;
			restoring = true;
			restore();
			restoring = false;
			editor.Focus();
			clear.Visibility = Visibility.Collapsed;
		};

		_fieldEditors.Add(field, editor);
		editor.Height = 28;
		editor.HorizontalAlignment = HorizontalAlignment.Stretch;
		editor.VerticalAlignment = VerticalAlignment.Center;
		editor.HorizontalContentAlignment = HorizontalAlignment.Stretch;
		editor.VerticalContentAlignment = VerticalAlignment.Center;
		System.Windows.Automation.AutomationProperties.SetLabeledBy(editor, label);
		var editorPanel = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
		DockPanel.SetDock(clear, Dock.Right);
		editorPanel.Children.Add(clear);
		editorPanel.Children.Add(editor);
		Grid.SetColumn(editorPanel, editorColumn);
		if (EditorModel.IsGroupTemplate)
			Grid.SetRowSpan(editorPanel, 2);
		row.Children.Add(editorPanel);
		var border = new Border
		{
			Style = (Style)Resources["PlacementFieldRowStyle"],
			Padding = EditorModel.IsGroupTemplate ? new Thickness(10, 7, 10, 7) : new Thickness(10, 4, 10, 4),
			Child = row
		};
		return border;
	}

	private static void SetPickerValue(DateTimePickerControl picker, PlacementAttributeEditorFieldState field)
	{
		string value = field.CurrentValue;
		if (picker.Mode == DateTimeMode.DateTimeOffset &&
			DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset))
		{
			picker.SelectedDate = offset.DateTime;
			picker.Offset = offset.Offset;
		}
		else if (picker.Mode == DateTimeMode.TimeOnly &&
			TimeOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
		{
			picker.SelectedDate = DateOnly.FromDateTime(DateTime.Today).ToDateTime(time);
		}
		else
		{
			picker.SelectedDate = DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
				? date
				: null;
		}
	}

	private UIElement BuildFooter()
	{
		const double buttonHeight = DialogAppearance.PlacementActionHeight;
		Grid grid = new Grid();
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = GridLength.Auto
		});
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			VerticalAlignment = VerticalAlignment.Center
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = "Preset",
			Foreground = SecondaryTextBrush,
			VerticalAlignment = VerticalAlignment.Center,
			FontSize = 11
		});
		stackPanel.Children.Add(_favouriteComboBox);
		Button button = new Button
		{
			Content = "Apply",
			Padding = new Thickness(10, 0, 10, 0),
			Height = buttonHeight,
			Margin = new Thickness(0.0, 0.0, 6.0, 0.0),
		};
		button.Click += ApplyFavouriteButton_Click;
		stackPanel.Children.Add(button);
		Button button2 = new Button
		{
			Content = "Save",
			Padding = new Thickness(10, 0, 10, 0),
			Height = buttonHeight,
			Margin = new Thickness(0.0, 0.0, 6.0, 0.0),
		};
		button2.Click += SaveFavouriteButton_Click;
		stackPanel.Children.Add(button2);
		Button button3 = new Button
		{
			Content = "Delete",
			Padding = new Thickness(10, 0, 10, 0),
			Height = buttonHeight,
		};
		button3.Click += DeleteFavouriteButton_Click;
		void UpdatePresetActions()
		{
			button.IsEnabled = button3.IsEnabled = _favouriteComboBox.SelectedItem != null;
		}
		_favouriteComboBox.SelectionChanged += (_, _) => UpdatePresetActions();
		UpdatePresetActions();
		stackPanel.Children.Add(button3);
		grid.Children.Add(stackPanel);
		StackPanel stackPanel2 = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center
		};
		Button element = DialogAppearance.CreatePlacementButton("Cancel", (_, _) => DialogResult = false);
		element.MinWidth = 80;
		element.Margin = new Thickness(0, 0, DialogAppearance.PlacementActionGap, 0);
		element.IsCancel = true;

		Button button4 = DialogAppearance.CreatePlacementButton("Use These Values", SaveButton_Click);
		button4.IsDefault = true;
		stackPanel2.Children.Add(element);
		stackPanel2.Children.Add(button4);
		grid.Children.Add(stackPanel2);
		Grid.SetColumn(stackPanel2, 1);
		grid.SizeChanged += (_, args) =>
		{
			var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
			stackPanel.Measure(unconstrained);
			stackPanel2.Measure(unconstrained);
			bool wrap = args.NewSize.Width < stackPanel.DesiredSize.Width + stackPanel2.DesiredSize.Width + 12;
			Grid.SetRow(stackPanel2, wrap ? 1 : 0);
			Grid.SetColumn(stackPanel2, wrap ? 0 : 1);
			Grid.SetColumnSpan(stackPanel2, wrap ? 2 : 1);
			stackPanel2.Margin = wrap ? new Thickness(0, 8, 0, 0) : new Thickness(0);
		};
		return grid;
	}

	private void SaveButton_Click(object sender, RoutedEventArgs e)
	{
		if (ValidateOverrides())
			DialogResult = true;
	}

	private bool ValidateOverrides()
	{
		foreach (var part in EditorModel.Parts)
		{
			foreach (var field in part.AttributeFields.Where(field => field.HasOverride))
			{
				try
				{
					field.GetOverrideValue();
				}
				catch (Exception exception) when (exception is FormatException or OverflowException)
				{
					DialogService.Show($"{part.DisplayName}\n{field.Label ?? field.FieldName}\n\n{exception.Message}", Title);
					FocusField(part, field);
					return false;
				}
			}
		}
		return true;
	}

	private void FocusField(PlacementAttributeEditorPartState part, PlacementAttributeEditorFieldState field)
	{
		if (!ReferenceEquals(_selectedPart, part) && _partListBox != null)
			_partListBox.SelectedItem = _partListBox.Items.OfType<ListBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, part));
		if (_fieldEditors.TryGetValue(field, out Control editor))
		{
			editor.BringIntoView();
			editor.Focus();
		}
	}

	private void ApplyFavouriteButton_Click(object sender, RoutedEventArgs e)
	{
		string favouriteId = _favouriteComboBox.SelectedValue as string;
		string text = PlacementAttributeOverrideService.ApplyFavouriteToEditorModel(EditorModel, favouriteId);
		RefreshPartEditor();
		if (!string.IsNullOrWhiteSpace(text))
		{
			DialogService.Show(text, "Template Editor");
		}
	}

	private void SaveFavouriteButton_Click(object sender, RoutedEventArgs e)
	{
		if (!ValidateOverrides())
			return;
		string initialValue = ((_favouriteComboBox.SelectedItem is PlacementAttributeOverrideFavouriteSummary placementAttributeOverrideFavouriteSummary && !string.IsNullOrWhiteSpace(placementAttributeOverrideFavouriteSummary.Name)) ? placementAttributeOverrideFavouriteSummary.Name : (EditorModel.TemplateDisplayName + " favourite"));
		string text = TextEntryPromptWindow.ShowPrompt("Save Override Preset", "Enter a name for this placement override preset.", initialValue, base.Owner ?? Application.Current?.MainWindow);
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		try
		{
			PlacementAttributeOverrideService.SavePlacementFavourite(EditorModel, text);
			RefreshFavouriteChoices(text);
		}
		catch (Exception ex)
		{
			DialogService.Show(ex.Message, "Template Editor");
		}
	}

	private void DeleteFavouriteButton_Click(object sender, RoutedEventArgs e)
	{
		if (!(_favouriteComboBox.SelectedItem is PlacementAttributeOverrideFavouriteSummary placementAttributeOverrideFavouriteSummary))
		{
			DialogService.Show("Choose a favourite to delete.", "Template Editor");
		}
		else if (DialogService.Show("Delete the saved placement favourite '" + placementAttributeOverrideFavouriteSummary.Name + "'?", "Template Editor", MessageBoxButton.YesNo) == MessageBoxResult.Yes && PlacementAttributeOverrideService.DeletePlacementFavourite(EditorModel.TemplateKey, placementAttributeOverrideFavouriteSummary.Id))
		{
			RefreshFavouriteChoices();
		}
	}

	private void RefreshFavouriteChoices(string selectFavouriteByName = null)
	{
		List<PlacementAttributeOverrideFavouriteSummary> list = PlacementAttributeOverrideService.GetPlacementFavourites(EditorModel.TemplateKey).ToList();
		EditorModel.AvailableFavourites = list;
		_favouriteComboBox.ItemsSource = list;
		if (!string.IsNullOrWhiteSpace(selectFavouriteByName))
		{
			_favouriteComboBox.SelectedItem = list.FirstOrDefault((PlacementAttributeOverrideFavouriteSummary favourite) => string.Equals(favourite.Name, selectFavouriteByName, StringComparison.OrdinalIgnoreCase));
		}
		else
		{
			_favouriteComboBox.SelectedIndex = ((list.Count <= 0) ? (-1) : 0);
		}
	}

	private void AttachFieldEditorScrollProxy(UIElement element)
	{
		if (element != null)
		{
			element.PreviewMouseWheel -= ForwardFieldEditorMouseWheel;
			element.PreviewMouseWheel += ForwardFieldEditorMouseWheel;
		}
	}

	private void ForwardFieldEditorMouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (sender is not ComboBox { IsDropDownOpen: false } ||
			_fieldScrollViewer is not ScrollViewer listScroll)
		{
			return;
		}

		e.Handled = true;
		if (e.Delta > 0)
			listScroll.LineUp();
		else if (e.Delta < 0)
			listScroll.LineDown();
	}

}
