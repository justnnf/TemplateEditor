using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal enum DraftResolution { Shared, Draft }
internal sealed record DraftConflict(string Id, string Name, string Kind, string Baseline, string Shared, string Draft);

internal sealed class NamedDraftMerge
{
    private sealed record Entry(string Id, WorkingEntry Value, string[] Dependencies);
    private readonly TemplateConfigDocument _shared;
    private readonly Dictionary<string, Entry> _sharedEntries;
    private readonly Dictionary<string, Entry> _draftEntries;
    private readonly Dictionary<string, Entry> _automatic = new();
    public IReadOnlyList<DraftConflict> Conflicts { get; }

    public NamedDraftMerge(TemplateConfigDocument baseline, TemplateConfigDocument shared, TemplateConfigDocument draft)
    {
        _shared = shared;
        var previous = Read(baseline);
        _sharedEntries = Read(shared);
        _draftEntries = Read(draft);
        var conflicts = new List<DraftConflict>();
        foreach (string id in previous.Keys.Union(_sharedEntries.Keys).Union(_draftEntries.Keys))
        {
            previous.TryGetValue(id, out var original);
            _sharedEntries.TryGetValue(id, out var server);
            _draftEntries.TryGetValue(id, out var local);
            if (Equal(server, local) || Equal(original, local)) _automatic.Add(id, server);
            else if (Equal(original, server)) _automatic.Add(id, local);
            else
            {
                var entry = (local ?? server ?? original).Value;
                conflicts.Add(new(id, entry.Name, entry.Array == "GroupTemplates" ? "Group" : "Simple",
                    Describe(original, previous), Describe(server, _sharedEntries), Describe(local, _draftEntries)));
            }
        }
        Conflicts = conflicts.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public TemplateConfigDocument Apply(IReadOnlyDictionary<string, DraftResolution> choices)
    {
        var selected = new Dictionary<string, Entry>(_automatic);
        foreach (var conflict in Conflicts)
        {
            if (!choices.TryGetValue(conflict.Id, out var choice))
                throw new ArgumentException("Choose Shared or Draft for every conflict.");
            var entries = choice == DraftResolution.Shared ? _sharedEntries : _draftEntries;
            selected.Add(conflict.Id, entries.GetValueOrDefault(conflict.Id));
        }

        // Retain shared ordering and append draft additions in draft order.
        var ordered = _sharedEntries.Keys.Concat(_draftEntries.Keys).Distinct()
            .Select(id => selected[id]).Where(entry => entry != null).ToArray();
        var groups = ordered.Where(entry => entry.Value.Array == "GroupTemplates").ToArray();
        var simple = ordered.Where(entry => entry.Value.Array == "SimpleTemplates").ToArray();
        var wanted = groups.SelectMany(group => group.Dependencies).Where(id => id != null).Distinct().ToArray();
        var sharedParts = _sharedEntries.Values.SelectMany(group => group.Dependencies).ToHashSet();
        var sharedRoots = _sharedEntries.Values.Where(entry => !sharedParts.Contains(entry.Id)).Select(entry => entry.Id).ToHashSet();
        var usedParts = wanted.ToHashSet();
        var duplicate = ordered.Where(entry => !usedParts.Contains(entry.Id)).GroupBy(entry => entry.Value.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1 && group.Any(entry => !sharedRoots.Contains(entry.Id) ||
                !string.Equals(entry.Value.Name, _sharedEntries[entry.Id].Value.Name, StringComparison.OrdinalIgnoreCase)));
        if (duplicate != null)
            throw new ArgumentException($"Both copies contain a template named '{duplicate.Key}'. Rename the draft entry before checking in.");
        foreach (var group in groups)
            if (group.Dependencies.Any(id => id != null && selected.GetValueOrDefault(id) == null))
                throw new ArgumentException($"The choices remove a part used by '{group.Value.Name}'. Keep the required definition or edit the group in the draft before checking in.");

        var indexById = simple.ToDictionary(entry => entry.Id);
        foreach (var matching in simple.Select((entry, index) => (entry, index))
            .GroupBy(item => item.entry.Value.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            int[] slots = matching.Select(item => item.index).ToArray();
            var ids = matching.Select(item => item.entry.Id).ToHashSet();
            var orderedIds = wanted.Where(ids.Contains).Concat(slots.Select(index => simple[index].Id)).Distinct().ToArray();
            for (int index = 0; index < slots.Length; index++) simple[slots[index]] = indexById[orderedIds[index]];
        }

        var proposed = _shared.Fork();
        void Write(string array, Entry[] entries)
        {
            var before = _shared.WorkingState.EntryIds[array];
            if (before.SequenceEqual(entries.Select(entry => entry.Id)) &&
                entries.All(entry => entry.Value.Bytes.AsSpan().SequenceEqual(_sharedEntries[entry.Id].Value.Bytes))) return;
            proposed.ReplaceLibraryEntries(array, entries.Select(entry => JsonSerializer.Deserialize<JsonElement>(entry.Value.Bytes)).ToArray());
            proposed.WorkingState.EntryIds[array] = entries.Select(entry => entry.Id).ToList();
        }
        Write("SimpleTemplates", simple);
        Write("GroupTemplates", groups);
        var resolved = Read(proposed);
        foreach (var group in groups)
            if (!group.Dependencies.SequenceEqual(resolved[group.Id].Dependencies))
                throw new ArgumentException($"The choices change which definition is used by '{group.Value.Name}'. Resolve the repeated part names in the draft or change the conflict choices.");
        return proposed;
    }

    private static Dictionary<string, Entry> Read(TemplateConfigDocument document)
    {
        var config = document.ReadConfig();
        var ids = document.WorkingState.EntryIds;
        var bindings = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        var definitions = config.SimpleTemplates.Select((item, index) => (item, index)).Where(pair => pair.item != null)
            .ToDictionary(pair => pair.item, pair => ids["SimpleTemplates"][pair.index]);
        return new WorkingSnapshot(document.GetUtf8()).Entries.ToDictionary(entry => ids[entry.Array][entry.Ordinal], entry =>
            new Entry(ids[entry.Array][entry.Ordinal], entry, entry.Array == "GroupTemplates"
                ? (config.GroupTemplates[entry.Ordinal]?.SimpleTemplates ?? new()).Select(reference =>
                    reference != null && bindings.TryGetValue(reference, out var part) ? definitions[part] : null).ToArray()
                : Array.Empty<string>()));
    }

    private static bool Equal(Entry first, Entry second) => ReferenceEquals(first, second) || (first != null && second != null &&
        first.Value.Array == second.Value.Array && first.Dependencies.SequenceEqual(second.Dependencies) &&
        (first.Value.Bytes.AsSpan().SequenceEqual(second.Value.Bytes) || TemplateJsonValues.Equal(JsonNode.Parse(first.Value.Bytes), JsonNode.Parse(second.Value.Bytes))));

    private static string Describe(Entry entry, IReadOnlyDictionary<string, Entry> entries)
    {
        if (entry == null) return "Absent";
        using var json = JsonDocument.Parse(entry.Value.Bytes);
        return JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions { WriteIndented = true }) +
            (entry.Dependencies.Length == 0 ? "" : "\n\nResolved part definitions\n" + string.Join("\n", entry.Dependencies.Select((id, index) =>
                id == null ? $"Part {index + 1} is unresolved" : $"Part {index + 1} uses {entries[id].Value.Name} (definition {entries[id].Value.Ordinal + 1})")));
    }
}
