using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AutomationProperties = System.Windows.Automation.AutomationProperties;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ArcGIS.Desktop.Framework;

namespace TemplateEditor;

public class EditorDockpaneView : UserControl
{
	private sealed class StatusBrushConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			string status = value as string ?? string.Empty;
			if (status.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 || status.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return new SolidColorBrush(Color.FromRgb(218, 54, 51));
			}
			if (status.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0 || status.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0 || status.IndexOf("choose", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return new SolidColorBrush(Color.FromRgb(224, 154, 35));
			}
			return new SolidColorBrush(Color.FromRgb(52, 168, 83));
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
		{
			return Binding.DoNothing;
		}
	}

	private static readonly IValueConverter StatusBrush = new StatusBrushConverter();

	internal ListView listViewUnits;
	private TextBox _searchBox;

	private GridViewColumn _nameColumn;

	private GridViewColumn _typeColumn;

	private GridViewColumn _descriptionColumn;

	private DisplayTemplate _contextMenuTarget;

	private MenuItem _continuousPlacementMenuItem;

	private MenuItem _stopContinuousPlacementMenuItem;

	private MenuItem _mirrorPlacementMenuItem;

	private MenuItem _normalMirrorMenuItem;

	private MenuItem _horizontalMirrorMenuItem;

	private MenuItem _verticalMirrorMenuItem;

	private MenuItem _bothMirrorMenuItem;

	private MenuItem _favouriteMenuItem;

	private MenuItem _placeWithOverridesMenuItem;

	private MenuItem _placeAtOffsetMenuItem;

	private ContextMenu _itemContextMenu;

