using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed record BulkAttributeTarget(TemplateLibraryEntry Entry, CapturedTemplatePart Part);
internal sealed record BulkAttributeRequest(int Index, string Field, string SchemaSignature, JsonElement Value);
internal sealed record BulkAttributePlan(TemplateConfigDocument Proposed, IReadOnlyList<TemplateValueChange> Changes, string Explanation, int Updated, int Skipped, bool HasSharedImpact);

internal static class TemplateBulkAttributes
{
    public static string SchemaSignature(TemplateFieldSchema schema) => JsonSerializer.Serialize(new
    {
        schema.Name, schema.DataType, schema.IsEditable, schema.IsNullable, schema.IsSubtype, schema.IsCodedDomain, schema.Length, schema.Minimum, schema.Maximum,
        Choices = schema.Choices.OrderBy(choice => choice.Code.GetRawText(), StringComparer.Ordinal).ThenBy(choice => choice.Description, StringComparer.Ordinal)
            .Select(choice => new { Code = choice.Code.GetRawText(), choice.Description })
    });
    public static IReadOnlyList<BulkAttributeTarget> Resolve(TemplateConfigDocument document, IEnumerable<TemplateLibraryEntry> selected)
    {
        var entries = selected?.DistinctBy(entry => entry.Pointer).ToArray() ?? Array.Empty<TemplateLibraryEntry>();
        if (entries.Length == 0) throw new ArgumentException("Check at least one template or part.");
        var catalog = TemplateLibraryMaintenance.Catalog(document).ToDictionary(entry => entry.Pointer);
        var config = document.ReadConfig(); var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        var indices = new SortedSet<int>();
        foreach (var entry in entries)
        {
            if (!catalog.TryGetValue(entry.Pointer, out var actual) || actual != entry) throw new ArgumentException("The checked entries changed. Reopen Manage Templates.");
            if (entry.Kind == "Simple") indices.Add(entry.Index);
            else
            {
                var parts = config.GroupTemplates[entry.Index].SimpleTemplates;
                if (parts == null || parts.Count == 0 || parts.Any(part => part == null || !resolved.ContainsKey(part))) throw new ArgumentException("Group '" + entry.Name + "' has empty or unresolved parts. Repair it before bulk attribute maintenance.");
                foreach (var part in parts) indices.Add(config.SimpleTemplates.IndexOf(resolved[part]));
            }
        }
        return indices.Select(index =>
        {
            var definition = config.SimpleTemplates[index];
            return new BulkAttributeTarget(catalog["/SimpleTemplates/" + index], new CapturedTemplatePart
            {
                Key = "definition:" + index, OriginalDefinitionIndex = index, Dataset = definition.GroupLayer, SubtypeLayer = definition.SubtypeLayer,
                DefaultsJson = JsonSerializer.Serialize(definition.DefaultFieldValues ?? new()), TemplatePartName = definition.Name
            });
        }).ToArray();
    }
    public static JsonElement Current(BulkAttributeTarget target, string field, out bool exists)
    {
        using var json = JsonDocument.Parse(target.Part.DefaultsJson);
        var matches = json.RootElement.EnumerateObject().Where(item => string.Equals(item.Name, field, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1) throw new ArgumentException("The field '" + field + "' has ambiguous casing in '" + target.Entry.Name + "'.");
        exists = matches.Length == 1; return exists ? matches[0].Value.Clone() : JsonSerializer.SerializeToElement<object>(null);
    }
    private static bool EqualScalar(JsonElement left, JsonElement right)
    {
        if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
        {
            if (left.TryGetDecimal(out decimal a) && right.TryGetDecimal(out decimal b)) return a == b;
            return left.GetDouble() == right.GetDouble();
        }
        return TemplateJsonValues.Equal(JsonNode.Parse(left.GetRawText()), JsonNode.Parse(right.GetRawText()));
    }
    private static JsonElement Store(BulkAttributeTarget target, TemplateFieldSchema schema, JsonElement input)
    {
        JsonElement original = Current(target, schema.Name, out bool exists);
        return StoreValue(schema, input, original, exists);
    }

    internal static JsonElement StoreValue(TemplateFieldSchema schema, JsonElement input, JsonElement original, bool exists)
    {
        if (schema.IsCodedDomain || schema.Choices.Count > 0)
        {
            var matches = schema.Choices.Where(choice => EqualScalar(choice.Code, input)).ToArray();
            if (matches.Length == 0) matches = schema.Choices.Where(choice => choice.Matches(input)).ToArray();
            if (matches.Length > 1) throw new ArgumentException("This domain value is ambiguous. Edit the definition individually.");
            var choice = matches.SingleOrDefault();
            if (input.ValueKind == JsonValueKind.Null)
            {
                if (!schema.IsNullable) throw new ArgumentException("A value is required.");
                return input.Clone();
            }
            if (choice == null) throw new ArgumentException("Choose a value in this subtype's current domain.");
            // Missing defaults follow the legacy description convention. Existing descriptions,
            // numeric codes and string codes retain their own representation per definition.
            if (!exists || original.ValueKind == JsonValueKind.Null)
            {
                if (schema.Choices.Count(item => string.Equals(item.Description, choice.Description, StringComparison.OrdinalIgnoreCase)) > 1) throw new ArgumentException("This domain description is ambiguous. Use a code value in Edit Template first.");
                return JsonSerializer.SerializeToElement(choice.Description, TemplateJsonValues.Compact);
            }
            var row = new TemplateAttributeRow(schema.Name, original, schema, strictDomain: true);
            row.SelectedChoice = row.Choices.Single(item => !item.IsLegacy && item.Code.GetRawText() == choice.Code.GetRawText() && item.Description == choice.Description);
            var stored = row.ReadValue();
            if (stored.ValueKind == JsonValueKind.String && stored.GetString() == choice.Description && schema.Choices.Count(item => string.Equals(item.Description, choice.Description, StringComparison.OrdinalIgnoreCase)) > 1)
                throw new ArgumentException("This domain description is ambiguous. Use a code value in Edit Template first.");
            return stored;
        }
        if (schema.DataType == "String" && input.ValueKind == JsonValueKind.Number) input = JsonSerializer.SerializeToElement(input.ToString());
        string error = schema.Validate(input); if (!string.IsNullOrEmpty(error)) throw new ArgumentException(error);
        return input.Clone();
    }
    public static BulkAttributePlan Prepare(TemplateConfigDocument document, IEnumerable<TemplateLibraryEntry> selected, IReadOnlyList<BulkAttributeTarget> targets, string field, IReadOnlyList<BulkAttributeRequest> requests)
    {
        if (string.IsNullOrWhiteSpace(field)) throw new ArgumentException("Choose a default attribute.");
        if (requests.Count == 0) throw new ArgumentException("Choose Apply and set a value for at least one schema group.");
        var expected = Resolve(document, selected).ToDictionary(target => target.Entry.Index);
        if (targets.Count != expected.Count || targets.Any(target => !expected.TryGetValue(target.Entry.Index, out var actual) || actual.Entry != target.Entry || !TemplateJsonValues.Equal(JsonNode.Parse(actual.Part.DefaultsJson), JsonNode.Parse(target.Part.DefaultsJson))))
            throw new ArgumentException("The selection or defaults changed. Reload checked fields.");
        if (requests.GroupBy(request => request.Index).Any(group => group.Count() > 1) || requests.Any(request => !expected.ContainsKey(request.Index) || !string.Equals(request.Field, field, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("The requested targets are not the loaded selection.");
        var byIndex = targets.ToDictionary(target => target.Entry.Index);
        var proposed = document.Fork(); var changes = new List<TemplateValueChange>(); var replacements = new Dictionary<int, JsonElement>(); var updated = new HashSet<int>(); int skipped = 0;
        var raw = new WorkingSnapshot(document.GetUtf8()).Entries.Where(entry => entry.Array == "SimpleTemplates").ToDictionary(entry => entry.Ordinal);
        foreach (var request in requests)
        {
            var target = byIndex[request.Index];
            try
            {
                if (!target.Part.FieldSchemas.TryGetValue(field, out var schema)) throw new ArgumentException("Field or map schema is unavailable.");
                if (!schema.CanUseAsDefault || schema.IsSubtype) throw new ArgumentException("This field is read-only, excluded, or a subtype field. Change subtypes in Edit Template.");
                if (SchemaSignature(schema) != request.SchemaSignature) throw new ArgumentException("The field schema changed. Reload checked fields.");
                if (request.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined) throw new ArgumentException("Enter a scalar default value.");
                JsonElement value = Store(target, schema, request.Value), before = Current(target, field, out bool exists);
                if (exists && EqualScalar(before, value)) continue;
                var isolated = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes("{\"SimpleTemplates\":[" + Encoding.UTF8.GetString(raw[request.Index].Bytes) + "],\"GroupTemplates\":[]}"));
                using var entry = JsonDocument.Parse(raw[request.Index].Bytes);
                if (!entry.RootElement.TryGetProperty("DefaultFieldValues", out var defaults) || defaults.ValueKind == JsonValueKind.Null)
                    isolated.SetJsonProperty("/SimpleTemplates/0", "DefaultFieldValues", JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [schema.Name] = value }));
                else
                {
                    string key = defaults.EnumerateObject().Where(item => string.Equals(item.Name, field, StringComparison.OrdinalIgnoreCase)).Select(item => item.Name).FirstOrDefault() ?? schema.Name;
                    isolated.SetJsonProperty("/SimpleTemplates/0/DefaultFieldValues", key, value);
                }
                using var replacement = JsonDocument.Parse(new WorkingSnapshot(isolated.GetUtf8()).Entries.Single().Bytes);
                replacements[request.Index] = replacement.RootElement.Clone();
                updated.Add(request.Index);
                string Display(JsonElement stored) { var choice = schema.Choices.FirstOrDefault(choice => choice.Matches(stored)); return choice == null ? stored.GetRawText() : choice.Label + " (stored " + stored.GetRawText() + ")"; }
                changes.Add(new(exists ? "Default attribute" : "Add default", "Simple / " + target.Entry.Name + " [entry " + (request.Index + 1) + "] / " + (schema.Alias ?? schema.Name) + " (" + schema.Name + ")", exists ? Display(before) : "(absent)", Display(value)));
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
            {
                skipped++; changes.Add(new("Skipped", "Simple / " + target.Entry.Name + " [entry " + (request.Index + 1) + "] / " + field, "Unchanged", exception.Message));
            }
        }
        foreach (var target in targets.Where(target => requests.All(request => request.Index != target.Entry.Index)))
        {
            string reason = target.Part.FieldSchemas.Count == 0 ? "Map schema could not be loaded for this definition." :
                !target.Part.FieldSchemas.TryGetValue(field, out var schema) ? "This field is absent from the target dataset." :
                schema.IsSubtype ? "Subtype fields must be changed in Edit Template." :
                !schema.CanUseAsDefault ? "This field is read-only or excluded from template defaults." : "Apply was not selected for this compatible schema group.";
            skipped++; changes.Add(new("Skipped", "Simple / " + target.Entry.Name + " [entry " + (target.Entry.Index + 1) + "] / " + field, "Unchanged", reason));
        }
        proposed.ReplaceLibraryEntriesAt("SimpleTemplates", replacements);
        var config = document.ReadConfig(); var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates); var checkedGroups = selected.Where(entry => entry.Kind == "Group").Select(entry => entry.Index).ToHashSet(); bool shared = false;
        for (int index = 0; index < config.GroupTemplates.Count; index++)
        {
            var group = config.GroupTemplates[index];
            foreach (var part in group?.SimpleTemplates ?? new())
                if (part != null && resolved.TryGetValue(part, out var definition) && updated.Contains(config.SimpleTemplates.IndexOf(definition)))
                {
                    bool outside = !checkedGroups.Contains(index); shared |= outside;
                    changes.Add(new(outside ? "Shared impact" : "Group impact", "Group / " + group.Name + " [entry " + (index + 1) + "] / part " + part.FeatureId, "Uses " + definition.Name, "Uses the updated " + field + " default" + (outside ? "; group was not checked" : "; checked group")));
                }
        }
        return new(proposed, changes, updated.Count + " unique simple definitions will change; " + skipped + " skipped. Checking a group includes its resolved definitions for this action. Each shared definition is edited once and affects every referencing group, including groups not checked. Geometry, associations, names, categories and statuses are retained. This saves one working revision; production JSON is unchanged until Publish.", updated.Count, skipped, shared);
    }
}
