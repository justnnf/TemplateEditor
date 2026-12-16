using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed record TemplatePartDefaultEdit(string Field, JsonElement? Value, bool AddOnly = false);

internal static class TemplatePartAttributes
{
	internal static CapturedTemplatePart[] Targets(IReadOnlyList<CapturedTemplatePart> allParts, IReadOnlyList<CapturedTemplatePart> selected)
	{
		var sharedIds = selected.Where(part => part.OriginalDefinitionIndex >= 0).Select(part => part.OriginalDefinitionIndex).ToHashSet();
		return allParts.Where(part => selected.Contains(part) || sharedIds.Contains(part.OriginalDefinitionIndex)).ToArray();
	}

	internal static bool SameDatasetAndSubtype(IReadOnlyList<CapturedTemplatePart> parts)
	{
		if (parts.Count < 2) return false;
		string dataset = UtilityNetworkLayerNames.Canonical(parts[0].Dataset);
		string subtype = parts[0].AttributeSubtype;
		return !string.IsNullOrWhiteSpace(dataset) && parts.All(part => !part.HasPendingSubtypeEdit &&
			string.Equals(UtilityNetworkLayerNames.Canonical(part.Dataset), dataset, StringComparison.OrdinalIgnoreCase) &&
			string.Equals(part.AttributeSubtype, subtype, StringComparison.OrdinalIgnoreCase) &&
			(subtype.Length > 0 || part.FieldSchemas.Count > 0 && part.FieldSchemas.Values.All(field => !field.IsSubtype)));
	}

	internal static IReadOnlyList<TemplateFieldSchema> WritableFields(IReadOnlyList<CapturedTemplatePart> parts)
	{
		if (parts.Count == 0) return Array.Empty<TemplateFieldSchema>();
		return parts[0].FieldSchemas.Values
			.Where(field => field.CanUseAsDefault && CanChangeField(parts[0], field.Name))
			.Where(field => parts.Skip(1).All(part => part.FieldSchemas.TryGetValue(field.Name, out var other) &&
				TemplateBulkAttributes.SchemaSignature(field) == TemplateBulkAttributes.SchemaSignature(other)))
			.OrderBy(field => field.Alias ?? field.Name, StringComparer.OrdinalIgnoreCase).ToArray();
	}

	internal static IReadOnlyList<string> RemovableFields(IReadOnlyList<CapturedTemplatePart> parts) => parts
		.SelectMany(part => part.AttributeRows.Select(row => row.Field))
		.Distinct(StringComparer.OrdinalIgnoreCase)
		.Where(field => parts.All(part => CanChangeField(part, field)))
		.OrderBy(field => field, StringComparer.OrdinalIgnoreCase).ToArray();

	private static bool CanChangeField(CapturedTemplatePart part, string field) =>
		!field.Equals("ASSETGROUP", StringComparison.OrdinalIgnoreCase) &&
		!field.Equals("ASSETTYPE", StringComparison.OrdinalIgnoreCase) &&
		(!part.FieldSchemas.TryGetValue(field, out var schema) || !schema.IsSubtype);

	internal static void Apply(IReadOnlyList<CapturedTemplatePart> allParts, IReadOnlyList<CapturedTemplatePart> selected,
		string field, JsonElement? replacement) => Apply(allParts, selected, new[] { new TemplatePartDefaultEdit(field, replacement) });

	internal static void Apply(IReadOnlyList<CapturedTemplatePart> allParts, IReadOnlyList<CapturedTemplatePart> selected,
		IReadOnlyList<TemplatePartDefaultEdit> changes)
	{
		if (selected.Count < 2 || selected.Any(part => !allParts.Contains(part)))
			throw new ArgumentException("Select at least two parts in this template.");
		var targets = Targets(allParts, selected);
		if (!SameDatasetAndSubtype(targets)) throw new ArgumentException("Select parts from the same dataset and subtype.");
		var writable = WritableFields(targets).ToDictionary(schema => schema.Name, StringComparer.OrdinalIgnoreCase);
		var removable = RemovableFields(targets).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var change in changes)
		{
			if ((change.Value.HasValue || change.AddOnly) && !writable.ContainsKey(change.Field))
				throw new ArgumentException("Choose a field with a compatible type and domain on every selected part.");
			if (!change.Value.HasValue && !change.AddOnly && !removable.Contains(change.Field))
				throw new ArgumentException("Choose a stored default that can be removed from these parts.");
		}

		foreach (var part in targets) part.CommitAttributeEdits(validateSchema: false);
		var edits = new List<(CapturedTemplatePart Part, string Defaults)>();
		foreach (var part in targets)
		{
			if (JsonNode.Parse(part.DefaultsJson ?? "{}") is not JsonObject defaults)
				throw new ArgumentException($"Correct the default attributes for '{part.Label}' before applying this change.");
			foreach (var change in changes)
			{
				var matches = defaults.Where(property => property.Key.Equals(change.Field, StringComparison.OrdinalIgnoreCase)).ToArray();
				if (matches.Length > 1) throw new ArgumentException($"'{part.Label}' has more than one default named '{change.Field}'.");
				bool exists = matches.Length == 1;
				if (change.AddOnly)
				{
					if (!exists)
					{
						var schema = part.FieldSchemas[change.Field];
						defaults[schema.Name] = part.SourceFieldValues.TryGetValue(schema.Name, out var source)
							? JsonNode.Parse(source.GetRawText())
							: schema.DataType == "String" && !schema.IsCodedDomain && schema.Choices.Count == 0 ? JsonValue.Create("") : null;
					}
				}
				else if (change.Value is JsonElement input)
				{
					var schema = part.FieldSchemas[change.Field];
					string key = exists ? matches[0].Key : schema.Name;
					var original = JsonSerializer.SerializeToElement(defaults[key], TemplateJsonValues.Compact);
					var stored = TemplateBulkAttributes.StoreValue(schema, input, original, exists);
					defaults[key] = JsonNode.Parse(stored.GetRawText());
				}
				else if (exists)
					defaults.Remove(matches[0].Key);
			}
			edits.Add((part, defaults.ToJsonString(TemplateJsonValues.Indented)));
		}
		foreach (var edit in edits) edit.Part.DefaultsJson = edit.Defaults;
	}
}
