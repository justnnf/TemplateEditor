#if TEMPLATE_PLACEMENT_TEST
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using ArcGIS.Desktop.Framework.Contracts;

namespace TemplateEditor;

internal sealed class PlacementTestOptionsPage : ArcGIS.Desktop.Framework.Contracts.Page
{
	private static string PreferencePath => Path.Combine(AddinConfiguration.LocalUserDataDirectoryPath, "placement-test.enabled");

	internal static bool IsPlacementTestEnabled => File.Exists(PreferencePath);

	private bool _enablePlacementTest;

	public bool EnablePlacementTest
	{
		get => _enablePlacementTest;
		set
		{
			if (SetProperty(ref _enablePlacementTest, value, () => EnablePlacementTest))
				IsModified = true;
		}
	}

	protected override Task InitializeAsync()
	{
		EnablePlacementTest = IsPlacementTestEnabled;
		IsModified = false;
		return Task.CompletedTask;
	}

	protected override Task CommitAsync()
	{
		if (IsModified && EnablePlacementTest != IsPlacementTestEnabled)
		{
			if (EnablePlacementTest)
				AtomicFileService.WriteAllText(PreferencePath, "enabled");
			else
				File.Delete(PreferencePath);
		}
		return Task.CompletedTask;
	}
}

public partial class PlacementTestOptionsView : UserControl
{
	public PlacementTestOptionsView()
	{
		InitializeComponent();
	}
}
#endif
