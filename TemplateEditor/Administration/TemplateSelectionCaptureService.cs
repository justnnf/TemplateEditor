using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.UtilityNetwork;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor.Administration;

internal static class TemplateSelectionCaptureService
{

	public static Task<TemplateCapture> CaptureAsync(string attributeFields, bool includeAssociations, bool includeContained, CancellationToken cancellationToken, bool freeDraw = false)
	{
		MapView view = MapView.Active;
		if (view == null) throw new InvalidOperationException("Open a map and select features before capturing a template.");
		return QueuedTask.Run(() => Capture(view, attributeFields, includeAssociations, includeContained, cancellationToken, freeDraw));
	}

	private static TemplateCapture Capture(MapView view, string attributeFields, bool includeAssociations, bool includeContained, CancellationToken cancellationToken, bool freeDraw)
	{
		if (!ReferenceEquals(view, MapView.Active)) throw new InvalidOperationException("The active map changed. Capture the selection again.");
		SpatialReference spatialReference = view.Map.SpatialReference;
		if (spatialReference == null || !freeDraw && (!spatialReference.IsProjected || spatialReference.Unit == null))
			throw new InvalidOperationException("Use a map with a projected coordinate system. Template offsets use the map's linear units. Free draw can use a geographic map.");
		var wanted = new HashSet<string>((attributeFields ?? "").Split(',').Select(value => value.Trim()).Where(value => value.Length > 0), StringComparer.OrdinalIgnoreCase);
		wanted.UnionWith(TemplateDefaultFields.AutomaticCaptureFields);
		var capture = new TemplateCapture { Units = spatialReference.Unit?.Name ?? "map units" };
		var parts = new Dictionary<string, CapturedTemplatePart>(StringComparer.OrdinalIgnoreCase);
		var associations = new HashSet<CapturedTemplateAssociation>();
		var endpointLabels = new Dictionary<string, string>();
		foreach (var selection in view.Map.GetSelection().ToDictionary())
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (selection.Key is not IDisplayTable display) throw new InvalidOperationException($"'{selection.Key.Name}' is not a supported feature layer or table.");
			using Table table = display.GetTable();
			using UtilityNetwork network = includeAssociations ? FindNetwork(table) : null;
			using RowCursor cursor = table.Search(new QueryFilter { ObjectIDs = selection.Value }, false);
			while (cursor.MoveNext())
			{
				using Row row = cursor.Current;
				capture.SelectedPartKeys.Add(Key(table, row.GetGlobalID(), row.GetObjectID()));
				ReadRow(table, row, network);
			}
		}
		if (parts.Count == 0) throw new InvalidOperationException("Select at least one point, line, or polygon feature in the active map.");
		if (!parts.Values.Any(part => part.IsSpatial)) throw new InvalidOperationException("Include a spatial feature to define the template origin.");
		capture.Parts.AddRange(parts.Values);
		foreach (CapturedTemplateAssociation association in associations)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (!parts.ContainsKey(association.FromKey) || !parts.ContainsKey(association.ToKey))
			{
				capture.ExcludedAssociations.Add($"{association.Type}: {endpointLabels[association.FromKey]} to {endpointLabels[association.ToKey]}");
				continue;
			}
			if (association.Type == "Unsupported") throw new InvalidOperationException("The selection contains a junction-edge object association that the template config cannot fully represent. Capture a supported subset.");
			capture.Associations.Add(association);
		}
		if (!includeAssociations) capture.Notes.Add("Associations were not captured.");
		else if (capture.Associations.Count == 0) capture.Notes.Add("No internal Utility Network associations were found; geometric coincidence is not an association record.");
		if (!ReferenceEquals(view, MapView.Active)) throw new InvalidOperationException("The active map changed during capture. Capture the selection again.");
		cancellationToken.ThrowIfCancellationRequested();
		return capture;

		void ReadRow(Table table, Row row, UtilityNetwork network)
		{
			cancellationToken.ThrowIfCancellationRequested();
			string key = Key(table, row.GetGlobalID(), row.GetObjectID());
			if (parts.ContainsKey(key)) return;
			if (parts.Count >= 500) throw new InvalidOperationException("Capture is limited to 500 parts. Select a smaller template.");
			parts.Add(key, ReadPart(table, row, key, spatialReference, wanted, freeDraw));
			if (network == null) return;
			Element element = network.CreateElement(row);
			foreach (Association association in network.GetAssociations(element))
			{
				Element from = association.FromElement;
				Element to = association.ToElement;
				using Table fromTable = network.GetTable(from.NetworkSource);
				using Table toTable = network.GetTable(to.NetworkSource);
				string fromKey = Key(fromTable, from.GlobalID, from.ObjectID);
				string toKey = Key(toTable, to.GlobalID, to.ObjectID);
				endpointLabels.TryAdd(fromKey, $"{fromTable.GetName()} (OID {from.ObjectID})");
				endpointLabels.TryAdd(toKey, $"{toTable.GetName()} (OID {to.ObjectID})");
				string type = association.Type switch
				{
					AssociationType.Containment => "Containment",
					AssociationType.JunctionJunctionConnectivity => "JunctionJunctionConnectivity",
					AssociationType.Attachment => "Attachment", _ => "Unsupported"
				};
				associations.Add(new CapturedTemplateAssociation(type, fromKey, toKey, (int)(from.Terminal?.ID ?? 0), (int)(to.Terminal?.ID ?? 0)));
				if (includeContained && type == "Containment" && fromKey == key && !parts.ContainsKey(toKey))
				{
					using TableDefinition definition = toTable.GetDefinition();
					using RowCursor contents = toTable.Search(new QueryFilter { WhereClause = $"{definition.GetGlobalIDField()} = '{to.GlobalID:B}'" }, false);
					if (!contents.MoveNext()) throw new InvalidOperationException("A contained record could not be read. Check access to all source datasets.");
					using Row child = contents.Current;
					ReadRow(toTable, child, network);
				}
			}
		}
	}

	private static string Key(Table table, Guid globalId, long objectId) =>
		(table.GetPath()?.ToString() ?? table.GetName()).ToUpperInvariant() + "|" +
		(globalId != Guid.Empty ? globalId.ToString("B") : objectId.ToString(CultureInfo.InvariantCulture));

	private static UtilityNetwork FindNetwork(Table table)
	{
		if (!table.IsControllerDatasetSupported()) return null;
		UtilityNetwork result = null;
		foreach (Dataset controller in table.GetControllerDatasets())
		{
			if (result == null && controller is UtilityNetwork network) result = network;
			else controller.Dispose();
		}
		return result;
	}

	private static CapturedTemplatePart ReadPart(Table table, Row row, string key, SpatialReference spatialReference, HashSet<string> wanted, bool freeDraw)
	{
		using TableDefinition definition = table.GetDefinition();
		var fields = definition.GetFields();
		var subtypes = definition.GetSubtypes();
		try
		{
			string subtypeField = definition.GetSubtypeField();
			object subtypeCode = string.IsNullOrEmpty(subtypeField) ? null : row[subtypeField];
			Subtype subtype = subtypes.FirstOrDefault(item => string.Equals(Convert.ToString(item.GetCode(), CultureInfo.InvariantCulture), Convert.ToString(subtypeCode, CultureInfo.InvariantCulture), StringComparison.Ordinal));
			string dataset = UtilityNetworkLayerNames.Canonical(UtilityNetworkLayerNames.Unqualified(table.GetName()));
			var defaults = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
			var sourceValues = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
			var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string assetType = "";
			foreach (Field field in fields)
			{
				if (!new TemplateFieldSchema { Name = field.Name, DataType = field.FieldType.ToString(), IsEditable = field.IsEditable }.CanUseAsDefault) continue;
				allowed.Add(field.Name);
				object value = row[field.Name];
				if (value == null || value == DBNull.Value) { sourceValues[field.Name] = JsonSerializer.SerializeToElement<object>(null); continue; }
				using Domain domain = field.GetDomain(subtype) ?? (subtype == null ? null : field.GetDomain(null));
				object exported = FeatureInfoCache.GetDomainDescription(domain, value) ?? value;
				if (string.Equals(field.Name, subtypeField, StringComparison.OrdinalIgnoreCase) && subtype != null) exported = subtype.GetName();
				sourceValues[field.Name] = JsonSerializer.SerializeToElement(exported);
				if (wanted.Contains(field.Name)) defaults[field.Name] = exported;
				if (string.Equals(field.Name, "ASSETTYPE", StringComparison.OrdinalIgnoreCase)) assetType = Convert.ToString(exported, CultureInfo.InvariantCulture);
			}
			string kind = "Table";
			var coordinates = new List<double[]>();
			double[] anchor = null;
			string fixedIssue = null;
			if (row is Feature feature)
			{
				Geometry shape = feature.GetShape();
				if (shape == null || shape.IsEmpty) throw new InvalidOperationException($"{dataset} OID {row.GetObjectID()} has no geometry.");
				shape = GeometryEngine.Instance.Project(shape, spatialReference);
				if (!spatialReference.IsProjected || spatialReference.Unit == null) fixedIssue = "Fixed geometry requires a projected map. Keep Free draw or recapture in a projected map.";
				if (shape is MapPoint point)
				{
					kind = "Point";
					coordinates.Add(new[] { point.X, point.Y });
				}
				else if (shape is Multipart multipart)
				{
					if (multipart.PartCount != 1 || multipart.HasCurves)
					{
						fixedIssue = $"{dataset} OID {row.GetObjectID()} contains multiple parts, polygon holes or curves. Keep Free draw, or recapture single-part straight geometry for fixed placement.";
						if (!freeDraw) throw new InvalidOperationException(fixedIssue);
					}
					kind = shape is Polygon ? "Polygon" : "Line";
					coordinates.AddRange(multipart.Points.Select(vertex => new[] { vertex.X, vertex.Y }));
				}
				else throw new InvalidOperationException($"{dataset} has unsupported geometry. Capture points, lines, or polygons.");
				MapPoint centroid = GeometryEngine.Instance.Centroid(shape);
				anchor = new[] { centroid.X, centroid.Y };
			}
			return new CapturedTemplatePart
			{
				Key = key, Dataset = dataset, SubtypeLayer = subtype?.GetName(), AssetType = assetType, ObjectId = row.GetObjectID(), GeometryKind = kind,
				FixedGeometryIssue = fixedIssue, Coordinates = coordinates, Anchor = anchor, AllowedFields = allowed, SourceFieldValues = sourceValues, DefaultsJson = JsonSerializer.Serialize(defaults, TemplateJsonValues.Indented)
			};
		}
		finally
		{
			foreach (Field field in fields) field.Dispose();
			foreach (Subtype subtype in subtypes) subtype.Dispose();
		}
	}
}
