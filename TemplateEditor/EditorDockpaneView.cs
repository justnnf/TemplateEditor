using System;
using System.Collections.Generic;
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
using ArcGIS.Desktop.Framework.Controls;

namespace TemplateEditor;

public class EditorDockpaneView : UserControl
{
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

	private MenuItem _templateListMenuItem;

	private MenuItem _placeWithOverridesMenuItem;

	private MenuItem _placeAtOffsetMenuItem;

	private ContextMenu _itemContextMenu;
	private TreeView _browseTree;

	private readonly Dictionary<string, (double HorizontalOffset, double VerticalOffset)> _scrollOffsetsByView = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);

	private string _currentTemplateViewKey = "All";
	private string _lastFlatTemplateViewKey = "All";

	private bool _lastCompactLayout;

	private bool _lastSidebarLayout;

	private bool IsCompactLayout => AddinConfiguration.Settings?.UseCompactDockpaneLayout ?? false;

	private bool IsSidebarLayout => AddinConfiguration.Settings?.UseSidebarDockpaneLayout ?? true;

	public EditorDockpaneView()
	{
		try
		{
			LogService.Write("EditorDockpaneView constructor starting.");
			_currentTemplateViewKey = "All";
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
			UIElement element = CreateFilterPanel(flag, sidebar);
			Grid.SetRow(element, 0);
			grid.Children.Add(element);
			UIElement element2 = CreateTemplateListHost(flag, sidebar);
			Grid.SetRow(element2, 1);
			grid.Children.Add(element2);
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
		UpdateTypeViewLayout();
		EditorDockpaneViewModel.RefreshSettingsStatus();
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		AddinConfiguration.SettingsChanged -= OnSettingsChanged;
	}

	private void OnSettingsChanged()
	{
		EditorDockpaneViewModel.RefreshSettingsStatus();
		bool isCompactLayout = IsCompactLayout;
		bool isSidebarLayout = IsSidebarLayout;
		if (isCompactLayout != _lastCompactLayout || isSidebarLayout != _lastSidebarLayout)
		{
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(InitializeComponent), (DispatcherPriority)3, Array.Empty<object>());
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
#if TEMPLATE_ADMINISTRATION
		var adminIndicator = new Administration.AdministrationIndicator { Margin = new Thickness(0, 0, 0, 6) };
		adminIndicator.SetBinding(Administration.AdministrationIndicator.StatusProperty, new Binding(nameof(EditorDockpaneViewModel.AdministrationStatus)));
		grid.Children.Add(adminIndicator);
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
#endif
		Grid grid2 = new Grid
		{
			MinWidth = 0
		};
		Border searchFrame = new Border
		{
			Child = grid2,
			BorderThickness = new Thickness(1),
			Margin = new Thickness(0, compact ? 5 : 7, 0, sidebar ? SidebarFilterGap : 6)
		};
		searchFrame.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
		searchFrame.SetResourceReference(Border.BackgroundProperty, "Esri_ControlBackgroundBrush");
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid2.Children.Add(CreateSearchFilterButton());
		TextBox searchBox = new TextBox
		{
			Padding = (compact ? new Thickness(24.0, 3.0, 4.0, 3.0) : new Thickness(28.0, 5.0, 4.0, 5.0)),
			BorderThickness = new Thickness(0),
			BorderBrush = GetSubtleBorderBrush(),
			Background = Brushes.Transparent,
			Foreground = GetPrimaryForegroundBrush()
		};
		_searchBox = searchBox;
		searchBox.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		searchBox.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
		AutomationProperties.SetName(searchBox, "Search templates");
		searchBox.SetBinding(TextBox.TextProperty, new Binding("SearchText")
		{
			UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
		});
		searchBox.SetBinding(AutomationProperties.HelpTextProperty, new Binding("TemplateCount"));
		Grid.SetColumn(searchBox, 1);
		grid2.Children.Add(searchBox);
		Button searchIcon = new Button
		{
			Content = "⌕",
			Width = compact ? 22 : 26,
			Padding = new Thickness(0),
			BorderThickness = new Thickness(0),
			Style = CreateSearchActionButtonStyle(),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Stretch,
			ToolTip = "Search templates"
		};
		AutomationProperties.SetName(searchIcon, "Search templates");
		ToolTipService.SetInitialShowDelay(searchIcon, 1200);
		Grid.SetColumn(searchIcon, 1);
		grid2.Children.Add(searchIcon);
		TextBlock placeholder = new TextBlock
		{
			Text = "Search Templates",
			FontStyle = FontStyles.Italic,
			TextTrimming = TextTrimming.CharacterEllipsis,
			Foreground = GetMutedForegroundBrush(),
			Margin = new Thickness(compact ? 24.0 : 28.0, 0.0, 4.0, 0.0),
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
			searchFrame.SetResourceReference(Border.BorderBrushProperty, SystemColors.HighlightBrushKey);
			UpdatePlaceholderVisibility();
		};
		searchBox.LostKeyboardFocus += delegate
		{
			searchFrame.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
			UpdatePlaceholderVisibility();
		};
		searchBox.Loaded += delegate
		{
			UpdatePlaceholderVisibility();
		};
		Grid.SetColumn(placeholder, 1);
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
		Grid.SetColumn(resultCount, 2);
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
		ToolTipService.SetInitialShowDelay(button, 1200);
		button.SetResourceReference(Control.ForegroundProperty, "Esri_TextStyleSubduedBrush");
		button.Click += (_, _) => searchBox.Focus();
		button.SetBinding(ButtonBase.CommandProperty, new Binding("ClearSearchCommand"));
		button.Style = CreateClearSearchButtonStyle();
		Grid.SetColumn(button, 3);
		grid2.Children.Add(button);
		Button recentSearches = new Button
		{
			Width = compact ? 22 : 26,
			MinWidth = 0,
			Padding = new Thickness(0),
			Margin = new Thickness(0),
			BorderThickness = new Thickness(1, 0, 0, 0),
			Style = CreateSearchActionButtonStyle(),
			ToolTip = "Recent template searches"
		};
		ToolTipService.SetInitialShowDelay(recentSearches, 1200);
		ToolTipService.SetBetweenShowDelay(recentSearches, 1200);
		System.Windows.Shapes.Path chevron = new System.Windows.Shapes.Path
		{
			Data = Geometry.Parse("M 1,2 L 6,7 L 11,2"),
			Width = 12,
			Height = 9,
			StrokeThickness = 1.5,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			StrokeLineJoin = PenLineJoin.Round,
			Stretch = Stretch.None
		};
		chevron.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Esri_TextControlBrush");
		recentSearches.Content = chevron;
		recentSearches.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		AutomationProperties.SetName(recentSearches, "Recent template searches");
		Grid.SetColumn(recentSearches, 4);
		grid2.Children.Add(recentSearches);
		void RecordSearch()
		{
			AddinConfiguration.RecordRecentTemplateSearch(searchBox.Text);
			recentSearches.IsEnabled = AddinConfiguration.Settings?.RecentTemplateSearches?.Count > 0;
		}
		searchBox.KeyDown += (_, args) =>
		{
			if (args.Key != Key.Enter) return;
			RecordSearch();
			args.Handled = true;
		};
		searchIcon.Click += (_, _) => RecordSearch();
		recentSearches.IsEnabled = AddinConfiguration.Settings?.RecentTemplateSearches?.Count > 0;
		StackPanel historyItems = new StackPanel();
		Border historyFrame = new Border { Child = historyItems, BorderThickness = new Thickness(1) };
		historyFrame.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
		historyFrame.SetResourceReference(Border.BackgroundProperty, "Esri_ControlBackgroundBrush");
		Popup history = new Popup
		{
			PlacementTarget = searchFrame,
			Placement = PlacementMode.Bottom,
			StaysOpen = true,
			AllowsTransparency = true,
			Child = historyFrame
		};
		Window popupHost = null;
		MouseButtonEventHandler closeOutside = (_, _) =>
		{
			if (!recentSearches.IsMouseOver) history.IsOpen = false;
		};
		EventHandler closeOnDeactivate = (_, _) => history.IsOpen = false;
		history.Opened += (_, _) =>
		{
			popupHost = Window.GetWindow(this);
			if (popupHost == null) return;
			popupHost.PreviewMouseDown += closeOutside;
			popupHost.Deactivated += closeOnDeactivate;
		};
		history.Closed += (_, _) =>
		{
			if (popupHost != null)
			{
				popupHost.PreviewMouseDown -= closeOutside;
				popupHost.Deactivated -= closeOnDeactivate;
				popupHost = null;
			}
			if (!searchBox.IsKeyboardFocusWithin)
				searchFrame.SetResourceReference(Border.BorderBrushProperty, "Esri_BorderBrush");
			recentSearches.ClearValue(Control.BackgroundProperty);
			recentSearches.BorderThickness = new Thickness(1, 0, 0, 0);
			recentSearches.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		};
		recentSearches.Click += (_, _) =>
		{
			if (history.IsOpen)
			{
				history.IsOpen = false;
				return;
			}
			historyItems.Children.Clear();
			historyFrame.Width = searchFrame.ActualWidth;
			TextBlock heading = new TextBlock
			{
				Text = "Recent Searches",
				FontWeight = FontWeights.SemiBold,
				Margin = new Thickness(12, 10, 12, 12),
				IsHitTestVisible = false
			};
			heading.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextControlBrush");
			historyItems.Children.Add(heading);
			var searches = AddinConfiguration.Settings?.RecentTemplateSearches;
			if (searches != null)
				foreach (string query in searches.ToList())
				{
					Grid row = new Grid();
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
					Button queryButton = new Button
					{
						Content = new TextBlock { Text = query, TextTrimming = TextTrimming.CharacterEllipsis },
						Style = CreateHistoryRowButtonStyle(),
						Padding = new Thickness(12, 8, 30, 8),
						HorizontalAlignment = HorizontalAlignment.Stretch
					};
					queryButton.Click += (_, _) =>
					{
						searchBox.Text = query;
						searchBox.Focus();
						searchBox.CaretIndex = searchBox.Text.Length;
						history.IsOpen = false;
					};
					Grid.SetColumnSpan(queryButton, 2);
					row.Children.Add(queryButton);
					Button remove = new Button
					{
						Width = 22, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0),
						Style = CreateHistoryRemoveButtonStyle(),
						ToolTip = "Remove recent search"
					};
					remove.Content = new System.Windows.Shapes.Path
					{
						Data = Geometry.Parse("M 1,1 L 11,11 M 11,1 L 1,11"),
						Width = 12, Height = 12, StrokeThickness = 2.2,
						Stroke = new SolidColorBrush(Color.FromRgb(212, 81, 50)),
						StrokeStartLineCap = PenLineCap.Square,
						StrokeEndLineCap = PenLineCap.Square,
						Stretch = Stretch.None
					};
					ToolTipService.SetInitialShowDelay(remove, 1200);
					ToolTipService.SetBetweenShowDelay(remove, 1200);
					AutomationProperties.SetName(remove, "Remove recent search " + query);
					Grid.SetColumn(remove, 1);
					row.Children.Add(remove);
					remove.Click += (_, args) =>
					{
						AddinConfiguration.RemoveRecentTemplateSearch(query);
						historyItems.Children.Remove(row);
						recentSearches.IsEnabled = AddinConfiguration.Settings?.RecentTemplateSearches?.Count > 0;
						if (!recentSearches.IsEnabled) history.IsOpen = false;
						args.Handled = true;
					};
					historyItems.Children.Add(row);
				}
			Border divider = new Border { Height = 1, Margin = new Thickness(0, 3, 0, 0) };
			divider.SetResourceReference(Border.BackgroundProperty, "Esri_BorderBrush");
			historyItems.Children.Add(divider);
			Button clearHistory = new Button
			{
				Content = "Clear History",
				Style = CreateHistoryRowButtonStyle(),
				Padding = new Thickness(12, 8, 12, 8),
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			clearHistory.Click += (_, _) =>
			{
				AddinConfiguration.ClearRecentTemplateSearches();
				recentSearches.IsEnabled = false;
				history.IsOpen = false;
			};
			historyItems.Children.Add(clearHistory);
			searchFrame.SetResourceReference(Border.BorderBrushProperty, SystemColors.HighlightBrushKey);
			recentSearches.SetResourceReference(Control.BackgroundProperty, "Esri_BackgroundHoverSelectedBrush");
			recentSearches.BorderThickness = new Thickness(1);
			recentSearches.SetResourceReference(Control.BorderBrushProperty, SystemColors.HighlightBrushKey);
			history.IsOpen = true;
		};
		grid2.SizeChanged += (_, _) => resultCount.Visibility = grid2.ActualWidth < 360 ? Visibility.Collapsed : Visibility.Visible;
		var tabsRow = new DockPanel { LastChildFill = true };
		var menuButton = CreateDockpaneMenuButton();
		menuButton.Margin = new Thickness(4, 0, 0, 0);
		DockPanel.SetDock(menuButton, Dock.Right);
		tabsRow.Children.Add(menuButton);

		var tabs = new WrapPanel { Orientation = Orientation.Horizontal };
		tabs.Children.Add(CreateRadioButton("All", "ShowAllTemplates", compact));
		tabs.Children.Add(CreateRadioButton("Recents", "ShowRecentTemplates", compact, "Recent"));
		tabs.Children.Add(CreateRadioButton("Favourites", "ShowFavouriteTemplates", compact, "Favourites"));
		tabsRow.Children.Add(tabs);

		var panel = new StackPanel();
		panel.Children.Add(tabsRow);
		panel.Children.Add(searchFrame);
#if TEMPLATE_ADMINISTRATION
		Grid.SetRow(panel, 1);
#endif
		grid.Children.Add(panel);
		return grid;
		void UpdatePlaceholderVisibility()
		{
			placeholder.Visibility = ((!string.IsNullOrWhiteSpace(searchBox.Text) || searchBox.IsKeyboardFocusWithin) ? Visibility.Collapsed : Visibility.Visible);
		}
	}

	private Button CreateSearchFilterButton()
	{
		var icon = new System.Windows.Shapes.Path
		{
			Data = Geometry.Parse("M 1,2 L 15,2 L 10,8 L 10,14 L 6,12 L 6,8 Z"), Width = 15, Height = 14,
			StrokeThickness = 1.4, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center
		};
		icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Esri_TextControlBrush");
		var count = new TextBlock { Margin = new Thickness(3, 0, 0, 0), FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
		count.SetResourceReference(TextBlock.ForegroundProperty, "Esri_TextCaptionActiveBrush");
		count.SetBinding(TextBlock.TextProperty, new Binding(nameof(EditorDockpaneViewModel.ActiveSearchFilterText)));
		var content = new StackPanel { Orientation = Orientation.Horizontal };
		content.Children.Add(icon);
		content.Children.Add(count);
		var button = new Button
		{
			MinWidth = 28, Padding = new Thickness(5, 0, 5, 0), BorderThickness = new Thickness(0, 0, 1, 0),
			Style = CreateSearchActionButtonStyle(), Content = content, ToolTip = "Search filters"
		};
		button.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		AutomationProperties.SetName(button, "Template search filters");
		var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = button };
		button.ContextMenu = menu;
		menu.Opened += (_, _) =>
		{
			menu.Items.Clear();
			if (DataContext is not EditorDockpaneViewModel model) return;
			var filters = model.SearchFilters;
			void Add(string title, string current, Action<string> choose, params (string Label, string Value)[] options)
			{
				bool IsSelected(string value) => string.Equals(value, current, StringComparison.OrdinalIgnoreCase);
				var group = new MenuItem { Header = title + "  ·  " + options.FirstOrDefault(option => IsSelected(option.Value)).Label };
				foreach (var (label, value) in options)
				{
					var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = IsSelected(value) };
					item.Click += (_, _) => choose(value);
					group.Items.Add(item);
				}
				menu.Items.Add(group);
			}
			Add("Status", filters.Status, value => model.SetSearchFilters(filters with { Status = value }),
				("Use settings (" + model.DefaultPublicationFilter + ")", "Use settings"),
				("All statuses", "All statuses"), ("Active", "Active"), ("Obsolete", "Obsolete"));
#if TEMPLATE_ADMINISTRATION
			Add("Library state", filters.LibraryState, value => model.SetSearchFilters(filters with { LibraryState = value }),
				("All states", "All states"), ("Published", "Published"), ("Working", "Working"), ("Retired", "Retired"));
#endif
			var categories = model.SearchCategories.Concat(new[] { filters.Category }).Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(category => category, StringComparer.OrdinalIgnoreCase)
				.Select(category => (TemplateSearchFilters.CategoryLabel(category), category)).ToArray();
			Add("Category", filters.Category, value => model.SetSearchFilters(filters with { Category = value }), categories);
			Add("Template kind", filters.Kind, value => model.SetSearchFilters(filters with { Kind = value }),
				("Any kind", "Any kind"), ("Standalone", "Standalone"), ("Groups", "Groups"));
			Add("Placement", filters.Placement, value => model.SetSearchFilters(filters with { Placement = value }),
				("Any placement", "Any placement"), ("Points", "Points"), ("Lines", "Lines"),
				("Polygons", "Polygons"), ("Table records", "Table records"), ("Mixed geometry", "Mixed geometry"));
			menu.Items.Add(new Separator());
			var reset = new MenuItem { Header = "Reset search filters", IsEnabled = filters != TemplateSearchFilters.Default };
			reset.Click += (_, _) => model.SetSearchFilters(TemplateSearchFilters.Default);
			menu.Items.Add(reset);
		};
		button.Click += (_, _) => menu.IsOpen = !menu.IsOpen;
		return button;
	}

	private UIElement CreateTemplateListHost(bool compact, bool sidebar)
	{
		Grid host = new Grid();
		InitializeTemplateContextMenu();
		TemplateBrowseTreeView tree = new TemplateBrowseTreeView();
		_browseTree = tree.Tree;
		tree.Tree.ContextMenu = _itemContextMenu;
		tree.Tree.ContextMenuOpening += OnContextMenuOpening;
		host.Children.Add(tree);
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

	private BurgerButton CreateDockpaneMenuButton()
	{
		var menu = new ContextMenu();
		var reload = new MenuItem { Header = "_Reload Templates", Icon = CreateMenuIcon("GenericRefresh16") };
		reload.SetBinding(MenuItem.CommandProperty, new Binding($"{nameof(DataContext)}.{nameof(EditorDockpaneViewModel.ReloadConfigCommand)}")
		{
			Source = this
		});
		var compact = new MenuItem { Header = "_Compact Layout", Icon = CreateMenuIcon("GenericList16"), IsCheckable = true };
		compact.Click += (_, _) =>
		{
			var settings = AddinConfiguration.Settings?.Clone() ?? new TemplateEditorSettings();
			settings.UseCompactDockpaneLayout = compact.IsChecked;
			AddinConfiguration.ApplySettings(settings);
		};
		menu.Opened += (_, _) => compact.IsChecked = IsCompactLayout;

		var overrides = new MenuItem { Header = "Session _Overrides…", Icon = CreateMenuIcon("EditingAttributesWindowShow16") };
		overrides.Click += (_, _) => TemplateSettingsButton.OpenSettings(showAttributeOverrides: true);
		var settingsItem = new MenuItem { Header = "Template _Settings…", Icon = CreateMenuIcon("OptionsGeneralSettings16") };
		settingsItem.Click += (_, _) => TemplateSettingsButton.OpenSettings();
		var validate = new MenuItem { Header = "_Validate Configuration…", Icon = CreateMenuIcon("TaskValidate16") };
		validate.Click += (_, _) => TaskObservationService.Forget(
			EditorDockpaneViewModel.RunConfigurationValidationAsync(showReport: true), "Configuration validation failed.");
		menu.Items.Add(reload);
		menu.Items.Add(validate);
#if TEMPLATE_ADMINISTRATION
		var health = new MenuItem { Header = "Library _Health...", Icon = CreateMenuIcon("TaskValidate16") };
		health.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.OpenHealthAsync(), "Library health report failed.");
		menu.Items.Add(health);
		var createTemplate = new MenuItem { Header = "_Create Template from Selection…", Icon = CreateMenuIcon("EditingOrganizeTemplates16") };
		createTemplate.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.CreateAsync(), "Template capture failed.");
		menu.Items.Add(createTemplate);
		var retiredTemplates = new MenuItem { Header = "_Retired Templates…", Icon = CreateMenuIcon("GeodatabaseConnectionTime16") };
		retiredTemplates.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.OpenRetiredAsync(), "Retired templates could not be opened.");
		menu.Items.Add(retiredTemplates);
		var manageCategories = new MenuItem { Header = "_Manage Templates...", Icon = CreateMenuIcon("Legend16") };
		manageCategories.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.ManageCategoriesAsync(), "Category maintenance failed.");
		menu.Items.Add(manageCategories);
		var verifyWorking = new MenuItem { Header = "Verify _Working Library…", Icon = CreateMenuIcon("TaskValidate16") };
		verifyWorking.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.VerifyWorkingLibraryAsync(), "Working-library verification failed.");
		menu.Items.Add(verifyWorking);
		var exportWorking = new MenuItem { Header = "Export _JSON Preview…", Icon = CreateMenuIcon("GenericExport16") };
		exportWorking.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.ExportPreviewAsync(), "Working preview export failed.");
		menu.Items.Add(exportWorking);
		var workingLibrary = new MenuItem { Header = "W_orking Library…", Icon = CreateMenuIcon("Geodatabase16") };
		workingLibrary.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.OpenWorkingLibraryAsync(), "Working library could not be opened.");
		menu.Items.Add(workingLibrary);
		var namedDrafts = new MenuItem { Header = "_Named Drafts…", Icon = CreateMenuIcon("EditCopy16") };
		namedDrafts.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.OpenNamedDraftsAsync(), "Named drafts could not be opened.");
		menu.Items.Add(namedDrafts);
		var releases = new MenuItem { Header = "_Library History and Publishing…", Icon = CreateMenuIcon("GenericHistory16") };
		releases.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.OpenReleasesAsync(), "Template releases could not be opened.");
		menu.Items.Add(releases);
