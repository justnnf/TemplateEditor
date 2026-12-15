using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TemplateEditor.Administration;

internal sealed record TemplateBrowseStatus(string TemplateId, string Status, string Detail);
internal sealed record TemplateLibraryBrowseCatalog(IReadOnlyDictionary<string, TemplateBrowseStatus> Current, IReadOnlyList<DisplayTemplate> Retired);

internal sealed partial class SqliteWorkingLibrary
{
    private sealed record BrowseEntry(string Id, string Kind, int Ordinal, string Hash);
    private static Dictionary<string, string> BrowseSignatures(SqliteConnection connection, SqliteTransaction transaction, string snapshot)
    {
        var entries = new List<BrowseEntry>();
        using (var command = Command(connection, transaction, "SELECT e.template_id,e.kind,e.ordinal,r.content_hash FROM snapshot_entries e JOIN revisions r ON r.id=e.revision_id WHERE e.snapshot_id=$snapshot", ("$snapshot", snapshot)))
        using (var reader = command.ExecuteReader()) while (reader.Read()) entries.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3)));
        var simple = entries.Where(item => item.Kind == "SimpleTemplates").ToDictionary(item => item.Ordinal);
        var links = new Dictionary<int, List<object>>();
        using (var command = Command(connection, transaction, "SELECT group_ordinal,part_ordinal,definition_ordinal FROM group_parts WHERE snapshot_id=$snapshot ORDER BY group_ordinal,part_ordinal", ("$snapshot", snapshot)))
        using (var reader = command.ExecuteReader()) while (reader.Read())
        {
            int group = reader.GetInt32(0); if (!links.TryGetValue(group, out var parts)) links[group] = parts = new();
            var definition = reader.IsDBNull(2) ? null : simple.GetValueOrDefault(reader.GetInt32(2));
            parts.Add(new { Part = reader.GetInt32(1), definition?.Id, definition?.Hash });
        }
        return entries.ToDictionary(item => item.Id, item => WorkingSnapshot.HashBytes(JsonSerializer.SerializeToUtf8Bytes(new { item.Hash, Parts = item.Kind == "GroupTemplates" ? links.GetValueOrDefault(item.Ordinal) : null })));
    }
    /// <summary>Read-only projection of working state, current release and retirement archives.</summary>
    public TemplateLibraryBrowseCatalog ReadBrowseCatalog(TemplateConfigDocument document)
    {
        if (!document.IsWorkingLibrary || !string.Equals(document.WorkingDatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose this working library.");
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true);
        var info = Info(connection, transaction);
        if (info.CommitId != document.WorkingState.CommitId || info.SnapshotId != document.WorkingState.SnapshotId) throw new IOException("The working library changed. Reload Templates.");
        // Reading the library never upgrades its schema or initializes publishing.
        string publishedSnapshot = info.ImportSnapshot;
        if (Convert.ToInt32(Scalar(connection, transaction, "PRAGMA user_version")) >= 2)
            publishedSnapshot = Release(connection, Meta(connection, "production_release_id", transaction), transaction).SnapshotId;
        var current = BrowseSignatures(connection, transaction, info.SnapshotId);
        var published = publishedSnapshot == info.SnapshotId ? current : BrowseSignatures(connection, transaction, publishedSnapshot);
        var statuses = new Dictionary<string, TemplateBrowseStatus>();
        foreach (var array in document.WorkingState.EntryIds)
            for (int index = 0; index < array.Value.Count; index++)
            {
                string id = array.Value[index]; bool wasPublished = published.TryGetValue(id, out string signature);
                bool unchanged = wasPublished && signature == current[id];
                statuses[$"/{array.Key}/{index}"] = new(id, unchanged ? "Active" : "Working", unchanged ? "Active: matches the current recorded production release." : wasPublished ? "Working: unpublished changes. A published version is still available. Group status includes changes to shared part definitions." : "Working: new template, not published. Working templates are included when the library is explicitly published.");
            }
        var records = new List<TemplateRetirementRecord>();
        using (var command = Command(connection, transaction, "SELECT metadata_json,before_snapshot FROM retirements"))
        using (var reader = command.ExecuteReader()) while (reader.Read())
        {
            var record = JsonSerializer.Deserialize<TemplateRetirementRecord>(reader.GetString(0)); record.WorkingBeforeSnapshotId = reader.GetString(1); records.Add(record);
        }
        var retired = new List<DisplayTemplate>(); var seen = new HashSet<string>(current.Keys);
        var historical = new Dictionary<string, (TemplateConfig Config, Dictionary<string, List<string>> Ids, Dictionary<SimpleTemplateReference, SimpleTemplate> Resolved)>();
        foreach (var record in records.OrderByDescending(item => item.RetiredAt))
        {
            if (record.RestoredAt.HasValue || record.State != "Retired") continue;
            string snapshot = record.WorkingBeforeSnapshotId;
            if (!historical.TryGetValue(snapshot, out var old))
            {
                var config = TemplateConfigDocument.FromUtf8(ReadSnapshot(connection, snapshot, transaction)).ReadConfig();
                old = (config, ReadIds(connection, snapshot, transaction), TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates)); historical[snapshot] = old;
            }
            bool group = record.Kind == "Group"; string array = group ? "GroupTemplates" : "SimpleTemplates";
            int index = (group ? record.RemovedGroups : record.RemovedDefinitions).Single();
            string id = old.Ids[array][index]; if (!seen.Add(id)) continue;
            var display = new DisplayTemplate { LibraryTemplateId = id, RetirementId = record.Id, LibraryStatus = "Retired", LibraryStatusDetail = published.ContainsKey(id) ? "Retired in the working library. Still published until a release removes it. Restore before editing or placing." : "Retired: not in the current recorded production release. Restore before editing or placing." };
            if (group)
            {
                var source = old.Config.GroupTemplates[index]; display.Name = source.Name; display.TemplateType = source.TemplateType; display.Description = source.Description; display.Status = source.Status;
                foreach (var reference in source.SimpleTemplates ?? new())
                {
                    old.Resolved.TryGetValue(reference, out var definition);
                    display.ChildTemplates.Add(new DisplayTemplateChild { Name = reference.Name, FeatureId = reference.FeatureId, SketchType = reference.SketchType, ParentTemplateName = source.Name, ParentLibraryTemplateId = id, Status = definition?.Status, TemplateType = definition?.TemplateType, Description = definition?.Description, PlacementKind = TemplatePlacementKinds.ForReference(reference, definition), LibraryTemplateId = definition == null ? null : old.Ids["SimpleTemplates"][old.Config.SimpleTemplates.IndexOf(definition)], RetirementId = record.Id, LibraryStatus = "Retired", LibraryStatusDetail = "Archived group part. Restore the group before placing. Its shared definition may still be active in another group." });
                }
                DisplayTemplateChild.SetContainment(display.ChildTemplates, source.Associations);
                display.PlacementKind = TemplatePlacementKinds.Combine(display.ChildTemplates.Select(child => child.PlacementKind));
            }
            else
            {
                var source = old.Config.SimpleTemplates[index]; display.Name = source.Name; display.TemplateType = source.TemplateType; display.Description = source.Description; display.Status = source.Status; display.PlacementKind = TemplatePlacementKinds.ForDefinition(source);
            }
            retired.Add(display);
        }
        return new(statuses, retired);
    }
}
