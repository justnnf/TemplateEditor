using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed record PublicationTemplateChange(string Action, string Kind, string Name, string PreviousName, string Category, string Status, string Details, bool IsPartDefinition);
internal sealed record PublicationSummary(IReadOnlyList<PublicationTemplateChange> Items, string Note)
{
    public string SuggestedNotes(string earlierRelease = null)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(earlierRelease))
            lines.Add("Republish " + earlierRelease + ".");
        lines.Add(Caption);
        var templates = Items.Where(item => !item.IsPartDefinition).ToArray();
        foreach (var item in templates.Take(12))
        {
            string name = string.IsNullOrWhiteSpace(item.PreviousName) ? item.Name : $"{item.PreviousName} to {item.Name}";
            lines.Add($"- {item.Action} {name} ({item.Details})");
        }
        if (templates.Length > 12)
            lines.Add($"- {templates.Length - 12} more templates. See the publication review for the full list.");
        return string.Join(Environment.NewLine, lines);
    }

    public string Caption
    {
        get
        {
            var counts = Items.Where(item => !item.IsPartDefinition).GroupBy(item => item.Action).Select(group => group.Count() + " " + group.Key.ToLowerInvariant()).ToList();
            if (counts.Count == 0) counts.Add("No top-level template content changes.");
            int parts = Items.Count(item => item.IsPartDefinition);
            if (parts > 0) counts.Add(parts + (parts == 1 ? " part definition changed" : " part definitions changed"));
            return string.Join(" | ", counts);
        }
    }
}

internal static class PublicationSummaries
{
    internal static IReadOnlyList<PlacementTestCase> ChangedPlacementTests(TemplateConfigDocument baseline, TemplateConfigDocument working)
    {
        var summary = Compare(new WorkingSnapshot(baseline.GetUtf8()), baseline.WorkingState.EntryIds,
            new WorkingSnapshot(working.GetUtf8()), working.WorkingState.EntryIds, new HashSet<string>(), new HashSet<string>());
        var changes = summary.Items.Where(item => item.Action is "Added" or "Updated").ToLookup(item => item.Kind);
        return PlacementTestCase.FromConfig(working.ReadConfig()).Where(test =>
            changes[test.Group == null ? "Simple" : "Group"].Any(item => string.Equals(item.Name, test.Name, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    private sealed record Entry(string Id, string Kind, JsonNode Value, bool Part, IReadOnlyList<(string Id, JsonNode Value)> Dependencies);
    private static string Text(JsonNode value, string field) => value is JsonObject obj ? obj[field]?.ToString() ?? "" : "";
    private static Dictionary<string, Entry> Entries(WorkingSnapshot snapshot, Dictionary<string, List<string>> ids)
    {
        if (snapshot == null) return new();
        var config = TemplateConfigDocument.FromUtf8(snapshot.Bytes).ReadConfig();
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        var rawDefinitions = snapshot.Entries.Where(entry => entry.Array == "SimpleTemplates").ToDictionary(entry => entry.Ordinal, entry => JsonNode.Parse(entry.Bytes));
        var used = new HashSet<int>();
        var dependencies = new Dictionary<int, List<(string, JsonNode)>>();
        for (int index = 0; index < config.GroupTemplates.Count; index++)
        {
            var parts = new List<(string, JsonNode)>(); dependencies[index] = parts;
            foreach (var part in config.GroupTemplates[index]?.SimpleTemplates ?? new())
                if (part != null && resolved.TryGetValue(part, out var definition))
                {
                    int ordinal = config.SimpleTemplates.IndexOf(definition); used.Add(ordinal);
                    parts.Add((ids["SimpleTemplates"][ordinal], rawDefinitions[ordinal]));
                }
        }
        return snapshot.Entries.ToDictionary(entry => ids[entry.Array][entry.Ordinal], entry => new Entry(ids[entry.Array][entry.Ordinal], entry.Array == "GroupTemplates" ? "Group" : "Simple", JsonNode.Parse(entry.Bytes), entry.Array == "SimpleTemplates" && used.Contains(entry.Ordinal), entry.Array == "GroupTemplates" ? dependencies[entry.Ordinal] : Array.Empty<(string, JsonNode)>()));
    }
    public static PublicationSummary Compare(WorkingSnapshot before, Dictionary<string, List<string>> beforeIds, WorkingSnapshot after, Dictionary<string, List<string>> afterIds, ISet<string> retired, ISet<string> restored)
    {
        var old = Entries(before, beforeIds); var next = Entries(after, afterIds); var changes = new List<PublicationTemplateChange>();
        foreach (string id in old.Keys.Union(next.Keys))
        {
            old.TryGetValue(id, out var first); next.TryGetValue(id, out var second); var entry = second ?? first;
            bool own = first == null || second == null || !TemplateJsonValues.Equal(first.Value, second.Value);
            bool dependencies = first != null && second != null && (first.Dependencies.Count != second.Dependencies.Count || first.Dependencies.Where((part, index) => index >= second.Dependencies.Count || part.Id != second.Dependencies[index].Id || !TemplateJsonValues.Equal(part.Value, second.Dependencies[index].Value)).Any());
            if (!own && !dependencies) continue;
            string action = first == null ? restored.Contains(id) || retired.Contains(id) ? "Restored" : "Added" : second == null ? retired.Contains(id) ? "Retired" : "Removed" : "Updated";
            var details = new List<string>();
            if (first != null && second != null)
            {
                var fields = ((first.Value as JsonObject)?.Select(item => item.Key) ?? Array.Empty<string>()).Union((second.Value as JsonObject)?.Select(item => item.Key) ?? Array.Empty<string>());
                foreach (string field in fields.Where(field => ((first.Value as JsonObject)?.ContainsKey(field) != (second.Value as JsonObject)?.ContainsKey(field) || !TemplateJsonValues.Equal((first.Value as JsonObject)?[field], (second.Value as JsonObject)?[field]))))
                    details.Add(field switch { "DefaultFieldValues" => "Default attributes", "TemplateType" => "Category", "SimpleTemplates" => "Parts / geometry", "Status" => "Status: " + TemplatePublicationStatus.Normalize(Text(first.Value, field)) + " to " + TemplatePublicationStatus.Normalize(Text(second.Value, field)), _ => field });
            }
            if (dependencies) details.Add("Referenced part definitions");
            if (details.Count == 0) details.Add(action == "Restored" ? "Returned to production" : action == "Retired" ? "Excluded from production" : action == "Added" ? "New in production" : action == "Updated" ? "Template representation" : "Excluded from candidate");
            changes.Add(new(action, entry.Kind, Text(entry.Value, "Name"), first != null && second != null && Text(first.Value, "Name") != Text(second.Value, "Name") ? Text(first.Value, "Name") : "", Text(entry.Value, "TemplateType"), TemplatePublicationStatus.Normalize(Text(entry.Value, "Status")), string.Join(", ", details), first?.Part == true || second?.Part == true));
        }
        return new(changes.OrderBy(item => item.IsPartDefinition).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(), "Compared with the production bytes captured for this review. Group changes include referenced part definitions. Part definitions can be shown separately. Library metadata, ordering and formatting remain visible in Field details.");
    }
}
