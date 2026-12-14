using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ArcGIS.Desktop.Core.Events;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Mapping;
using ArcGIS.Desktop.Mapping.Events;

namespace TemplateEditor;

internal class AddinModule : Module
{
	private static AddinModule _this;
	private bool _startupChecked;
	private bool _startupRunning;

	public static AddinModule Current => _this ?? (_this = (AddinModule)(object)FrameworkApplication.FindModule("TemplateEditor_Module"));

	private AddinModule()
	{
		try
		{
			LogService.Write("AddinModule " + typeof(AddinModule).Assembly.GetName().Version + " constructor starting.");
			LogService.Write("User settings directory: " + AddinConfiguration.UserDataDirectoryPath);
			AddinConfiguration.Initialize();
			AssetSearchMapPanel.UpdateLocation();
			AddinConfiguration.SettingsChanged += AssetSearchMapPanel.UpdateLocation;
			LogService.Write("AddinConfiguration initialized successfully.");
			ProjectOpenedEvent.Subscribe((Action<ProjectEventArgs>)OnProjectOpened, false);
			ActiveMapViewChangedEvent.Subscribe((Action<ActiveMapViewChangedEventArgs>)OnActiveMapViewChanged, false);
			LogService.Write("ProjectOpenedEvent subscribed.");
		}
		catch (Exception ex)
		{
			LogService.LogException("Error instantiating the add-in module.", ex);
			StartupNoticeService.LoadFailed();
		}
	}

	private void OnProjectOpened(ProjectEventArgs args)
	{
		TaskObservationService.Forget(PlacementEnhancementService.ClearMetadataCacheAsync(), "Could not clear cached map metadata after opening a project.");
		DockPane val = FrameworkApplication.DockPaneManager.Find("TemplateEditor_EditorDockpaneV2");
		if (val != null && val.IsVisible)
		{
			val.Hide();
		}
		_startupChecked = false;
		ScheduleInitialSetup();
	}

	private void OnActiveMapViewChanged(ActiveMapViewChangedEventArgs args)
	{
		AssetSearchMapPanel.OnMapChanged(args.IncomingView);
		if (args.IncomingView != null)
		{
			ScheduleInitialSetup();
		}
	}

	private void ScheduleInitialSetup()
	{
		if (!_startupChecked && !_startupRunning && Application.Current != null)
			Application.Current.Dispatcher.BeginInvoke(new Action(() => TaskObservationService.Forget(CheckStartupAsync(), "Template startup check failed.")), DispatcherPriority.ApplicationIdle);
	}

	private async Task CheckStartupAsync()
	{
		if (_startupChecked || _startupRunning) return;
		_startupRunning = true;
		try
		{
			AddinConfiguration.ReloadUserSettingsIfMissing();
			if (!AddinConfiguration.HasValidTemplateConfigPath()) { StartupNoticeService.MissingConfig(); return; }
			var config = await Task.Run(() => AddinConfiguration.LoadTemplateConfig());
			AddinConfiguration.SetTemplates(config);
			if (!File.Exists(AssociationRuleCatalog.RuleFilePath) || !AssociationRuleCatalog.Current.IsAvailable || !AssociationRuleCatalog.Current.HasRules) StartupNoticeService.MissingRules();
		}
		catch (Exception exception)
		{
			LogService.LogException("Template startup check failed; settings were retained.", exception);
			StartupNoticeService.LoadFailed();
		}
		finally { _startupRunning = false; _startupChecked = true; }
	}

	protected override bool CanUnload()
	{
#if TEMPLATE_ADMINISTRATION
		Administration.TemplateWorkingLibrary.CloseSessions();
#endif
		AddinConfiguration.SettingsChanged -= AssetSearchMapPanel.UpdateLocation;
		AssetSearchMapPanel.Close();
		ProjectOpenedEvent.Unsubscribe((Action<ProjectEventArgs>)OnProjectOpened);
		ActiveMapViewChangedEvent.Unsubscribe((Action<ActiveMapViewChangedEventArgs>)OnActiveMapViewChanged);
		TaskObservationService.Forget(PlacementEnhancementService.ClearMetadataCacheAsync(), "Could not clear cached map metadata while unloading the add-in.");
		return true;
	}
}
