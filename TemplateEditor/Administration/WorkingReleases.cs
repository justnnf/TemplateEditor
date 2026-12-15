using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace TemplateEditor.Administration;

internal sealed record WorkingRelease(string Id, long Number, string Label, string Kind, string State, string SnapshotId, string Hash, string CreatedUtc, string Notes, string RollbackOf, string PreviousRelease, bool ExpectedExists, string ExpectedHash)
{
	public string Version => Number + " - " + Label;
	public string CompletedUtc { get; init; }
	public string Created => DateTimeOffset.Parse(CompletedUtc ?? CreatedUtc).ToLocalTime().ToString("g");
	public bool CanRollback => State is "Published" or "Baseline";
	public bool NeedsReconciliation => State == "Prepared";
	public bool IsCurrent { get; init; }
	public string Current => IsCurrent ? "Current" : "";
	public string DisplayStatus => IsCurrent ? "Current (recorded)" : State switch
	{
		"Prepared" => "Publish interrupted",
		"Baseline" => "Imported copy",
		"Published" => "Earlier release",
		"Conflict" => "Production changed outside this publish",
		"Failed" => "Publish did not complete",
		_ => State
	};
	public string Error { get; init; }
}
internal sealed record PublicationPlan(string DatabasePath, WorkingRelease Release, long? WorkingCommit, byte[] Before, byte[] Bytes, IReadOnlyList<TemplateValueChange> Changes, string ProductionPath)
{
	public PublicationSummary Summary { get; init; }
}
internal enum PublicationStep { Prepared, Staged, ProductionWritten }

