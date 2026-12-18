using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ArcGIS.Core.Data;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;

namespace TemplateEditor.Administration;

internal static class TemplateAttributeSchemaService
{
	internal sealed record MapFields(IReadOnlyList<TemplateFieldSchema> Fields, int UnavailableTables);

	public static async Task<MapFields> ListMapFieldsAsync()
	{
		var map = MapView.Active?.Map ?? throw new InvalidOperationException("Open a map to browse its editable fields.");
		var catalog = await QueuedTask.Run(() =>
		{
			var result = new Dictionary<string, TemplateFieldSchema>(StringComparer.OrdinalIgnoreCase);
			int unavailable = 0;
			foreach (var member in map.GetLayersAsFlattenedList().OfType<IDisplayTable>().Concat(map.GetStandaloneTablesAsFlattenedList().OfType<IDisplayTable>()))
			{
				try
				{
					using var table = member.GetTable();
					if (table == null) { unavailable++; continue; }
					using var definition = table.GetDefinition();
					var fields = definition.GetFields();
					try
					{
						foreach (var field in fields)
						{
							var schema = new TemplateFieldSchema { Name = field.Name, Alias = field.AliasName, DataType = field.FieldType.ToString(), IsEditable = field.IsEditable };
							if (schema.CanUseAsDefault) result.TryAdd(field.Name, schema);
						}
					}
					finally { foreach (var field in fields) field.Dispose(); }
				}
				catch (Exception exception)
				{
					unavailable++;
					LogService.LogException("Could not read available capture fields from a map layer or table.", exception);
				}
			}
			return new MapFields(result.Values.OrderBy(field => field.Alias ?? field.Name, StringComparer.OrdinalIgnoreCase).ToArray(), unavailable);
		});
		if (!ReferenceEquals(map, MapView.Active?.Map)) throw new InvalidOperationException("The active map changed. Refresh Map Fields to use the current map.");
		return catalog;
	}
	private sealed record Request(CapturedTemplatePart Part, string Defaults);
	private sealed record Result(CapturedTemplatePart Part, IReadOnlyDictionary<string, TemplateFieldSchema> Fields, string Note);

	public static async Task<string> LoadAsync(IEnumerable<CapturedTemplatePart> parts)
	{
		var requests = parts.Select(part => { part.CommitAttributeEdits(validateSchema: false); return new Request(part, part.DefaultsJson); }).ToArray();
		MapView view = MapView.Active;
		if (view == null) return "Open a map to load field aliases and domains. Stored defaults remain editable by field name.";
		var results = await QueuedTask.Run(() =>
		{
			var output = new List<Result>();
			foreach (Request request in requests)
			{
				try
				{
					if (!ReferenceEquals(view.Map, MapView.Active?.Map)) throw new InvalidOperationException("The active map changed. Reload field definitions.");
					using Table table = FindTable(view.Map, request.Part);
					if (table == null) throw new InvalidOperationException($"'{request.Part.Dataset}' was not found in the active map.");
					output.Add(new Result(request.Part, ReadFields(table, request), null));
				}
				catch (Exception exception)
				{
					LogService.LogException("Could not load template attribute schema.", exception);
					output.Add(new Result(request.Part, null, exception.Message));
				}
			}
			return output;
		});
		// Only detached field descriptions cross back to WPF. No SDK object is retained.
		foreach (Result result in results)
			if (result.Fields != null) result.Part.ApplyFieldSchemas(result.Fields);
		var notes = results.Where(result => result.Note != null).Select(result => result.Note).Distinct().ToArray();
		return notes.Length == 0 ? "Field aliases and subtype-specific domains loaded from the active map." :
			string.Join(" ", notes.Take(2)) + " Fields without map schema use their stored names and types.";
	}