	private readonly Dictionary<string, (double HorizontalOffset, double VerticalOffset)> _scrollOffsetsByView = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);

	private string _currentTemplateViewKey = "All";

	private bool _lastCompactLayout;

	private bool _lastSidebarLayout;

	private bool IsCompactLayout => AddinConfiguration.Settings?.UseCompactDockpaneLayout ?? false;

	private bool IsSidebarLayout => AddinConfiguration.Settings?.UseSidebarDockpaneLayout ?? true;

	public EditorDockpaneView()
	{
		try
		{
			LogService.Write("EditorDockpaneView constructor starting.");
			InitializeComponent();
			base.PreviewKeyDown += OnPreviewKeyDown;
			base.Loaded += OnLoaded;
			base.Unloaded += OnUnloaded;
			LogService.Write("EditorDockpaneView constructor completed.");
		}
		catch (Exception ex)
		{
			LogService.LogException("EditorDockpaneView constructor failed.", ex);
			base.Content = BuildFailureContent(ex);
		}
	}

	public void InitializeComponent()
	{
		try
		{
			LogService.Write("EditorDockpaneView.InitializeComponent starting.");
			bool flag = (_lastCompactLayout = IsCompactLayout);
			bool sidebar = (_lastSidebarLayout = IsSidebarLayout);
			Grid grid = new Grid
			{
				Margin = (flag ? new Thickness(4.0, 3.0, 4.0, 3.0) : new Thickness(10.0, 8.0, 10.0, 8.0))
			};
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			grid.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			UIElement element = CreateFilterPanel(flag, sidebar);
			Grid.SetRow(element, 0);
			grid.Children.Add(element);
			UIElement element2 = CreateTemplateListHost(flag, sidebar);
			Grid.SetRow(element2, 1);
			grid.Children.Add(element2);
			UIElement element3 = CreateStatusFooter(flag);
			Grid.SetRow(element3, 2);
			grid.Children.Add(element3);
			base.Content = grid;
			LogService.Write("EditorDockpaneView.InitializeComponent completed.");
		}
		catch (Exception ex)
		{
			LogService.LogException("EditorDockpaneView.InitializeComponent failed.", ex);
			base.Content = BuildFailureContent(ex);
		}
	}

	private static UIElement BuildFailureContent(Exception ex)
	{
		return new Border
		{
			Margin = new Thickness(10.0),
			Padding = new Thickness(12.0),
			BorderBrush = Brushes.OrangeRed,
			BorderThickness = new Thickness(1.0),
			Background = (((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(48, 30, 30)) : new SolidColorBrush(Color.FromRgb(byte.MaxValue, 244, 244))),
			Child = new TextBlock
			{
				Text = "Template Editor could not build its dockpane view.\n\n" + ex.Message,
				TextWrapping = TextWrapping.Wrap,
				Foreground = (((int)FrameworkApplication.ApplicationTheme == 1) ? Brushes.White : Brushes.Black)
			}
		};
	}

	private void OnLoaded(object sender, RoutedEventArgs e)
	{
		AddinConfiguration.SettingsChanged -= OnSettingsChanged;
		AddinConfiguration.SettingsChanged += OnSettingsChanged;
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		AddinConfiguration.SettingsChanged -= OnSettingsChanged;
	}

	private void OnSettingsChanged()
	{
		bool isCompactLayout = IsCompactLayout;
		bool isSidebarLayout = IsSidebarLayout;
		if (isCompactLayout != _lastCompactLayout || isSidebarLayout != _lastSidebarLayout)
		{
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(InitializeComponent), (DispatcherPriority)3, Array.Empty<object>());
		}
		else
		{
			EditorDockpaneViewModel.RefreshSettingsStatus();
		}
	}

	private const double SidebarFilterGap = 4;

	private UIElement CreateFilterPanel(bool compact, bool sidebar)
	{
		Grid grid = new Grid
		{
			Margin = new Thickness(0, 0, 0, sidebar ? SidebarFilterGap : compact ? 4 : 8)
		};
		grid.ColumnDefinitions.Add(new ColumnDefinition
		{
			Width = new GridLength(1.0, GridUnitType.Star)
		});
		grid.RowDefinitions.Add(new RowDefinition
		{
			Height = GridLength.Auto
		});
		Grid grid2 = new Grid
		{
			Margin = sidebar ? new Thickness(0, 0, 0, SidebarFilterGap) : new Thickness(compact ? 8.0 : 12.0, 0.0, 0.0, 0.0),
			MinWidth = 0
		};
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		TextBox searchBox = new TextBox
		{
			Padding = (compact ? new Thickness(24.0, 3.0, 92.0, 3.0) : new Thickness(28.0, 5.0, 110.0, 5.0)),
			BorderBrush = GetSubtleBorderBrush(),
			Background = GetPanelBackgroundBrush(),
			Foreground = GetPrimaryForegroundBrush()
		};
		_searchBox = searchBox;
		searchBox.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		searchBox.SetResourceReference(Control.BackgroundProperty, "Esri_ControlBackgroundBrush");
		searchBox.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		AutomationProperties.SetName(searchBox, "Search templates");
		searchBox.SetBinding(TextBox.TextProperty, new Binding("SearchText")
		{
			UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
		});
		searchBox.SetBinding(AutomationProperties.HelpTextProperty, new Binding("TemplateCount"));
		Grid.SetColumnSpan(searchBox, 3);
		grid2.Children.Add(searchBox);
		TextBlock element = new TextBlock
		{
			Text = "⌕",
			Foreground = GetMutedForegroundBrush(),
			Margin = new Thickness(compact ? 7.0 : 9.0, 0.0, 0.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			IsHitTestVisible = false
		};
		grid2.Children.Add(element);
		element.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		TextBlock placeholder = new TextBlock
		{
			Text = "Search templates...",
			TextTrimming = TextTrimming.CharacterEllipsis,
			Foreground = GetMutedForegroundBrush(),
			Margin = new Thickness(compact ? 24.0 : 28.0, 0.0, 0.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			IsHitTestVisible = false
		};
		placeholder.SetBinding(UIElement.VisibilityProperty, new Binding("HasSearchText")
		{
			Converter = new InverseBooleanToVisibilityConverter()
		});
		searchBox.TextChanged += delegate
		{
			UpdatePlaceholderVisibility();
		};
		searchBox.GotKeyboardFocus += delegate
		{
			UpdatePlaceholderVisibility();
		};
		searchBox.LostKeyboardFocus += delegate
		{
			UpdatePlaceholderVisibility();
		};
		searchBox.Loaded += delegate
		{
			UpdatePlaceholderVisibility();
		};
		grid2.Children.Add(placeholder);
		placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		TextBlock resultCount = new TextBlock
		{
			Foreground = GetMutedForegroundBrush(),
			Margin = new Thickness(0, 0, 6, 0),
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center,
			IsHitTestVisible = false
		};
		resultCount.SetBinding(TextBlock.TextProperty, new Binding("TemplateCount"));
		resultCount.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		Grid.SetColumn(resultCount, 1);
		grid2.Children.Add(resultCount);
		Button button = new Button
		{
			Content = "×",
			MinWidth = 0,
			MinHeight = 0,
			Width = 18.0,
			Height = 18.0,
			Margin = new Thickness(0.0, 0.0, 4.0, 0.0),
			Padding = new Thickness(0.0),
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center,
			Foreground = GetMutedForegroundBrush(),
			FontWeight = FontWeights.Bold,
			ToolTip = "Clear search",
		};
		AutomationProperties.SetName(button, "Clear template search");
		button.SetResourceReference(Control.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		button.Click += (_, _) => searchBox.Focus();
		button.SetBinding(ButtonBase.CommandProperty, new Binding("ClearSearchCommand"));
		button.Style = CreateClearSearchButtonStyle();
		Grid.SetColumn(button, 2);
		grid2.Children.Add(button);
		grid2.SizeChanged += (_, _) => UpdateSearchLayout();
		resultCount.SizeChanged += (_, _) => UpdateSearchLayout();
		button.IsVisibleChanged += (_, _) => UpdateSearchLayout();
		button.SizeChanged += (_, _) => UpdateSearchLayout();
		if (sidebar)
		{
			StackPanel panel = new StackPanel();
			panel.Children.Add(grid2);
			var primaryFilters = CreateSidebarFilterRow(
				CreateRadioButton("All", "ShowAllTemplates", compact),
				CreateRadioButton("Groups", "ShowGroupTemplates", compact),
				CreateRadioButton("Simple", "ShowSimpleTemplates", compact));
			primaryFilters.Margin = new Thickness(0, 0, 0, SidebarFilterGap);
			panel.Children.Add(primaryFilters);
			panel.Children.Add(CreateSidebarFilterRow(
				CreateRadioButton("★ Favourites", "ShowFavouriteTemplates", compact, "Favourites"),
				CreateRadioButton("◷ Recent", "ShowRecentTemplates", compact, "Recent")));
			grid.Children.Add(panel);
		}
		else
		{
			WrapPanel filters = new WrapPanel { Orientation = Orientation.Horizontal };
			filters.Children.Add(CreateRadioButton("All", "ShowAllTemplates", compact));
			filters.Children.Add(CreateRadioButton("Groups", "ShowGroupTemplates", compact));
			filters.Children.Add(CreateRadioButton("Simple", "ShowSimpleTemplates", compact));
			filters.Children.Add(CreateRadioButton("★ Favourites", "ShowFavouriteTemplates", compact, "Favourites"));
			filters.Children.Add(CreateRadioButton("◷ Recent", "ShowRecentTemplates", compact, "Recent"));
			Grid filterLayout = new Grid();
			filterLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			filterLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			filterLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			filterLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			filterLayout.Children.Add(filters);
			Grid.SetColumn(grid2, 1);
			filterLayout.Children.Add(grid2);
			filterLayout.SizeChanged += (_, _) => UpdateBottomFilterLayout();
			grid.Children.Add(filterLayout);

			void UpdateBottomFilterLayout()
			{
				bool stacked = filterLayout.ActualWidth < (compact ? 790 : 920);
				int row = stacked ? 1 : 0;
				if (Grid.GetRow(grid2) == row && Grid.GetColumn(grid2) == (stacked ? 0 : 1)) return;
				filterLayout.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
				filterLayout.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
				Grid.SetRow(grid2, row);
				Grid.SetColumn(grid2, stacked ? 0 : 1);
				grid2.Margin = stacked ? new Thickness(0, compact ? 4 : 8, 0, 0) : new Thickness(compact ? 8 : 12, 0, 0, 0);
			}
		}
		return grid;
		void UpdatePlaceholderVisibility()
		{
			placeholder.Visibility = ((!string.IsNullOrWhiteSpace(searchBox.Text) || searchBox.IsKeyboardFocusWithin) ? Visibility.Collapsed : Visibility.Visible);
		}
		void UpdateSearchLayout()
		{
			double clearWidth = button.IsVisible ? button.ActualWidth + button.Margin.Right : 0;
			double rightPadding = resultCount.ActualWidth + resultCount.Margin.Right + clearWidth + 8;
			Thickness padding = searchBox.Padding;
			if (Math.Abs(padding.Right - rightPadding) > 0.5)
				searchBox.Padding = new Thickness(padding.Left, padding.Top, rightPadding, padding.Bottom);
			Thickness placeholderMargin = new Thickness(compact ? 24 : 28, 0, rightPadding, 0);
			if (placeholder.Margin != placeholderMargin)
				placeholder.Margin = placeholderMargin;
		}
	}

	private static UIElement CreateStatusFooter(bool compact)
	{
		Border footer = new Border
		{
			Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(0, 8, 0, 0),
			Padding = compact ? new Thickness(6, 2, 6, 2) : new Thickness(7, 2, 7, 2),
			Background = GetPanelBackgroundBrush(),
			BorderBrush = GetSubtleBorderBrush(),
			BorderThickness = new Thickness(1),
			MinHeight = 28
		};
		footer.SetBinding(FrameworkElement.ToolTipProperty, new Binding("FooterDetailsStatus"));
		footer.SetResourceReference(Border.BackgroundProperty, "Esri_ControlBackgroundBrush");
		footer.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
		DockPanel panel = new DockPanel { LastChildFill = true };
		StackPanel details = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			HorizontalAlignment = HorizontalAlignment.Right
		};
		TextBlock attention = CreateFooterText("FooterAttentionStatus");
		details.Children.Add(attention);
		DockPanel.SetDock(details, Dock.Right);
		panel.Children.Add(details);
		DockPanel status = new DockPanel
		{
			VerticalAlignment = VerticalAlignment.Center,
			LastChildFill = true
		};
		TextBlock statusIndicator = new TextBlock
		{
			Text = "●",
			FontSize = 16,
			Margin = new Thickness(0, 0, 6, 0),
			VerticalAlignment = VerticalAlignment.Center
		};
		statusIndicator.SetBinding(TextBlock.ForegroundProperty, new Binding("PlacementStatus") { Converter = StatusBrush });
		DockPanel.SetDock(statusIndicator, Dock.Left);
		status.Children.Add(statusIndicator);
		TextBlock placement = new TextBlock
		{
			Foreground = GetPrimaryForegroundBrush(),
			TextTrimming = TextTrimming.CharacterEllipsis,
			VerticalAlignment = VerticalAlignment.Center
		};
		placement.SetBinding(TextBlock.TextProperty, new Binding("PlacementStatus"));
		placement.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
		placement.SetBinding(FrameworkElement.ToolTipProperty, new Binding("PlacementStatus"));
		status.Children.Add(placement);
		panel.Children.Add(status);
		footer.Child = panel;
		return footer;

		static TextBlock CreateFooterText(string bindingPath)
		{
			TextBlock text = new TextBlock
			{
				Foreground = GetMutedForegroundBrush(),
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			text.SetBinding(TextBlock.TextProperty, new Binding(bindingPath));
			text.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
			text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(bindingPath));
			return text;
		}
	}

	private UIElement CreateTemplateListHost(bool compact, bool sidebar)
	{
		Grid host = new Grid();
		host.Children.Add(CreateTemplateList(compact, sidebar));
		TextBlock emptyState = new TextBlock
		{
			Foreground = GetMutedForegroundBrush(),
			TextAlignment = TextAlignment.Center,
			TextWrapping = TextWrapping.Wrap,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(24),
			IsHitTestVisible = false
		};
		emptyState.SetBinding(TextBlock.TextProperty, new Binding("EmptyStateMessage"));
		emptyState.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		emptyState.SetBinding(UIElement.VisibilityProperty, new Binding("HasTemplates") { Converter = new InverseBooleanToVisibilityConverter() });
		host.Children.Add(emptyState);
		return host;
	}

	private ListView CreateTemplateList(bool compact, bool sidebar)
	{
		listViewUnits = new ListView
		{
			MinHeight = (compact ? 60.0 : 80.0),
			VerticalAlignment = VerticalAlignment.Stretch,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Background = GetTableBackgroundBrush(),
			BorderBrush = GetSubtleBorderBrush(),
			Foreground = GetPrimaryForegroundBrush(),
			ItemContainerStyle = CreateTemplateListItemStyle(compact),
			AlternationCount = 2
		};
		listViewUnits.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		listViewUnits.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		AutomationProperties.SetName(listViewUnits, "Templates");
		ScrollViewer.SetHorizontalScrollBarVisibility((DependencyObject)(object)listViewUnits, sidebar ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
		ScrollViewer.SetVerticalScrollBarVisibility((DependencyObject)(object)listViewUnits, ScrollBarVisibility.Auto);
		ScrollViewer.SetCanContentScroll((DependencyObject)(object)listViewUnits, canContentScroll: true);
		VirtualizingPanel.SetIsVirtualizing((DependencyObject)(object)listViewUnits, value: true);
		VirtualizingPanel.SetVirtualizationMode((DependencyObject)(object)listViewUnits, VirtualizationMode.Recycling);
		listViewUnits.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Templates")
		{
			NotifyOnTargetUpdated = true
		});
		listViewUnits.SetBinding(Selector.SelectedItemProperty, new Binding("SelectedTemplate")
		{
			Mode = BindingMode.TwoWay
		});
		listViewUnits.PreviewMouseLeftButtonDown += OnTemplateListPreviewMouseLeftButtonDown;
		listViewUnits.PreviewMouseRightButtonDown += OnTemplateListPreviewMouseRightButtonDown;
		_continuousPlacementMenuItem = new MenuItem
		{
			Header = "Place Continuously"
		};
		_continuousPlacementMenuItem.Click += OnContinuousPlacementMenuItemClick;
		_stopContinuousPlacementMenuItem = new MenuItem
		{
			Header = "Stop Continuous Placement"
		};
		_stopContinuousPlacementMenuItem.Click += OnStopContinuousPlacementMenuItemClick;
		_mirrorPlacementMenuItem = new MenuItem
		{
			Header = "Mirror Placement"
		};
		_normalMirrorMenuItem = CreateMirrorMenuItem("Normal", PlacementMirrorMode.None);
		_horizontalMirrorMenuItem = CreateMirrorMenuItem("Mirror Horizontal", PlacementMirrorMode.Horizontal);
		_verticalMirrorMenuItem = CreateMirrorMenuItem("Mirror Vertical", PlacementMirrorMode.Vertical);
		_bothMirrorMenuItem = CreateMirrorMenuItem("Mirror Both", PlacementMirrorMode.Both);
		_mirrorPlacementMenuItem.Items.Add(_normalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(new Separator());
		_mirrorPlacementMenuItem.Items.Add(_horizontalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(_verticalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(_bothMirrorMenuItem);
		_favouriteMenuItem = new MenuItem();
		_favouriteMenuItem.Click += OnFavouriteMenuItemClick;
		_placeWithOverridesMenuItem = new MenuItem
		{
			Header = "Place With Overrides..."
		};
		_placeWithOverridesMenuItem.Click += OnPlaceWithOverridesMenuItemClick;
		_placeAtOffsetMenuItem = new MenuItem
		{
			Header = "Place at Offset...",
			ToolTip = "Click the insert point, then move around the distance ring to choose the offset direction. The original insert point remains the line split location."
		};
		_placeAtOffsetMenuItem.Click += OnPlaceAtOffsetMenuItemClick;
		_itemContextMenu = new ContextMenu();
		_itemContextMenu.Items.Add(_continuousPlacementMenuItem);
		_itemContextMenu.Items.Add(_stopContinuousPlacementMenuItem);
		_itemContextMenu.Items.Add(_mirrorPlacementMenuItem);
		_itemContextMenu.Items.Add(_placeWithOverridesMenuItem);
		_itemContextMenu.Items.Add(_placeAtOffsetMenuItem);
		_itemContextMenu.Items.Add(new Separator());
		_itemContextMenu.Items.Add(_favouriteMenuItem);
		listViewUnits.ContextMenu = _itemContextMenu;
		listViewUnits.ContextMenuOpening += OnContextMenuOpening;
		_nameColumn = new GridViewColumn
		{
			Header = CreateSortableHeader(sidebar ? "Template details" : "Name", "Name"),
			CellTemplate = CreateNameCellTemplate(sidebar, compact),
			Width = 220.0
		};
		_typeColumn = new GridViewColumn
		{
			Header = CreateSortableHeader("Template Type", "TemplateType"),
			CellTemplate = CreateTextCellTemplate("TemplateType"),
			Width = 160.0
		};
		_descriptionColumn = new GridViewColumn
		{
			Header = CreateSortableHeader("Description", "Description"),
			CellTemplate = CreateTextCellTemplate("Description", trimOverflow: true),
			Width = 360.0
		};
		GridView tableView = new GridView();
		tableView.Columns.Add(_nameColumn);
		if (!sidebar)
		{
			tableView.Columns.Add(_typeColumn);
			tableView.Columns.Add(_descriptionColumn);
		}
		listViewUnits.View = tableView;
		listViewUnits.Loaded += delegate
		{
			QueueAutoSizeColumns();
		};
		listViewUnits.SizeChanged += delegate
		{
			QueueAutoSizeColumns();
		};
		listViewUnits.TargetUpdated += delegate
		{
			QueueAutoSizeColumns();
		};
		return listViewUnits;
	}

	private void OnTemplateListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		object originalSource = e.OriginalSource;
		if (!IsFromGroupToggleButton((DependencyObject)((originalSource is DependencyObject) ? originalSource : null)))
		{
			ListView itemsControl = listViewUnits;
			object originalSource2 = e.OriginalSource;
			ListViewItem listViewItem = ItemsControl.ContainerFromElement(itemsControl, (DependencyObject)((originalSource2 is DependencyObject) ? originalSource2 : null)) as ListViewItem;
			if (listViewItem?.DataContext != null && object.Equals(listViewItem.DataContext, listViewUnits?.SelectedItem) && base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && editorDockpaneViewModel.ActivateSelectedTemplateCommand.CanExecute(null))
			{
				editorDockpaneViewModel.ActivateSelectedTemplateCommand.Execute(null);
			}
		}
	}

	private void OnTemplateListPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
	{
		ListView itemsControl = listViewUnits;
		object originalSource = e.OriginalSource;
		ListViewItem listViewItem = ItemsControl.ContainerFromElement(itemsControl, (DependencyObject)((originalSource is DependencyObject) ? originalSource : null)) as ListViewItem;
		if (!(listViewItem?.DataContext is DisplayTemplate displayTemplate))
		{
			_contextMenuTarget = null;
			e.Handled = true;
			return;
		}
		_contextMenuTarget = displayTemplate;
		UpdateFavouriteMenuItem(displayTemplate);
		UpdateContinuousPlacementMenuItem();
		UpdateMirrorPlacementMenuItems();
		UpdatePlaceWithOverridesMenuItem();
		UpdatePlaceAtOffsetMenuItem();
		_itemContextMenu.PlacementTarget = listViewItem;
		_itemContextMenu.IsOpen = true;
		e.Handled = true;
	}

	private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
	{
		if (!(base.DataContext is EditorDockpaneViewModel))
		{
			e.Handled = true;
			return;
		}
		object originalSource = e.OriginalSource;
		DependencyObject val = (DependencyObject)((originalSource is DependencyObject) ? originalSource : null);
		while (val != null && !(val is ListViewItem))
		{
			val = GetParentObject(val);
		}
		ListViewItem row = val as ListViewItem;
		if (row == null && Keyboard.FocusedElement is DependencyObject focused)
			row = ItemsControl.ContainerFromElement(listViewUnits, focused) as ListViewItem;
		row ??= listViewUnits.ItemContainerGenerator.ContainerFromItem(listViewUnits.SelectedItem) as ListViewItem;
		_contextMenuTarget = row?.DataContext as DisplayTemplate;
		if (_contextMenuTarget == null)
		{
			e.Handled = true;
			return;
		}
		_itemContextMenu.PlacementTarget = row;
		UpdateFavouriteMenuItem(_contextMenuTarget);
		UpdateContinuousPlacementMenuItem();
		UpdateMirrorPlacementMenuItems();
		UpdatePlaceWithOverridesMenuItem();
		UpdatePlaceAtOffsetMenuItem();
	}

	private MenuItem CreateMirrorMenuItem(string header, PlacementMirrorMode mirrorMode)
	{
		MenuItem menuItem = new MenuItem
		{
			Header = header,
			Tag = mirrorMode
		};
		menuItem.Click += OnMirrorPlacementMenuItemClick;
		return menuItem;
	}

	private void UpdateContinuousPlacementMenuItem()
	{
		bool flag = AddinConfiguration.Settings?.EnableContinuousPlacementMode ?? false;
		_continuousPlacementMenuItem.Header = (flag ? "Place Continuously (On)" : "Place Continuously");
		_continuousPlacementMenuItem.IsChecked = flag;
		_stopContinuousPlacementMenuItem.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
	}

	private void UpdateMirrorPlacementMenuItems()
	{
		PlacementMirrorMode placementMirrorMode = AddinConfiguration.PlacementMirrorMode;
		_normalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.None;
		_horizontalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Horizontal;
		_verticalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Vertical;
		_bothMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Both;
	}

	private void UpdatePlaceWithOverridesMenuItem()
	{
		// One-time overrides are discovered from the selected template itself; they
		// do not require workflow-wide fields to be configured in Settings.
		_placeWithOverridesMenuItem.IsEnabled = _contextMenuTarget != null;
		_placeWithOverridesMenuItem.ToolTip = "Choose one-time attribute overrides for the next placement of this template.";
	}

	private void UpdatePlaceAtOffsetMenuItem()
	{
		_placeAtOffsetMenuItem.IsEnabled = _contextMenuTarget != null;
		_placeAtOffsetMenuItem.ToolTip = "Available for point templates. Click the insert point, then move around the distance ring to choose the offset direction. The original insert point remains the line split location.";
	}

	private void UpdateFavouriteMenuItem(DisplayTemplate template)
	{
		bool valueOrDefault = AddinConfiguration.Settings?.FavouriteTemplateKeys?.Exists((string k) => string.Equals(k, template.UniqueKey, StringComparison.OrdinalIgnoreCase)) == true;
		_favouriteMenuItem.Header = (valueOrDefault ? "Remove from Favourites" : "Add to Favourites");
	}

	private void OnFavouriteMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null)
		{
			editorDockpaneViewModel.ToggleFavouriteCommand.Execute(_contextMenuTarget);
		}
	}

	private void OnContinuousPlacementMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null)
		{
			editorDockpaneViewModel.ActivateContinuousPlacementCommand.Execute(_contextMenuTarget);
		}
	}

	private void OnStopContinuousPlacementMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel)
		{
			editorDockpaneViewModel.StopContinuousPlacementCommand.Execute(null);
		}
	}

	private void OnMirrorPlacementMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null && sender is MenuItem { Tag: var tag } && tag is PlacementMirrorMode item)
		{
			editorDockpaneViewModel.ActivateMirrorPlacementCommand.Execute(Tuple.Create(_contextMenuTarget, item));
		}
	}

	private void OnPlaceWithOverridesMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null)
		{
			editorDockpaneViewModel.PlaceWithOverridesCommand.Execute(_contextMenuTarget);
		}
	}

	private void OnPlaceAtOffsetMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null)
		{
			editorDockpaneViewModel.PlaceAtOffsetCommand.Execute(_contextMenuTarget);
		}
	}

	private static bool IsFromGroupToggleButton(DependencyObject source)
	{
		while (source != null)
		{
			if (source is Button { Tag: string tag } && tag == "GroupToggle")
			{
				return true;
			}
			source = GetParentObject(source);
		}
		return false;
	}

	private static DependencyObject GetParentObject(DependencyObject source)
	{
		if (source == null)
		{
			return null;
		}
		if (source is Visual || source is Visual3D)
		{
			return VisualTreeHelper.GetParent(source);
		}
		if (!(source is FrameworkContentElement { Parent: var parent }))
		{
			return LogicalTreeHelper.GetParent(source);
		}
		return parent;
	}

	private void OnTemplateViewChecked(object sender, RoutedEventArgs e)
	{
		if (sender is RadioButton { Tag: string tag } && !string.Equals(tag, _currentTemplateViewKey, StringComparison.OrdinalIgnoreCase))
		{
			SaveCurrentTemplateScrollOffset();
			_currentTemplateViewKey = tag;
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(RestoreCurrentTemplateScrollOffset), (DispatcherPriority)3, Array.Empty<object>());
		}
	}

	private void SaveCurrentTemplateScrollOffset()
	{
		ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>((DependencyObject)(object)listViewUnits);
		if (scrollViewer != null && !string.IsNullOrWhiteSpace(_currentTemplateViewKey))
		{
			_scrollOffsetsByView[_currentTemplateViewKey] = (scrollViewer.HorizontalOffset, scrollViewer.VerticalOffset);
		}
	}

	private void RestoreCurrentTemplateScrollOffset()
	{
		ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>((DependencyObject)(object)listViewUnits);
		if (scrollViewer != null)
		{
			if (!_scrollOffsetsByView.TryGetValue(_currentTemplateViewKey, out (double, double) value))
			{
				value = (0.0, 0.0);
			}
			scrollViewer.ScrollToHorizontalOffset(value.Item1);
			scrollViewer.ScrollToVerticalOffset(value.Item2);
		}
	}

	private static TChild FindVisualChild<TChild>(DependencyObject parent) where TChild : DependencyObject
	{
		if (parent == null)
		{
			return default(TChild);
		}
		int childrenCount = VisualTreeHelper.GetChildrenCount(parent);
		for (int i = 0; i < childrenCount; i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			TChild val = (TChild)(object)((child is TChild) ? child : null);
			if (val != null)
			{
				return val;
			}
			TChild val2 = FindVisualChild<TChild>(child);
			if (val2 != null)
			{
				return val2;
			}
		}
		return default(TChild);
	}

	private void OnPreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel)
		{
			if (_searchBox?.IsKeyboardFocusWithin == true)
			{
				if (e.Key == Key.Escape && !string.IsNullOrEmpty(editorDockpaneViewModel.SearchText))
				{
					editorDockpaneViewModel.ClearSearchCommand.Execute(null);
					e.Handled = true;
				}
				return;
			}
			if (listViewUnits?.IsKeyboardFocusWithin != true)
				return;
			if (e.Key == Key.Enter && !IsKeyboardFocusOnAction() && editorDockpaneViewModel.ActivateSelectedTemplateCommand.CanExecute(null))
			{
				editorDockpaneViewModel.ActivateSelectedTemplateCommand.Execute(null);
				e.Handled = true;
			}
			else if (e.Key == Key.Escape && editorDockpaneViewModel.DeactivateTemplateCommand.CanExecute(null))
			{
				editorDockpaneViewModel.DeactivateTemplateCommand.Execute(null);
				e.Handled = true;
			}
		}
	}

	private static bool IsKeyboardFocusOnAction()
		=> Keyboard.FocusedElement is ButtonBase or MenuItem or ComboBox;

	private static DataTemplate CreateTextCellTemplate(string bindingPath, bool trimOverflow = false)
	{
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(SearchHighlightTextBlock));
		frameworkElementFactory.SetBinding(SearchHighlightTextBlock.HighlightTextProperty, new Binding(bindingPath));
		frameworkElementFactory.SetBinding(SearchHighlightTextBlock.SearchTextProperty, new Binding("DataContext.SearchText")
		{
			RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(EditorDockpaneView), 1)
		});
		frameworkElementFactory.SetBinding(FrameworkElement.ToolTipProperty, new Binding(bindingPath));
		frameworkElementFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
		frameworkElementFactory.SetValue(TextBlock.TextTrimmingProperty, trimOverflow ? TextTrimming.CharacterEllipsis : TextTrimming.None);
		frameworkElementFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0.0, 0.0, 12.0, 0.0));
		return new DataTemplate
		{
			VisualTree = frameworkElementFactory
		};
	}

	private DataTemplate CreateNameCellTemplate(bool sidebar, bool compact)
	{
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(DockPanel));
		frameworkElementFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0.0, 0.0, 12.0, 0.0));
		frameworkElementFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory.SetValue(DockPanel.LastChildFillProperty, true);
		FrameworkElementFactory frameworkElementFactory2 = new FrameworkElementFactory(typeof(Button));
		frameworkElementFactory2.SetValue(FrameworkElement.MinWidthProperty, 0.0);
		frameworkElementFactory2.SetValue(FrameworkElement.WidthProperty, sidebar ? 22.0 : 16.0);
		frameworkElementFactory2.SetValue(FrameworkElement.HeightProperty, 22.0);
		frameworkElementFactory2.SetValue(FrameworkElement.VerticalAlignmentProperty, sidebar ? VerticalAlignment.Top : VerticalAlignment.Center);
		frameworkElementFactory2.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, sidebar ? 4 : 2, 0));
		frameworkElementFactory2.SetValue(Control.PaddingProperty, new Thickness(0.0));
		frameworkElementFactory2.SetValue(FrameworkElement.StyleProperty, CreateGroupToggleButtonStyle());
		frameworkElementFactory2.SetValue(FrameworkElement.TagProperty, "GroupToggle");
		frameworkElementFactory2.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnGroupToggleButtonClick));
		frameworkElementFactory2.SetBinding(UIElement.VisibilityProperty, new Binding("CanToggleGroup")
		{
			Converter = new BooleanToVisibilityConverter()
		});
		frameworkElementFactory2.SetValue(DockPanel.DockProperty, Dock.Left);
		frameworkElementFactory.AppendChild(frameworkElementFactory2);
		FrameworkElementFactory frameworkElementFactory3;
		if (sidebar)
		{
			frameworkElementFactory3 = new FrameworkElementFactory(typeof(StackPanel));
			frameworkElementFactory3.SetBinding(FrameworkElement.MarginProperty, new Binding("IsIndentedChild") { Converter = new ChildRowIndentConverter() });
			frameworkElementFactory3.SetBinding(FrameworkElement.ToolTipProperty, new Binding("FullDetails"));
			FrameworkElementFactory name = CreateHighlightedTextFactory("DisplayName");
			name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
			name.SetBinding(FrameworkElement.ToolTipProperty, new Binding("FullDetails"));
			frameworkElementFactory3.AppendChild(name);
			FrameworkElementFactory type = CreateHighlightedTextFactory("TemplateType");
			type.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			type.SetValue(UIElement.OpacityProperty, 0.78);
			frameworkElementFactory3.AppendChild(type);
			FrameworkElementFactory description = CreateHighlightedTextFactory("Description");
			description.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			description.SetValue(UIElement.OpacityProperty, 0.68);
			frameworkElementFactory3.AppendChild(description);
		}
		else
		{
			frameworkElementFactory3 = CreateHighlightedTextFactory("DisplayName");
			frameworkElementFactory3.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
			frameworkElementFactory3.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			frameworkElementFactory3.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
			frameworkElementFactory3.SetBinding(FrameworkElement.MarginProperty, new Binding("IsIndentedChild") { Converter = new ChildRowIndentConverter() });
		}
		frameworkElementFactory.AppendChild(frameworkElementFactory3);
		return new DataTemplate
		{
			VisualTree = frameworkElementFactory
		};
	}

	private void OnGroupToggleButtonClick(object sender, RoutedEventArgs e)
	{
		ListView itemsControl = listViewUnits;
		object originalSource = e.OriginalSource;
		ListViewItem listViewItem = ItemsControl.ContainerFromElement(itemsControl, (DependencyObject)((originalSource is DependencyObject) ? originalSource : null)) as ListViewItem;
		object obj = listViewItem?.DataContext;
		DisplayTemplate template = obj as DisplayTemplate;
		if (template != null && base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel)
		{
			ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>((DependencyObject)(object)listViewUnits);
			double originalVerticalOffset = scrollViewer?.VerticalOffset ?? 0.0;
			double num;
			if (scrollViewer != null)
			{
				Point val = listViewItem.TransformToAncestor(scrollViewer).Transform(new Point(0.0, 0.0));
				num = val.Y;
			}
			else
			{
				num = 0.0;
			}
			double originalGroupY = num;
			editorDockpaneViewModel.ToggleGroupExpansion(template);
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)delegate
			{
				RestoreExpandedGroupPosition(template, originalVerticalOffset, originalGroupY);
			}, (DispatcherPriority)3, Array.Empty<object>());
			e.Handled = true;
		}
	}

	private void RestoreExpandedGroupPosition(DisplayTemplate template, double originalVerticalOffset, double originalGroupY)
	{
		ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>((DependencyObject)(object)listViewUnits);
		ListViewItem listViewItem = listViewUnits.ItemContainerGenerator.ContainerFromItem(template) as ListViewItem;
		if (scrollViewer != null && listViewItem != null)
		{
			listViewUnits.UpdateLayout();
			Point val = listViewItem.TransformToAncestor(scrollViewer).Transform(new Point(0.0, 0.0));
			double y = val.Y;
			scrollViewer.ScrollToVerticalOffset(Math.Max(0.0, originalVerticalOffset + y - originalGroupY));
		}
	}

	private static Style CreateGroupToggleButtonStyle()
	{
		var nativeStyle = Application.Current?.TryFindResource("Esri_ButtonBorderless") as Style;
		var style = new Style(typeof(Button), nativeStyle);
		style.Setters.Add(new Setter(ContentControl.ContentProperty, "▸"));
		style.Setters.Add(new Setter(AutomationProperties.NameProperty, "Expand group"));
		style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Expand group"));

		var expanded = new DataTrigger { Binding = new Binding("IsExpanded"), Value = true };
		expanded.Setters.Add(new Setter(ContentControl.ContentProperty, "▾"));
		expanded.Setters.Add(new Setter(AutomationProperties.NameProperty, "Collapse group"));
		expanded.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Collapse group"));
		style.Triggers.Add(expanded);
		return style;
	}

	private static FrameworkElementFactory CreateHighlightedTextFactory(string bindingPath)
	{
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(SearchHighlightTextBlock));
		frameworkElementFactory.SetBinding(SearchHighlightTextBlock.HighlightTextProperty, new Binding(bindingPath));
		frameworkElementFactory.SetBinding(SearchHighlightTextBlock.SearchTextProperty, new Binding("DataContext.SearchText")
		{
			RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(EditorDockpaneView), 1)
		});
		frameworkElementFactory.SetBinding(FrameworkElement.ToolTipProperty, new Binding(bindingPath));
		return frameworkElementFactory;
	}

	private void QueueAutoSizeColumns()
	{
		if (listViewUnits != null)
		{
			((DispatcherObject)listViewUnits).Dispatcher.BeginInvoke((Delegate)new Action(AutoSizeColumns), (DispatcherPriority)4, Array.Empty<object>());
		}
	}

	private void AutoSizeColumns()
	{
		if (listViewUnits?.Items != null && _nameColumn != null && _typeColumn != null && _descriptionColumn != null)
		{
			double availableWidth = Math.Max(0, listViewUnits.ActualWidth - 24);
			if (IsSidebarLayout)
			{
				_nameColumn.Width = availableWidth;
				return;
			}
			_nameColumn.Width = availableWidth * 0.42;
			_typeColumn.Width = availableWidth * 0.24;
			_descriptionColumn.Width = availableWidth - _nameColumn.Width - _typeColumn.Width;
		}
	}

	private static Button CreateSortableHeader(string text, string sortField)
	{
		Button button = new Button
		{
			Content = text,
			CommandParameter = sortField,
			HorizontalContentAlignment = HorizontalAlignment.Left,
			Padding = new Thickness(0.0),
			Margin = new Thickness(0.0),
			Foreground = GetTableHeaderForeground(),
			Style = CreateHeaderButtonStyle()
		};
		AutomationProperties.SetName(button, "Sort by " + text);
		button.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		button.SetBinding(ButtonBase.CommandProperty, new Binding("SortCommand"));
		return button;
	}

	private static Brush GetTableHeaderForeground()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? Brushes.White : SystemColors.ControlTextBrush;
	}

	private static Brush GetPrimaryForegroundBrush()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(238, 238, 238)) : new SolidColorBrush(Color.FromRgb(32, 32, 32));
	}

	private static Brush GetMutedForegroundBrush()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(174, 174, 174)) : new SolidColorBrush(Color.FromRgb(96, 96, 96));
	}

	private static Brush GetPanelBackgroundBrush()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(45, 45, 48)) : new SolidColorBrush(Color.FromRgb(247, 247, 247));
	}

	private static Brush GetTableBackgroundBrush()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(28, 28, 28)) : Brushes.White;
	}

	private static Brush GetSubtleBorderBrush()
	{
		return ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(86, 86, 86)) : new SolidColorBrush(Color.FromRgb(196, 196, 196));
	}

	private static Style CreateTemplateListItemStyle(bool compact)
	{
		Style style = new Style(typeof(ListViewItem));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Esri_TextControlBrush")));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0.0)));
		style.Setters.Add(new Setter(Control.PaddingProperty, compact ? new Thickness(3.0, 0.0, 3.0, 0.0) : new Thickness(4.0, 2.0, 4.0, 2.0)));
		style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, compact ? 24.0 : 30.0));
		ControlTemplate controlTemplate = new ControlTemplate(typeof(ListViewItem));
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(Border));
		frameworkElementFactory.SetBinding(Border.BackgroundProperty, new Binding("Background")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		FrameworkElementFactory frameworkElementFactory2 = new FrameworkElementFactory(typeof(GridViewRowPresenter));
		frameworkElementFactory2.SetBinding(GridViewRowPresenter.ContentProperty, new Binding());
		frameworkElementFactory2.SetBinding(GridViewRowPresenterBase.ColumnsProperty, new Binding("View.Columns")
		{
			RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListView), 1)
		});
		frameworkElementFactory2.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory2.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory.AppendChild(frameworkElementFactory2);
		controlTemplate.VisualTree = frameworkElementFactory;
		style.Setters.Add(new Setter(Control.TemplateProperty, controlTemplate));
		Trigger trigger = new Trigger
		{
			Property = UIElement.IsMouseOverProperty,
			Value = true
		};
		trigger.Setters.Add(new Setter(Control.BackgroundProperty, ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(40, 48, 56)) : new SolidColorBrush(Color.FromRgb(232, 242, 252))));
		style.Triggers.Add(trigger);
		Trigger alternatingRowTrigger = new Trigger
		{
			Property = ItemsControl.AlternationIndexProperty,
			Value = 1
		};
		alternatingRowTrigger.Setters.Add(new Setter(Control.BackgroundProperty,
			((int)FrameworkApplication.ApplicationTheme == 1)
				? new SolidColorBrush(Color.FromRgb(33, 33, 33))
				: new SolidColorBrush(Color.FromRgb(248, 250, 252))));
		style.Triggers.Insert(0, alternatingRowTrigger);
		Trigger trigger2 = new Trigger
		{
			Property = ListBoxItem.IsSelectedProperty,
			Value = true
		};
		trigger2.Setters.Add(new Setter(Control.BackgroundProperty, ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(24, 74, 116)) : new SolidColorBrush(Color.FromRgb(210, 231, 250))));
		trigger2.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(51, 153, byte.MaxValue))));
		trigger2.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(3.0, 0.0, 0.0, 0.0)));
		trigger2.Setters.Add(new Setter(Control.ForegroundProperty, ((int)FrameworkApplication.ApplicationTheme == 1) ? Brushes.White : Brushes.Black));
		style.Triggers.Add(trigger2);
		MultiTrigger multiTrigger = new MultiTrigger
		{
			Conditions =
			{
				new Condition(ListBoxItem.IsSelectedProperty, true),
				new Condition(UIElement.IsMouseOverProperty, true)
			}
		};
		multiTrigger.Setters.Add(new Setter(Control.BackgroundProperty, ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(28, 86, 132)) : new SolidColorBrush(Color.FromRgb(198, 224, 248))));
		style.Triggers.Add(multiTrigger);
		Trigger focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
		focusTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
		focusTrigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
		style.Triggers.Add(focusTrigger);
		return style;
	}

	private static Style CreateHeaderButtonStyle()
	{
		Style style = new Style(typeof(Button));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0.0)));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0.0)));
		ControlTemplate controlTemplate = new ControlTemplate(typeof(Button));
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(Border));
		frameworkElementFactory.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
		frameworkElementFactory.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
		FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
		content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
		content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory.AppendChild(content);
		controlTemplate.VisualTree = frameworkElementFactory;
		style.Setters.Add(new Setter(Control.TemplateProperty, controlTemplate));
		Trigger focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
		focusTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
		focusTrigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
		style.Triggers.Add(focusTrigger);
		return style;
	}

	private static Style CreateClearSearchButtonStyle()
	{
		var nativeStyle = Application.Current?.TryFindResource("Esri_ButtonBorderless") as Style;
		Style style = new Style(typeof(Button), nativeStyle);
		style.Triggers.Add(new DataTrigger
		{
			Binding = new Binding("SearchText"),
			Value = string.Empty,
			Setters = { (SetterBase)new Setter(UIElement.VisibilityProperty, Visibility.Collapsed) }
		});
		return style;
	}

	private static Grid CreateSidebarFilterRow(params RadioButton[] buttons)
	{
		var row = new Grid();
		foreach (RadioButton button in buttons)
		{
			if (row.ColumnDefinitions.Count > 0)
			{
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarFilterGap) });
			}

			Grid.SetColumn(button, row.ColumnDefinitions.Count);
			row.ColumnDefinitions.Add(new ColumnDefinition());
			button.Margin = new Thickness(0);
			row.Children.Add(button);
		}
		return row;
	}

	private RadioButton CreateRadioButton(string text, string bindingPath, bool compact, string viewKey = null)
	{
		RadioButton radioButton = new RadioButton
		{
			Content = text,
			Tag = viewKey ?? text,
			GroupName = "TemplateView",
			Margin = new Thickness(0, 0, compact ? 4 : 6, 0),
			Padding = (compact ? new Thickness(8.0, 3.0, 8.0, 3.0) : new Thickness(10.0, 4.0, 10.0, 4.0)),
			Style = CreateSegmentedRadioButtonStyle()
		};
		radioButton.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		AutomationProperties.SetName(radioButton, viewKey ?? text);
		radioButton.Checked += OnTemplateViewChecked;
		radioButton.SetBinding(ToggleButton.IsCheckedProperty, new Binding(bindingPath)
		{
			Mode = BindingMode.TwoWay
		});
		return radioButton;
	}

	private static Style CreateSegmentedRadioButtonStyle()
	{
		Style style = new Style(typeof(RadioButton));
		style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Esri_ControlBackgroundBrush")));
		style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("Esri_BorderBrush")));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1.0)));
		ControlTemplate controlTemplate = new ControlTemplate(typeof(RadioButton));
		FrameworkElementFactory frameworkElementFactory = new FrameworkElementFactory(typeof(Border));
		frameworkElementFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(0.0));
		frameworkElementFactory.SetBinding(Border.BackgroundProperty, new Binding("Background")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		FrameworkElementFactory frameworkElementFactory2 = new FrameworkElementFactory(typeof(ContentPresenter));
		frameworkElementFactory2.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
		frameworkElementFactory2.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory2.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding")
		{
			RelativeSource = RelativeSource.TemplatedParent
		});
		frameworkElementFactory.AppendChild(frameworkElementFactory2);
		controlTemplate.VisualTree = frameworkElementFactory;
		style.Setters.Add(new Setter(Control.TemplateProperty, controlTemplate));
		Trigger trigger = new Trigger
		{
			Property = ToggleButton.IsCheckedProperty,
			Value = true
		};
		trigger.Setters.Add(new Setter(Control.BackgroundProperty, ((int)FrameworkApplication.ApplicationTheme == 1) ? new SolidColorBrush(Color.FromRgb(35, 82, 130)) : new SolidColorBrush(Color.FromRgb(214, 234, 252))));
		trigger.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(51, 153, byte.MaxValue))));
		style.Triggers.Add(trigger);
		Trigger focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
		focusTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
		focusTrigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(2)));
		style.Triggers.Add(focusTrigger);
		return style;
	}
}