#endif
		menu.Items.Add(new Separator());
		menu.Items.Add(compact);
		menu.Items.Add(new Separator());
		menu.Items.Add(overrides);
		menu.Items.Add(settingsItem);

		var button = new BurgerButton
		{
			PopupMenu = menu,
			ToolTip = "Templates menu",
			VerticalAlignment = VerticalAlignment.Center
		};
		AutomationProperties.SetName(button, "Templates menu");
		return button;
	}

	private static Image CreateMenuIcon(string resourceKey)
	{
		var icon = new Image { Width = 16, Height = 16 };
		icon.SetResourceReference(Image.SourceProperty, resourceKey);
		return icon;
	}

	private void InitializeTemplateContextMenu()
	{
		_continuousPlacementMenuItem = new MenuItem { Header = "Place Continuously", Icon = CreateMenuIcon("SliderRepeat16") };
		_continuousPlacementMenuItem.Click += OnContinuousPlacementMenuItemClick;
		_stopContinuousPlacementMenuItem = new MenuItem { Header = "Stop Continuous Placement", Icon = CreateMenuIcon("GenericStop16") };
		_stopContinuousPlacementMenuItem.Click += OnStopContinuousPlacementMenuItemClick;
		_mirrorPlacementMenuItem = new MenuItem { Header = "Mirror Placement", Icon = CreateMenuIcon("EditingMirrorTool16") };
		_normalMirrorMenuItem = CreateMirrorMenuItem("Normal", PlacementMirrorMode.None);
		_horizontalMirrorMenuItem = CreateMirrorMenuItem("Mirror Horizontal", PlacementMirrorMode.Horizontal);
		_verticalMirrorMenuItem = CreateMirrorMenuItem("Mirror Vertical", PlacementMirrorMode.Vertical);
		_bothMirrorMenuItem = CreateMirrorMenuItem("Mirror Both", PlacementMirrorMode.Both);
		_mirrorPlacementMenuItem.Items.Add(_normalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(new Separator());
		_mirrorPlacementMenuItem.Items.Add(_horizontalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(_verticalMirrorMenuItem);
		_mirrorPlacementMenuItem.Items.Add(_bothMirrorMenuItem);
		_templateListMenuItem = new MenuItem();
		_templateListMenuItem.Click += OnTemplateListMenuItemClick;
		_placeWithOverridesMenuItem = new MenuItem { Header = "Place With Overrides...", Icon = CreateMenuIcon("EditingAttributesWindowShow16") };
		_placeWithOverridesMenuItem.Click += OnPlaceWithOverridesMenuItemClick;
		_placeAtOffsetMenuItem = new MenuItem
		{
			Header = "Place at Offset...",
			Icon = CreateMenuIcon("MeasureOffset16"),
			ToolTip = "Click the insert point, then move around the distance ring to choose the offset direction. The original insert point remains the line split location."
		};
		_placeAtOffsetMenuItem.Click += OnPlaceAtOffsetMenuItemClick;
		_itemContextMenu = new ContextMenu();
		var placeWithoutContents = new MenuItem
		{
			Header = "Place _Without Contents",
			Icon = CreateMenuIcon("EditingOrganizeTemplates16"),
			ToolTip = "Place the selected part by itself."
		};
		placeWithoutContents.Click += (_, _) =>
		{
			if (DataContext is EditorDockpaneViewModel viewModel && TemplateCache.GetContainedPlacement(_contextMenuTarget) != null)
				viewModel.ActivateSelectedTemplateCommand.Execute(_contextMenuTarget.WithoutContents());
		};
		_itemContextMenu.Opened += (_, _) =>
			placeWithoutContents.Visibility = TemplateCache.GetContainedPlacement(_contextMenuTarget) == null ? Visibility.Collapsed : Visibility.Visible;
#if TEMPLATE_ADMINISTRATION
		var editTemplate = new MenuItem { Header = "_Edit Template…", Icon = CreateMenuIcon("EditingAttributesWindowShow16") };
		editTemplate.Click += (_, _) =>
		{
			var target = _contextMenuTarget;
			if (target is { IsTypeHeader: false, IsRetired: false })
				TaskObservationService.Forget(Administration.TemplateAdministrationService.EditAsync(target), "Template editing failed.");
		};
		_itemContextMenu.Items.Add(editTemplate);
		_itemContextMenu.Opened += (_, _) => editTemplate.IsEnabled = _contextMenuTarget is { IsTypeHeader: false, IsRetired: false };
		var replaceGroup = new MenuItem { Header = "Replace from Map _Selection…", Icon = CreateMenuIcon("EditingOrganizeTemplates16") };
		replaceGroup.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.ReplaceFromSelectionAsync(_contextMenuTarget), "Template replacement failed.");
		_itemContextMenu.Opened += (_, _) => replaceGroup.Visibility = _contextMenuTarget is { CanPlace: true, IsGroupChild: false, HasChildTemplates: true } ? Visibility.Visible : Visibility.Collapsed;
		_itemContextMenu.Items.Add(replaceGroup);
		var restoreTemplate = new MenuItem { Header = "_Restore Template...", Icon = CreateMenuIcon("GenericHistory16") };
		restoreTemplate.Click += (_, _) => { if (_contextMenuTarget is { IsRetired: true, IsGroupChild: false } target) TaskObservationService.Forget(Administration.TemplateAdministrationService.RestoreAsync(target), "Template restore failed."); };
		_itemContextMenu.Opened += (_, _) => restoreTemplate.Visibility = _contextMenuTarget is { IsRetired: true, IsGroupChild: false } ? Visibility.Visible : Visibility.Collapsed;
		_itemContextMenu.Items.Add(restoreTemplate);
		var templateHistory = new MenuItem { Header = "View _History…", Icon = CreateMenuIcon("GenericHistory16") };
		templateHistory.Click += (_, _) =>
		{
			if (_contextMenuTarget is { IsTypeHeader: false } target)
				TaskObservationService.Forget(Administration.TemplateAdministrationService.ViewHistoryAsync(target), "Template history could not be opened.");
		};
		_itemContextMenu.Opened += (_, _) => templateHistory.IsEnabled = _contextMenuTarget is { IsTypeHeader: false };
		_itemContextMenu.Items.Add(templateHistory);
		var duplicateTemplate = new MenuItem { Header = "_Duplicate Template…", Icon = CreateMenuIcon("EditCopy16") };
		duplicateTemplate.Click += (_, _) =>
		{
			if (_contextMenuTarget is { IsTypeHeader: false } target)
				TaskObservationService.Forget(Administration.TemplateAdministrationService.DuplicateAsync(target), "Template duplication failed.");
		};
		_itemContextMenu.Opened += (_, _) => duplicateTemplate.IsEnabled = _contextMenuTarget is { IsTypeHeader: false, IsRetired: false };
		_itemContextMenu.Items.Add(duplicateTemplate);
		var retireTemplate = new MenuItem { Header = "_Retire Template…", Icon = CreateMenuIcon("GeodatabaseConnectionTime16") };
		retireTemplate.Click += (_, _) =>
		{
			if (_contextMenuTarget is { IsTypeHeader: false, IsGroupChild: false, IsRetired: false } target)
				TaskObservationService.Forget(Administration.TemplateAdministrationService.RetireAsync(target), "Template retirement failed.");
		};
		_itemContextMenu.Opened += (_, _) => retireTemplate.IsEnabled = _contextMenuTarget is { IsTypeHeader: false, IsGroupChild: false, IsRetired: false };
		_itemContextMenu.Items.Add(retireTemplate);
		var deleteTemplate = new MenuItem { Header = "_Delete Permanently…", Icon = CreateMenuIcon("GenericDeleteRed16") };
		deleteTemplate.Click += (_, _) => TaskObservationService.Forget(Administration.TemplateAdministrationService.DeleteAsync(_contextMenuTarget), "Template deletion failed.");
		_itemContextMenu.Opened += (_, _) => deleteTemplate.Visibility = _contextMenuTarget is { CanPlace: true, IsGroupChild: false } ? Visibility.Visible : Visibility.Collapsed;
		_itemContextMenu.Items.Add(deleteTemplate);
		_itemContextMenu.Items.Add(new Separator());
#endif
		_itemContextMenu.Items.Add(placeWithoutContents);
		_itemContextMenu.Items.Add(_continuousPlacementMenuItem);
		_itemContextMenu.Items.Add(_stopContinuousPlacementMenuItem);
		_itemContextMenu.Items.Add(_mirrorPlacementMenuItem);
		_itemContextMenu.Items.Add(_placeWithOverridesMenuItem);
		_itemContextMenu.Items.Add(_placeAtOffsetMenuItem);
		_itemContextMenu.Items.Add(new Separator());
		_itemContextMenu.Items.Add(_templateListMenuItem);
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
		if (IsHighContrastTheme)
		{
			listViewUnits.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
			listViewUnits.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
			listViewUnits.SetResourceReference(Control.BorderBrushProperty, SystemColors.WindowTextBrushKey);
		}
		else
		{
			listViewUnits.SetResourceReference(Control.ForegroundProperty, "Esri_TextControlBrush");
			listViewUnits.SetResourceReference(Control.BorderBrushProperty, "Esri_BorderBrush");
		}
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
		listViewUnits.PreviewMouseLeftButtonDown += OnTemplateListPreviewMouseLeftButtonDown;
		listViewUnits.PreviewMouseRightButtonDown += OnTemplateListPreviewMouseRightButtonDown;
		InitializeTemplateContextMenu();
		listViewUnits.ContextMenu = _itemContextMenu;
		listViewUnits.ContextMenuOpening += OnContextMenuOpening;
		_nameColumn = new GridViewColumn
		{
			Header = CreateSortableHeader(sidebar ? "Template" : "Name", "Name"),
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
		ListViewItem clickedRow = ItemsControl.ContainerFromElement(listViewUnits, originalSource as DependencyObject) as ListViewItem;
		if (clickedRow?.DataContext is DisplayTemplate { IsTypeHeader: true } header)
		{
			ToggleTypeHeader(header, clickedRow);
			e.Handled = true;
			return;
		}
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
		if (!(listViewItem?.DataContext is DisplayTemplate { IsTypeHeader: false } displayTemplate))
		{
			_contextMenuTarget = null;
			e.Handled = true;
			return;
		}
		_contextMenuTarget = displayTemplate;
		UpdateTemplateListMenuItem(displayTemplate);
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
		bool treeContext = sender is TreeView;
		while (val != null && !(val is ListViewItem) && !(val is TreeViewItem))
		{
			val = GetParentObject(val);
		}
		if (treeContext)
		{
			TreeView tree = sender as TreeView;
			TreeViewItem treeRow = val as TreeViewItem;
			_contextMenuTarget = (treeRow?.DataContext as TemplateBrowseNode)?.Template
				?? (e.CursorLeft < 0 ? (tree?.SelectedItem as TemplateBrowseNode)?.Template : null);
			if (_contextMenuTarget == null) { e.Handled = true; return; }
			_itemContextMenu.PlacementTarget = (UIElement)treeRow ?? tree;
			UpdateTemplateListMenuItem(_contextMenuTarget);
			UpdateContinuousPlacementMenuItem();
			UpdateMirrorPlacementMenuItems();
			UpdatePlaceWithOverridesMenuItem();
			UpdatePlaceAtOffsetMenuItem();
			return;
		}
		ListViewItem row = val as ListViewItem;
		if (row == null && Keyboard.FocusedElement is DependencyObject focused)
			row = ItemsControl.ContainerFromElement(listViewUnits, focused) as ListViewItem;
		row ??= listViewUnits.ItemContainerGenerator.ContainerFromItem(listViewUnits.SelectedItem) as ListViewItem;
		_contextMenuTarget = row?.DataContext as DisplayTemplate;
		if (_contextMenuTarget == null || _contextMenuTarget.IsTypeHeader)
		{
			e.Handled = true;
			return;
		}
		_itemContextMenu.PlacementTarget = row;
		UpdateTemplateListMenuItem(_contextMenuTarget);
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
		_continuousPlacementMenuItem.IsEnabled = _contextMenuTarget?.CanPlace == true;
		bool flag = AddinConfiguration.Settings?.EnableContinuousPlacementMode ?? false;
		_continuousPlacementMenuItem.Header = (flag ? "Place Continuously (On)" : "Place Continuously");
		_continuousPlacementMenuItem.IsChecked = flag;
		_stopContinuousPlacementMenuItem.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
	}

	private void UpdateMirrorPlacementMenuItems()
	{
		_mirrorPlacementMenuItem.IsEnabled = _contextMenuTarget?.CanPlace == true;
		PlacementMirrorMode placementMirrorMode = AddinConfiguration.PlacementMirrorMode;
		_normalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.None;
		_horizontalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Horizontal;
		_verticalMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Vertical;
		_bothMirrorMenuItem.IsChecked = placementMirrorMode == PlacementMirrorMode.Both;
	}

	private void UpdatePlaceWithOverridesMenuItem()
	{
		_placeWithOverridesMenuItem.IsEnabled = _contextMenuTarget?.CanPlace == true;
		_placeWithOverridesMenuItem.ToolTip = AddinConfiguration.Settings?.EnableContinuousPlacementMode == true
			? "Choose attribute overrides for each continuous placement of this template."
			: "Choose attribute overrides for the next placement of this template.";
	}

	private void UpdatePlaceAtOffsetMenuItem()
	{
		_placeAtOffsetMenuItem.IsEnabled = _contextMenuTarget?.CanPlace == true;
		_placeAtOffsetMenuItem.ToolTip = "Available for point templates. Click the insert point, then move around the distance ring to choose the offset direction. The original insert point remains the line split location.";
	}

	private void UpdateTemplateListMenuItem(DisplayTemplate template)
	{
		if (DataContext is EditorDockpaneViewModel { ShowRecentTemplates: true })
		{
			bool isRecent = AddinConfiguration.Settings?.RecentTemplateKeys?.Any(key =>
				string.Equals(key, template.UniqueKey, StringComparison.OrdinalIgnoreCase)) == true;
			_templateListMenuItem.Header = "Remove from Recents";
			_templateListMenuItem.Icon = CreateMenuIcon("FilterRemove16");
			_templateListMenuItem.Visibility = isRecent ? Visibility.Visible : Visibility.Collapsed;
			return;
		}

		bool isFavourite = AddinConfiguration.Settings?.FavouriteTemplateKeys?.Any(key =>
			string.Equals(key, template.UniqueKey, StringComparison.OrdinalIgnoreCase)) == true;
		_templateListMenuItem.Header = isFavourite ? "Remove from Favourites" : "Add to Favourites";
		_templateListMenuItem.Icon = CreateMenuIcon(isFavourite ? "FavoriteStarRemove16" : "FavoriteStarAdd16");
		_templateListMenuItem.Visibility = Visibility.Visible;
	}

	private void OnTemplateListMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (base.DataContext is EditorDockpaneViewModel editorDockpaneViewModel && _contextMenuTarget != null)
		{
			editorDockpaneViewModel.UpdateTemplateListCommand.Execute(_contextMenuTarget);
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
			if (tag != "By type") _lastFlatTemplateViewKey = tag;
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)new Action(() => { UpdateTypeViewLayout(); RestoreCurrentTemplateScrollOffset(); }), (DispatcherPriority)3, Array.Empty<object>());
		}
	}

	private void SaveCurrentTemplateScrollOffset()
	{
		ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>(_browseTree);
		if (scrollViewer != null && !string.IsNullOrWhiteSpace(_currentTemplateViewKey))
		{
			_scrollOffsetsByView[_currentTemplateViewKey] = (scrollViewer.HorizontalOffset, scrollViewer.VerticalOffset);
		}
	}

	private void RestoreCurrentTemplateScrollOffset()
	{
		ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>(_browseTree);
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
			if (Keyboard.FocusedElement is Button { Tag: "TypeHeader", DataContext: DisplayTemplate { IsTypeHeader: true } focusedHeader } &&
				((e.Key == Key.Right && !focusedHeader.IsExpanded) || (e.Key == Key.Left && focusedHeader.IsExpanded)))
			{
				ToggleTypeHeader(focusedHeader, listViewUnits.ItemContainerGenerator.ContainerFromItem(focusedHeader) as ListViewItem);
				e.Handled = true;
				return;
			}
			if (listViewUnits.SelectedItem is DisplayTemplate { IsTypeHeader: true } header && (e.Key == Key.Enter || e.Key == Key.Space))
			{
				ToggleTypeHeader(header, listViewUnits.ItemContainerGenerator.ContainerFromItem(header) as ListViewItem);
				e.Handled = true;
				return;
			}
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
		frameworkElementFactory.SetBinding(FrameworkElement.MarginProperty, new Binding("IndentLevel") { Converter = new ChildRowIndentConverter() });
		frameworkElementFactory.SetBinding(UIElement.VisibilityProperty, new Binding("IsTypeHeader") { Converter = new InverseBooleanToVisibilityConverter() });
		frameworkElementFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory.SetValue(DockPanel.LastChildFillProperty, true);
		FrameworkElementFactory frameworkElementFactory2 = new FrameworkElementFactory(typeof(Button));
		frameworkElementFactory2.SetValue(FrameworkElement.MinWidthProperty, 0.0);
		frameworkElementFactory2.SetValue(FrameworkElement.MinHeightProperty, 0.0);
		frameworkElementFactory2.SetValue(FrameworkElement.WidthProperty, sidebar ? 18.0 : 16.0);
		frameworkElementFactory2.SetValue(FrameworkElement.HeightProperty, 20.0);
		frameworkElementFactory2.SetValue(FrameworkElement.VerticalAlignmentProperty, sidebar ? VerticalAlignment.Top : VerticalAlignment.Center);
		frameworkElementFactory2.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 0));
		frameworkElementFactory2.SetValue(Control.PaddingProperty, new Thickness(0.0));
		frameworkElementFactory2.SetValue(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center);
		frameworkElementFactory2.SetValue(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center);
		frameworkElementFactory2.SetValue(FrameworkElement.StyleProperty, CreateGroupToggleButtonStyle());
		frameworkElementFactory2.SetBinding(ContentControl.ContentProperty, new Binding());
		frameworkElementFactory2.SetValue(ContentControl.ContentTemplateProperty, CreateGroupToggleIconTemplate());
		frameworkElementFactory2.SetValue(FrameworkElement.TagProperty, "GroupToggle");
		frameworkElementFactory2.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnGroupToggleButtonClick));
		frameworkElementFactory2.SetBinding(UIElement.VisibilityProperty, new Binding("CanToggleGroup")
		{
			Converter = new BooleanToVisibilityConverter()
		});
		frameworkElementFactory2.SetValue(DockPanel.DockProperty, Dock.Left);
		frameworkElementFactory.AppendChild(frameworkElementFactory2);
		var placementIcon = new FrameworkElementFactory(typeof(TemplatePlacementIcon));
		placementIcon.SetValue(FrameworkElement.WidthProperty, 20.0);
		placementIcon.SetValue(FrameworkElement.HeightProperty, 20.0);
		placementIcon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
		placementIcon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		placementIcon.SetBinding(TemplatePlacementIcon.ContentsProperty, new Binding("PlacementContents"));
		placementIcon.SetBinding(TemplatePlacementIcon.IsGroupProperty, new Binding("HasChildTemplates"));
		placementIcon.SetBinding(FrameworkElement.ToolTipProperty, new Binding("PlacementCaption"));
		frameworkElementFactory.AppendChild(placementIcon);
		var lifecycleBadge = new FrameworkElementFactory(typeof(TemplateLifecycleBadge));

		lifecycleBadge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		lifecycleBadge.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
		lifecycleBadge.SetBinding(TemplateLifecycleBadge.StatusProperty, new Binding("LibraryStateCaption"));
		lifecycleBadge.SetBinding(FrameworkElement.ToolTipProperty, new Binding("LibraryStatusDetail"));
		var flags = new FrameworkElementFactory(typeof(StackPanel));
		flags.SetValue(DockPanel.DockProperty, Dock.Right);
		flags.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		var publicationBadge = new FrameworkElementFactory(typeof(TemplateLifecycleBadge));
		publicationBadge.SetBinding(TemplateLifecycleBadge.StatusProperty, new Binding("PublicationStatus"));
		publicationBadge.SetBinding(FrameworkElement.ToolTipProperty, new Binding("PublicationStatusDetail"));
		flags.AppendChild(publicationBadge); flags.AppendChild(lifecycleBadge); frameworkElementFactory.AppendChild(flags);
		FrameworkElementFactory frameworkElementFactory3;
		if (sidebar)
		{
			frameworkElementFactory3 = new FrameworkElementFactory(typeof(StackPanel));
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
			description.SetValue(TextBlock.FontSizeProperty, 10.0);
			description.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
			description.SetValue(UIElement.OpacityProperty, 0.68);
			frameworkElementFactory3.AppendChild(description);
		}
		else
		{
			frameworkElementFactory3 = CreateHighlightedTextFactory("DisplayName");
			frameworkElementFactory3.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
			frameworkElementFactory3.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			frameworkElementFactory3.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		}
		frameworkElementFactory.AppendChild(frameworkElementFactory3);
		FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
		root.AppendChild(frameworkElementFactory);
		FrameworkElementFactory typeHeader = new FrameworkElementFactory(typeof(Button));
		typeHeader.SetValue(FrameworkElement.StyleProperty, CreateTypeHeaderButtonStyle());
		typeHeader.SetValue(FrameworkElement.TagProperty, "TypeHeader");
		typeHeader.SetBinding(ContentControl.ContentProperty, new Binding());
		typeHeader.SetValue(ContentControl.ContentTemplateProperty, CreateTypeHeaderContentTemplate());
		typeHeader.SetBinding(UIElement.VisibilityProperty, new Binding("IsTypeHeader") { Converter = new BooleanToVisibilityConverter() });
		typeHeader.SetBinding(AutomationProperties.NameProperty, new Binding("TypeGroupCaption"));
		typeHeader.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnTypeHeaderButtonClick));
		root.AppendChild(typeHeader);
		return new DataTemplate
		{
			VisualTree = root
		};
	}

	private void OnTypeHeaderButtonClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { DataContext: DisplayTemplate { IsTypeHeader: true } header } button)
		{
			ToggleTypeHeader(header, ItemsControl.ContainerFromElement(listViewUnits, button) as ListViewItem);
			e.Handled = true;
		}
	}

	private void ToggleTypeHeader(DisplayTemplate header, ListViewItem row)
	{
		if (base.DataContext is not EditorDockpaneViewModel viewModel) return;
		ScrollViewer scroll = FindVisualChild<ScrollViewer>(listViewUnits);
		double previousOffset = scroll?.VerticalOffset ?? 0;
		double previousY = scroll != null && row != null ? row.TransformToAncestor(scroll).Transform(new Point()).Y : 0;
		viewModel.ToggleTypeGroupExpansion(header);
		Dispatcher.BeginInvoke((Action)(() =>
		{
			ScrollViewer currentScroll = FindVisualChild<ScrollViewer>(listViewUnits);
			DisplayTemplate currentHeader = listViewUnits.Items.OfType<DisplayTemplate>().FirstOrDefault(item => item.IsTypeHeader && string.Equals(item.Name, header.Name, StringComparison.OrdinalIgnoreCase));
			ListViewItem currentRow = listViewUnits.ItemContainerGenerator.ContainerFromItem(currentHeader) as ListViewItem;
			if (currentScroll == null || currentRow == null) return;
			listViewUnits.UpdateLayout();
			double currentY = currentRow.TransformToAncestor(currentScroll).Transform(new Point()).Y;
			currentScroll.ScrollToVerticalOffset(Math.Max(0, previousOffset + currentY - previousY));
		}), DispatcherPriority.Loaded);
	}

	private static Style CreateTypeHeaderButtonStyle()
	{
		var nativeStyle = Application.Current?.TryFindResource("Esri_ButtonBorderless") as Style;
		var style = new Style(typeof(Button), nativeStyle);
		style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 2, 2, 2)));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(IsHighContrastTheme ? SystemColors.WindowTextBrushKey : "Esri_TextControlBrush")));
		style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Expand or collapse this template type"));
		return style;
	}

	private static DataTemplate CreateTypeHeaderContentTemplate()
	{
		var row = new FrameworkElementFactory(typeof(StackPanel));
		row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
		row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		var triangle = new FrameworkElementFactory(typeof(ContentControl));
		triangle.SetValue(FrameworkElement.WidthProperty, 15.0);
		triangle.SetBinding(ContentControl.ContentProperty, new Binding());
		triangle.SetValue(ContentControl.ContentTemplateProperty, CreateGroupToggleIconTemplate());
		row.AppendChild(triangle);
		var folder = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
		folder.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M1,4 L6,4 L8,6 L16,6 L16,14 L1,14 Z M1,4 L1,2 L6,2 L8,4"));
		folder.SetValue(FrameworkElement.WidthProperty, 17.0);
		folder.SetValue(FrameworkElement.HeightProperty, 15.0);
		folder.SetValue(System.Windows.Shapes.Shape.FillProperty, Brushes.Transparent);
		folder.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground")
		{
			RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
		});
		folder.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1.2);
		folder.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 7, 0));
		row.AppendChild(folder);
		var label = new FrameworkElementFactory(typeof(TextBlock));
		label.SetBinding(TextBlock.TextProperty, new Binding("TypeGroupCaption"));
		label.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
		label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
		row.AppendChild(label);
		return new DataTemplate { VisualTree = row };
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
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Esri_TextControlBrush")));
		style.Setters.Add(new Setter(AutomationProperties.NameProperty, "Expand group"));
		style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Expand group"));

		var expanded = new DataTrigger { Binding = new Binding("IsExpanded"), Value = true };
		expanded.Setters.Add(new Setter(AutomationProperties.NameProperty, "Collapse group"));
		expanded.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Collapse group"));
		style.Triggers.Add(expanded);
		return style;
	}

	private static DataTemplate CreateGroupToggleIconTemplate()
	{
		var iconStyle = new Style(typeof(System.Windows.Shapes.Path));
		iconStyle.Setters.Add(new Setter(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 0,0 L 7,4 0,8 Z")));
		var expanded = new DataTrigger { Binding = new Binding("IsExpanded"), Value = true };
		expanded.Setters.Add(new Setter(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 0,0 L 8,0 4,7 Z")));
		iconStyle.Triggers.Add(expanded);
		var icon = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
		icon.SetValue(FrameworkElement.WidthProperty, 8.0);
		icon.SetValue(FrameworkElement.HeightProperty, 8.0);
		icon.SetValue(FrameworkElement.StyleProperty, iconStyle);
		icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding("Foreground")
		{
			RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
		});
		return new DataTemplate { VisualTree = icon };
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

	private void UpdateTypeViewLayout()
	{
		if (listViewUnits?.View is not GridView view || _nameColumn == null) return;
		bool byType = base.DataContext is EditorDockpaneViewModel { ShowTypeView: true };
		if (byType)
			BindingOperations.ClearBinding(listViewUnits, Selector.SelectedItemProperty);
		else if (BindingOperations.GetBindingBase(listViewUnits, Selector.SelectedItemProperty) == null)
			listViewUnits.SetBinding(Selector.SelectedItemProperty, new Binding("SelectedTemplate") { Mode = BindingMode.TwoWay });
		bool singleColumn = byType || IsSidebarLayout;
		_nameColumn.Header = byType ? "Templates by type" : CreateSortableHeader(IsSidebarLayout ? "Template" : "Name", "Name");
		if (singleColumn)
		{
			view.Columns.Remove(_typeColumn);
			view.Columns.Remove(_descriptionColumn);
		}
		else
		{
			if (!view.Columns.Contains(_typeColumn)) view.Columns.Add(_typeColumn);
			if (!view.Columns.Contains(_descriptionColumn)) view.Columns.Add(_descriptionColumn);
		}
		QueueAutoSizeColumns();
	}

	private void AutoSizeColumns()
	{
		if (listViewUnits?.Items != null && _nameColumn != null && _typeColumn != null && _descriptionColumn != null)
		{
			double availableWidth = Math.Max(0, listViewUnits.ActualWidth - 24);
			if (IsSidebarLayout || base.DataContext is EditorDockpaneViewModel { ShowTypeView: true })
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

	private static bool IsHighContrastTheme => SystemParameters.HighContrast || FrameworkApplication.ApplicationTheme == ApplicationTheme.HighContrast;

	private static Style CreateTemplateListItemStyle(bool compact)
	{
		bool highContrast = IsHighContrastTheme;
		Style style = new Style(typeof(ListViewItem));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.WindowTextBrushKey : "Esri_TextControlBrush")));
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
		Trigger alternatingRowTrigger = new Trigger
		{
			Property = ItemsControl.AlternationIndexProperty,
			Value = 1
		};
		alternatingRowTrigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.WindowBrushKey : "Esri_ControlBackgroundBrush")));
		style.Triggers.Add(alternatingRowTrigger);
		DataTrigger typeHeader = new DataTrigger { Binding = new Binding("IsTypeHeader"), Value = true };
		typeHeader.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.WindowBrushKey : "Esri_ControlBackgroundBrush")));
		typeHeader.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, compact ? 28.0 : 34.0));
		typeHeader.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 3, 4, 3)));
		typeHeader.Setters.Add(new Setter(UIElement.FocusableProperty, false));
		typeHeader.Setters.Add(new Setter(Control.IsTabStopProperty, false));
		style.Triggers.Add(typeHeader);
		trigger.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightBrushKey : "Esri_BackgroundHoverSelectedBrush")));
		if (highContrast)
			trigger.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(SystemColors.HighlightTextBrushKey)));
		style.Triggers.Add(trigger);
		Trigger trigger2 = new Trigger
		{
			Property = ListBoxItem.IsSelectedProperty,
			Value = true
		};
		trigger2.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightBrushKey : "Esri_BackgroundHoverSelectedBrush")));
		trigger2.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightTextBrushKey : SystemColors.HighlightBrushKey)));
		trigger2.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(3.0, 0.0, 0.0, 0.0)));
		trigger2.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightTextBrushKey : "Esri_TextControlBrush")));
		style.Triggers.Add(trigger2);
		Trigger focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
		focusTrigger.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey)));
		focusTrigger.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
		style.Triggers.Add(focusTrigger);
		MultiTrigger selectedFocus = new MultiTrigger();
		selectedFocus.Conditions.Add(new Condition(ListBoxItem.IsSelectedProperty, true));
		selectedFocus.Conditions.Add(new Condition(UIElement.IsKeyboardFocusWithinProperty, true));
		selectedFocus.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightTextBrushKey : "Esri_TextControlBrush")));
		style.Triggers.Add(selectedFocus);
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

	private RadioButton CreateRadioButton(string text, string bindingPath, bool compact, string viewKey = null)
	{
		RadioButton radioButton = new RadioButton
		{
			Content = text,
			Tag = viewKey ?? text,
			GroupName = "TemplateView",
			FontSize = 14,
			Margin = new Thickness(0),
			Padding = (compact ? new Thickness(8.0, 6.0, 8.0, 6.0) : new Thickness(10.0, 8.0, 10.0, 8.0)),
			Style = CreateSegmentedRadioButtonStyle()
		};
		AutomationProperties.SetName(radioButton, viewKey ?? text);
		radioButton.Checked += OnTemplateViewChecked;
		radioButton.SetBinding(ToggleButton.IsCheckedProperty, new Binding(bindingPath)
		{
			Mode = BindingMode.TwoWay
		});
		return radioButton;
	}

	private static Style CreateSearchActionButtonStyle()
	{
		Style style = new Style(typeof(Button));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Esri_TextControlBrush")));
		ControlTemplate template = new ControlTemplate(typeof(Button));
		FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
		border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
		border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
		border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
		FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
		content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
		content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		border.AppendChild(content);
		template.VisualTree = border;
		style.Setters.Add(new Setter(Control.TemplateProperty, template));
		Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
		hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Esri_BackgroundHoverSelectedBrush")));
		style.Triggers.Add(hover);
		Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
		disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
		style.Triggers.Add(disabled);
		return style;
	}

	private static Style CreateHistoryRemoveButtonStyle()
	{
		Style style = new Style(typeof(Button));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
		ControlTemplate template = new ControlTemplate(typeof(Button));
		FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
		content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
		content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		template.VisualTree = content;
		style.Setters.Add(new Setter(Control.TemplateProperty, template));
		return style;
	}

	private static Style CreateHistoryRowButtonStyle()
	{
		Style style = new Style(typeof(Button));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Esri_TextControlBrush")));
		ControlTemplate template = new ControlTemplate(typeof(Button));
		FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
		border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
		FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
		content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
		content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		content.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
		border.AppendChild(content);
		template.VisualTree = border;
		style.Setters.Add(new Setter(Control.TemplateProperty, template));
		Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
		hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Esri_BackgroundHoverSelectedBrush")));
		style.Triggers.Add(hover);
		return style;
	}

	private static Style CreateSegmentedRadioButtonStyle()
	{
		bool highContrast = IsHighContrastTheme;
		Style style = new Style(typeof(RadioButton));
		style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.WindowTextBrushKey : "Esri_TextControlBrush")));
		style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
		style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
		style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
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
		FrameworkElementFactory labelAndUnderline = new FrameworkElementFactory(typeof(StackPanel));
		labelAndUnderline.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
		labelAndUnderline.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 10, 0));
		FrameworkElementFactory label = new FrameworkElementFactory(typeof(ContentPresenter));
		label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
		label.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 8, 0, 6));
		labelAndUnderline.AppendChild(label);
		FrameworkElementFactory underline = new FrameworkElementFactory(typeof(Border));
		underline.Name = "TabUnderline";
		underline.SetValue(Border.BackgroundProperty, Brushes.Transparent);
		underline.SetValue(FrameworkElement.HeightProperty, 2.0);
		underline.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
		labelAndUnderline.AppendChild(underline);
		frameworkElementFactory.AppendChild(labelAndUnderline);
		controlTemplate.VisualTree = frameworkElementFactory;
		style.Setters.Add(new Setter(Control.TemplateProperty, controlTemplate));
		Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
		hover.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		hover.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightTextBrushKey : SystemColors.HighlightBrushKey)));
		Trigger trigger = new Trigger
		{
			Property = ToggleButton.IsCheckedProperty,
			Value = true
		};
		trigger.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
		trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(highContrast ? SystemColors.HighlightTextBrushKey : SystemColors.HighlightBrushKey), "TabUnderline"));
		trigger.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
		controlTemplate.Triggers.Add(trigger);
		style.Triggers.Add(hover);
		Trigger focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
		focusTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(SystemColors.HighlightBrushKey), "TabUnderline"));
		controlTemplate.Triggers.Add(focusTrigger);
		return style;
	}
}
