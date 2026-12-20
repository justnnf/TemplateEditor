using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using System.Windows.Input;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;

namespace TemplateEditor;

internal class EditorDockpaneViewModel : DockPane
{
	private const string _dockPaneID = "TemplateEditor_EditorDockpaneV2";

	internal const string ReadyPlacementStatus = "Ready. Select a template to place.";

	private string _defaultPublicationFilter = "All statuses";
	internal TemplateSearchFilters SearchFilters { get; private set; } = TemplateSearchFilters.Default;
	internal string DefaultPublicationFilter => _defaultPublicationFilter;
	internal IEnumerable<string> SearchCategories => TemplateSearchFilters.CategoryOptions(
		(_allTemplates ?? Enumerable.Empty<DisplayTemplate>()).Concat(GetCurrentViewTemplates()));
	public int ActiveSearchFilterCount => SearchFilters.ActiveCount(_defaultPublicationFilter);
	public string ActiveSearchFilterText => ActiveSearchFilterCount > 0 ? ActiveSearchFilterCount.ToString() : "";

	internal void SetSearchFilters(TemplateSearchFilters filters)
	{
		if (SearchFilters == filters) return;
		SearchFilters = filters;
		FilterTemplates();
	}

	private List<DisplayTemplate> _simpleTemplates;

	private List<DisplayTemplate> _groupTemplates;

	private List<DisplayTemplate> _allTemplates;

	private DisplayTemplate _selectedTemplate;
	private string _searchText = string.Empty;

	private bool _showGroupTemplates;

	private bool _showSimpleTemplates;

	private bool _showAllTemplates;

	private bool _showFavouriteTemplates;

	private bool _showRecentTemplates;

	private bool _showTypeView;

