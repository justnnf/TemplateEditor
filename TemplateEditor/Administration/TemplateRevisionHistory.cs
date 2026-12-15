using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TemplateEditor.Administration;

internal sealed record TemplateHistoryEntry(long CommitId, string SnapshotId, string TemplateId, string Kind, string Name, string Category, string CreatedUtc, string Author, string Note, string Change, string Signature, bool IsPresent, bool IsCurrent = false, bool CanRestore = false, bool MatchesCurrent = false)
{
    public string Revision => CommitId == 0 ? "Retirement archive" : "Library revision " + CommitId;
    public string Created => DateTimeOffset.TryParse(CreatedUtc, out var date) ? date.ToLocalTime().ToString("g") : CreatedUtc;
    public string Status => IsCurrent ? IsPresent ? "Current" : "Current (inactive)" : !IsPresent ? "Inactive" : MatchesCurrent ? "Matches current" : "Earlier version";
}

internal sealed partial class SqliteWorkingLibrary
{
    private const string Lineage = "WITH RECURSIVE lineage(id) AS (SELECT $head UNION SELECT c.parent_id FROM commits c JOIN lineage l ON c.id=l.id WHERE c.parent_id IS NOT NULL) ";
    private sealed record HistoryDependency(int Part, string Id, int? Ordinal, string Hash, byte[] Bytes);
    private sealed record HistoryGraph(string Id, string Kind, int Ordinal, string Name, string Category, byte[] Bytes, string Hash, List<HistoryDependency> Dependencies)
    {
        public string Signature => WorkingSnapshot.HashBytes(JsonSerializer.SerializeToUtf8Bytes(new { Hash, Links = Dependencies.Select(item => new { item.Part, item.Id, item.Hash }) }));
    }
    private static byte[] HistoryBlob(SqliteConnection connection, SqliteTransaction transaction, string hash)
    {
        var bytes = Scalar(connection, transaction, "SELECT bytes FROM contents WHERE hash=$hash", ("$hash", hash)) as byte[];
        if (bytes == null || WorkingSnapshot.HashBytes(bytes) != hash) throw new InvalidDataException("A template revision failed content verification."); return bytes;
    }
    private static HistoryGraph ReadHistoryGraph(SqliteConnection connection, SqliteTransaction transaction, string snapshot, string template)
    {
        string kind, name, category, hash; int ordinal;
        using (var command = Command(connection, transaction, "SELECT e.kind,e.ordinal,r.name,r.category,r.content_hash FROM snapshot_entries e JOIN revisions r ON r.id=e.revision_id WHERE e.snapshot_id=$snapshot AND e.template_id=$template", ("$snapshot", snapshot), ("$template", template)))
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return null;
            kind = reader.GetString(0); ordinal = reader.GetInt32(1); name = reader.GetString(2); category = reader.GetString(3); hash = reader.GetString(4);
        }
        var dependencies = new List<HistoryDependency>();
        if (kind == "GroupTemplates")
        {
            var links = new List<(int Part, string Id, int? Ordinal, string Hash)>();
            using (var command = Command(connection, transaction, "SELECT p.part_ordinal,d.template_id,p.definition_ordinal,r.content_hash FROM group_parts p LEFT JOIN snapshot_entries d ON d.snapshot_id=p.snapshot_id AND d.kind='SimpleTemplates' AND d.ordinal=p.definition_ordinal LEFT JOIN revisions r ON r.id=d.revision_id WHERE p.snapshot_id=$snapshot AND p.group_ordinal=$group ORDER BY p.part_ordinal", ("$snapshot", snapshot), ("$group", ordinal)))
            using (var reader = command.ExecuteReader()) while (reader.Read()) links.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
            foreach (var item in links) dependencies.Add(new(item.Part, item.Id, item.Ordinal, item.Hash, item.Hash == null ? null : HistoryBlob(connection, transaction, item.Hash)));
        }
        return new(template, kind, ordinal, name, category, HistoryBlob(connection, transaction, hash), hash, dependencies);
    }
    public string HistoryIdentity(TemplateConfigDocument document, DisplayTemplate target)
    {
        if (!document.IsWorkingLibrary || !string.Equals(document.WorkingDatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a template from this working library.");
        if (!string.IsNullOrEmpty(target.LibraryTemplateId))
        {
            using var connection = Open();
            if (Convert.ToInt64(Scalar(connection, null, "SELECT COUNT(*) FROM templates WHERE id=$id", ("$id", target.LibraryTemplateId))) == 1) return target.LibraryTemplateId;
            throw new ArgumentException("The template identity is not part of this working library. Reload Templates.");
        }
        TemplateLibraryEntry entry;
        if (target is { HasChildTemplates: true, IsGroupChild: false })
            entry = TemplateLibraryMaintenance.Catalog(document).Single(item => item.Kind == "Group" && string.Equals(item.Name, target.Name, StringComparison.OrdinalIgnoreCase));
        else entry = TemplateLibraryMaintenance.ResolveTarget(document, target);
        return document.WorkingState.EntryIds[entry.ArrayName][entry.Index];
    }
    public IReadOnlyList<TemplateHistoryEntry> TemplateHistory(string template)
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true); var info = Info(connection, transaction);
        string kind = Convert.ToString(Scalar(connection, transaction, "SELECT kind FROM templates WHERE id=$id", ("$id", template)));
        if (string.IsNullOrEmpty(kind)) throw new ArgumentException("The template identity is not part of this working library.");
        var commits = new List<(long Id, string Snapshot, string Time, string Author, string Note)>();
        using (var command = Command(connection, transaction, Lineage + "SELECT c.id,c.snapshot_id,c.created_utc,c.author,c.note FROM commits c JOIN lineage l ON l.id=c.id ORDER BY c.id", ("$head", info.CommitId)))
        using (var reader = command.ExecuteReader()) while (reader.Read()) commits.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? "Imported" : reader.GetString(3), reader.GetString(4)));
        var entries = new List<TemplateHistoryEntry>(); HistoryGraph previous = null; bool seen = false;
        foreach (var commit in commits)
        {
            var graph = ReadHistoryGraph(connection, transaction, commit.Snapshot, template);
            if (graph == null && !seen) continue;
            if (seen && graph?.Signature == previous?.Signature) continue;
            string change = graph == null ? "Retired" : previous == null ? seen ? "Restored" : commit.Id == 1 ? "Imported" : "Created" : commit.Note.StartsWith("Restore template revision ", StringComparison.Ordinal) ? "Revision restored" : graph.Hash == previous.Hash ? "Shared definitions changed" : "Edited";
            entries.Add(new(commit.Id, commit.Snapshot, template, kind == "GroupTemplates" ? "Group" : "Simple", graph?.Name ?? previous?.Name ?? "", graph?.Category ?? previous?.Category ?? "", commit.Time, commit.Author, commit.Note, change, graph?.Signature, graph != null));
            previous = graph; seen = true;
        }
        if (entries.Count == 0)
        {
            // Imported retirements can predate the first working commit. Keep the
            // verified archive available for comparison, without inventing a commit.
            var archives = new List<(string Snapshot, TemplateRetirementRecord Record)>();
            using (var command = Command(connection, transaction, "SELECT r.before_snapshot,r.metadata_json FROM retirements r JOIN snapshot_entries e ON e.snapshot_id=r.before_snapshot WHERE e.template_id=$id", ("$id", template)))
            using (var reader = command.ExecuteReader()) while (reader.Read()) archives.Add((reader.GetString(0), JsonSerializer.Deserialize<TemplateRetirementRecord>(reader.GetString(1))));
            var archive = archives.OrderByDescending(item => item.Record.RetiredAt).FirstOrDefault();
            if (archive.Record == null) throw new InvalidDataException("No revisions are available in the current working history.");
            var graph = ReadHistoryGraph(connection, transaction, archive.Snapshot, template);
            entries.Add(new(0, archive.Snapshot, template, kind == "GroupTemplates" ? "Group" : "Simple", graph.Name, graph.Category, archive.Record.RetiredAt.ToUniversalTime().ToString("O"), "Imported archive", "Verified version retained before retirement", "Archived before retirement", graph.Signature, true));
            entries.Add(new(info.CommitId, info.SnapshotId, template, kind == "GroupTemplates" ? "Group" : "Simple", graph.Name, graph.Category, archive.Record.RetiredAt.ToUniversalTime().ToString("O"), "Imported archive", "Restore from the template library context menu", "Retired", null, false));
        }
        string current = entries[^1].Signature;
        return entries.Select((entry, index) => entry with { IsCurrent = index == entries.Count - 1, CanRestore = entries[^1].IsPresent && entry.IsPresent && entry.Signature != current, MatchesCurrent = entry.Signature == current }).Reverse().ToArray();
    }
    private static void CheckHistorySource(SqliteConnection connection, SqliteTransaction transaction, long head, TemplateHistoryEntry entry)
    {
        bool committed = Convert.ToInt64(Scalar(connection, transaction, Lineage + "SELECT COUNT(*) FROM commits c JOIN lineage l ON l.id=c.id WHERE c.id=$commit AND c.snapshot_id=$snapshot", ("$head", head), ("$commit", entry.CommitId), ("$snapshot", entry.SnapshotId))) == 1;
        bool archived = entry.CommitId == 0 && Convert.ToInt64(Scalar(connection, transaction, "SELECT COUNT(*) FROM retirements r JOIN snapshot_entries e ON e.snapshot_id=r.before_snapshot WHERE r.before_snapshot=$snapshot AND e.template_id=$id", ("$snapshot", entry.SnapshotId), ("$id", entry.TemplateId))) > 0;
        if (!committed && !archived) throw new IOException("The selected revision is not in this library's working history. Refresh History.");
        var graph = ReadHistoryGraph(connection, transaction, entry.SnapshotId, entry.TemplateId);
        if (graph?.Signature != entry.Signature || (graph != null) != entry.IsPresent) throw new InvalidDataException("The selected revision does not match its stored content.");
    }
    private static (WorkingSnapshot Snapshot, Dictionary<string, List<string>> Ids) HistoryComparisonGraph(HistoryGraph graph)
    {
        var simple = new List<(string Id, byte[] Bytes)>();
        if (graph?.Kind == "SimpleTemplates") simple.Add((graph.Id, graph.Bytes));
        else if (graph != null) simple.AddRange(graph.Dependencies.Where(item => item.Id != null).DistinctBy(item => item.Id).OrderBy(item => item.Ordinal).Select(item => (item.Id, item.Bytes)));
        string json = "{\"SimpleTemplates\":[" + string.Join(",", simple.Select(item => Encoding.UTF8.GetString(item.Bytes))) + "],\"GroupTemplates\":[" + (graph?.Kind == "GroupTemplates" ? Encoding.UTF8.GetString(graph.Bytes) : "") + "]}";
        return (new WorkingSnapshot(Encoding.UTF8.GetBytes(json)), new() { ["SimpleTemplates"] = simple.Select(item => item.Id).ToList(), ["GroupTemplates"] = graph?.Kind == "GroupTemplates" ? new() { graph.Id } : new() });
    }
    public IReadOnlyList<TemplateValueChange> CompareTemplateHistory(TemplateHistoryEntry selected, TemplateHistoryEntry baseline = null)
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true); var info = Info(connection, transaction);
        CheckHistorySource(connection, transaction, info.CommitId, selected);
        if (baseline != null) { if (baseline.TemplateId != selected.TemplateId) throw new ArgumentException("Compare revisions of the same template."); CheckHistorySource(connection, transaction, info.CommitId, baseline); }
        var first = ReadHistoryGraph(connection, transaction, baseline?.SnapshotId ?? info.SnapshotId, selected.TemplateId); var second = ReadHistoryGraph(connection, transaction, selected.SnapshotId, selected.TemplateId);
        var before = HistoryComparisonGraph(first); var after = HistoryComparisonGraph(second);
        var changes = ReleaseChanges(before.Snapshot, before.Ids, after.Snapshot, after.Ids).ToList();
        foreach (int part in (first?.Dependencies.Select(item => item.Part) ?? Enumerable.Empty<int>()).Intersect(second?.Dependencies.Select(item => item.Part) ?? Enumerable.Empty<int>()))
        {
            var old = first.Dependencies.Single(item => item.Part == part); var next = second.Dependencies.Single(item => item.Part == part);
            if (old.Id != next.Id)
            {
                string Describe(HistoryDependency dependency)
                {
                    if (dependency.Id == null) return "Unresolved";
                    using var json = JsonDocument.Parse(dependency.Bytes); return json.RootElement.GetProperty("Name").GetString() + " (definition " + (dependency.Ordinal + 1) + ")";
                }
                string beforeLabel = Describe(old), afterLabel = Describe(next);
                if (beforeLabel == afterLabel) { beforeLabel += " [" + old.Id[..8] + "]"; afterLabel += " [" + next.Id[..8] + "]"; }
                changes.Add(new("Assignment", "Part " + (part + 1) + " / resolved definition", beforeLabel, afterLabel));
            }
        }
        return changes;
    }
    public TemplateMaintenancePlan PrepareTemplateRevisionRestore(TemplateConfigDocument current, TemplateHistoryEntry entry)
    {
        if (!current.IsWorkingLibrary || !string.Equals(current.WorkingDatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The current document belongs to another working library.");
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true); var info = Info(connection, transaction);
        if (info.CommitId != current.WorkingState.CommitId || info.SnapshotId != current.WorkingState.SnapshotId) throw new IOException("The working library changed. Refresh History before reviewing a restore.");
        CheckHistorySource(connection, transaction, info.CommitId, entry);
        var archived = ReadHistoryGraph(connection, transaction, entry.SnapshotId, entry.TemplateId) ?? throw new ArgumentException("This row records an inactive template. Select an earlier active revision, or use Retired Templates.");
        var active = ReadHistoryGraph(connection, transaction, info.SnapshotId, entry.TemplateId) ?? throw new ArgumentException("This template is inactive. Restore it through Retired Templates first.");
        // Verify the complete historical artifact before using its definition graph.
        var historicalConfig = TemplateConfigDocument.FromUtf8(ReadSnapshot(connection, entry.SnapshotId, transaction)).ReadConfig();
        var historicalIds = ReadIds(connection, entry.SnapshotId, transaction);
        if (archived.Kind == "GroupTemplates")
        {
            var bindings = TemplateCache.ResolveGroupParts(historicalConfig.SimpleTemplates, historicalConfig.GroupTemplates);
            var parts = historicalConfig.GroupTemplates[archived.Ordinal].SimpleTemplates ?? new();
            if (parts.Count != archived.Dependencies.Count) throw new InvalidDataException("The historical dependency manifest is incomplete.");
            for (int index = 0; index < parts.Count; index++)
            {
                string id = parts[index] != null && bindings.TryGetValue(parts[index], out var definition) ? historicalIds["SimpleTemplates"][historicalConfig.SimpleTemplates.IndexOf(definition)] : null;
                if (id != archived.Dependencies[index].Id) throw new InvalidDataException("The historical dependency assignments failed verification.");
            }
        }
        var replacements = new Dictionary<string, byte[]>();
        if (archived.Kind == "SimpleTemplates") replacements.Add(archived.Id, archived.Bytes);
        else foreach (var dependency in archived.Dependencies)
        {
            if (dependency.Id == null) throw new ArgumentException("The historical group contains unresolved parts. Repair the dependency before restoring this revision.");
            replacements[dependency.Id] = dependency.Bytes;
        }
        var proposed = current.Fork(); var config = current.ReadConfig(); var ids = current.WorkingState.EntryIds;
        var currentSnapshot = new WorkingSnapshot(current.GetUtf8());
        var currentDefinitions = currentSnapshot.Entries.Where(item => item.Array == "SimpleTemplates").ToDictionary(item => item.Ordinal);
        var simpleById = ids["SimpleTemplates"].Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        var missing = archived.Dependencies.Where(item => !simpleById.ContainsKey(item.Id)).DistinctBy(item => item.Id).OrderBy(item => item.Ordinal).ToArray();
        foreach (var dependency in missing)
        {
            // Recover only definitions removed by a group edit. Other missing dependencies
            // still require separate recovery, including an explicit retirement.
            var removalNote = Scalar(connection, transaction, Lineage + """
                SELECT CASE WHEN EXISTS (SELECT 1 FROM snapshot_entries g JOIN group_parts part
                      ON part.snapshot_id=g.snapshot_id AND part.group_ordinal=g.ordinal
                      WHERE g.snapshot_id=p.snapshot_id AND g.kind='GroupTemplates' AND part.definition_ordinal=e.ordinal
                        AND EXISTS (SELECT 1 FROM snapshot_entries a WHERE a.snapshot_id=c.snapshot_id AND a.template_id=g.template_id))
                    THEN c.note END
                FROM commits c JOIN lineage l ON l.id=c.id
                JOIN commits p ON p.id=c.parent_id
                JOIN snapshot_entries e ON e.snapshot_id=p.snapshot_id AND e.template_id=$id
                WHERE NOT EXISTS (SELECT 1 FROM snapshot_entries a WHERE a.snapshot_id=c.snapshot_id AND a.template_id=$id)
                ORDER BY c.id DESC LIMIT 1
                """, ("$head", info.CommitId), ("$id", dependency.Id)) as string;
            if (removalNote?.StartsWith(TemplateEditSession.PartRemovalRevisionPrefix, StringComparison.Ordinal) != true)
                throw new ArgumentException("A historical dependency is no longer active. Restore retired dependencies through Retired Templates first.");
        }
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        var desired = config.GroupTemplates.Select(group => (group?.SimpleTemplates ?? new()).Select(part => part != null && resolved.TryGetValue(part, out var definition) ? ids["SimpleTemplates"][config.SimpleTemplates.IndexOf(definition)] : null).ToArray()).ToArray();
        int groupIndex = archived.Kind == "GroupTemplates" ? ids["GroupTemplates"].IndexOf(archived.Id) : -1;
        string Name(byte[] bytes) { using var json = JsonDocument.Parse(bytes); return json.RootElement.GetProperty("Name").GetString(); }
        var rename = replacements.ToDictionary(item => item.Key, item => Name(item.Value));
        var historicalNames = historicalIds["SimpleTemplates"].Select((id, index) => (id, Name: historicalConfig.SimpleTemplates[index]?.Name))
            .ToDictionary(item => item.id, item => item.Name);
        foreach (var item in rename)
        {
            bool isActive = simpleById.TryGetValue(item.Key, out int currentIndex);
            string oldName = isActive ? config.SimpleTemplates[currentIndex].Name : null;
            if (string.Equals(oldName, item.Value, StringComparison.OrdinalIgnoreCase)) continue;
            bool nameConflict = config.SimpleTemplates.Where((_, index) =>
            {
                string id = ids["SimpleTemplates"][index];
                return !replacements.ContainsKey(id) && (isActive || !historicalNames.TryGetValue(id, out string historicalName) ||
                    !string.Equals(historicalName, item.Value, StringComparison.OrdinalIgnoreCase));
            }).Any(definition => string.Equals(definition?.Name, item.Value, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(item.Value) || config.GroupTemplates.Any(group => string.Equals(group?.Name, item.Value, StringComparison.OrdinalIgnoreCase)) || nameConflict)
                throw new ArgumentException("A historical name is now used by another active entry. Resolve the name conflict before restoring.");
        }
        if (groupIndex >= 0 && !string.Equals(active.Name, archived.Name, StringComparison.OrdinalIgnoreCase) && TemplateLibraryMaintenance.Catalog(current).Any(item => item.Pointer != "/GroupTemplates/" + groupIndex && string.Equals(item.Name, archived.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("The historical group name is now used by another active entry.");
        if (missing.Length == 0)
        {
            proposed.ReplaceLibraryEntriesAt("SimpleTemplates", replacements.ToDictionary(item => simpleById[item.Key], item => JsonSerializer.Deserialize<JsonElement>(item.Value)));
        }
        else
        {
            var entries = ids["SimpleTemplates"].Select((id, index) => (Id: id,
                Value: JsonSerializer.Deserialize<JsonElement>(replacements.TryGetValue(id, out var bytes) ? bytes : currentDefinitions[index].Bytes))).ToList();
            foreach (var dependency in missing)
                entries.Insert(Math.Min(dependency.Ordinal.Value, entries.Count), (dependency.Id, JsonSerializer.Deserialize<JsonElement>(dependency.Bytes)));
            proposed.ReplaceLibraryEntries("SimpleTemplates", entries.Select(item => item.Value).ToArray());
            proposed.WorkingState.EntryIds["SimpleTemplates"] = entries.Select(item => item.Id).ToList();
            simpleById = entries.Select((item, index) => (item.Id, index)).ToDictionary(item => item.Id, item => item.index);
        }
        if (groupIndex >= 0)
        {
            proposed.ReplaceLibraryEntriesAt("GroupTemplates", new Dictionary<int, JsonElement> { [groupIndex] = JsonSerializer.Deserialize<JsonElement>(archived.Bytes) });
            desired[groupIndex] = archived.Dependencies.Select(item => item.Id).ToArray();
        }
        for (int group = 0; group < desired.Length; group++) if (group != groupIndex)
            for (int part = 0; part < desired[group].Length; part++) if (desired[group][part] is string id && rename.TryGetValue(id, out string name) && config.GroupTemplates[group].SimpleTemplates[part].Name != name)
                proposed.SetStringProperty($"/GroupTemplates/{group}/SimpleTemplates/{part}", "Name", name);
        // Repeat-name definitions follow occurrence order in the legacy reader.
        // Reorder only those definition slots, then prove every group's assignments.
        var changed = proposed.ReadConfig(); var wanted = desired.SelectMany(items => items).Where(id => id != null).Select(id => simpleById[id]).ToArray();
        int[] order = Enumerable.Range(0, changed.SimpleTemplates.Count).ToArray();
        foreach (var group in order.Where(index => changed.SimpleTemplates[index] != null).GroupBy(index => changed.SimpleTemplates[index].Name ?? "", StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            int[] slots = group.ToArray(); int[] assigned = wanted.Where(slots.Contains).Distinct().Concat(slots.Where(index => !wanted.Contains(index))).ToArray();
            for (int index = 0; index < slots.Length; index++) order[slots[index]] = assigned[index];
        }
        if (!order.SequenceEqual(Enumerable.Range(0, order.Length))) proposed.ReorderArray("/SimpleTemplates", order);
        changed = proposed.ReadConfig(); var newResolved = TemplateCache.ResolveGroupParts(changed.SimpleTemplates, changed.GroupTemplates);
        for (int group = 0; group < desired.Length; group++)
            for (int part = 0; part < desired[group].Length; part++)
            {
                var reference = changed.GroupTemplates[group].SimpleTemplates[part]; string actual = reference != null && newResolved.TryGetValue(reference, out var definition) ? proposed.WorkingState.EntryIds["SimpleTemplates"][changed.SimpleTemplates.IndexOf(definition)] : null;
                if (actual != desired[group][part]) throw new ArgumentException("Restore would reassign a repeated-name or unresolved part. Repair the conflicting references first.");
            }
        var originalById = ids["SimpleTemplates"].Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        var changedDefinitions = replacements.Where(item => !originalById.TryGetValue(item.Key, out int index) || !item.Value.AsSpan().SequenceEqual(currentDefinitions[index].Bytes)).Select(item => item.Key).ToHashSet();
        var affected = config.GroupTemplates.Select((group, index) => (group, index)).Where(item => item.index != groupIndex && desired[item.index].Any(id => id != null && changedDefinitions.Contains(id))).Select(item => item.group.Name).ToArray();
        var changes = ReleaseChanges(currentSnapshot, ids, new WorkingSnapshot(proposed.GetUtf8()), proposed.WorkingState.EntryIds);
        string explanation = "Restore '" + archived.Name + "' from library revision " + entry.CommitId + ". This creates a new working revision; production JSON and unrelated library entries are retained. " + (archived.Kind == "GroupTemplates" ? "Group revisions include their simple-definition values, layout, associations, and metadata." : "The selected simple definition is restored, and active group references retain their definition identities.") + "\n\n" + (affected.Length == 0 ? "No other groups use changed restored definitions." : "Shared-definition impact on other groups:\n" + string.Join("\n", affected)) + (missing.Length == 0 ? "" : "\n\nRecovered part definitions: " + string.Join(", ", missing.Select(item => Name(item.Bytes)))) + "\n\nPublishing remains a separate action.";
        return new(proposed, changes, explanation);
    }
}
