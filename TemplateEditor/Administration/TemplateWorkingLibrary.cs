using System;
using System.IO;
using System.Text;

namespace TemplateEditor.Administration;

internal static class TemplateWorkingLibrary
{
	private static readonly System.Collections.Generic.Dictionary<string, PortableWorkingLibrary> Sessions = new(StringComparer.OrdinalIgnoreCase);
	private static readonly System.Collections.Generic.Dictionary<string, NamedDraftWorkspace> DraftSessions = new(StringComparer.OrdinalIgnoreCase);
	public static string SelectedPath => AddinConfiguration.Settings?.WorkingLibraryFilePath;
	public static NamedDraftWorkspace Drafts()
	{
		var portable = Selected();
		lock (Sessions)
		{
			if (!DraftSessions.TryGetValue(portable.MasterPath, out var drafts)) DraftSessions[portable.MasterPath] = drafts = new NamedDraftWorkspace(portable);
			return drafts;
		}
	}
	public static string ActiveDraftName => string.IsNullOrWhiteSpace(SelectedPath) ? null : Drafts().Active?.Name;
	public static string StatusLabel
	{
		get
		{
			try { return ActiveDraftName is string name ? "Draft: " + name : string.IsNullOrWhiteSpace(SelectedPath) ? "Local library" : Selected().IsCheckedOut ? "Checked out" : Selected().HasRecovery ? "Recovery retained" : "Read-only snapshot"; }
			catch { return "Library unavailable"; }
		}
	}
	public static PortableWorkingLibrary Selected(string path = null)
	{
		path = Path.GetFullPath(path ?? SelectedPath ?? throw new InvalidOperationException("Select a SQLite working library in Template Settings > Working Library first."));
		lock (Sessions) { if (!Sessions.TryGetValue(path, out var session)) Sessions[path] = session = new(path, Path.Combine(AddinConfiguration.LocalUserDataDirectoryPath, "LibraryCheckouts")); return session; }
	}
	public static bool HasPendingCheckout(string path) => !string.IsNullOrWhiteSpace(path) && Selected(path).HasRecovery;
	public static void CloseSessions() { lock (Sessions) { foreach (var draft in DraftSessions.Values) draft.Dispose(); foreach (var session in Sessions.Values) session.Dispose(); } }
	public static string DatabaseFor(string productionPath)
	{
		string path = Path.GetFullPath(productionPath);
		string key = WorkingSnapshot.HashBytes(Encoding.UTF8.GetBytes(path.ToUpperInvariant())).Substring(0, 20);
		return Path.Combine(AddinConfiguration.LocalUserDataDirectoryPath, "WorkingLibraries", Path.GetFileNameWithoutExtension(path) + "_" + key + ".sqlite");
	}
	public static SqliteWorkingLibrary Open(string productionPath) => string.IsNullOrWhiteSpace(SelectedPath) ? SqliteWorkingLibrary.Import(productionPath, DatabaseFor(productionPath)) : new SqliteWorkingLibrary(Drafts().ActivePath ?? Selected().EnsureSnapshot(), productionPath, useConfiguredDestination: true);
	public static TemplateConfigDocument Load(string productionPath) => Open(productionPath).ReadDocument();
	public static TemplateConfig ReadBrowser(string productionPath)
	{
		var library = Open(productionPath); var document = library.ReadDocument(); var config = document.ReadConfig();
		try { config.BrowseCatalog = library.ReadBrowseCatalog(document); }
		catch (Exception exception) { LogService.LogException("Template lifecycle status could not be loaded. Reload Templates to retry.", exception); }
		return config;
	}
	public static bool Exists(string productionPath) => string.IsNullOrWhiteSpace(SelectedPath) ? !string.IsNullOrWhiteSpace(productionPath) && File.Exists(DatabaseFor(productionPath)) : File.Exists(Selected().LocalPath) || File.Exists(SelectedPath);
	public static RetiredTemplateEntry Hydrate(RetiredTemplateEntry entry, TemplateConfigDocument document) => document.IsWorkingLibrary ? new SqliteWorkingLibrary(document.WorkingDatabasePath).Hydrate(entry) : entry;
	public static string SavedMessage(TemplateConfigDocument document, string action) => document.IsWorkingLibrary ? action + " Working revision " + document.WorkingState.CommitId + " saved locally. " + (File.Exists(document.WorkingDatabasePath + ".portable.json") || NamedDraftWorkspace.IsDraft(document.WorkingDatabasePath) ? "Check in to share these changes. " : "") + "Production JSON is unchanged." : action + " Previous config archived at:\n" + document.LastBackupPath;
}
