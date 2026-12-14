using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TemplateEditor.Administration;

internal static class TemplateNameSuggestions
{
    private static readonly HashSet<string> Fields = new(new[] { "COMPATIBLE_UNIT", "FRAMING_NUMBER", "ITEM_NUMBER", "ASSETGROUP", "ASSETTYPE", "phasesnormal" }, StringComparer.OrdinalIgnoreCase);
    private static string Clean(string value)
    {
        string text = Regex.Replace(value ?? "", @"\s+", " ").Trim();
        return text.Length == 0 || new[] { "Unknown", "Not Applicable", "None", "Null", "(Null)" }.Contains(text, StringComparer.OrdinalIgnoreCase) ? "" : text;
    }
    private static Dictionary<string, JsonElement> Values(CapturedTemplatePart part)
    {
        var values = new Dictionary<string, JsonElement>(part.SourceFieldValues, StringComparer.OrdinalIgnoreCase);
        using var parsed = JsonDocument.Parse(part.DefaultsJson ?? "{}");
        if (parsed.RootElement.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in parsed.RootElement.EnumerateObject()) values[property.Name] = property.Value.Clone();
        // Read current editor values without committing them or rebuilding the grid.
        foreach (var row in part.AttributeRows.Where(row => Fields.Contains(row.Field) && row.HasChanges)) values[row.Field] = row.ReadValue();
        return values;
    }
    private static string Text(CapturedTemplatePart part, Dictionary<string, JsonElement> values, string field, bool description = false)
    {
        if (!values.TryGetValue(field, out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
        if (description && part.FieldSchemas.TryGetValue(field, out var schema))
        {
            var choice = schema.Choices.FirstOrDefault(item => item.Matches(value));
            if (choice != null) return Clean(choice.Description);
        }
        return Clean(value.ToString());
    }
    public static string Suggest(CapturedTemplatePart primary)
    {
        if (primary == null) return "";
        try
        {
            var values = Values(primary); if (values == null) return null;
            string id = Text(primary, values, "COMPATIBLE_UNIT");
            if (id.Length == 0)
            {
                id = Text(primary, values, "FRAMING_NUMBER");
                if (id.Length > 0 && !id.StartsWith("SS", StringComparison.OrdinalIgnoreCase)) id = "SS" + id;
            }
            if (id.Length == 0) id = Text(primary, values, "ITEM_NUMBER");
            string group = values.ContainsKey("ASSETGROUP") ? Text(primary, values, "ASSETGROUP", true) : Clean(primary.SubtypeLayer);
            string type = values.ContainsKey("ASSETTYPE") ? Text(primary, values, "ASSETTYPE", true) : Clean(primary.AssetType);
            if (id.Length > 0 && primary.GeometryKind == "Line")
            {
                string phase = Regex.IsMatch(type, @"\b(Single|One|1)\s*(Phase|PH)\b", RegexOptions.IgnoreCase) ? "1" : Regex.IsMatch(type, @"\b(Two|2)\s*(Phase|PH)\b", RegexOptions.IgnoreCase) ? "2" : Regex.IsMatch(type, @"\b(Three|3)\s*(Phase|PH)\b", RegexOptions.IgnoreCase) ? "3" : "";
                if (phase.Length == 0)
                {
                    string phases = Regex.Replace(Text(primary, values, "phasesnormal", true).ToUpperInvariant(), @"[\s,]", "");
                    if (Regex.IsMatch(phases, @"^[ABCXYZ]{1,3}$")) phase = phases.Distinct().Count().ToString(CultureInfo.InvariantCulture);
                }
                string role = group.Contains("Primary", StringComparison.OrdinalIgnoreCase) ? "P" : group.Contains("Secondary", StringComparison.OrdinalIgnoreCase) ? "S" : "";
                if (phase.Length > 0 && role.Length > 0) id = Regex.Replace(id, @"-[123][PS]$", "", RegexOptions.IgnoreCase) + "-" + phase + role;
            }
            if (id.Length > 0) return id;
            string label = string.Join(" | ", new[] { group, type }.Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            return label.Length > 0 ? label : Clean(primary.Dataset);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or OverflowException) { return null; }
    }
    public static (string Group, string Type) PartLabels(CapturedTemplatePart part)
    {
        try
        {
            var values = Values(part); if (values != null) return (values.ContainsKey("ASSETGROUP") ? Text(part, values, "ASSETGROUP", true) : Clean(part.SubtypeLayer), values.ContainsKey("ASSETTYPE") ? Text(part, values, "ASSETTYPE", true) : Clean(part.AssetType));
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException or OverflowException) { }
        return (part.SubtypeLayer, part.AssetType);
    }
}
