using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace TemplateEditor.Administration;

internal sealed record WorkingLibraryInfo(string DatabasePath, string SourcePath, string ImportHash, string ImportSnapshot, long CommitId, string SnapshotId, int Templates, int Retirements);
internal sealed record WorkingVerification(int Snapshots, int Templates, int Links, bool ImportedBytesMatch, bool ProductionMatchesImport);

internal sealed partial class SqliteWorkingLibrary
{
	private const int ApplicationId = 1413827920;
	public string DatabasePath { get; }
	private readonly string _productionPath;
	private readonly bool _useConfiguredDestination;
	public SqliteWorkingLibrary(string path, string productionPath = null, bool useConfiguredDestination = false) { DatabasePath = Path.GetFullPath(path); _productionPath = string.IsNullOrWhiteSpace(productionPath) ? null : Path.GetFullPath(productionPath); _useConfiguredDestination = useConfiguredDestination || productionPath != null; }
	private static string NewId() => Guid.NewGuid().ToString("N");
	private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
	private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Key, object Value)[] values)
	{
		var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
		foreach (var value in values) command.Parameters.AddWithValue(value.Key, value.Value ?? DBNull.Value);
		return command;
	}
	private static object Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Key, object Value)[] values)
	{ using var command = Command(connection, transaction, sql, values); return command.ExecuteScalar(); }
	private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Key, object Value)[] values)
	{ using var command = Command(connection, transaction, sql, values); command.ExecuteNonQuery(); }
	private SqliteConnection Open(bool writable = false, bool create = false)
	{
		SqliteRuntime.EnsureInitialized();
		if (new Uri(DatabasePath).IsUnc || new DriveInfo(Path.GetPathRoot(DatabasePath)).DriveType == DriveType.Network) throw new IOException("Open shared working libraries through checkout, using a local snapshot.");
		if (writable)
		{
			PortableWorkingLibrary.AssertWritable(DatabasePath);
			NamedDraftWorkspace.AssertWritable(DatabasePath);
		}
		var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = create ? SqliteOpenMode.ReadWriteCreate : writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, ForeignKeys = true, Pooling = false, DefaultTimeout = 10 }.ToString());
		try
		{
			connection.Open();
			if (!create && (Convert.ToInt32(Scalar(connection, null, "PRAGMA application_id")) != ApplicationId || Convert.ToInt32(Scalar(connection, null, "PRAGMA user_version")) is not (1 or 2))) throw new InvalidDataException("This is not a supported template working library.");
			return connection;
		}
		catch { connection.Dispose(); throw; }
	}
	private static string Meta(SqliteConnection connection, string key, SqliteTransaction transaction = null) => Convert.ToString(Scalar(connection, transaction, "SELECT value FROM metadata WHERE key=$key", ("$key", key)), CultureInfo.InvariantCulture);

	public static SqliteWorkingLibrary Import(string sourcePath, string databasePath)
	{
		sourcePath = Path.GetFullPath(sourcePath); databasePath = Path.GetFullPath(databasePath);
		if (string.Equals(sourcePath, databasePath, StringComparison.OrdinalIgnoreCase) || Path.GetExtension(databasePath) is not (".sqlite" or ".db")) throw new ArgumentException("Choose a separate SQLite working-library file.");
		if (new Uri(databasePath).IsUnc || new DriveInfo(Path.GetPathRoot(databasePath)).DriveType == DriveType.Network) throw new ArgumentException("Keep the SQLite working library on a local drive.");
		var destination = new SqliteWorkingLibrary(databasePath);
		if (File.Exists(databasePath))
		{
			var info = destination.Info();
			if (!string.Equals(info.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("This working library belongs to another production config.");
			return destination;
		}
		byte[] original = File.ReadAllBytes(sourcePath); var source = new WorkingSnapshot(original);
		var archives = ReadLegacyArchives(sourcePath);
		Directory.CreateDirectory(Path.GetDirectoryName(databasePath));
		string temporary = Path.Combine(Path.GetDirectoryName(databasePath), "working-import-" + NewId() + ".sqlite");
		try
		{
			var staging = new SqliteWorkingLibrary(temporary);
			using (var connection = staging.Open(writable: true, create: true))
			{
				Execute(connection, null, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version=1;");
				using var transaction = connection.BeginTransaction();
				Execute(connection, transaction, Schema);
				var identities = FreshIds(source);
				string snapshot = StoreSnapshot(connection, transaction, source, identities, "Legacy import");
				foreach (var item in new[] { ("source_path", sourcePath), ("import_hash", source.Hash), ("import_snapshot", snapshot), ("created_utc", Now()) }) Execute(connection, transaction, "INSERT INTO metadata(key,value) VALUES($key,$value)", ("$key", item.Item1), ("$value", item.Item2));
				Execute(connection, transaction, "INSERT INTO commits(parent_id,snapshot_id,created_utc,author,note) VALUES(NULL,$snapshot,$time,NULL,'Import production config')", ("$snapshot", snapshot), ("$time", Now()));
				long head = Convert.ToInt64(Scalar(connection, transaction, "SELECT last_insert_rowid()"));
				Execute(connection, transaction, "INSERT INTO metadata(key,value) VALUES('head_commit',$head)", ("$head", head.ToString(CultureInfo.InvariantCulture)));
				foreach (var archive in archives)
				{
					var record = JsonSerializer.Deserialize<TemplateRetirementRecord>(archive.Bytes);
					// This validates the legacy snapshots, indices, and reference assignments.
					TemplateRetirement.PrepareRestore(TemplateConfigDocument.FromUtf8(record.After), record);
					var before = new WorkingSnapshot(record.Before); var after = new WorkingSnapshot(record.After);
					bool beforeIsCurrent = before.Hash == source.Hash;
					var beforeIds = InferLegacyIds(before, source, identities);
					var afterIds = beforeIsCurrent ? Arrays.ToDictionary(array => array, array => beforeIds[array].Where((_, index) => !(array == "SimpleTemplates" ? record.RemovedDefinitions : record.RemovedGroups).Contains(index)).ToList()) : InferLegacyIds(after, source, identities);
					string afterSnapshot = StoreSnapshot(connection, transaction, after, afterIds, "Imported retirement history");
					foreach (string array in Arrays)
					{
						var removed = array == "SimpleTemplates" ? record.RemovedDefinitions : record.RemovedGroups; int next = 0;
						for (int index = 0; index < beforeIds[array].Count; index++) if (!removed.Contains(index)) beforeIds[array][index] = afterIds[array][next++];
						// Removed occurrences must have identities distinct from retained ones.
						var used = new HashSet<string>(beforeIds[array].Where((_, index) => !removed.Contains(index)));
						foreach (int index in removed) { if (!used.Add(beforeIds[array][index])) { beforeIds[array][index] = NewId(); used.Add(beforeIds[array][index]); } }
					}
					string beforeSnapshot = StoreSnapshot(connection, transaction, before, beforeIds, "Imported retirement history");
					string metadata = RetirementMetadata(archive.Bytes);
					Execute(connection, transaction, "INSERT INTO retirements(id,before_snapshot,after_snapshot,metadata_json,source_path,source_hash) VALUES($id,$before,$after,$metadata,$source,$hash)", ("$id", record.Id), ("$before", beforeSnapshot), ("$after", afterSnapshot), ("$metadata", metadata), ("$source", archive.Path), ("$hash", WorkingSnapshot.HashBytes(archive.Bytes)));
				}
				if (!File.ReadAllBytes(sourcePath).AsSpan().SequenceEqual(original) || archives.Any(archive => !File.ReadAllBytes(archive.Path).AsSpan().SequenceEqual(archive.Bytes))) throw new IOException("A source file changed during import. Retry after those edits finish.");
				transaction.Commit();
			}
			if (!staging.Verify().ProductionMatchesImport || archives.Any(archive => !File.ReadAllBytes(archive.Path).AsSpan().SequenceEqual(archive.Bytes))) throw new IOException("A source changed while import was being verified. Retry the import.");
			File.Move(temporary, databasePath, overwrite: false);
			return destination;
		}
		finally { if (File.Exists(temporary)) File.Delete(temporary); }
	}
	private static readonly string[] Arrays = { "SimpleTemplates", "GroupTemplates" };
	private static Dictionary<string, List<string>> FreshIds(WorkingSnapshot snapshot) => Arrays.ToDictionary(array => array, array => snapshot.Entries.Where(entry => entry.Array == array).Select(_ => NewId()).ToList());
	private static Dictionary<string, List<string>> InferLegacyIds(WorkingSnapshot target, WorkingSnapshot current, Dictionary<string, List<string>> ids)
	{
		var result = FreshIds(target);
		foreach (string array in Arrays)
		{
			var old = current.Entries.Where(entry => entry.Array == array).ToArray(); var next = target.Entries.Where(entry => entry.Array == array).ToArray(); var used = new HashSet<int>();
			foreach (var entry in next)
			{
				var exact = old.Where(candidate => !used.Contains(candidate.Ordinal) && candidate.Bytes.AsSpan().SequenceEqual(entry.Bytes)).ToArray();
				var sameName = old.Where(candidate => !used.Contains(candidate.Ordinal) && string.Equals(candidate.Name, entry.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
				var match = exact.FirstOrDefault() ?? (sameName.Length == 1 && next.Count(candidate => string.Equals(candidate.Name, entry.Name, StringComparison.OrdinalIgnoreCase)) == 1 ? sameName[0] : null);
				if (match != null) { result[array][entry.Ordinal] = ids[array][match.Ordinal]; used.Add(match.Ordinal); }
			}
		}
		return result;
	}
	private static List<(string Path, byte[] Bytes)> ReadLegacyArchives(string source)
	{
		string directory = TemplateRetirementStore.ArchiveDirectory(source); var result = new List<(string, byte[])>(); var ids = new HashSet<string>();
		if (!Directory.Exists(directory)) return result;
		foreach (string path in Directory.EnumerateFiles(directory, "*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
		{
			byte[] bytes = File.ReadAllBytes(path); var record = JsonSerializer.Deserialize<TemplateRetirementRecord>(bytes);
			if (record?.FormatVersion != 1 || string.IsNullOrWhiteSpace(record.Name) || record.Kind is not ("Simple" or "Group") || record.Before == null || record.After == null || !Guid.TryParseExact(record.Id, "N", out _) || !string.Equals(Path.GetFileNameWithoutExtension(path), record.Id, StringComparison.OrdinalIgnoreCase) || !string.Equals(record.LibraryFileName, Path.GetFileName(source), StringComparison.OrdinalIgnoreCase) || !ids.Add(record.Id)) throw new InvalidDataException("Unsupported or mismatched retirement archive: " + path);
			result.Add((path, bytes));
		}
		return result;
	}
	private static string RetirementMetadata(byte[] bytes)
	{
		var metadata = JsonNode.Parse(bytes).AsObject(); metadata.Remove("Before"); metadata.Remove("After"); return metadata.ToJsonString();
	}
	private static string StoreBlob(SqliteConnection connection, SqliteTransaction transaction, byte[] bytes)
	{
		string hash = WorkingSnapshot.HashBytes(bytes); Execute(connection, transaction, "INSERT OR IGNORE INTO contents(hash,bytes) VALUES($hash,$bytes)", ("$hash", hash), ("$bytes", bytes)); return hash;
	}
	private static string StoreSnapshot(SqliteConnection connection, SqliteTransaction transaction, WorkingSnapshot snapshot, Dictionary<string, List<string>> ids, string note)
	{
		foreach (string array in Arrays) if (ids[array].Count != snapshot.Entries.Count(entry => entry.Array == array) || ids[array].Distinct().Count() != ids[array].Count) throw new InvalidDataException("Working entry identities are inconsistent.");
		string identityHash = WorkingSnapshot.HashBytes(Encoding.UTF8.GetBytes(string.Join("|", Arrays.SelectMany(array => ids[array]))));
		string existing = Convert.ToString(Scalar(connection, transaction, "SELECT id FROM snapshots WHERE content_hash=$hash AND identity_hash=$identity", ("$hash", snapshot.Hash), ("$identity", identityHash)));
		if (!string.IsNullOrEmpty(existing)) return existing;
		string id = NewId();
		Execute(connection, transaction, "INSERT INTO snapshots(id,content_hash,identity_hash,byte_count) VALUES($id,$hash,$identity,$size)", ("$id", id), ("$hash", snapshot.Hash), ("$identity", identityHash), ("$size", snapshot.Bytes.Length));
		for (int index = 0; index < snapshot.Pieces.Count; index++)
		{
			var piece = snapshot.Pieces[index]; string hash = StoreBlob(connection, transaction, piece.Bytes);
			Execute(connection, transaction, "INSERT INTO pieces(snapshot_id,ordinal,content_hash) VALUES($snapshot,$ordinal,$hash)", ("$snapshot", id), ("$ordinal", index), ("$hash", hash));
		}
		foreach (var entry in snapshot.Entries)
		{
			string template = ids[entry.Array][entry.Ordinal], hash = StoreBlob(connection, transaction, entry.Bytes);
			Execute(connection, transaction, "INSERT OR IGNORE INTO templates(id,kind) VALUES($id,$kind)", ("$id", template), ("$kind", entry.Array));
			string revision = Convert.ToString(Scalar(connection, transaction, "SELECT id FROM revisions WHERE template_id=$template AND content_hash=$hash", ("$template", template), ("$hash", hash)));
			if (string.IsNullOrEmpty(revision))
			{
				revision = NewId(); Execute(connection, transaction, "INSERT INTO revisions(id,template_id,content_hash,name,category,created_utc,note) VALUES($id,$template,$hash,$name,$category,$time,$note)", ("$id", revision), ("$template", template), ("$hash", hash), ("$name", entry.Name), ("$category", entry.Category), ("$time", Now()), ("$note", note));
			}
			Execute(connection, transaction, "INSERT INTO snapshot_entries(snapshot_id,kind,ordinal,template_id,revision_id) VALUES($snapshot,$kind,$ordinal,$template,$revision)", ("$snapshot", id), ("$kind", entry.Array), ("$ordinal", entry.Ordinal), ("$template", template), ("$revision", revision));
		}
		var config = TemplateConfigDocument.FromUtf8(snapshot.Bytes).ReadConfig(); var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		for (int group = 0; group < config.GroupTemplates.Count; group++)
			for (int part = 0; part < (config.GroupTemplates[group]?.SimpleTemplates?.Count ?? 0); part++)
			{
				var reference = config.GroupTemplates[group].SimpleTemplates[part];
				int? definition = reference != null && resolved.TryGetValue(reference, out var assigned) ? config.SimpleTemplates.IndexOf(assigned) : null;
				Execute(connection, transaction, "INSERT INTO group_parts(snapshot_id,group_ordinal,part_ordinal,definition_ordinal) VALUES($snapshot,$group,$part,$definition)", ("$snapshot", id), ("$group", group), ("$part", part), ("$definition", definition));
			}
		return id;
	}
	private static byte[] ReadSnapshot(SqliteConnection connection, string snapshot, SqliteTransaction transaction = null)
	{
		using var command = Command(connection, transaction, "SELECT c.hash,c.bytes FROM pieces p JOIN contents c ON c.hash=p.content_hash WHERE p.snapshot_id=$snapshot ORDER BY p.ordinal", ("$snapshot", snapshot));
		using var reader = command.ExecuteReader(); using var output = new MemoryStream();
		while (reader.Read()) { byte[] bytes = (byte[])reader[1]; if (WorkingSnapshot.HashBytes(bytes) != reader.GetString(0)) throw new InvalidDataException("A working-library content block failed verification."); output.Write(bytes); }
		byte[] result = output.ToArray(); string expected = Convert.ToString(Scalar(connection, transaction, "SELECT content_hash FROM snapshots WHERE id=$id", ("$id", snapshot)));
		if (string.IsNullOrEmpty(expected) || WorkingSnapshot.HashBytes(result) != expected) throw new InvalidDataException("The working snapshot could not be reconstructed exactly.");
		return result;
	}
	public Dictionary<string, List<string>> SnapshotIds(string snapshot)
	{
		using var connection = Open(); return ReadIds(connection, snapshot);
	}
	private static Dictionary<string, List<string>> ReadIds(SqliteConnection connection, string snapshot, SqliteTransaction transaction = null)
	{
		var ids = Arrays.ToDictionary(array => array, _ => new List<string>());
		using var command = Command(connection, transaction, "SELECT kind,template_id FROM snapshot_entries WHERE snapshot_id=$snapshot ORDER BY kind,ordinal", ("$snapshot", snapshot)); using var reader = command.ExecuteReader();
		while (reader.Read()) ids[reader.GetString(0)].Add(reader.GetString(1)); return ids;
	}
	public WorkingLibraryInfo Info()
	{
		using var connection = Open(); return Info(connection);
	}
	private WorkingLibraryInfo Info(SqliteConnection connection, SqliteTransaction transaction = null)
	{
		long head = long.Parse(Meta(connection, "head_commit", transaction), CultureInfo.InvariantCulture); string snapshot = Convert.ToString(Scalar(connection, transaction, "SELECT snapshot_id FROM commits WHERE id=$id", ("$id", head)));
		return new(DatabasePath, _useConfiguredDestination ? _productionPath : Meta(connection, "source_path", transaction), Meta(connection, "import_hash", transaction), Meta(connection, "import_snapshot", transaction), head, snapshot, Convert.ToInt32(Scalar(connection, transaction, "SELECT COUNT(*) FROM snapshot_entries WHERE snapshot_id=$id", ("$id", snapshot))), Convert.ToInt32(Scalar(connection, transaction, "SELECT COUNT(*) FROM retirements")));
	}
	public void BackupTo(string destination)
	{
		destination = Path.GetFullPath(destination);
		if (new Uri(destination).IsUnc || new DriveInfo(Path.GetPathRoot(destination)).DriveType == DriveType.Network) throw new IOException("SQLite backups must be staged locally before transfer to a shared library.");
		using var reserved = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite); reserved.Close();
		try { using var source = Open(); using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()); target.Open(); source.BackupDatabase(target); }
		catch { File.Delete(destination); throw; }
	}
	public TemplateConfigDocument ReadDocument()
	{
		using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: true); var info = Info(connection, transaction);
		return TemplateConfigDocument.FromWorking(ReadSnapshot(connection, info.SnapshotId, transaction), info.SourcePath, new WorkingDocumentState { DatabasePath = DatabasePath, CommitId = info.CommitId, SnapshotId = info.SnapshotId, EntryIds = ReadIds(connection, info.SnapshotId, transaction) });
	}
	public void Save(TemplateConfigDocument document, string note, TemplateRetirementRecord retirement = null, RetiredTemplateEntry restore = null)
	{
		if ((retirement != null || restore != null) && NamedDraftWorkspace.IsDraft(DatabasePath))
			throw new InvalidOperationException("Retire and restore templates from a shared checkout. Named drafts can edit the working template content.");
		if (!document.IsWorkingLibrary || !string.Equals(document.WorkingDatabasePath, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The document belongs to another working library.");
		using var connection = Open(writable: true); using var transaction = connection.BeginTransaction();
		long head = long.Parse(Meta(connection, "head_commit", transaction), CultureInfo.InvariantCulture);
		if (head != document.WorkingState.CommitId || Convert.ToString(Scalar(connection, transaction, "SELECT snapshot_id FROM commits WHERE id=$id", ("$id", head))) != document.WorkingState.SnapshotId) throw new IOException("The working library changed. Reopen this operation before saving.");
		if (retirement != null)
		{
			string beforeHash = Convert.ToString(Scalar(connection, transaction, "SELECT content_hash FROM snapshots WHERE id=$id", ("$id", document.WorkingState.SnapshotId)));
			if (retirement.Before == null || retirement.After == null || WorkingSnapshot.HashBytes(retirement.Before) != beforeHash || !document.GetUtf8().AsSpan().SequenceEqual(retirement.After)) throw new InvalidDataException("The retirement snapshots do not match the working revision.");
		}
		if (restore != null && !string.Equals(Path.GetFullPath(restore.Path), DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("The retirement record belongs to another working library.");
		if (!document.HasChanges) return;
		string snapshot = StoreSnapshot(connection, transaction, new WorkingSnapshot(document.GetUtf8()), document.WorkingState.EntryIds, note);
		Execute(connection, transaction, "INSERT INTO commits(parent_id,snapshot_id,created_utc,author,note) VALUES($parent,$snapshot,$time,$author,$note)", ("$parent", head), ("$snapshot", snapshot), ("$time", Now()), ("$author", Environment.UserName), ("$note", note));
		long commit = Convert.ToInt64(Scalar(connection, transaction, "SELECT last_insert_rowid()"));
		Execute(connection, transaction, "UPDATE metadata SET value=$value WHERE key='head_commit'", ("$value", commit.ToString(CultureInfo.InvariantCulture)));
		if (retirement != null)
		{
			retirement.LibraryFileName = Path.GetFileName(document.SourcePath); retirement.State = "Retired";
			Execute(connection, transaction, "INSERT INTO retirements(id,before_snapshot,after_snapshot,metadata_json,source_path,source_hash) VALUES($id,$before,$after,$metadata,NULL,NULL)", ("$id", retirement.Id), ("$before", document.WorkingState.SnapshotId), ("$after", snapshot), ("$metadata", RetirementMetadata(JsonSerializer.SerializeToUtf8Bytes(retirement))));
		}
		if (restore != null)
		{
			string current = Convert.ToString(Scalar(connection, transaction, "SELECT metadata_json FROM retirements WHERE id=$id", ("$id", restore.Record.Id)));
			if (current != Encoding.UTF8.GetString(restore.LoadedBytes)) throw new IOException("The retirement record changed. Refresh the list before restoring.");
			var metadata = JsonNode.Parse(current).AsObject();
			if (metadata["RestoredAt"] != null) throw new InvalidOperationException("This retirement has already been restored.");
			metadata["State"] = "Restored"; metadata["RestoredAt"] = JsonSerializer.SerializeToNode(DateTimeOffset.Now);
			Execute(connection, transaction, "UPDATE retirements SET metadata_json=$metadata WHERE id=$id", ("$metadata", metadata.ToJsonString()), ("$id", restore.Record.Id));
		}
		transaction.Commit(); document.AcceptWorkingSave(commit, snapshot);
	}
	public IReadOnlyList<RetiredTemplateEntry> Retirements()
	{
		using var connection = Open(); var info = Info(connection); string headHash = Convert.ToString(Scalar(connection, null, "SELECT content_hash FROM snapshots WHERE id=$id", ("$id", info.SnapshotId)));
		using var command = Command(connection, null, "SELECT r.metadata_json,r.before_snapshot,r.after_snapshot,s.content_hash FROM retirements r JOIN snapshots s ON s.id=r.before_snapshot"); using var reader = command.ExecuteReader(); var result = new List<RetiredTemplateEntry>();
		while (reader.Read())
		{
			byte[] bytes = Encoding.UTF8.GetBytes(reader.GetString(0)); var record = JsonSerializer.Deserialize<TemplateRetirementRecord>(bytes); record.WorkingBeforeSnapshotId = reader.GetString(1); record.WorkingAfterSnapshotId = reader.GetString(2);
			result.Add(new(DatabasePath, record, bytes, headHash == reader.GetString(3)));
		}
		return result.OrderByDescending(entry => entry.Record.RetiredAt).ToArray();
	}
	internal byte[] ReadSnapshotBytes(string snapshot)
	{
		using var connection = Open();
		return ReadSnapshot(connection, snapshot);
	}
	internal void ValidateNamedDraftMerge(TemplateConfigDocument current, TemplateConfigDocument merged)
	{
		var before = current.WorkingState.EntryIds.Values.SelectMany(ids => ids).ToHashSet();
		var after = merged.WorkingState.EntryIds.Values.SelectMany(ids => ids).ToHashSet();
		if (!merged.HasChanges && !current.WorkingState.EntryIds.All(item => item.Value.SequenceEqual(merged.WorkingState.EntryIds[item.Key])))
			throw new InvalidOperationException("This merge changes library identities without changing template content. Rename the conflicting draft template and review again.");
		foreach (var retirement in Retirements().Where(item => item.Record.State == "Retired" && !item.Record.RestoredAt.HasValue))
		{
			var ids = SnapshotIds(retirement.Record.WorkingBeforeSnapshotId);
			bool group = retirement.Kind == "Group";
			string root = group ? ids["GroupTemplates"][retirement.Record.RemovedGroups.Single()] : ids["SimpleTemplates"][retirement.Record.RemovedDefinitions.Single()];
			bool bringsBackRetiredPart = retirement.Record.RemovedDefinitions.Select(index => ids["SimpleTemplates"][index])
				.Any(id => !before.Contains(id) && after.Contains(id));
			if (before.Contains(root) != after.Contains(root) || bringsBackRetiredPart)
				throw new InvalidOperationException($"'{retirement.Name}' is retired in the shared library. Keep the shared choice or restore it through Retired Templates before checking in.");
		}
	}
	public RetiredTemplateEntry Hydrate(RetiredTemplateEntry entry)
	{
		var current = Retirements().Single(item => item.Record.Id == entry.Record.Id);
		if (!current.LoadedBytes.AsSpan().SequenceEqual(entry.LoadedBytes)) throw new IOException("The retirement record changed. Refresh the list.");
		using var connection = Open(); current.Record.Before = ReadSnapshot(connection, current.Record.WorkingBeforeSnapshotId); current.Record.After = ReadSnapshot(connection, current.Record.WorkingAfterSnapshotId); return current;
	}
	public WorkingVerification Verify()
	{
		using var connection = Open();
		if (Convert.ToString(Scalar(connection, null, "PRAGMA integrity_check")) != "ok") throw new InvalidDataException("SQLite integrity verification failed.");
		using (var foreign = Command(connection, null, "PRAGMA foreign_key_check")) using (var errors = foreign.ExecuteReader()) if (errors.Read()) throw new InvalidDataException("Working-library relationships failed verification.");
		var snapshots = new List<string>(); using (var command = Command(connection, null, "SELECT id FROM snapshots")) using (var reader = command.ExecuteReader()) while (reader.Read()) snapshots.Add(reader.GetString(0));
		int links = 0, templates = 0;
		foreach (string id in snapshots)
		{
			var snapshot = new WorkingSnapshot(ReadSnapshot(connection, id)); var ids = ReadIds(connection, id);
			string identity = WorkingSnapshot.HashBytes(Encoding.UTF8.GetBytes(string.Join("|", Arrays.SelectMany(array => ids[array]))));
			if (identity != Convert.ToString(Scalar(connection, null, "SELECT identity_hash FROM snapshots WHERE id=$id", ("$id", id)))) throw new InvalidDataException("Working template identities failed verification.");
			if (Convert.ToInt64(Scalar(connection, null, "SELECT COUNT(*) FROM snapshot_entries e JOIN revisions r ON r.id=e.revision_id JOIN templates t ON t.id=e.template_id WHERE e.snapshot_id=$id AND (r.template_id<>e.template_id OR t.kind<>e.kind)", ("$id", id))) != 0) throw new InvalidDataException("A working revision belongs to the wrong template.");
			foreach (var entry in snapshot.Entries)
			{
				string hash = Convert.ToString(Scalar(connection, null, "SELECT r.content_hash FROM snapshot_entries e JOIN revisions r ON r.id=e.revision_id WHERE e.snapshot_id=$snapshot AND e.kind=$kind AND e.ordinal=$ordinal", ("$snapshot", id), ("$kind", entry.Array), ("$ordinal", entry.Ordinal)));
				if (hash != WorkingSnapshot.HashBytes(entry.Bytes)) throw new InvalidDataException("An exported definition does not match its stored revision."); templates++;
			}
			if (snapshot.Entries.Count != ids.Values.Sum(list => list.Count)) throw new InvalidDataException("Exported entry counts do not match the snapshot manifest.");
			var config = TemplateConfigDocument.FromUtf8(snapshot.Bytes).ReadConfig(); var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
			using var command = Command(connection, null, "SELECT group_ordinal,part_ordinal,definition_ordinal FROM group_parts WHERE snapshot_id=$id", ("$id", id)); using var reader = command.ExecuteReader();
			int count = 0;
			while (reader.Read())
			{
				var part = config.GroupTemplates[reader.GetInt32(0)].SimpleTemplates[reader.GetInt32(1)]; int? expected = part != null && resolved.TryGetValue(part, out var definition) ? config.SimpleTemplates.IndexOf(definition) : null;
				int? actual = reader.IsDBNull(2) ? null : reader.GetInt32(2); if (expected != actual) throw new InvalidDataException("A repeated-name part changed its legacy definition assignment."); count++;
			}
			if (count != config.GroupTemplates.Sum(group => group?.SimpleTemplates?.Count ?? 0)) throw new InvalidDataException("Group dependency counts do not match legacy export."); links += count;
		}
		var info = Info(connection); bool imported = WorkingSnapshot.HashBytes(ReadSnapshot(connection, info.ImportSnapshot)) == info.ImportHash;
		if (!imported) throw new InvalidDataException("The imported production snapshot failed byte verification.");
		if (Convert.ToInt32(Scalar(connection, null, "PRAGMA user_version")) == 2)
		{
			var active = Release(connection, Meta(connection, "production_release_id"));
			if (!active.CanRollback) throw new InvalidDataException("The recorded production release has an invalid status.");
			using var releases = Command(connection, null, "SELECT snapshot_id,content_hash,previous_bytes_hash FROM releases"); using var reader = releases.ExecuteReader();
			while (reader.Read())
			{
				if (WorkingSnapshot.HashBytes(ReadSnapshot(connection, reader.GetString(0))) != reader.GetString(1)) throw new InvalidDataException("A release artifact failed byte verification.");
				if (!reader.IsDBNull(2)) { string hash = reader.GetString(2); var bytes = (byte[])Scalar(connection, null, "SELECT bytes FROM contents WHERE hash=$hash", ("$hash", hash)); if (WorkingSnapshot.HashBytes(bytes) != hash) throw new InvalidDataException("A publication recovery artifact failed byte verification."); }
			}
		}
		return new(snapshots.Count, templates, links, imported, File.Exists(info.SourcePath) && WorkingSnapshot.HashBytes(File.ReadAllBytes(info.SourcePath)) == info.ImportHash);
	}
	public void ValidatePreviewDestination(string path)
	{
		path = Path.GetFullPath(path);
		bool IsDestination(string other) => !string.IsNullOrWhiteSpace(other) &&
			string.Equals(path, Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);
		using var connection = Open();
		if (IsDestination(Meta(connection, "source_path")) || IsDestination(_productionPath) || IsDestination(DatabasePath) ||
			!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
			throw new IOException("Choose a separate JSON file for the working preview. Use Library History and Publishing to publish production.");
	}
	public void ExportPreview(string path, bool overwrite = false)
	{
		ValidatePreviewDestination(path);
		Verify(); byte[] bytes = ReadDocument().GetUtf8(); AtomicFileService.WriteAllBytes(path, bytes, overwrite);
	}
	private const string Schema = """
        CREATE TABLE metadata(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE contents(hash TEXT PRIMARY KEY, bytes BLOB NOT NULL);
        CREATE TABLE snapshots(id TEXT PRIMARY KEY, content_hash TEXT NOT NULL, identity_hash TEXT NOT NULL, byte_count INTEGER NOT NULL, UNIQUE(content_hash,identity_hash));
        CREATE TABLE pieces(snapshot_id TEXT NOT NULL REFERENCES snapshots(id),ordinal INTEGER NOT NULL,content_hash TEXT NOT NULL REFERENCES contents(hash),PRIMARY KEY(snapshot_id,ordinal));
        CREATE TABLE templates(id TEXT PRIMARY KEY,kind TEXT NOT NULL);
        CREATE TABLE revisions(id TEXT PRIMARY KEY,template_id TEXT NOT NULL REFERENCES templates(id),content_hash TEXT NOT NULL REFERENCES contents(hash),name TEXT NOT NULL,category TEXT NOT NULL,created_utc TEXT NOT NULL,note TEXT NOT NULL,UNIQUE(template_id,content_hash));
        CREATE TABLE snapshot_entries(snapshot_id TEXT NOT NULL REFERENCES snapshots(id),kind TEXT NOT NULL,ordinal INTEGER NOT NULL,template_id TEXT NOT NULL REFERENCES templates(id),revision_id TEXT NOT NULL REFERENCES revisions(id),PRIMARY KEY(snapshot_id,kind,ordinal),UNIQUE(snapshot_id,template_id));
        CREATE TABLE group_parts(snapshot_id TEXT NOT NULL REFERENCES snapshots(id),group_ordinal INTEGER NOT NULL,part_ordinal INTEGER NOT NULL,definition_ordinal INTEGER NULL,PRIMARY KEY(snapshot_id,group_ordinal,part_ordinal));
        CREATE TABLE commits(id INTEGER PRIMARY KEY AUTOINCREMENT,parent_id INTEGER REFERENCES commits(id),snapshot_id TEXT NOT NULL REFERENCES snapshots(id),created_utc TEXT NOT NULL,author TEXT NULL,note TEXT NOT NULL);
        CREATE TABLE retirements(id TEXT PRIMARY KEY,before_snapshot TEXT NOT NULL REFERENCES snapshots(id),after_snapshot TEXT NOT NULL REFERENCES snapshots(id),metadata_json TEXT NOT NULL,source_path TEXT NULL,source_hash TEXT NULL);
        """;
}