	private static Table FindTable(Map map, CapturedTemplatePart part)
	{
		MapMember exact = (MapMember)MapMemberLookupService.GetFeatureLayerByName(part.SubtypeLayer, part.Dataset) ??
			MapMemberLookupService.GetTableByName(part.SubtypeLayer, part.Dataset);
		if (exact is IDisplayTable display) return display.GetTable();
		// Layer captions may be renamed. A unique underlying dataset is a safe fallback.
		Table found = null;
		try
		{
			foreach (var member in map.GetLayersAsFlattenedList().OfType<IDisplayTable>().Concat(map.GetStandaloneTablesAsFlattenedList().OfType<IDisplayTable>()))
			{
				Table table = member.GetTable();
				string name = UtilityNetworkLayerNames.Canonical(UtilityNetworkLayerNames.Unqualified(table.GetName()));
				if (!string.Equals(name, UtilityNetworkLayerNames.Canonical(part.Dataset), StringComparison.OrdinalIgnoreCase)) { table.Dispose(); continue; }
				if (found != null)
				{
					bool same = Equals(found.GetPath(), table.GetPath());
					table.Dispose();
					if (!same) throw new InvalidOperationException($"Multiple datasets match '{part.Dataset}'. Use the configured subtype/group layer names to identify the source.");
				}
				else found = table;
			}
			return found;
		}
		catch { found?.Dispose(); throw; }
	}

	private static IReadOnlyDictionary<string, TemplateFieldSchema> ReadFields(Table table, Request request)
	{
		using var definition = table.GetDefinition();
		var fields = definition.GetFields();
		IReadOnlyList<Subtype> subtypes = Array.Empty<Subtype>();
		try
		{
			string subtypeField = "";
			try { subtypeField = definition.GetSubtypeField(); subtypes = definition.GetSubtypes(); } catch (NotSupportedException) { }
			using var defaults = JsonDocument.Parse(request.Defaults ?? "{}");
			string subtypeValue = defaults.RootElement.EnumerateObject().FirstOrDefault(property => string.Equals(property.Name, subtypeField, StringComparison.OrdinalIgnoreCase)).Value.ToString();
			Subtype subtype = subtypes.FirstOrDefault(item => string.Equals(item.GetName(), subtypeValue, StringComparison.OrdinalIgnoreCase) || item.GetCode().ToString(CultureInfo.InvariantCulture) == subtypeValue)
				?? subtypes.FirstOrDefault(item => string.Equals(item.GetName(), request.Part.SubtypeLayer, StringComparison.OrdinalIgnoreCase));
			var result = new Dictionary<string, TemplateFieldSchema>(StringComparer.OrdinalIgnoreCase);
			foreach (Field field in fields)
			{
				using Domain domain = field.GetDomain(subtype) ?? (subtype == null ? null : field.GetDomain(null));
				bool isSubtype = string.Equals(field.Name, subtypeField, StringComparison.OrdinalIgnoreCase);
				var choices = isSubtype ? subtypes.Select(item => new TemplateDomainChoice(JsonSerializer.SerializeToElement(item.GetCode()), item.GetName())).ToList() :
					domain is CodedValueDomain coded ? coded.GetCodedValuePairs().Select(pair => new TemplateDomainChoice(JsonSerializer.SerializeToElement(pair.Key), pair.Value)).ToList() : new List<TemplateDomainChoice>();
				double? Numeric(object value) => double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
				result[field.Name] = new TemplateFieldSchema
				{
					Name = field.Name, Alias = field.AliasName, DataType = field.FieldType.ToString(), Length = field.Length,
					IsEditable = field.IsEditable && field.FieldType is not (FieldType.OID or FieldType.GlobalID or FieldType.Geometry), IsNullable = field.IsNullable,
					IsSubtype = isSubtype, IsCodedDomain = isSubtype && subtypes.Count > 0 || domain is CodedValueDomain, Choices = choices, Minimum = domain is RangeDomain rangeMin ? Numeric(rangeMin.GetMinValue()) : null,
					Maximum = domain is RangeDomain rangeMax ? Numeric(rangeMax.GetMaxValue()) : null
				};
			}
			return result;
		}
		finally { foreach (Field field in fields) field.Dispose(); foreach (Subtype subtype in subtypes) subtype.Dispose(); }
	}
}