internal sealed partial class SqliteWorkingLibrary
{
	private const string ReleaseSchema = """
        CREATE TABLE releases(id TEXT PRIMARY KEY,number INTEGER NOT NULL UNIQUE,label TEXT NOT NULL COLLATE NOCASE UNIQUE,kind TEXT NOT NULL,state TEXT NOT NULL,snapshot_id TEXT NOT NULL REFERENCES snapshots(id),content_hash TEXT NOT NULL,created_utc TEXT NOT NULL,author TEXT NULL,notes TEXT NOT NULL,rollback_of TEXT NULL REFERENCES releases(id),previous_release TEXT NULL REFERENCES releases(id),expected_exists INTEGER NOT NULL,expected_hash TEXT NULL,previous_bytes_hash TEXT NULL REFERENCES contents(hash),completed_utc TEXT NULL,error TEXT NULL);
        """;
	public void EnsurePublishingSchema()
	{
		using (var existing = Open()) if (Convert.ToInt32(Scalar(existing, null, "PRAGMA user_version")) == 2) return;
		using var connection = Open(writable: true);
		if (Convert.ToInt32(Scalar(connection, null, "PRAGMA user_version")) == 2) return;
		string backup = DatabasePath + ".before-publishing.sqlite";
		if (!File.Exists(backup))
		{
			using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString()); destination.Open(); connection.BackupDatabase(destination);
		}
		using var transaction = connection.BeginTransaction();
		if (Convert.ToInt32(Scalar(connection, transaction, "PRAGMA user_version")) == 2) return;
		Execute(connection, transaction, ReleaseSchema);
		string id = NewId(), snapshot = Meta(connection, "import_snapshot", transaction), hash = Meta(connection, "import_hash", transaction);
		Execute(connection, transaction, "INSERT INTO releases(id,number,label,kind,state,snapshot_id,content_hash,created_utc,notes,expected_exists,expected_hash) VALUES($id,0,'Imported production','Baseline','Baseline',$snapshot,$hash,$time,'Original imported production baseline; no publish was performed.',1,$hash)", ("$id", id), ("$snapshot", snapshot), ("$hash", hash), ("$time", Meta(connection, "created_utc", transaction)));
		Execute(connection, transaction, "INSERT INTO metadata(key,value) VALUES('production_release_id',$id)", ("$id", id));
		Execute(connection, transaction, "PRAGMA user_version=2"); transaction.Commit();
	}
	private static WorkingRelease ReadRelease(SqliteDataReader reader) => new(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetInt64(11) != 0, reader.IsDBNull(12) ? null : reader.GetString(12));
	private const string ReleaseColumns = "id,number,label,kind,state,snapshot_id,content_hash,created_utc,notes,rollback_of,previous_release,expected_exists,expected_hash";
	private static WorkingRelease Release(SqliteConnection connection, string id, SqliteTransaction transaction = null)
	{
		using var command = Command(connection, transaction, "SELECT " + ReleaseColumns + " FROM releases WHERE id=$id", ("$id", id)); using var reader = command.ExecuteReader();
		if (!reader.Read()) throw new InvalidDataException("The release no longer exists."); return ReadRelease(reader);
	}
	public IReadOnlyList<WorkingRelease> Releases()
	{
		EnsurePublishingSchema(); using var connection = Open(); string active = Meta(connection, "production_release_id"); using var command = Command(connection, null, "SELECT " + ReleaseColumns + ",error,completed_utc FROM releases ORDER BY number DESC"); using var reader = command.ExecuteReader(); var result = new List<WorkingRelease>();
		while (reader.Read()) { var release = ReadRelease(reader); result.Add(release with { IsCurrent = release.Id == active, Error = reader.IsDBNull(13) ? null : reader.GetString(13), CompletedUtc = reader.IsDBNull(14) ? null : reader.GetString(14) }); } return result;
	}

	internal IReadOnlyList<string> RecordedPublicationStates()
	{
		using var connection = Open();
		if (Convert.ToInt32(Scalar(connection, null, "PRAGMA user_version")) < 2) return Array.Empty<string>();
		using var command = Command(connection, null, "SELECT id,state FROM releases WHERE number>0 ORDER BY number");
		using var rows = command.ExecuteReader();
		var states = new List<string>();
		while (rows.Read()) states.Add(rows.GetString(0) + "|" + rows.GetString(1));
		return states;
	}
    public TemplateConfigDocument ReadPublishedBaseline()
    {
        using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true);
        var info = Info(connection, transaction);
        string snapshot = Convert.ToInt32(Scalar(connection, transaction, "PRAGMA user_version")) >= 2
            ? Release(connection, Meta(connection, "production_release_id", transaction), transaction).SnapshotId : info.ImportSnapshot;
        return TemplateConfigDocument.FromWorking(ReadSnapshot(connection, snapshot, transaction), info.SourcePath,
            new WorkingDocumentState { DatabasePath = DatabasePath, CommitId = info.CommitId, SnapshotId = snapshot, EntryIds = ReadIds(connection, snapshot, transaction) });
    }

	public PublicationPlan PreparePublication(string label, string notes, string rollbackReleaseId = null)
	{
		AssertSharedPublication();
		EnsurePublishingSchema(); label = label?.Trim();
		if (string.IsNullOrEmpty(label)) throw new ArgumentException("Enter a release name or version.");
		Verify(); using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true);
		var info = Info(connection, transaction); var active = Release(connection, Meta(connection, "production_release_id", transaction), transaction);
		if (string.IsNullOrWhiteSpace(info.SourcePath) || !string.Equals(Path.GetExtension(info.SourcePath), ".json", StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a production JSON destination in Template Settings before preparing a publication.");
		if (Convert.ToInt64(Scalar(connection, transaction, "SELECT COUNT(*) FROM releases WHERE state='Prepared'")) > 0) throw new IOException("A previous publish needs reconciliation. Open Release History before publishing again.");
		if (Convert.ToInt64(Scalar(connection, transaction, "SELECT COUNT(*) FROM releases WHERE label=$label COLLATE NOCASE", ("$label", label))) > 0) throw new ArgumentException("That release name is already used. Enter a unique name or version.");
		byte[] before = File.Exists(info.SourcePath) ? File.ReadAllBytes(info.SourcePath) : null;
		string beforeHash = before == null ? null : WorkingSnapshot.HashBytes(before);
		if (rollbackReleaseId == null && before != null && beforeHash != active.Hash) throw new IOException("Production differs from the recorded release. Review Release History and reconcile external changes before publishing. An explicit rollback can restore a recorded release.");
		var target = rollbackReleaseId == null ? null : Release(connection, rollbackReleaseId, transaction);
		if (target != null && !target.CanRollback) throw new ArgumentException("Choose a published release or the imported baseline for rollback.");
		string snapshot = target?.SnapshotId ?? info.SnapshotId; byte[] bytes = ReadSnapshot(connection, snapshot, transaction);
		long number = Convert.ToInt64(Scalar(connection, transaction, "SELECT COALESCE(MAX(number),0)+1 FROM releases"));
		var release = new WorkingRelease(NewId(), number, label, target == null ? "Publish" : "Rollback", "Prepared", snapshot, WorkingSnapshot.HashBytes(bytes), Now(), notes?.Trim() ?? "", target?.Id, active.Id, before != null, beforeHash);
		WorkingSnapshot oldSnapshot = null; Dictionary<string, List<string>> oldIds = null;
		if (before != null)
		{
			try { oldSnapshot = new WorkingSnapshot(before); oldIds = beforeHash == active.Hash ? ReadIds(connection, active.SnapshotId, transaction) : InferLegacyIds(oldSnapshot, new WorkingSnapshot(ReadSnapshot(connection, active.SnapshotId, transaction)), ReadIds(connection, active.SnapshotId, transaction)); }
			catch (System.Text.Json.JsonException) when (target != null) { oldSnapshot = null; oldIds = null; }
		}
		var changes = ReleaseChanges(oldSnapshot, oldIds, new WorkingSnapshot(bytes), ReadIds(connection, snapshot, transaction));
		if (before != null && oldSnapshot == null) changes = new[] { new TemplateValueChange("Replace invalid JSON", "Production file", "Invalid legacy JSON; original bytes retained with this attempt", "Validated release " + target.Label) };
		var retired = new HashSet<string>(); var restored = new HashSet<string>();
        using (var command = Command(connection, transaction, "SELECT metadata_json,before_snapshot FROM retirements"))
        using (var reader = command.ExecuteReader())
        {
            var records = new List<(TemplateRetirementRecord Record, string Snapshot)>();
            while (reader.Read()) records.Add((System.Text.Json.JsonSerializer.Deserialize<TemplateRetirementRecord>(reader.GetString(0)), reader.GetString(1)));
            reader.Close();
            foreach (var record in records)
            {
                var identities = ReadIds(connection, record.Snapshot, transaction);
                foreach (string id in record.Record.RemovedDefinitions.Select(index => identities["SimpleTemplates"][index]).Concat(record.Record.RemovedGroups.Select(index => identities["GroupTemplates"][index])))
                    if (record.Record.RestoredAt.HasValue) restored.Add(id); else if (record.Record.State == "Retired") retired.Add(id);
            }
        }
        return new(DatabasePath, release, target == null ? info.CommitId : null, before, bytes, changes, info.SourcePath)
        { Summary = PublicationSummaries.Compare(oldSnapshot, oldIds, new WorkingSnapshot(bytes), ReadIds(connection, snapshot, transaction), retired, restored) };
	}
	private static IReadOnlyList<TemplateValueChange> ReleaseChanges(WorkingSnapshot before, Dictionary<string, List<string>> beforeIds, WorkingSnapshot after, Dictionary<string, List<string>> afterIds)
	{
		var changes = new List<TemplateValueChange>();
		var old = before?.Entries.ToDictionary(entry => beforeIds[entry.Array][entry.Ordinal]) ?? new Dictionary<string, WorkingEntry>();
		var next = after.Entries.ToDictionary(entry => afterIds[entry.Array][entry.Ordinal]);
		void Compare(JsonNode a, JsonNode b, string label)
		{
			if (TemplateJsonValues.Equal(a, b)) return;
			if (a is JsonObject first && b is JsonObject second)
			{
				foreach (string key in first.Select(item => item.Key).Union(second.Select(item => item.Key)))
					if (!first.ContainsKey(key)) changes.Add(new("Added", label + " / " + key, "(absent)", second[key]?.ToJsonString() ?? "null"));
					else if (!second.ContainsKey(key)) changes.Add(new("Removed", label + " / " + key, first[key]?.ToJsonString() ?? "null", "(absent)"));
					else Compare(first[key], second[key], label + " / " + key);
			}
			else changes.Add(new("Changed", label, a?.ToJsonString() ?? "null", b?.ToJsonString() ?? "null"));
		}
		foreach (string id in old.Keys.Union(next.Keys))
		{
			old.TryGetValue(id, out var first); next.TryGetValue(id, out var second); var item = second ?? first; string label = (item.Array == "SimpleTemplates" ? "Simple / " : "Group / ") + item.Name;
			if (first == null) changes.Add(new("Added", label, "(absent)", Encoding.UTF8.GetString(second.Bytes)));
			else if (second == null) changes.Add(new("Removed", label, Encoding.UTF8.GetString(first.Bytes), "(absent)"));
			else Compare(JsonNode.Parse(first.Bytes), JsonNode.Parse(second.Bytes), label);
		}
		foreach (string array in new[] { "SimpleTemplates", "GroupTemplates" })
		{
			var previousOrder = beforeIds == null ? Array.Empty<string>() : beforeIds[array].Where(next.ContainsKey).ToArray();
			var proposedOrder = afterIds[array].Where(old.ContainsKey).ToArray();
			if (!previousOrder.SequenceEqual(proposedOrder)) changes.Add(new("Reordered", array + " / definition order", string.Join(", ", previousOrder.Select(id => old[id].Name)), string.Join(", ", proposedOrder.Select(id => next[id].Name))));
		}
		JsonObject Metadata(WorkingSnapshot snapshot)
		{
			if (snapshot == null) return new JsonObject(); byte[] bytes = snapshot.Bytes; var root = JsonNode.Parse(bytes.AsSpan(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0)).AsObject(); root.Remove("SimpleTemplates"); root.Remove("GroupTemplates"); return root;
		}
		Compare(Metadata(before), Metadata(after), "Library metadata");
		if (changes.Count == 0 && (before == null || before.Hash != after.Hash)) changes.Add(new("Formatting/order", "Legacy JSON representation", before?.Hash ?? "(missing)", after.Hash));
		return changes;
	}

	internal static IReadOnlyList<TemplateValueChange> CompareWorkingCopies(TemplateConfigDocument before, TemplateConfigDocument after) =>
		ReleaseChanges(new WorkingSnapshot(before.GetUtf8()), before.WorkingState.EntryIds,
			new WorkingSnapshot(after.GetUtf8()), after.WorkingState.EntryIds);
	private static string Fingerprint(string path) => File.Exists(path) ? WorkingSnapshot.HashBytes(File.ReadAllBytes(path)) : null;
	private static FileStream PublicationLock(string production)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(production));
		try { return new FileStream(production + ".publish.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
		catch (IOException exception) { throw new IOException("Another publication may be using this production file. Retry after it finishes.", exception); }
	}
	public WorkingRelease Publish(PublicationPlan plan, Action<PublicationStep> checkpoint = null)
	{
		AssertSharedPublication();
		if (!string.Equals(plan.DatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The publish plan belongs to another working library.");
		EnsurePublishingSchema(); var info = Info();
		if (!string.Equals(info.SourcePath, plan.ProductionPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("The production destination changed after review. Review the release again.");
		using var publicationLock = PublicationLock(info.SourcePath);
		using (var connection = Open(writable: true))
		using (var transaction = connection.BeginTransaction())
		{
			if (Fingerprint(info.SourcePath) != plan.Release.ExpectedHash || Meta(connection, "production_release_id", transaction) != plan.Release.PreviousRelease) throw new IOException("Production or release history changed after review. Review the release again.");
			if (plan.WorkingCommit.HasValue && long.Parse(Meta(connection, "head_commit", transaction)) != plan.WorkingCommit) throw new IOException("The working library changed after review. Review the release again.");
			if (Convert.ToInt64(Scalar(connection, transaction, "SELECT COUNT(*) FROM releases WHERE state='Prepared'")) > 0) throw new IOException("A pending publication needs reconciliation first.");
			byte[] pinned = ReadSnapshot(connection, plan.Release.SnapshotId, transaction);
			if (!pinned.AsSpan().SequenceEqual(plan.Bytes) || WorkingSnapshot.HashBytes(pinned) != plan.Release.Hash) throw new InvalidDataException("The reviewed release bytes changed.");
			string previous = plan.Before == null ? null : StoreBlob(connection, transaction, plan.Before);
			Execute(connection, transaction, "INSERT INTO releases(id,number,label,kind,state,snapshot_id,content_hash,created_utc,author,notes,rollback_of,previous_release,expected_exists,expected_hash,previous_bytes_hash) VALUES($id,$number,$label,$kind,'Prepared',$snapshot,$hash,$time,$author,$notes,$rollback,$previous,$exists,$expected,$bytes)", ("$id", plan.Release.Id), ("$number", plan.Release.Number), ("$label", plan.Release.Label), ("$kind", plan.Release.Kind), ("$snapshot", plan.Release.SnapshotId), ("$hash", plan.Release.Hash), ("$time", plan.Release.CreatedUtc), ("$author", Environment.UserName), ("$notes", plan.Release.Notes), ("$rollback", plan.Release.RollbackOf), ("$previous", plan.Release.PreviousRelease), ("$exists", plan.Release.ExpectedExists ? 1 : 0), ("$expected", plan.Release.ExpectedHash), ("$bytes", previous));
			transaction.Commit();
		}
		string stage = Path.Combine(Path.GetDirectoryName(info.SourcePath), ".template-publish-" + plan.Release.Id + ".tmp");
		string backup = Path.Combine(Path.GetDirectoryName(info.SourcePath), ".template-previous-" + plan.Release.Id + ".tmp");
		bool deployed = false;
		try
		{
			checkpoint?.Invoke(PublicationStep.Prepared);
			AtomicFileService.WriteAllBytes(stage, plan.Bytes, overwrite: false); checkpoint?.Invoke(PublicationStep.Staged);
			if (Fingerprint(info.SourcePath) != plan.Release.ExpectedHash) throw new IOException("Production changed while the release was staged.");
			if (plan.Release.ExpectedExists)
			{
				File.Replace(stage, info.SourcePath, backup); deployed = true;
				if (Fingerprint(backup) != plan.Release.ExpectedHash)
				{
					if (Fingerprint(info.SourcePath) == plan.Release.Hash) { File.Replace(backup, info.SourcePath, null); deployed = false; }
					throw new IOException("A concurrent external change was detected during replacement.");
				}
			}
			else { File.Move(stage, info.SourcePath, overwrite: false); deployed = true; }
			checkpoint?.Invoke(PublicationStep.ProductionWritten);
			CompletePublication(plan.Release.Id, info.SourcePath);
			return Releases().Single(release => release.Id == plan.Release.Id);
		}
		catch (Exception exception)
		{
			if (!deployed) TryFailPublication(plan.Release.Id, exception.Message);
			throw new IOException(deployed ? "Production was written, but release status needs reconciliation. Open Release History. " + exception.Message : "The release was not published. " + exception.Message, exception);
		}
		finally
		{
			// Cleanup must never obscure a completed publication or recovery status.
			try { if (File.Exists(stage)) File.Delete(stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			try { if (File.Exists(backup) && Fingerprint(backup) == plan.Release.ExpectedHash) File.Delete(backup); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}
	private void TryFailPublication(string id, string error)
	{
		try { using var connection = Open(writable: true); Execute(connection, null, "UPDATE releases SET state='Failed',error=$error,completed_utc=$time WHERE id=$id AND state='Prepared'", ("$id", id), ("$error", error), ("$time", Now())); }
		catch (SqliteException) { /* The Prepared record remains available for reconciliation. */ }
	}
	private void CompletePublication(string id, string production)
	{
		using var connection = Open(writable: true); using var transaction = connection.BeginTransaction(); var release = Release(connection, id, transaction);
		if (release.State != "Prepared" || Fingerprint(production) != release.Hash || Meta(connection, "production_release_id", transaction) != release.PreviousRelease) throw new IOException("Production or release history changed before the publication could be recorded.");
		Execute(connection, transaction, "UPDATE releases SET state='Published',completed_utc=$time WHERE id=$id", ("$id", id), ("$time", Now()));
		Execute(connection, transaction, "UPDATE metadata SET value=$id WHERE key='production_release_id'", ("$id", id)); transaction.Commit();
	}
	public string ReconcilePublication(string id)
	{
		AssertSharedPublication();
		EnsurePublishingSchema(); var info = Info(); using var publicationLock = PublicationLock(info.SourcePath);
		WorkingRelease release; using (var connection = Open()) release = Release(connection, id);
		if (!release.NeedsReconciliation) throw new InvalidOperationException("This release is not pending.");
		string hash = Fingerprint(info.SourcePath);
		if (hash == release.Hash) { CompletePublication(id, info.SourcePath); return "The production file already contains this release. History now shows it as the current release."; }
		if (hash == release.ExpectedHash) { TryFailPublication(id, "The production file still matches the previous copy."); return "The production file still contains the previous copy. History now shows that this publish did not complete."; }
		using (var connection = Open(writable: true)) Execute(connection, null, "UPDATE releases SET state='Conflict',error='Production differs from both reviewed states',completed_utc=$time WHERE id=$id AND state='Prepared'", ("$time", Now()), ("$id", id));
		return "The production file differs from both releases. History now shows that production changed outside this publish. Review a publication to choose which copy to send to editors.";
	}

	private void AssertSharedPublication()
	{
		if (NamedDraftWorkspace.IsDraft(DatabasePath))
			throw new InvalidOperationException("Check in the draft and open the shared working library before publishing or checking publication status.");
	}
}
