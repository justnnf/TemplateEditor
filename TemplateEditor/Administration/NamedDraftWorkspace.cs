using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record NamedDraft(string Id, string Name, string Generation, long BaseCommit, string BaseSnapshot, DateTimeOffset UpdatedUtc)
{
    public string Updated => UpdatedUtc.ToLocalTime().ToString("g");
}

internal sealed record DraftCheckInReview(NamedDraft Draft, TemplateConfigDocument Baseline, TemplateConfigDocument Local,
    TemplateConfigDocument Shared, NamedDraftMerge Merge);

internal sealed class NamedDraftWorkspace : IDisposable
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> WritableDrafts = new(StringComparer.OrdinalIgnoreCase);
    private readonly PortableWorkingLibrary _portable;
    private readonly string _root;
    private FileStream _lease;
    public NamedDraft Active { get; private set; }
    public string ActivePath => Active == null ? null : Database(Active);
    public bool HasCheckout => _portable.IsCheckedOut || _portable.HasRecovery;

    public NamedDraftWorkspace(PortableWorkingLibrary portable)
    {
        _portable = portable;
        _root = Path.Combine(Path.GetDirectoryName(portable.LocalPath), "Drafts");
    }

    private string Folder(string id) => Path.Combine(_root, ValidateId(id));
    private string Descriptor(string id) => Path.Combine(Folder(id), "draft.json");
    private string Database(NamedDraft draft) => Path.Combine(Folder(draft.Id), ValidateId(draft.Generation) + ".sqlite");
    private static string ValidateId(string id) => Guid.TryParseExact(id, "N", out var guid) ? guid.ToString("N") : throw new InvalidDataException("Invalid draft identity.");
    private NamedDraft Read(string id)
    {
        var draft = JsonSerializer.Deserialize<NamedDraft>(File.ReadAllBytes(Descriptor(id)));
        if (draft?.Id != id || !File.Exists(Database(draft))) throw new InvalidDataException("This draft is incomplete.");
        return draft;
    }
    private void Write(NamedDraft draft) => AtomicFileService.WriteAllBytes(Descriptor(draft.Id),
        JsonSerializer.SerializeToUtf8Bytes(draft), overwrite: File.Exists(Descriptor(draft.Id)));

    public IReadOnlyList<NamedDraft> List() => !Directory.Exists(_root) ? Array.Empty<NamedDraft>() : Directory.EnumerateDirectories(_root)
        .Select(Path.GetFileName).Where(id => Guid.TryParseExact(id, "N", out _) && File.Exists(Descriptor(id)))
        .Select(Read).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    public NamedDraft Create(string name, bool fromCheckout = false)
    {
        if (!fromCheckout) RequireSharedMode();
        name = name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) throw new ArgumentException("Enter a draft name of up to 80 characters.");
        Directory.CreateDirectory(_root);
        using var names = new FileStream(Path.Combine(_root, "names.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (List().Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("You already have a draft with that name for this library.");
        using var transfer = new Transfer(_portable.MasterPath);
        transfer.Library.Refresh();
        var source = new SqliteWorkingLibrary(transfer.Library.LocalPath);
        var info = source.Info();
        var draft = new NamedDraft(Guid.NewGuid().ToString("N"), name, Guid.NewGuid().ToString("N"), info.CommitId, info.SnapshotId, DateTimeOffset.UtcNow);
        if (fromCheckout)
        {
            var local = new SqliteWorkingLibrary(_portable.LocalPath);
            _portable.ConvertCheckoutToDraft(transfer.Library.LocalPath, () =>
            {
                if (!source.RecordedPublicationStates().SequenceEqual(local.RecordedPublicationStates()) ||
                    !source.Retirements().Select(item => Convert.ToBase64String(item.LoadedBytes)).SequenceEqual(local.Retirements().Select(item => Convert.ToBase64String(item.LoadedBytes))))
                    throw new IOException("This checkout has publication or retirement records to share. Check it in from Working Library before creating a named draft.");
                if (!local.HasWorkingAncestor(info.CommitId, info.SnapshotId))
                    throw new IOException("The checkout does not contain its starting shared save. Save a recovery copy before releasing it.");
                Seed(local, draft);
                Write(draft);
            });
        }
        else
        {
            Seed(source, draft);
            Write(draft);
        }
        Open(draft.Id);
        return draft;
    }

    private void RequireSharedMode()
    {
        if (_portable.HasRecovery || _portable.IsCheckedOut)
            throw new IOException("Finish the shared checkout or save its recovery copy before opening a named draft.");
    }

    public void Open(string id)
    {
        RequireSharedMode();
        if (Active?.Id == id) return;
        string folder = Folder(id);
        var lease = new FileStream(Path.Combine(folder, "draft.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var draft = Read(id);
            new SqliteWorkingLibrary(Database(draft)).Verify();
            Dispose();
            Active = draft;
            _lease = lease;
            lock (Gate) WritableDrafts.Add(ActivePath);
        }
        catch { lease.Dispose(); throw; }
    }

    public bool Remove(NamedDraft selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (Active?.Id == selected.Id) throw new InvalidOperationException("Close the draft before removing it.");
        string folder = Path.GetFullPath(Folder(selected.Id));
        if (!string.Equals(Path.GetDirectoryName(folder), _root, StringComparison.OrdinalIgnoreCase) ||
            (File.GetAttributes(_root) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("This draft folder is outside the expected local drafts location.");

        string lockPath = Path.Combine(folder, "draft.lock");
        string removedDescriptor = Path.Combine(folder, "removed.json");
        bool removedFiles = true;
        using (var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            if (Read(selected.Id) != selected) throw new IOException("The draft changed. Reopen Named Drafts and review it before removing it.");
            var files = Directory.GetFiles(folder);
            // Remove the listing under the draft lock first. A new session can no longer open it.
            File.Move(Descriptor(selected.Id), removedDescriptor);
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                int extension = name.IndexOf('.');
                if (extension != 32 || !Guid.TryParseExact(name[..extension], "N", out _) ||
                    name[extension..] is not (".sqlite" or ".sqlite.draft" or ".sqlite-wal" or ".sqlite-shm" or ".sqlite-journal")) continue;
                try { File.Delete(file); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    removedFiles = false;
                    LogService.LogException("Could not remove a local named draft file.", exception);
                }
            }
        }
        if (!removedFiles) return false;
        try
        {
            File.Delete(removedDescriptor);
            File.Delete(lockPath);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogService.LogException("Could not clean up a removed draft folder.", exception);
            return false;
        }
        return true;
    }

    private void Seed(SqliteWorkingLibrary source, NamedDraft draft)
    {
        Directory.CreateDirectory(Folder(draft.Id));
        string database = Database(draft);
        // The marker keeps the file from being written or published outside an open draft.
        AtomicFileService.WriteAllBytes(database + ".draft", Array.Empty<byte>(), overwrite: false);
        source.BackupTo(database);
        new SqliteWorkingLibrary(database).Verify();
    }

    public static bool IsDraft(string database) => File.Exists(database + ".draft");

    public static void AssertWritable(string database)
    {
        if (!IsDraft(database)) return;
        lock (Gate) if (WritableDrafts.Contains(database)) return;
        throw new IOException("Open this named draft before saving changes.");
    }

    public DraftCheckInReview Prepare()
    {
        RequireSharedMode();
        var active = Active ?? throw new InvalidOperationException("Open a named draft to check it in.");
        var localLibrary = new SqliteWorkingLibrary(Database(active));
        var local = localLibrary.ReadDocument();
        var baseline = local.WithContents(localLibrary.ReadSnapshotBytes(active.BaseSnapshot), active.BaseSnapshot);
        using var transfer = new Transfer(_portable.MasterPath);
        transfer.Library.Refresh();
        var sharedLibrary = new SqliteWorkingLibrary(transfer.Library.LocalPath);
        if (!sharedLibrary.HasWorkingAncestor(active.BaseCommit, active.BaseSnapshot))
            throw new IOException("The shared library no longer contains this draft's starting revision. The local draft is retained. Check that the intended shared library is selected.");
        var shared = sharedLibrary.ReadDocument();
        return new(active, baseline, local, shared, new NamedDraftMerge(baseline, shared, local));
    }

    public bool CheckIn(DraftCheckInReview review, IReadOnlyDictionary<string, DraftResolution> choices,
        TemplateConfigDocument approved, bool keepEditing)
    {
        RequireSharedMode();
        if (Active != review.Draft) throw new IOException("The open draft changed. Review check-in again.");
        var local = new SqliteWorkingLibrary(ActivePath).ReadDocument();
        RequireSameSave(local, review.Local, "Your draft changed. Review check-in again.");
        using var transfer = new Transfer(_portable.MasterPath);
        transfer.Library.CheckOut();
        var server = new SqliteWorkingLibrary(transfer.Library.LocalPath);
        var current = server.ReadDocument();
        RequireSameSave(current, review.Shared, "The shared library changed during review. Review check-in again.");
        var merged = new NamedDraftMerge(review.Baseline, current, local).Apply(choices);
        RequireSameContent(merged, approved);
        server.ValidateNamedDraftMerge(current, merged);
        if (merged.HasChanges)
        {
            merged.Save("Check in draft: " + Active.Name);
            transfer.Library.CheckIn();
        }

        // Rebase onto the checked-in snapshot while retaining the previous draft file.
        // Switching the descriptor is atomic, so a failed rebase leaves the original draft usable.
        var info = server.Info();
        var rebased = Active with { Generation = Guid.NewGuid().ToString("N"), BaseCommit = info.CommitId, BaseSnapshot = info.SnapshotId, UpdatedUtc = DateTimeOffset.UtcNow };
        try
        {
            Seed(server, rebased);
            Write(rebased);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            LogService.LogException("Named draft could not be refreshed after check-in.", exception);
            return false;
        }
        lock (Gate) { WritableDrafts.Remove(ActivePath); Active = rebased; WritableDrafts.Add(ActivePath); }
        if (!keepEditing) Dispose();
        return true;
    }

    private static void RequireSameSave(TemplateConfigDocument current, TemplateConfigDocument expected, string message)
    {
        if (current.WorkingState.CommitId != expected.WorkingState.CommitId || current.WorkingState.SnapshotId != expected.WorkingState.SnapshotId)
            throw new IOException(message);
    }
    private static void RequireSameContent(TemplateConfigDocument current, TemplateConfigDocument approved)
    {
        if (!current.GetUtf8().AsSpan().SequenceEqual(approved.GetUtf8()) ||
            !current.WorkingState.EntryIds.All(item => item.Value.SequenceEqual(approved.WorkingState.EntryIds[item.Key])))
            throw new IOException("The merge differs from the reviewed version. Review check-in again.");
    }

    public void Dispose()
    {
        if (ActivePath != null) lock (Gate) WritableDrafts.Remove(ActivePath);
        Active = null;
        _lease?.Dispose();
        _lease = null;
    }

    private sealed class Transfer : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "TemplateDraftTransfer-" + Guid.NewGuid().ToString("N"));
        public PortableWorkingLibrary Library { get; }
        public Transfer(string master) => Library = new PortableWorkingLibrary(master, _folder);
        public void Dispose()
        {
            Library.Dispose();
            try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
            catch (IOException exception) { LogService.LogException("Draft transfer cleanup failed.", exception); }
            catch (UnauthorizedAccessException exception) { LogService.LogException("Draft transfer cleanup failed.", exception); }
        }
    }
}