	private readonly HashSet<string> _expandedTypeGroups = new(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _collapsedBrowseNodesDuringSearch = new(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _expandedBrowseNodesDuringSearch = new(StringComparer.OrdinalIgnoreCase);

	private string _sortField = "Name";

	private bool _sortAscending = true;

	private int _activationVersion;

	private bool _isApplyingMirrorPlacementSelection;

	private List<DisplayTemplate> _favouriteTemplates;

	private List<DisplayTemplate> _recentTemplates;

	private Dictionary<string, DisplayTemplate> _allTemplatesByKey;

	private string _placementStatus = ReadyPlacementStatus;

	private List<TemplateBrowseNode> _browseTreeRoots = new();

	public IReadOnlyList<TemplateBrowseNode> BrowseTreeRoots => _browseTreeRoots;

	public List<DisplayTemplate> Templates { get; set; }

	public string TemplateCount { get; set; }

	public bool HasTemplates => Templates?.Count > 0;

	public string EmptyStateMessage
	{
		get
		{
			if (HasSearchText)
			{
				return ActiveSearchFilterCount > 0 ? $"No templates match “{SearchText.Trim()}” with these filters." : $"No templates match “{SearchText.Trim()}”";
			}
			if (ActiveSearchFilterCount > 0) return "No templates match these filters. Use Search filters to change or reset them.";
			if (_showFavouriteTemplates)
			{
				return "No favourite templates yet\nRight-click a template to add it to Favourites.";
			}
			if (_showRecentTemplates)
			{
				return "No recently used templates yet.";
			}
			return "No templates are available in this view.";
		}
	}

	public string SelectedTemplateStatus => (SelectedTemplate == null) ? "No template selected" : ("Selected: " + SelectedTemplate.DisplayName);

	public string PlacementStatus => _placementStatus;
#if TEMPLATE_ADMINISTRATION
	public string AdministrationStatus => Administration.TemplateWorkingLibrary.StatusLabel;
#endif

	public string ConfigurationHealthStatus
	{
		get
		{
			if (!AddinConfiguration.HasValidTemplateConfigPath())
			{
				return "Config: missing";
			}
			AssociationRuleCatalog current = AssociationRuleCatalog.Current;
			if (!current.IsAvailable)
			{
				return "Rules: unavailable";
			}
			return current.HasRules ? "Config and rules ready" : "Config ready; no rules";
		}
	}

	public bool IsContinuousPlacementEnabled => AddinConfiguration.Settings?.EnableContinuousPlacementMode ?? false;

	public string PlacementOptionsStatus
	{
		get
		{
			TemplateEditorSettings settings = AddinConfiguration.Settings;
			if (settings == null)
			{
				return string.Empty;
			}
			List<string> list = new List<string>();
			list.Add(settings.PreventDefaultVersionPlacement ? "DEFAULT blocked" : "DEFAULT allowed");
			list.Add(settings.EnableAssociationPrompts ? "Associations on" : "Associations off");
			list.Add(settings.EnableLineSplitPrompts ? "Splits on" : "Splits off");
			if (settings.EnableContinuousPlacementMode)
			{
				list.Add("Continuous on");
			}
			if (AddinConfiguration.PlacementMirrorMode != PlacementMirrorMode.None)
			{
				list.Add("Mirror " + GetMirrorModeLabel(AddinConfiguration.PlacementMirrorMode));
			}
			string statusLabel = PlacementAttributeOverrideService.GetStatusLabel();
			if (!string.IsNullOrWhiteSpace(statusLabel))
			{
				list.Add(statusLabel);
			}
			return string.Join(" | ", list);
		}
	}

	public string FooterAttentionStatus
	{
		get
		{
			List<string> attentionItems = new List<string>();
			if (!string.Equals(ConfigurationHealthStatus, "Config and rules ready", StringComparison.Ordinal))
			{
				attentionItems.Add(ConfigurationHealthStatus);
			}

			TemplateEditorSettings settings = AddinConfiguration.Settings;
			if (settings != null)
			{
				if (!settings.PreventDefaultVersionPlacement) attentionItems.Add("DEFAULT allowed");
				if (!settings.EnableAssociationPrompts) attentionItems.Add("Associations off");
				if (!settings.EnableLineSplitPrompts) attentionItems.Add("Splits off");
				if (settings.EnableContinuousPlacementMode) attentionItems.Add("Continuous on");
			}
			if (AddinConfiguration.PlacementMirrorMode != PlacementMirrorMode.None)
			{
				attentionItems.Add("Mirror " + GetMirrorModeLabel(AddinConfiguration.PlacementMirrorMode));
			}
			string overrideStatus = PlacementAttributeOverrideService.GetStatusLabel();
			if (!string.IsNullOrWhiteSpace(overrideStatus))
			{
				attentionItems.Add(overrideStatus);
			}
			return string.Join(" · ", attentionItems);
		}
	}

	public string FooterDetailsStatus => ConfigurationHealthStatus + " | " + PlacementOptionsStatus;

	private void NotifyFooterStatus()
	{
#if TEMPLATE_ADMINISTRATION
		NotifyPropertyChanged(() => AdministrationStatus);
#endif
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => FooterAttentionStatus));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => FooterDetailsStatus));
	}

	public ICommand SortCommand { get; }

	public ICommand ClearSearchCommand { get; }

	public ICommand ActivateSelectedTemplateCommand { get; }

	public ICommand ActivateChildTemplateCommand { get; }

	public ICommand ToggleGroupExpansionCommand { get; }

	public ICommand DeactivateTemplateCommand { get; }

	public ICommand ReloadConfigCommand { get; }

	public ICommand UpdateTemplateListCommand { get; }

	public ICommand ActivateContinuousPlacementCommand { get; }

	public ICommand StopContinuousPlacementCommand { get; }

	public ICommand ActivateMirrorPlacementCommand { get; }

	public ICommand PlaceWithOverridesCommand { get; }

	public ICommand PlaceAtOffsetCommand { get; }

	public DisplayTemplate SelectedTemplate
	{
		get
		{
			return _selectedTemplate;
		}
		set
		{
			if (value?.IsTypeHeader == true) return;
			if (!object.Equals(_selectedTemplate, value))
			{
				SelectTemplate(value, !_isApplyingMirrorPlacementSelection);
			}
		}
	}

	public string SearchText
	{
		get
		{
			return _searchText;
		}
		set
		{
			_searchText = value ?? string.Empty;
			_collapsedBrowseNodesDuringSearch.Clear();
			_expandedBrowseNodesDuringSearch.Clear();
			FilterTemplates();
			NotifyPropertyChanged<string>((Expression<Func<string>>)(() => SearchText));
			NotifyPropertyChanged<bool>((Expression<Func<bool>>)(() => HasSearchText));
			NotifyPropertyChanged<string>((Expression<Func<string>>)(() => EmptyStateMessage));
		}
	}

	public bool HasSearchText => !string.IsNullOrWhiteSpace(_searchText);

	public bool ShowGroupTemplates
	{
		get
		{
			return _showGroupTemplates;
		}
		set
		{
			_showGroupTemplates = value;
			FilterTemplates();
		}
	}

	public bool ShowSimpleTemplates
	{
		get
		{
			return _showSimpleTemplates;
		}
		set
		{
			_showSimpleTemplates = value;
			FilterTemplates();
		}
	}

	public bool ShowAllTemplates
	{
		get
		{
			return _showAllTemplates;
		}
		set
		{
			_showAllTemplates = value;
			FilterTemplates();
		}
	}

	public bool ShowFavouriteTemplates
	{
		get
		{
			return _showFavouriteTemplates;
		}
		set
		{
			_showFavouriteTemplates = value;
			FilterTemplates();
		}
	}

	public bool ShowRecentTemplates
	{
		get
		{
			return _showRecentTemplates;
		}
		set
		{
			_showRecentTemplates = value;
			FilterTemplates();
		}
	}

	public bool ShowTypeView
	{
		get => _showTypeView;
		set
		{
			if (_showTypeView == value) return;
			_showTypeView = value;
			if (value && _selectedTemplate != null)
				ExpandSelectedBrowsePath(_selectedTemplate);
			FilterTemplates();
			NotifyPropertyChanged<bool>(() => ShowTypeView);
		}
	}

	private void SelectTemplate(DisplayTemplate template, bool resetMirrorMode = true, bool activateTemplate = true)
	{
		if (template?.IsRetired == true)
		{
			_activationVersion++; _selectedTemplate = template;
			AddinConfiguration.ClearSelectedTemplate(resetMirrorMode: true);
			ToolReactivationService.ActivateSelectTool(); NotifyTemplateCardSelection(); NotifyFooterStatus();
			SetPlacementStatusCore("Retired template. Use Restore Template from its context menu before placing."); return;
		}
		if (object.Equals(_selectedTemplate, template))
		{
			if (activateTemplate && template != null)
			{
				ApplySelectedTemplateState(template, resetMirrorMode);
				ActivateTemplate(template);
			}
			return;
		}
		_selectedTemplate = template;
		ApplySelectedTemplateState(template, resetMirrorMode);
		if (activateTemplate && template != null)
		{
			ActivateTemplate(template);
		}
	}

	private void ApplySelectedTemplateState(DisplayTemplate template, bool resetMirrorMode = true)
	{
		if (resetMirrorMode)
		{
			AddinConfiguration.SetPlacementMirrorMode(PlacementMirrorMode.None);
		}
		AddinConfiguration.SetSelectedTemplate(template);
		NotifyTemplateCardSelection();
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementOptionsStatus));
		NotifyFooterStatus();
		SetPlacementStatusCore((template == null) ? ReadyPlacementStatus : ("Selected: " + GetPlacementStatusTemplateText(template) + ". Click the map to place."));
	}

	private void NotifyTemplateCardSelection()
	{
		UpdateBrowseSelection(_browseTreeRoots, _selectedTemplate?.UniqueKey);
		NotifyPropertyChanged(() => SelectedTemplate);
		NotifyPropertyChanged(() => SelectedTemplateStatus);
	}

	private static void ActivateTemplate(DisplayTemplate selectedTemplate)
	{
		if (selectedTemplate != null)
		{
			int activationVersion = ((FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2") is EditorDockpaneViewModel editorDockpaneViewModel) ? (++editorDockpaneViewModel._activationVersion) : 0);
			TaskObservationService.Forget(ActivateSelectedTemplateToolAsync(selectedTemplate, activationVersion), "Template activation failed for '" + selectedTemplate?.Name + "'.");
		}
	}

	private static async Task ActivateSelectedTemplateToolAsync(DisplayTemplate selectedTemplate, int activationVersion)
	{
		try
		{
			if (selectedTemplate == null || !selectedTemplate.CanPlace || AddinConfiguration.SelectedTemplate == null)
			{
				return;
			}
			long targetCheck = PlacementTiming.Start();
			var check = CommonFunctions.CheckPlacementTargetsAsync(selectedTemplate);
			if (await Task.WhenAny(check, Task.Delay(250)) != check && !IsStaleActivation(activationVersion))
				SetPlacementStatus("Checking editable targets for " + selectedTemplate.CardTitle + "…");
			string blocked = await check;
			PlacementTiming.Record("Activation: check editable targets", targetCheck);
			if (IsStaleActivation(activationVersion))
				return;
			if (blocked != null)
			{
				ToolReactivationService.ActivateSelectTool();
				SetPlacementStatus("Placement unavailable. " + blocked.Replace('\n', ' '));
				DialogService.ShowToast(blocked, "Template placement", FeedbackSeverity.Warning);
				return;
			}
			long geometryLookup = PlacementTiming.Start();
			GeometryType templateGeometryType = await CommonFunctions.GetTemplateGeometryTypeAsync(selectedTemplate);
			PlacementTiming.Record("Activation: resolve sketch type", geometryLookup);
			if (!IsStaleActivation(activationVersion))
			{
				string toolId = GetToolIdForGeometryType(templateGeometryType);
				PreviewSketchTool.ResetActivePreviewTool();
				bool flag = toolId == "TemplateEditor_SketchPolylineTool";
				bool flag2 = flag;
				if (flag2)
				{
					flag2 = await ParallelCopyService.PromptAndCreateIfRequestedAsync();
				}
				if (!flag2 && !IsStaleActivation(activationVersion))
				{
					long recentUpdate = PlacementTiming.Start();
					ToolReactivationService.ActivateTool(toolId);
					SetPlacementStatus("Selected: " + selectedTemplate.CardTitle + ". Start placement in the map.");
					if (AddinConfiguration.RecordRecentTemplate(selectedTemplate.UniqueKey))
						RefreshFavouriteAndRecentLists(refreshVisibleTemplates: false);
					PlacementTiming.Record("Activation: update recent templates", recentUpdate);
				}
			}
		}
		catch (Exception ex)
		{
			if (IsStaleActivation(activationVersion)) return;
			SetPlacementStatus("Placement unavailable. " + ex.Message);
			DialogService.Show(ex.Message, "Template Editor");
		}
	}

	private static bool IsStaleActivation(int activationVersion)
	{
		return FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2") is EditorDockpaneViewModel editorDockpaneViewModel && activationVersion != 0 && activationVersion != editorDockpaneViewModel._activationVersion;
	}

	private static string GetToolIdForGeometryType(GeometryType templateGeometryType)
	{
		if (GeometryTypeHelper.IsTable(templateGeometryType))
		{
			return "TemplateEditor_AddRowTool";
		}
		if (GeometryTypeHelper.IsPoint(templateGeometryType))
		{
			return "TemplateEditor_SketchPointTool";
		}
		if (GeometryTypeHelper.IsPolyline(templateGeometryType))
		{
			return "TemplateEditor_SketchPolylineTool";
		}
		if (GeometryTypeHelper.IsPolygon(templateGeometryType))
		{
			DisplayTemplate selected = AddinConfiguration.SelectedTemplate;
			var reference = TemplateCache.GetGroupChildReference(selected);
			SimpleTemplate definition = selected?.IsGroupChild == true ? TemplateCache.GetSimpleTemplate(reference) : TemplateCache.GetSimpleTemplate(selected?.Name);
			return definition?.Geometry == null ? "TemplateEditor_SketchPolygonTool" : "TemplateEditor_SketchPointTool";
		}
		return "esri_mapping_exploreTool";
	}

	protected EditorDockpaneViewModel()
	{
		LogService.Write("EditorDockpaneViewModel constructor starting.");
		_showTypeView = true;
		_showAllTemplates = true;
		// Commands are bound by the generated WPF dockpane view; each one keeps UI
		// state changes in this view model and delegates map edits to service classes.
		SortCommand = new RelayCommand(SortTemplates);
		ClearSearchCommand = new RelayCommand(delegate
		{
			SearchText = string.Empty;
		});
		ActivateSelectedTemplateCommand = new RelayCommand(parameter =>
		{
			if ((parameter as DisplayTemplate ?? SelectedTemplate) is { } template)
				SelectTemplate(template);
		});
		ActivateChildTemplateCommand = new RelayCommand(ActivateChildTemplate);
		ToggleGroupExpansionCommand = new RelayCommand(ToggleGroupExpansion);
		DeactivateTemplateCommand = new RelayCommand(delegate
		{
			DeactivateTemplate();
		});
		ReloadConfigCommand = new RelayCommand(delegate
		{
			ReloadTemplateConfig();
		});
		UpdateTemplateListCommand = new RelayCommand(UpdateTemplateList);
		ActivateContinuousPlacementCommand = new RelayCommand(ActivateContinuousPlacement);
		StopContinuousPlacementCommand = new RelayCommand(delegate
		{
			StopContinuousPlacement();
		});
		ActivateMirrorPlacementCommand = new RelayCommand(ActivateMirrorPlacement);
		PlaceWithOverridesCommand = new RelayCommand(delegate (object parameter)
		{
			TaskObservationService.Forget(PlaceWithOverridesAsync(parameter), "Placement override setup failed.");
		});
		PlaceAtOffsetCommand = new RelayCommand(delegate (object parameter)
		{
			TaskObservationService.Forget(PlaceAtOffsetAsync(parameter), "Offset placement setup failed.");
		});
		try
		{
			LoadTemplatesFromConfig();
			LogService.Write("EditorDockpaneViewModel loaded templates successfully.");
		}
		catch (Exception ex)
		{
			InitializeEmptyTemplateLists();
			SetPlacementStatusCore("Choose a valid template configuration to begin.");
			LogService.LogException("Template editor dockpane could not load templates during initialization.", ex);
			if (AddinConfiguration.HasValidTemplateConfigPath()) StartupNoticeService.LoadFailed(); else StartupNoticeService.MissingConfig();
		}
	}

	private void ActivateContinuousPlacement(object parameter)
	{
		if (parameter is DisplayTemplate { CanPlace: true } template)
		{
			SetContinuousPlacementMode(enabled: true);
			SelectTemplate(template);
		}
	}

	private void ActivateMirrorPlacement(object parameter)
	{
		if (!(parameter is Tuple<DisplayTemplate, PlacementMirrorMode> { Item1: { CanPlace: true } } tuple))
		{
			return;
		}
		AddinConfiguration.SetPlacementMirrorMode(tuple.Item2);
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementOptionsStatus));
		NotifyFooterStatus();
		if (object.Equals(_selectedTemplate, tuple.Item1))
		{
			SelectTemplate(tuple.Item1, resetMirrorMode: false);
			return;
		}
		_isApplyingMirrorPlacementSelection = true;
		try
		{
			SelectedTemplate = tuple.Item1;
		}
		finally
		{
			_isApplyingMirrorPlacementSelection = false;
		}
	}

	private void StopContinuousPlacement()
	{
		SetContinuousPlacementMode(enabled: false);
		DeactivateTemplate();
	}

	private async Task PlaceWithOverridesAsync(object parameter)
	{
		if (!(parameter is DisplayTemplate { CanPlace: true } template))
		{
			return;
		}

		DisplayTemplate previousTemplate = _selectedTemplate;
		_selectedTemplate = template;
		NotifyTemplateCardSelection();

		bool confirmed = false;
		try
		{
			confirmed = await PlacementAttributeOverrideService.ConfigurePlacementOverridesAsync(template);
			if (confirmed)
				SelectTemplate(template);
		}
		catch (Exception exception)
		{
			LogService.LogException("Could not open placement overrides for '" + template.DisplayName + "'.", exception);
			DialogService.Show("Placement overrides could not be opened.\n\n" + exception.Message, "Template Editor");
		}
		finally
		{
			if (!confirmed && ReferenceEquals(_selectedTemplate, template))
			{
				_selectedTemplate = previousTemplate;
				NotifyTemplateCardSelection();
			}
		}
	}

	private async Task PlaceAtOffsetAsync(object parameter)
	{
		if (parameter is DisplayTemplate { CanPlace: true } template)
		{
			if (!GeometryTypeHelper.IsPoint(await CommonFunctions.GetTemplateGeometryTypeAsync(template)))
			{
				DialogService.Show("Offset placement is available for point templates.", "Template Editor");
			}
			else if (OffsetPlacementSession.Begin())
			{
				SelectTemplate(template);
			}
		}
	}

	private void SetContinuousPlacementMode(bool enabled)
	{
		TemplateEditorSettings templateEditorSettings = AddinConfiguration.Settings?.Clone() ?? new TemplateEditorSettings();
		if (templateEditorSettings.EnableContinuousPlacementMode == enabled)
		{
			NotifyPropertyChanged<bool>((Expression<Func<bool>>)(() => IsContinuousPlacementEnabled));
			NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementOptionsStatus));
			NotifyFooterStatus();
			return;
		}
		templateEditorSettings.EnableContinuousPlacementMode = enabled;
		AddinConfiguration.ApplySettings(templateEditorSettings);
		NotifyPropertyChanged<bool>((Expression<Func<bool>>)(() => IsContinuousPlacementEnabled));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementOptionsStatus));
		NotifyFooterStatus();
	}

	private void ActivateChildTemplate(object parameter)
	{
		DisplayTemplate childRow = parameter as DisplayTemplate;
		if (childRow != null && childRow.IsGroupChild && !string.IsNullOrWhiteSpace(childRow.ParentTemplateName))
		{
			DisplayTemplate displayTemplate = _groupTemplates?.FirstOrDefault((DisplayTemplate template) => childRow.IsChildOf(template));
			if (displayTemplate != null)
			{
				SelectTemplate(childRow, !_isApplyingMirrorPlacementSelection);
			}
		}
	}

	internal void ToggleGroupExpansion(object parameter)
	{
		if (!(parameter is DisplayTemplate { HasChildTemplates: not false } displayTemplate))
		{
			return;
		}
		displayTemplate.IsExpanded = !displayTemplate.IsExpanded;
		if (!displayTemplate.IsExpanded)
		{
			DisplayTemplate selectedTemplate = _selectedTemplate;
			if (selectedTemplate?.IsChildOf(displayTemplate) == true)
			{
				SelectTemplate(displayTemplate, resetMirrorMode: false, activateTemplate: false);
			}
		}
		FilterTemplates();
	}

	internal void ToggleTypeGroupExpansion(DisplayTemplate header)
	{
		if (header?.IsTypeHeader != true) return;
		bool searching = GetSearchTerms(_searchText).Length > 0;
		if (searching)
		{
			if (header.IsExpanded) _collapsedBrowseNodesDuringSearch.Add(header.Name);
			else _collapsedBrowseNodesDuringSearch.Remove(header.Name);
		}
		else if (!_expandedTypeGroups.Add(header.Name))
			_expandedTypeGroups.Remove(header.Name);
		if (header.IsExpanded && _selectedTemplate != null && string.Equals(GetTypeGroupName(_selectedTemplate), header.Name, StringComparison.OrdinalIgnoreCase))
			DeactivateTemplate();
		FilterTemplates();
	}

	private void DeactivateTemplate()
	{
		_activationVersion++;
		SelectTemplate(null, resetMirrorMode: true, activateTemplate: false);
		ToolReactivationService.ActivateSelectTool();
	}

	private void ReloadTemplateConfig()
	{
		try
		{
			var previous = SelectedTemplate;
			LoadTemplatesFromConfig();
			DisplayTemplate selected = previous != null && _allTemplatesByKey.TryGetValue(previous.UniqueKey, out var match) ? match : null;
			if (selected == null && !string.IsNullOrEmpty(previous?.LibraryTemplateId))
				selected = _allTemplatesByKey.Values.FirstOrDefault(item => item.LibraryTemplateId == previous.LibraryTemplateId && item.IsGroupChild == previous.IsGroupChild && (!item.IsGroupChild || item.FeatureId == previous.FeatureId && item.ParentLibraryTemplateId == previous.ParentLibraryTemplateId));
			if (selected != null && !(_showTypeView ? BrowseTreeContains(_browseTreeRoots, selected.UniqueKey) : Templates.Any(item => item.UniqueKey == selected.UniqueKey))) selected = null;
			SelectTemplate(selected, resetMirrorMode: false, activateTemplate: false);
		}
		catch (Exception ex)
		{
			DialogService.Show(ex.Message, "Template Editor");
		}
	}

	internal static void ReloadConfig()
	{
		try
		{
			if (FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2") is EditorDockpaneViewModel editorDockpaneViewModel)
			{
				editorDockpaneViewModel.ReloadTemplateConfig();
				Show();
			}
			else
			{
				AddinConfiguration.ReloadTemplates();
				Show();
			}
		}
		catch (Exception ex)
		{
			DialogService.Show(ex.Message, "Template Editor");
		}
	}

	private void LoadTemplatesFromConfig()
	{
		// The config JSON can describe simple templates, group templates, and simple
		// templates that are only children of groups. The dockpane keeps separate
		// lists so the tabs can show the user the right level of detail.
		TemplateConfig templateConfig = AddinConfiguration.ReloadTemplates();
		_defaultPublicationFilter = AddinConfiguration.Settings?.TemplateStatusFilter ?? "All statuses";
		TemplateConfig templateConfig2 = templateConfig;
		if (templateConfig2.SimpleTemplates == null)
		{
			List<SimpleTemplate> list = (templateConfig2.SimpleTemplates = new List<SimpleTemplate>());
		}
		templateConfig2 = templateConfig;
		if (templateConfig2.GroupTemplates == null)
		{
			List<GroupTemplate> list3 = (templateConfig2.GroupTemplates = new List<GroupTemplate>());
		}
		_simpleTemplates = new List<DisplayTemplate>();
		foreach (SimpleTemplate simpleTemplate in templateConfig.SimpleTemplates)
		{
			if (!templateConfig.GroupTemplates.Any(delegate (GroupTemplate n)
			{
				IEnumerable<SimpleTemplateReference> simpleTemplates = n.SimpleTemplates;
				return (simpleTemplates ?? Enumerable.Empty<SimpleTemplateReference>()).Any((SimpleTemplateReference r) => string.Equals(r.Name, simpleTemplate.Name, StringComparison.OrdinalIgnoreCase));
			}))
			{
				_simpleTemplates.Add(CreateDisplayTemplate(simpleTemplate));
			}
		}
		_groupTemplates = (from n in templateConfig.GroupTemplates
						   select CreateDisplayTemplate(n) into n
						   orderby n.Name
						   select n).ToList();
#if TEMPLATE_ADMINISTRATION
		ApplyLifecycleCatalog(templateConfig);
#endif
		// "All" intentionally includes group templates plus only standalone simple
		// templates. Group child parts remain accessible through their parent group.
		_allTemplates = (from n in _simpleTemplates.Concat(_groupTemplates)
						 orderby n.Name
						 select n).ToList();
		_allTemplatesByKey = BuildAllTemplatesByKey(_simpleTemplates, _groupTemplates);
		BuildFavouriteAndRecentLists();
		Templates = ApplySort(_groupTemplates).ToList();
		TemplateCount = $"{Templates.Count:N0} templates";
		if (!_showTypeView && !_showGroupTemplates && !_showSimpleTemplates && !_showAllTemplates && !_showFavouriteTemplates && !_showRecentTemplates)
		{
			_showAllTemplates = true;
		}
		FilterTemplates();
		_ = RefreshPlacementKindsAsync(templateConfig);
	}

#if TEMPLATE_ADMINISTRATION
	private void ApplyLifecycleCatalog(TemplateConfig config)
	{
		var catalog = config.BrowseCatalog;
		void Apply(DisplayTemplate display, string pointer)
		{
			if (catalog?.Current.TryGetValue(pointer, out var state) == true) { display.LibraryTemplateId = state.TemplateId; display.LibraryStatus = state.Status; display.LibraryStatusDetail = state.Detail; }
			else { display.LibraryStatus = "Unavailable"; display.LibraryStatusDetail = "Lifecycle status could not be loaded. Reload Templates to retry."; }
		}
		foreach (var display in _simpleTemplates) Apply(display, "/SimpleTemplates/" + config.SimpleTemplates.FindIndex(item => item.Name == display.Name));
		var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		foreach (var display in _groupTemplates)
		{
			int group = config.GroupTemplates.FindIndex(item => item.Name == display.Name); Apply(display, "/GroupTemplates/" + group);
			foreach (var child in display.ChildTemplates)
			{
				child.ParentLibraryTemplateId = display.LibraryTemplateId;
				var reference = config.GroupTemplates[group].SimpleTemplates.First(item => item.FeatureId == child.FeatureId);
				if (!resolved.TryGetValue(reference, out var definition)) continue;
				if (catalog?.Current.TryGetValue("/SimpleTemplates/" + config.SimpleTemplates.IndexOf(definition), out var state) == true)
				{ child.LibraryTemplateId = state.TemplateId; child.LibraryStatus = state.Status; child.LibraryStatusDetail = state.Detail; }
			}
		}
		foreach (var retired in catalog?.Retired ?? Array.Empty<DisplayTemplate>())
			if (retired.HasChildTemplates) _groupTemplates.Add(retired); else _simpleTemplates.Add(retired);
	}
#endif

	private int _placementGeneration;
	private async Task RefreshPlacementKindsAsync(TemplateConfig config)
	{
		int generation = ++_placementGeneration;
		try
		{
			// SDK 3.5 FeatureClassDefinition.GetShapeType requires the MCT:
			// https://pro.arcgis.com/en/pro-app/3.5/sdk/api-reference/topic7027.html
			var kinds = await ArcGIS.Desktop.Framework.Threading.Tasks.QueuedTask.Run(() =>
			{
				var result = new Dictionary<SimpleTemplate, TemplatePlacementKind>();
				foreach (var dataset in config.SimpleTemplates.Where(item => item != null).GroupBy(item => (item.GroupLayer, item.SubtypeLayer)))
				{
					var definition = dataset.First();
					TemplatePlacementKind? mapKind = null;
					try
					{
						var layer = MapMemberLookupService.GetFeatureLayerByName(definition.SubtypeLayer, definition.GroupLayer);
						if (layer != null)
						{
							using var featureClass = layer.GetFeatureClass();
							using var schema = featureClass?.GetDefinition();
							mapKind = schema?.GetShapeType() switch
							{
								GeometryType.Point or GeometryType.Multipoint => TemplatePlacementKind.Point,
								GeometryType.Polyline => TemplatePlacementKind.Line,
								GeometryType.Polygon => TemplatePlacementKind.Polygon,
								_ => TemplatePlacementKind.Unknown
							};
						}
						else if (MapMemberLookupService.GetTableByName(definition.SubtypeLayer, definition.GroupLayer) != null) mapKind = TemplatePlacementKind.Table;
					}
					catch { /* An unavailable dataset keeps the detached classification. */ }
					foreach (var item in dataset) result[item] = item.Geometry?.Count > 0 && mapKind != TemplatePlacementKind.Table ? TemplatePlacementKind.Polygon : mapKind ?? TemplatePlacementKinds.ForDefinition(item);
				}
				return result;
			});
			if (generation != _placementGeneration) return;
			var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
			foreach (var display in _simpleTemplates.Where(item => !item.IsRetired))
			{
				var definition = config.SimpleTemplates.FirstOrDefault(item => item?.Name == display.Name);
				if (definition != null) display.PlacementKind = kinds[definition];
			}
			foreach (var display in _groupTemplates.Where(item => !item.IsRetired))
			{
				var group = config.GroupTemplates.First(item => item.Name == display.Name);
				foreach (var child in display.ChildTemplates)
				{
					var reference = group.SimpleTemplates.First(item => item.FeatureId == child.FeatureId);
					resolved.TryGetValue(reference, out var definition);
					child.PlacementKind = TemplatePlacementKinds.ForReference(reference, definition, item => item != null && kinds.TryGetValue(item, out var kind) ? kind : TemplatePlacementKind.Unknown);
				}
				display.PlacementKind = TemplatePlacementKinds.Combine(display.ChildTemplates.Select(child => child.PlacementKind));
			}
			_allTemplatesByKey = BuildAllTemplatesByKey(_simpleTemplates, _groupTemplates);
			BuildFavouriteAndRecentLists(); FilterTemplates();
		}
		catch { /* Icon metadata never blocks loading or placement. */ }
	}

	private void InitializeEmptyTemplateLists()
	{
		_placementGeneration++;
		_simpleTemplates = new List<DisplayTemplate>();
		_groupTemplates = new List<DisplayTemplate>();
		_allTemplates = new List<DisplayTemplate>();
		_favouriteTemplates = new List<DisplayTemplate>();
		_recentTemplates = new List<DisplayTemplate>();
		_allTemplatesByKey = new Dictionary<string, DisplayTemplate>(StringComparer.OrdinalIgnoreCase);
		Templates = new List<DisplayTemplate>();
		TemplateCount = "0 templates";
		_showAllTemplates = true;
		NotifyPropertyChanged<List<DisplayTemplate>>((Expression<Func<List<DisplayTemplate>>>)(() => Templates));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => TemplateCount));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => ConfigurationHealthStatus));
		NotifyFooterStatus();
	}

	private static DisplayTemplate CreateDisplayTemplate(SimpleTemplate simpleTemplate)
	{
		return new DisplayTemplate
		{
			PlacementKind = TemplatePlacementKinds.ForDefinition(simpleTemplate),
			Status = simpleTemplate.Status,
			Name = simpleTemplate.Name,
			TemplateType = simpleTemplate.TemplateType,
			Description = simpleTemplate.Description
		};
	}

	private static DisplayTemplate CreateDisplayTemplate(GroupTemplate groupTemplate)
	{
		return new DisplayTemplate
		{
			Status = groupTemplate.Status,
			Name = groupTemplate.Name,
			TemplateType = groupTemplate.TemplateType,
			Description = groupTemplate.Description,
			ChildTemplates = CreateChildTemplates(groupTemplate),
			PlacementKind = TemplatePlacementKinds.Combine((groupTemplate.SimpleTemplates ?? new()).Select(reference => TemplatePlacementKinds.ForReference(reference, TemplateCache.GetSimpleTemplate(reference))))
		};
	}

	private static List<DisplayTemplateChild> CreateChildTemplates(GroupTemplate groupTemplate)
	{
		var parts = (from template in (groupTemplate.SimpleTemplates ?? new List<SimpleTemplateReference>()).Select(delegate (SimpleTemplateReference templateReference)
			{
				SimpleTemplate value = TemplateCache.GetSimpleTemplate(templateReference);
				return new DisplayTemplateChild
				{
					PlacementKind = TemplatePlacementKinds.ForReference(templateReference, value),
					Status = value?.Status,
					Name = templateReference.Name,
					FeatureId = templateReference.FeatureId,
					ParentTemplateName = groupTemplate.Name,
					SketchType = templateReference.SketchType,
					TemplateType = value?.TemplateType,
					Description = value?.Description
				};
			})
				orderby template.FeatureId
				select template).ThenBy<DisplayTemplateChild, string>((DisplayTemplateChild template) => template.Name, StringComparer.OrdinalIgnoreCase).ToList();
		DisplayTemplateChild.SetContainment(parts, groupTemplate.Associations);
		return parts;
	}

	private void FilterTemplates()
	{
		IEnumerable<DisplayTemplate> enumerable = GetCurrentViewTemplates().Where(item => SearchFilters.Matches(item, _defaultPublicationFilter));
		string[] searchTerms = GetSearchTerms(_searchText);
		if (searchTerms.Length != 0)
		{
			enumerable = enumerable.Where((DisplayTemplate template) => MatchesSearchTerms(template, searchTerms) ||
				(_showTypeView && ContainsSearchTerms(GetTypeGroupName(template), searchTerms)));
		}
		List<DisplayTemplate> list = _showTypeView
			? (_showRecentTemplates ? enumerable.ToList() : enumerable.OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase).ToList())
			: (_showRecentTemplates ? enumerable.ToList() : ApplySort(enumerable).ToList());
		foreach (DisplayTemplate template in _allTemplates ?? Enumerable.Empty<DisplayTemplate>())
			template.IsTypeGroupItem = _showTypeView;
		_browseTreeRoots = _showTypeView ? BuildBrowseTree(list, searchTerms) : new List<TemplateBrowseNode>();
		Templates = _showTypeView ? list : (ShouldShowExpandedGroupRows() ? ExpandGroupRows(list, searchTerms).ToList() : list);
		DisplayTemplate selectedTemplate = _selectedTemplate;
		bool selectionVisible = _showTypeView
			? BrowseTreeContains(_browseTreeRoots, selectedTemplate?.UniqueKey)
			: Templates.Any(template => string.Equals(template.UniqueKey, selectedTemplate?.UniqueKey, StringComparison.OrdinalIgnoreCase));
		if (selectedTemplate != null && (_showTypeView || selectedTemplate.IsGroupChild) && !selectionVisible)
		{
			_activationVersion++;
			_selectedTemplate = null;
			AddinConfiguration.ClearSelectedTemplate();
			NotifyPropertyChanged<DisplayTemplate>((Expression<Func<DisplayTemplate>>)(() => SelectedTemplate));
			NotifyPropertyChanged<string>((Expression<Func<string>>)(() => SelectedTemplateStatus));
			SetPlacementStatusCore(ReadyPlacementStatus);
			ToolReactivationService.ActivateSelectTool();
		}
		TemplateCount = $"{list.Count:N0} templates";
		NotifyPropertyChanged<List<DisplayTemplate>>((Expression<Func<List<DisplayTemplate>>>)(() => Templates));
		NotifyPropertyChanged<IReadOnlyList<TemplateBrowseNode>>(() => BrowseTreeRoots);
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => TemplateCount));
		NotifyPropertyChanged<bool>((Expression<Func<bool>>)(() => HasTemplates));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => EmptyStateMessage));
		NotifyPropertyChanged(() => ActiveSearchFilterCount);
		NotifyPropertyChanged(() => ActiveSearchFilterText);
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementOptionsStatus));
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => ConfigurationHealthStatus));
		NotifyFooterStatus();
	}

	private List<TemplateBrowseNode> BuildBrowseTree(List<DisplayTemplate> templates, IReadOnlyList<string> searchTerms)
	{
		List<TemplateBrowseNode> roots = new();
		bool groupByType = !_showRecentTemplates && !_showFavouriteTemplates;
		Dictionary<string, TemplateBrowseNode> folders = new(StringComparer.OrdinalIgnoreCase);
		foreach (DisplayTemplate template in templates)
		{
			List<TemplateBrowseNode> siblings = roots;
			if (groupByType)
			{
				string path = "type:";
				foreach (string segment in GetTypeSegments(template))
				{
					path += "/" + segment;
					if (!folders.TryGetValue(path, out TemplateBrowseNode folder))
					{
						folder = new TemplateBrowseNode(segment, path, null, IsBrowseNodeExpanded(path, searchTerms, true), false, OnBrowseNodeExpansionChanged);
						folders.Add(path, folder);
						siblings.Add(folder);
					}
					folder.TemplateCount++;
					siblings = folder.Children;
				}
			}
			string templateKey = "template:" + template.UniqueKey;
			Predicate<DisplayTemplateChild> partMatches = searchTerms.Count > 0 && !MatchesTemplateText(template, searchTerms)
				? child => MatchesChildSearchTerms(template, child, searchTerms)
				: null;
			var parts = TemplateBrowseNode.BuildParts(template, partMatches,
				(key, autoExpand) => IsBrowseNodeExpanded(key, searchTerms, autoExpand),
				_selectedTemplate?.UniqueKey, OnBrowseNodeExpansionChanged);
			TemplateBrowseNode templateNode = new(template.DisplayName, templateKey, template,
				IsBrowseNodeExpanded(templateKey, searchTerms, partMatches != null && parts.Count > 0),
				string.Equals(template.UniqueKey, _selectedTemplate?.UniqueKey, StringComparison.OrdinalIgnoreCase), OnBrowseNodeExpansionChanged);
			templateNode.Children.AddRange(parts);
			siblings.Add(templateNode);
		}
		if (groupByType) SortBrowseNodes(roots);
		return roots;
	}

	private static IEnumerable<string> GetTypeSegments(DisplayTemplate template)
	{
		return TemplateSearchFilters.CategorySegments(template.TemplateType);
	}

	private static string GetTypeGroupNameStatic(DisplayTemplate template) =>
		string.IsNullOrWhiteSpace(template?.TemplateType) ? "Other" : template.TemplateType.Trim();

	private bool IsBrowseNodeExpanded(string key, IReadOnlyList<string> terms, bool autoExpand) =>
		terms.Count > 0
			? !_collapsedBrowseNodesDuringSearch.Contains(key) && (autoExpand || _expandedBrowseNodesDuringSearch.Contains(key))
			: _expandedTypeGroups.Contains(key);

	private void OnBrowseNodeExpansionChanged(TemplateBrowseNode node, bool expanded)
	{
		if (GetSearchTerms(_searchText).Length > 0)
		{
			if (expanded)
			{
				_collapsedBrowseNodesDuringSearch.Remove(node.PathKey);
				_expandedBrowseNodesDuringSearch.Add(node.PathKey);
			}
			else
			{
				_expandedBrowseNodesDuringSearch.Remove(node.PathKey);
				_collapsedBrowseNodesDuringSearch.Add(node.PathKey);
			}
		}
		else if (expanded) _expandedTypeGroups.Add(node.PathKey);
		else _expandedTypeGroups.Remove(node.PathKey);
	}

	private void ExpandSelectedBrowsePath(DisplayTemplate template)
	{
		var selectedPart = template?.IsGroupChild == true ? template : null;
		if (template?.IsGroupChild == true)
			template = _groupTemplates?.FirstOrDefault(parent => template.IsChildOf(parent));
		if (template == null) return;
		string path = "type:";
		foreach (string segment in GetTypeSegments(template))
		{
			path += "/" + segment;
			_expandedTypeGroups.Add(path);
		}
		_expandedTypeGroups.Add("template:" + template.UniqueKey);
		if (selectedPart == null) return;
		var part = template.ChildTemplates.FirstOrDefault(child => child.FeatureId == selectedPart.FeatureId);
		while (part?.ContainerFeatureId is int parentId)
		{
			part = template.ChildTemplates.FirstOrDefault(child => child.FeatureId == parentId);
			if (part != null) _expandedTypeGroups.Add("part:" + part.ToBrowseTemplate(template).UniqueKey);
		}
	}

	private static void UpdateBrowseSelection(IEnumerable<TemplateBrowseNode> nodes, string templateKey)
	{
		foreach (TemplateBrowseNode node in nodes)
		{
			if (!node.IsFolder)
				node.IsSelected = string.Equals(node.Template.UniqueKey, templateKey, StringComparison.OrdinalIgnoreCase);
			UpdateBrowseSelection(node.Children, templateKey);
		}
	}

	private static bool BrowseTreeContains(IEnumerable<TemplateBrowseNode> nodes, string key) =>
		key != null && nodes.Any(node => string.Equals(node.Template?.UniqueKey, key, StringComparison.OrdinalIgnoreCase) || BrowseTreeContains(node.Children, key));

	private static void SortBrowseNodes(List<TemplateBrowseNode> nodes)
	{
		nodes.Sort((left, right) => left.IsFolder != right.IsFolder ? (left.IsFolder ? -1 : 1) : StringComparer.OrdinalIgnoreCase.Compare(left.Label, right.Label));
		foreach (TemplateBrowseNode node in nodes)
			if (node.IsFolder) SortBrowseNodes(node.Children);
	}

	private string GetTypeGroupName(DisplayTemplate template)
	{
		if (template?.IsGroupChild == true && !string.IsNullOrWhiteSpace(template.ParentTemplateName))
		{
			DisplayTemplate parent = _groupTemplates?.FirstOrDefault(item =>
				template.IsChildOf(item));
			if (parent != null) template = parent;
		}
		return string.IsNullOrWhiteSpace(template?.TemplateType) ? "Other" : template.TemplateType.Trim();
	}

	internal static void PostPlacementSummary(string summary, string details = null, bool warning = false)
	{
		CompleteTemplateSelectionAfterPlacement();
		string message = (string.IsNullOrWhiteSpace(details) ? summary : (summary + "\n" + details));
		DialogService.ShowToast(message, "Template Editor", (!warning) ? FeedbackSeverity.Success : FeedbackSeverity.Warning);
	}

	internal static bool ShouldReturnToSelectAfterPlacement(bool placementSucceeded)
	{
		return !placementSucceeded ||
			AddinConfiguration.Settings?.EnableContinuousPlacementMode != true ||
			AddinConfiguration.SelectedTemplate == null;
	}

	private static void CompleteTemplateSelectionAfterPlacement()
	{
		DockPane val = FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2");
		EditorDockpaneViewModel viewModel = val as EditorDockpaneViewModel;
		if (viewModel == null)
		{
			TemplateEditorSettings settings = AddinConfiguration.Settings;
			if (settings == null || !settings.EnableContinuousPlacementMode)
			{
				AddinConfiguration.ClearSelectedTemplate(resetMirrorMode: true);
			}
		}
		else if (viewModel.IsContinuousPlacementEnabled && viewModel._selectedTemplate != null)
		{
			AddinConfiguration.SetSelectedTemplate(viewModel._selectedTemplate);
			viewModel.NotifyPropertyChanged<DisplayTemplate>((Expression<Func<DisplayTemplate>>)(() => viewModel.SelectedTemplate));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.SelectedTemplateStatus));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.PlacementOptionsStatus));
			viewModel.NotifyFooterStatus();
			viewModel.SetPlacementStatusCore("Continuous: " + viewModel.GetPlacementStatusTemplateText(viewModel._selectedTemplate) + ". Click the map to place again.");
		}
		else
		{
			AddinConfiguration.SetPlacementMirrorMode(PlacementMirrorMode.None);
			viewModel.NotifyPropertyChanged<DisplayTemplate>((Expression<Func<DisplayTemplate>>)(() => viewModel.SelectedTemplate));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.SelectedTemplateStatus));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.PlacementOptionsStatus));
			viewModel.NotifyFooterStatus();
			viewModel.SetPlacementStatusCore((viewModel._selectedTemplate == null) ? ReadyPlacementStatus : ("Placed: " + viewModel.GetPlacementStatusTemplateText(viewModel._selectedTemplate) + ". Click the highlighted template or press Enter to place again."));
		}
	}

	internal static async Task RunConfigurationValidationAsync(bool showReport)
	{
		try
		{
			var report = await CommonFunctions.ValidateConfigurationAsync();
			if (showReport)
				DialogService.ShowConfigurationValidationReport(report);
			else if (AddinConfiguration.SelectedTemplate == null)
				SetPlacementStatus(report.Summary + (report.HasDetails
					? " Open Validate Configuration for details." : ""));
		}
		catch (Exception exception)
		{
			LogService.LogException("Configuration validation could not complete.", exception);
			if (showReport)
				DialogService.Show("Configuration validation could not complete. " + exception.Message, "Template Configuration Validation");
			else if (AddinConfiguration.SelectedTemplate == null)
				SetPlacementStatus("Configuration validation could not complete. Open Validate Configuration for details.");
		}
	}

	internal static void SetPlacementStatus(string status)
	{
		if (FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2") is EditorDockpaneViewModel editorDockpaneViewModel)
		{
			editorDockpaneViewModel.SetPlacementStatusCore(status);
		}
	}

	internal static void RefreshSettingsStatus()
	{
		DockPane val = FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2");
		EditorDockpaneViewModel viewModel = val as EditorDockpaneViewModel;
		if (viewModel != null)
		{
			viewModel.NotifyPropertyChanged<bool>((Expression<Func<bool>>)(() => viewModel.IsContinuousPlacementEnabled));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.PlacementOptionsStatus));
			viewModel.NotifyPropertyChanged<string>((Expression<Func<string>>)(() => viewModel.ConfigurationHealthStatus));
			viewModel.NotifyFooterStatus();
			string filter = AddinConfiguration.Settings?.TemplateStatusFilter ?? "All statuses";
			if (viewModel._defaultPublicationFilter != filter)
			{
				viewModel._defaultPublicationFilter = filter;
				viewModel.FilterTemplates();
			}
		}
	}

	private void SetPlacementStatusCore(string status)
	{
		_placementStatus = (string.IsNullOrWhiteSpace(status) ? ReadyPlacementStatus : status);
		NotifyPropertyChanged<string>((Expression<Func<string>>)(() => PlacementStatus));
	}

	private string GetPlacementStatusTemplateText(DisplayTemplate template)
	{
		if (template == null)
		{
			return string.Empty;
		}
		string name = template.DisplayName;
		if (template.PlacePartOnly)
			name += " (without contents)";
		else if (TemplateCache.GetContainedPlacement(template) is { } placement)
		{
			int count = placement.Parts.Count - 1;
			name += $" (with {count} contained {(count == 1 ? "part" : "parts")})";
		}
		string mirrorModeLabel = GetMirrorModeLabel(AddinConfiguration.PlacementMirrorMode);
		return string.IsNullOrWhiteSpace(mirrorModeLabel) ? name : name + " (" + mirrorModeLabel + ")";
	}

	private static string GetMirrorModeLabel(PlacementMirrorMode mirrorMode)
	{
		return mirrorMode switch
		{
			PlacementMirrorMode.Horizontal => "Horizontal",
			PlacementMirrorMode.Vertical => "Vertical",
			PlacementMirrorMode.Both => "Both",
			_ => string.Empty,
		};
	}

	private IEnumerable<DisplayTemplate> GetCurrentViewTemplates()
	{
		if (_showFavouriteTemplates)
			return _favouriteTemplates ?? Enumerable.Empty<DisplayTemplate>();
		if (_showRecentTemplates)
			return _recentTemplates ?? Enumerable.Empty<DisplayTemplate>();
		if (_showTypeView)
			return _allTemplates ?? Enumerable.Empty<DisplayTemplate>();
		if (_showGroupTemplates)
		{
			return _groupTemplates;
		}
		if (_showSimpleTemplates)
		{
			return _simpleTemplates;
		}
		if (_showAllTemplates)
		{
			return _allTemplates;
		}
		return Enumerable.Empty<DisplayTemplate>();
	}

	private bool ShouldShowExpandedGroupRows()
	{
		return _showGroupTemplates || _showAllTemplates || _showFavouriteTemplates || _showRecentTemplates;
	}

	internal void RefreshTemplateRows()
	{
		FilterTemplates();
	}

	internal static void RefreshFavouriteAndRecentLists(bool refreshVisibleTemplates = true)
	{
		if (FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2") is EditorDockpaneViewModel editorDockpaneViewModel)
		{
			editorDockpaneViewModel.BuildFavouriteAndRecentLists();
			if (refreshVisibleTemplates && (editorDockpaneViewModel._showFavouriteTemplates || editorDockpaneViewModel._showRecentTemplates))
			{
				editorDockpaneViewModel.FilterTemplates();
			}
		}
	}

	private static Dictionary<string, DisplayTemplate> BuildAllTemplatesByKey(IEnumerable<DisplayTemplate> simpleTemplates, IEnumerable<DisplayTemplate> groupTemplates)
	{
		Dictionary<string, DisplayTemplate> dictionary = new Dictionary<string, DisplayTemplate>(StringComparer.OrdinalIgnoreCase);
		foreach (DisplayTemplate item in simpleTemplates ?? Enumerable.Empty<DisplayTemplate>())
		{
			dictionary[item.UniqueKey] = item;
		}
		foreach (DisplayTemplate item2 in groupTemplates ?? Enumerable.Empty<DisplayTemplate>())
		{
			dictionary[item2.UniqueKey] = item2;
			IEnumerable<DisplayTemplateChild> childTemplates = item2.ChildTemplates;
			foreach (DisplayTemplateChild item3 in childTemplates ?? Enumerable.Empty<DisplayTemplateChild>())
			{
				DisplayTemplate displayTemplate = new DisplayTemplate
				{
					Status = item3.Status, PlacementKind = item3.PlacementKind,
					LibraryTemplateId = item3.LibraryTemplateId, LibraryStatus = item3.LibraryStatus, LibraryStatusDetail = item3.LibraryStatusDetail, RetirementId = item3.RetirementId,
					Name = item3.Name,
					TemplateType = item3.TemplateType,
					Description = item3.Description,
					IsGroupChild = true,
					ParentTemplateName = item3.ParentTemplateName, ParentLibraryTemplateId = item3.ParentLibraryTemplateId,
					FeatureId = item3.FeatureId,
					SketchType = item3.SketchType
				};
				dictionary[displayTemplate.UniqueKey] = displayTemplate;
			}
		}
		return dictionary;
	}

	private void BuildFavouriteAndRecentLists()
	{
		IEnumerable<string> enumerable = AddinConfiguration.Settings?.FavouriteTemplateKeys;
		HashSet<string> favouriteKeys = new HashSet<string>(enumerable ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
		IEnumerable<DisplayTemplate> enumerable2 = _allTemplatesByKey?.Values;
		_favouriteTemplates = (enumerable2 ?? Enumerable.Empty<DisplayTemplate>()).Where((DisplayTemplate t) => favouriteKeys.Contains(t.UniqueKey)).Select(CloneForFlatList).OrderBy<DisplayTemplate, string>((DisplayTemplate t) => t.Name, StringComparer.OrdinalIgnoreCase)
			.ToList();
		enumerable = AddinConfiguration.Settings?.RecentTemplateKeys;
		_recentTemplates = (from key in enumerable ?? Enumerable.Empty<string>()
							select (_allTemplatesByKey != null && _allTemplatesByKey.TryGetValue(key, out var value)) ? value : null into t
							where t != null
							select t).Select(CloneForFlatList).ToList();
	}

	private static DisplayTemplate CloneForFlatList(DisplayTemplate template)
	{
		return new DisplayTemplate
		{
			Status = template.Status, PlacementKind = template.PlacementKind,
			LibraryTemplateId = template.LibraryTemplateId, LibraryStatus = template.LibraryStatus, LibraryStatusDetail = template.LibraryStatusDetail, RetirementId = template.RetirementId,
			Name = template.Name,
			TemplateType = template.TemplateType,
			Description = template.Description,
			IsGroupChild = template.IsGroupChild,
			IsFlatListItem = template.IsGroupChild,
			ParentTemplateName = template.ParentTemplateName, ParentLibraryTemplateId = template.ParentLibraryTemplateId,
			FeatureId = template.FeatureId,
			SketchType = template.SketchType,
			ChildTemplates = ((template.ChildTemplates == null) ? new List<DisplayTemplateChild>() : new List<DisplayTemplateChild>(template.ChildTemplates))
		};
	}

	private void UpdateTemplateList(object parameter)
	{
		if (parameter is DisplayTemplate displayTemplate)
		{
			if (ShowRecentTemplates)
				AddinConfiguration.RemoveRecentTemplate(displayTemplate.UniqueKey);
			else
				AddinConfiguration.ToggleFavourite(displayTemplate.UniqueKey);
			BuildFavouriteAndRecentLists();
			FilterTemplates();
		}
	}

	private IEnumerable<DisplayTemplate> ExpandGroupRows(IEnumerable<DisplayTemplate> templates, IReadOnlyList<string> searchTerms)
	{
		foreach (DisplayTemplate template in templates)
		{
			bool showMatchingChildren = searchTerms.Count > 0 && !template.IsExpanded &&
				!ContainsSearchTerms(string.Join(" ", template.Name, template.TemplateType, template.Description), searchTerms);
			template.ShowsMatchingChildren = showMatchingChildren;
			yield return template;
			if ((!template.IsExpanded && !showMatchingChildren) || template.ChildTemplates == null)
			{
				continue;
			}
			foreach (DisplayTemplateChild childTemplate in template.ChildTemplates)
			{
				if (!template.IsExpanded && !MatchesChildSearchTerms(template, childTemplate, searchTerms))
					continue;
				yield return new DisplayTemplate
				{
					Status = childTemplate.Status, PlacementKind = childTemplate.PlacementKind,
					LibraryTemplateId = childTemplate.LibraryTemplateId, LibraryStatus = childTemplate.LibraryStatus, LibraryStatusDetail = childTemplate.LibraryStatusDetail, RetirementId = childTemplate.RetirementId,
					Name = childTemplate.Name,
					TemplateType = childTemplate.TemplateType,
					Description = childTemplate.Description,
					IsGroupChild = true,
					ParentTemplateName = template.Name, ParentLibraryTemplateId = template.LibraryTemplateId,
					FeatureId = childTemplate.FeatureId,
					SketchType = childTemplate.SketchType,
					IsTypeGroupItem = _showTypeView
				};
			}
		}
	}

	private void SortTemplates(object parameter)
	{
		string text = parameter as string;
		if (!string.IsNullOrWhiteSpace(text))
		{
			if (string.Equals(_sortField, text, StringComparison.Ordinal))
			{
				_sortAscending = !_sortAscending;
			}
			else
			{
				_sortField = text;
				_sortAscending = true;
			}
			FilterTemplates();
		}
	}

	private IEnumerable<DisplayTemplate> ApplySort(IEnumerable<DisplayTemplate> templates)
	{
		Func<DisplayTemplate, string> keySelector = _sortField switch
		{
			"TemplateType" => template => template.TemplateType,
			"Description" => template => template.Description,
			_ => template => template.Name
		};
		return _sortAscending
			? templates.OrderBy(keySelector, StringComparer.OrdinalIgnoreCase).ThenBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
			: templates.OrderByDescending(keySelector, StringComparer.OrdinalIgnoreCase).ThenBy(template => template.Name, StringComparer.OrdinalIgnoreCase);
	}

	private static string[] GetSearchTerms(string searchText)
	{
		if (string.IsNullOrWhiteSpace(searchText) || searchText.Trim().Length < 2)
		{
			return Array.Empty<string>();
		}
		return (from term in searchText.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
				select term.Trim() into term
				where term.Length > 0
				select term).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	private static bool MatchesSearchTerms(DisplayTemplate template, IReadOnlyList<string> searchTerms) =>
		MatchesTemplateText(template, searchTerms) ||
		(template.ChildTemplates?.Any(child => MatchesChildSearchTerms(template, child, searchTerms)) ?? false);

	private static bool MatchesTemplateText(DisplayTemplate template, IReadOnlyList<string> searchTerms) =>
		ContainsSearchTerms(string.Join(" ", template.Name, template.TemplateType, template.Description), searchTerms);

	private static bool MatchesChildSearchTerms(DisplayTemplate parent, DisplayTemplateChild child, IReadOnlyList<string> searchTerms)
	{
		string text = string.Join(" ", parent.Name, parent.TemplateType, parent.Description,
			child.Name, child.TemplateType, child.Description, child.SketchType);
		return ContainsSearchTerms(text, searchTerms);
	}

	private static bool ContainsSearchTerms(string text, IReadOnlyList<string> searchTerms)
		=> searchTerms.All(term => text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);

	internal static void Show()
	{
		DockPane val = FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2");
		if (val != null)
		{
			val.Activate();
		}
	}
}
