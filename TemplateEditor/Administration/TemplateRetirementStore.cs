using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record RetiredTemplateEntry(string Path, TemplateRetirementRecord Record, byte[] LoadedBytes, bool AlreadyActive = false)
{
	public string Name => Record.Name;
	public string Kind => Record.Kind;
	public string Retired => Record.RetiredAt.ToLocalTime().ToString("g");
	public string Status => Record.RestoredAt.HasValue ? "Restored" : AlreadyActive ? Record.State == "Prepared" ? "Retirement not applied" : "Active - recovered status" : Record.State == "Prepared" ? "Recovery record - review before restoring" : "Retired";
	public bool CanRestore => !Record.RestoredAt.HasValue && !AlreadyActive;
}

internal static class TemplateRetirementStore
{
	public static string ArchiveDirectory(string library) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(library)), "RetiredTemplates", Path.GetFileName(library));
	public static IReadOnlyList<RetiredTemplateEntry> List(string library)
	{
		if (TemplateWorkingLibrary.Exists(library)) return TemplateWorkingLibrary.Open(library).Retirements();
		string directory = ArchiveDirectory(library);
		if (!Directory.Exists(directory)) return Array.Empty<RetiredTemplateEntry>();
		var entries = new List<RetiredTemplateEntry>();
		byte[] active = File.ReadAllBytes(library);
		foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
		{
			byte[] bytes = File.ReadAllBytes(path);
			TemplateRetirementRecord record;
			try { record = JsonSerializer.Deserialize<TemplateRetirementRecord>(bytes); }
			catch (JsonException exception) { throw new IOException($"Retirement archive '{Path.GetFileName(path)}' is unreadable. The active library was not changed.", exception); }
			if (record?.FormatVersion != 1 || !Guid.TryParseExact(record.Id, "N", out _) || !string.Equals(Path.GetFileNameWithoutExtension(path), record.Id, StringComparison.OrdinalIgnoreCase) || !string.Equals(record.LibraryFileName, Path.GetFileName(library), StringComparison.OrdinalIgnoreCase)) throw new IOException($"Retirement archive '{Path.GetFileName(path)}' does not match this library or has an unsupported format.");
			entries.Add(new(path, record, bytes, record.Before != null && active.AsSpan().SequenceEqual(record.Before)));
		}
		return entries.OrderByDescending(entry => entry.Record.RetiredAt).ToArray();
	}

	public static string Retire(TemplateRetirementPlan plan)
	{
		if (plan.Proposed.IsWorkingLibrary)
		{
			new SqliteWorkingLibrary(plan.Proposed.WorkingDatabasePath).Save(plan.Proposed, "Retire template: " + plan.Record.Name, retirement: plan.Record); return null;
		}
		string library = plan.Proposed.SourcePath ?? throw new InvalidOperationException("Retirement requires a saved library.");
		if (!plan.Proposed.GetUtf8().AsSpan().SequenceEqual(plan.Record.After)) throw new InvalidOperationException("The retirement draft no longer matches its recovery record.");
		plan.Record.LibraryFileName = Path.GetFileName(library);
		string path = Path.Combine(ArchiveDirectory(library), plan.Record.Id + ".json");
		// Persist a recovery record before touching the library. A failed config write
		// leaves a Prepared record that can be inspected without losing the original.
		byte[] prepared = JsonSerializer.SerializeToUtf8Bytes(plan.Record);
		AtomicFileService.WriteAllBytes(path, prepared, overwrite: false);
		plan.Proposed.Save();
		plan.Record.State = "Retired";
		return UpdateStatus(path, plan.Record, prepared);
	}

	public static string Restore(RetiredTemplateEntry entry, TemplateRetirementPlan plan)
	{
		if (plan.Proposed.IsWorkingLibrary)
		{
			new SqliteWorkingLibrary(plan.Proposed.WorkingDatabasePath).Save(plan.Proposed, "Restore template: " + entry.Record.Name, restore: entry); return null;
		}
		string library = plan.Proposed.SourcePath ?? throw new InvalidOperationException("Restore requires a saved library.");
		if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(entry.Path)), ArchiveDirectory(library), StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetFileNameWithoutExtension(entry.Path), entry.Record.Id, StringComparison.OrdinalIgnoreCase)) throw new IOException("The retirement archive does not belong to this library.");
		if (!File.ReadAllBytes(entry.Path).AsSpan().SequenceEqual(entry.LoadedBytes)) throw new IOException("The retirement archive changed. Refresh the retired-template list before restoring.");
		if (!entry.CanRestore) throw new InvalidOperationException("This retirement record is already active or restored. Refresh the list.");
		plan.Proposed.Save();
		entry.Record.State = "Restored"; entry.Record.RestoredAt = DateTimeOffset.Now;
		return UpdateStatus(entry.Path, entry.Record, entry.LoadedBytes);
	}

	private static string UpdateStatus(string path, TemplateRetirementRecord record, byte[] expected)
	{
		try
		{
			if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected)) throw new IOException("The archive changed while the library was being saved; its newer contents were retained.");
			AtomicFileService.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(record)); return null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return "The library was saved, but the retirement record's status could not be updated: " + exception.Message + " Check the recovery record at " + path;
		}
	}
}
