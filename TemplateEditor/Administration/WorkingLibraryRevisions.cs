using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record WorkingLibraryRevision(long Commit, string Snapshot, string SavedUtc, string Author, string Note, bool IsCurrent)
{
    public string Saved => DateTimeOffset.Parse(SavedUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Status => IsCurrent ? "Current" : "Earlier save";
}

internal sealed partial class SqliteWorkingLibrary
{
    internal bool HasWorkingAncestor(long commit, string snapshot)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var info = Info(connection, transaction);
        return Convert.ToInt64(Scalar(connection, transaction, Lineage + "SELECT COUNT(*) FROM commits c JOIN lineage l ON l.id=c.id WHERE c.id=$commit AND c.snapshot_id=$snapshot",
            ("$head", info.CommitId), ("$commit", commit), ("$snapshot", snapshot))) == 1;
    }

    public IReadOnlyList<WorkingLibraryRevision> WorkingRevisions()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var info = Info(connection, transaction);
        using var command = Command(connection, transaction, Lineage + """
            SELECT c.id,c.snapshot_id,c.created_utc,c.author,c.note
            FROM commits c JOIN lineage l ON l.id=c.id ORDER BY c.id DESC
            """, ("$head", info.CommitId));
        using var rows = command.ExecuteReader();
        var revisions = new List<WorkingLibraryRevision>();
        while (rows.Read())
        {
            long commit = rows.GetInt64(0);
            revisions.Add(new(commit, rows.GetString(1), rows.GetString(2), rows.IsDBNull(3) ? "" : rows.GetString(3), rows.GetString(4), commit == info.CommitId));
        }
        return revisions;
    }

    public TemplateMaintenancePlan PrepareWorkingRestore(TemplateConfigDocument current, WorkingLibraryRevision selected)
    {
        if (!current.IsWorkingLibrary || !string.Equals(current.WorkingDatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a save from this working library.");
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var info = Info(connection, transaction);
        if (info.CommitId != current.WorkingState.CommitId || info.SnapshotId != current.WorkingState.SnapshotId)
            throw new IOException("The working library changed. Reopen Library History before restoring.");
        var snapshot = Scalar(connection, transaction, Lineage + "SELECT c.snapshot_id FROM commits c JOIN lineage l ON l.id=c.id WHERE c.id=$commit",
            ("$head", info.CommitId), ("$commit", selected.Commit)) as string;
        if (snapshot == null || snapshot != selected.Snapshot)
            throw new IOException("This save is no longer in the selected library's history.");

        var targetIds = ReadIds(connection, snapshot, transaction);
        var currentIds = current.WorkingState.EntryIds;
        var currentEntries = currentIds.Values.SelectMany(ids => ids).ToHashSet();
        var targetEntries = targetIds.Values.SelectMany(ids => ids).ToHashSet();
        // A config snapshot does not carry changes to the retirement archive itself.
        // Preserve those records and require lifecycle changes through their own review.
        using (var command = Command(connection, transaction, "SELECT metadata_json,before_snapshot FROM retirements"))
        using (var rows = command.ExecuteReader())
        {
            var records = new List<(TemplateRetirementRecord Record, string Snapshot)>();
            while (rows.Read()) records.Add((JsonSerializer.Deserialize<TemplateRetirementRecord>(rows.GetString(0)), rows.GetString(1)));
            rows.Close();
            var affected = new List<string>();
            foreach (var (record, before) in records)
            {
                bool group = record.Kind == "Group";
                string array = group ? "GroupTemplates" : "SimpleTemplates";
                int index = (group ? record.RemovedGroups : record.RemovedDefinitions).Single();
                string id = ReadIds(connection, before, transaction)[array][index];
                if (currentEntries.Contains(id) != targetEntries.Contains(id)) affected.Add(record.Name);
            }
            if (affected.Count > 0)
                throw new InvalidOperationException("This save crosses a retirement or restoration for: " + string.Join(", ", affected.Distinct()) +
                    ". Use Retired Templates or Retire Template to review those changes before restoring the working copy.");
        }

        byte[] bytes = ReadSnapshot(connection, snapshot, transaction);
        if (bytes.AsSpan().SequenceEqual(current.GetUtf8()) && !targetIds.All(pair => pair.Value.SequenceEqual(currentIds[pair.Key])))
            throw new InvalidOperationException("These saves contain identical template data with different library identities. Use individual template history to review the intended templates.");
        var proposed = current.WithContents(bytes, snapshot);
        var changes = ReleaseChanges(new WorkingSnapshot(current.GetUtf8()), currentIds, new WorkingSnapshot(bytes), targetIds);
        return new(proposed, changes, "Restore the working templates to the save from " + selected.Saved + " (revision " + selected.Commit + "). " +
            "This creates a new save in working history. The current save remains available in this list. Publish separately when you want editors to receive these templates.");
    }
}
