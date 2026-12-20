using ArcGIS.Desktop.Framework;
using System.Threading.Tasks;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor;

internal class SketchPolylineTool : PreviewSketchTool
{
	private MapPoint _fromPoint;
	private FeatureLayer _fromSnapLayer;
	private long _fromSnapObjectId = -1;
	private int? _fromTerminalId;
	private bool _choosingFrom;

	public SketchPolylineTool()
	{
		base.IsSketchTool = true;
		base.SketchType = (SketchGeometryType)3;
		base.SketchOutputMode = (SketchOutputMode)1;
		base.UseSnapping = true;
		base.Cursor = ToolCursorLoader.Load("lineCursor.cur");
	}

	protected override Task OnToolActivateAsync(bool active)
	{
		_fromPoint = null;
		_fromSnapLayer = null;
		_fromSnapObjectId = -1;
		_fromTerminalId = null;
		return base.OnToolActivateAsync(active);
	}

	protected override async Task<bool> OnSketchModifiedAsync()
	{
		bool modified = await base.OnSketchModifiedAsync();
		if (_choosingFrom || !LineTerminalPromptService.HasEligibleTemplate())
		{
			return modified;
		}
		if (await GetCurrentSketchAsync() is not Polyline line || line.PointCount == 0)
		{
			_fromPoint = null;
			_fromSnapLayer = null;
			_fromSnapObjectId = -1;
			_fromTerminalId = null;
			return modified;
		}
		MapPoint first = line.Points[0];
		var snapResults = SnappingResults;
		SnapResult firstSnap = snapResults?.Count > 0 ? snapResults[0] : null;
		FeatureLayer firstLayer = firstSnap?.Layer as FeatureLayer;
		long firstObjectId = firstSnap?.ObjectID ?? -1;
		if (_fromPoint != null && GeometryEngine.Instance.Equals(_fromPoint, first) && _fromSnapLayer == firstLayer && _fromSnapObjectId == firstObjectId)
		{
			return modified;
		}
		_choosingFrom = true;
		try
		{
			_fromPoint = first;
			_fromSnapLayer = firstLayer;
			_fromSnapObjectId = firstObjectId;
			_fromTerminalId = await LineTerminalPromptService.ChooseTerminalAsync(firstLayer, firstObjectId, "From");
		}
		finally
		{
			_choosingFrom = false;
		}
		return modified;
	}

	protected override Task<bool> OnSketchCanceledAsync()
	{
		_fromPoint = null;
		_fromSnapLayer = null;
		_fromSnapObjectId = -1;
		_fromTerminalId = null;
		return base.OnSketchCanceledAsync();
	}

	protected override async Task<bool> OnSketchCompleteAsync(Geometry geometry)
	{
		var placementView = MapView.Active;
		var template = AddinConfiguration.SelectedTemplate;
		LineTerminalSelection terminals = null;
		if (geometry is Polyline line && line.PointCount > 1 && LineTerminalPromptService.HasEligibleTemplate())
		{
			MapView map = MapView.Active;
			string tool = FrameworkApplication.CurrentTool;
			MapPoint first = line.Points[0];
			var snapResults = SnappingResults;
			SnapResult firstSnap = snapResults?.Count > 0 ? snapResults[0] : null;
			SnapResult lastSnap = snapResults?.Count > 0 ? snapResults[snapResults.Count - 1] : null;
			FeatureLayer firstLayer = firstSnap?.Layer as FeatureLayer;
			long firstObjectId = firstSnap?.ObjectID ?? -1;
			FeatureLayer lastLayer = lastSnap?.Layer as FeatureLayer;
			long lastObjectId = lastSnap?.ObjectID ?? -1;
			int? from = _fromPoint != null && GeometryEngine.Instance.Equals(_fromPoint, first) && _fromSnapLayer == firstLayer && _fromSnapObjectId == firstObjectId
				? _fromTerminalId
				: await LineTerminalPromptService.ChooseTerminalAsync(firstLayer, firstObjectId, "From");
			if (!ReferenceEquals(MapView.Active, map) || FrameworkApplication.CurrentTool != tool)
			{
				return false;
			}

			int? to = await LineTerminalPromptService.ChooseTerminalAsync(lastLayer, lastObjectId, "To");
			if (!ReferenceEquals(MapView.Active, map) || FrameworkApplication.CurrentTool != tool)
			{
				return false;
			}
			terminals = new LineTerminalSelection { FromTerminalId = from, ToTerminalId = to };
		}
		// Preview rotation may have supplied an anchor different from the final
		// sketch geometry; use it when present so preview and placement agree.
		await RefreshPlacementRotationAsync();
		Geometry placementGeometry = PlacementAnchorOverride ?? geometry;
		SuspendPreview();
		bool placementSucceeded = false;
		await RunWithPlacementCursorAsync(async delegate
		{
			placementSucceeded = await CommonFunctions.CreateFeatures(placementGeometry, base.RotationDegrees, lineTerminals: terminals);
		});
		if (!placementSucceeded && await RestoreFailedSketchAsync(geometry, placementView, template))
		{
			ResetAfterPlacement(true);
			return false;
		}
		bool returnToSelect = EditorDockpaneViewModel.ShouldReturnToSelectAfterPlacement(placementSucceeded);
		if (returnToSelect)
		{
			ToolReactivationService.ActivateSelectTool();
		}
		bool completed = await base.OnSketchCompleteAsync(geometry);
		ResetAfterPlacement(!returnToSelect);
		_fromPoint = null;
		_fromSnapLayer = null;
		_fromSnapObjectId = -1;
		_fromTerminalId = null;
		return completed;
	}
}
