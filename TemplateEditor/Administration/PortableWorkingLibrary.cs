using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TemplateEditor.Administration;

// Shared masters are closed file artifacts. Only local snapshots are opened by SQLite.
internal sealed class PortableWorkingLibrary : IDisposable
{
    private sealed record Checkout(string Master, string Token, string BaseHash, string Owner, string Started);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, PortableWorkingLibrary> Writers = new(StringComparer.OrdinalIgnoreCase);
    public string MasterPath { get; }
    public string LocalPath { get; }
    private string StatePath => LocalPath + ".portable.json";
    private string LockPath => MasterPath + ".checkout.lock";
    private FileStream _lease;
    public bool IsCheckedOut => _lease != null;
    public bool HasRecovery => ReadState()?.Token != null;
    public PortableWorkingLibrary(string master, string cacheRoot)
    {
        MasterPath = Path.GetFullPath(master);
        if (Path.GetExtension(master).ToLowerInvariant() is not (".sqlite" or ".db")) throw new ArgumentException("Choose a .sqlite or .db working library.");
        string key = WorkingSnapshot.HashBytes(Encoding.UTF8.GetBytes(MasterPath.ToUpperInvariant()));
        LocalPath = Path.Combine(Path.GetFullPath(cacheRoot), key, "working.sqlite");
    }
    private Checkout ReadState()
    {
        var state = File.Exists(StatePath) ? JsonSerializer.Deserialize<Checkout>(File.ReadAllBytes(StatePath)) : null;
        if (state != null && !string.Equals(state.Master, MasterPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The retained checkout belongs to a different shared library.");
        return state;
    }
    private void WriteState(Checkout state) => AtomicFileService.WriteAllBytes(StatePath, JsonSerializer.SerializeToUtf8Bytes(state), overwrite: File.Exists(StatePath));
    private static string Hash(string path) { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)); }
    private FileStream Acquire()
    {
        try { return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
        catch (IOException exception) { throw new IOException("This library is checked out or the share is unavailable. Refresh its status and retry. " + ReadOwner(), exception); }
    }
    private string ReadOwner()
    {
        try { using var stream = new FileStream(LockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return JsonSerializer.Deserialize<Checkout>(stream)?.Owner ?? ""; }
        catch (IOException) { return "Checkout owner is unavailable."; }
        catch (JsonException) { return "Checkout owner is unavailable."; }
    }
    private void RecordLease(Checkout state)
    {
        _lease.Position = 0; _lease.SetLength(0); JsonSerializer.Serialize(_lease, state); _lease.Flush(true);
    }
    private static void RequireClosedMaster(string path)
    {
        foreach (string suffix in new[] { "-wal", "-journal" })
            if (File.Exists(path + suffix) && new FileInfo(path + suffix).Length > 0) throw new IOException("The selected library has an active SQLite journal. Close other database tools and recover it locally before selecting it.");
    }
    private string CopySnapshot()
    {
        RequireClosedMaster(MasterPath);
        Directory.CreateDirectory(Path.GetDirectoryName(LocalPath));
        string stage = LocalPath + "." + Guid.NewGuid().ToString("N") + ".sqlite";
        try
        {
            string hash;
            using (var source = new FileStream(MasterPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using (var destination = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { source.CopyTo(destination); destination.Flush(true); }
                source.Position = 0; hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source));
                new SqliteWorkingLibrary(stage).Verify();
                RequireClosedMaster(MasterPath);
                if (Hash(stage) != hash) throw new IOException("The shared snapshot could not be verified.");
            }
            if (File.Exists(LocalPath)) File.Replace(stage, LocalPath, null); else File.Move(stage, LocalPath);
            return hash;
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    public string EnsureSnapshot()
    {
        if (!File.Exists(LocalPath)) Refresh();
        return LocalPath;
    }
    public void Refresh()
    {
        if (HasRecovery || IsCheckedOut) throw new IOException("A local checkout is retained. Check it in, or save a recovery copy and release it before refreshing.");
        string hash = CopySnapshot(); WriteState(new(MasterPath, null, hash, null, null));
    }
    public void CheckOut()
    {
        if (IsCheckedOut) return;
        if (HasRecovery) throw new IOException("A previous local checkout is retained. Use Resume checkout to recover it.");
        var lease = Acquire();
        try
        {
            string hash = CopySnapshot(); var state = new Checkout(MasterPath, Guid.NewGuid().ToString("N"), hash, Environment.UserName + " @ " + Environment.MachineName, DateTimeOffset.UtcNow.ToString("O"));
            _lease = lease; RecordLease(state); WriteState(state); Register();
        }
        catch { _lease = null; lease.Dispose(); throw; }
    }
    public void Resume()
    {
        if (IsCheckedOut) return;
        var state = ReadState();
        if (state?.Token == null || !File.Exists(LocalPath)) throw new IOException("No retained checkout is available.");
        var lease = Acquire();
        try
        {
            if (Hash(MasterPath) != state.BaseHash) throw new IOException("The shared library changed since this checkout. Your local edits were retained. Save a recovery copy; automatic overwrite is blocked.");
            new SqliteWorkingLibrary(LocalPath).Verify();
            _lease = lease; state = state with { Token = Guid.NewGuid().ToString("N"), Owner = Environment.UserName + " @ " + Environment.MachineName };
            RecordLease(state); WriteState(state); Register();
        }
        catch { _lease = null; lease.Dispose(); throw; }
    }
    private void Register()
    {
        lock (Gate)
        {
            if (Writers.TryGetValue(LocalPath, out var other) && other != this && other.IsCheckedOut) throw new IOException("This local checkout is already open in another session.");
            Writers[LocalPath] = this;
        }
    }
    public static void AssertWritable(string local)
    {
        if (!File.Exists(local + ".portable.json")) return;
        lock (Gate) if (Writers.TryGetValue(Path.GetFullPath(local), out var writer) && writer.IsCheckedOut) return;
        throw new IOException("This working library is read-only. Open Working Library and check it out, or resume the retained checkout, before saving changes.");
    }
    public void CheckIn()
    {
        if (!IsCheckedOut) throw new IOException("Check out or resume this library before checking in.");
        var state = ReadState();
        string candidate = LocalPath + ".checkin-" + Guid.NewGuid().ToString("N") + ".sqlite";
        string stage = Path.Combine(Path.GetDirectoryName(MasterPath), ".template-checkin-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            new SqliteWorkingLibrary(LocalPath).BackupTo(candidate); new SqliteWorkingLibrary(candidate).Verify();
            // Reacquire the server lock. A disconnected SMB handle must never authorize upload.
            _lease.Dispose(); _lease = null;
            var lease = Acquire();
            try
            {
                lease.Position = 0; var owner = JsonSerializer.Deserialize<Checkout>(lease);
                if (owner?.Token != state.Token) throw new IOException("Checkout ownership changed. Your local edits remain recoverable; check-in was blocked.");
                _lease = lease;
            }
            catch { lease.Dispose(); throw; }
            RequireClosedMaster(MasterPath);
            if (Hash(MasterPath) != state.BaseHash) throw new IOException("The shared library changed. Check-in was blocked and local edits were retained.");
            using (var source = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var destination = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { source.CopyTo(destination); destination.Flush(true); }
            string candidateHash = Hash(candidate);
            if (Hash(stage) != candidateHash || Hash(MasterPath) != state.BaseHash) throw new IOException("The transfer or shared baseline changed. Local edits were retained.");
            string previous = MasterPath + ".previous.sqlite";
            File.Replace(stage, MasterPath, previous);
            if (Hash(previous) != state.BaseHash)
            {
                if (Hash(MasterPath) == candidateHash) File.Replace(previous, MasterPath, null);
                throw new IOException("An external replacement was detected. Local edits and the displaced file were retained; refresh the shared status before retrying.");
            }
            WriteState(state with { Token = null, BaseHash = candidateHash }); Dispose();
        }
        finally
        {
            if (File.Exists(candidate)) File.Delete(candidate);
            try { if (File.Exists(stage)) File.Delete(stage); } catch (IOException) { }
        }
    }
    public void SaveRecoveryCopy(string destination)
    {
        if (string.Equals(Path.GetFullPath(destination), MasterPath, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFullPath(destination), LocalPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a separate new recovery file.");
        CopyLibrary(new SqliteWorkingLibrary(EnsureSnapshot()), destination);
    }
    public void ReleaseRetainingRecovery() => Dispose();

    internal void ConvertCheckoutToDraft(string sharedSnapshot, Action copyDraft)
    {
        // Resume takes the shared lock and verifies the retained checkout's starting file.
        if (!IsCheckedOut) Resume();
        var state = ReadState();
        RequireClosedMaster(MasterPath);
        if (Hash(MasterPath) != state.BaseHash || Hash(sharedSnapshot) != state.BaseHash)
            throw new IOException("The shared library has changed. Your checkout is retained. Open Working Library to save a recovery copy.");

        string stage = LocalPath + ".draft-conversion-" + Guid.NewGuid().ToString("N");
        string backup = stage + ".previous";
        try
        {
            File.Copy(sharedSnapshot, stage);
            if (Hash(stage) != state.BaseHash) throw new IOException("The shared copy could not be verified.");
            copyDraft();
            File.Replace(stage, LocalPath, backup);
            try { WriteState(state with { Token = null }); }
            catch
            {
                // Keep the retained checkout usable if writing its new status fails.
                File.Replace(backup, LocalPath, null);
                throw;
            }
            Dispose();
            try { File.Delete(backup); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { LogService.LogException("Could not clean up the checkout copy after draft conversion.", exception); }
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    public void SaveAndReleaseRecovery(string recovery)
    {
        SaveRecoveryCopy(recovery);
        var state = ReadState(); WriteState(state with { Token = null }); Dispose();
    }
    public static void CopyLibrary(SqliteWorkingLibrary source, string destination)
    {
        destination = Path.GetFullPath(destination);
        if (Path.GetExtension(destination).ToLowerInvariant() is not (".sqlite" or ".db")) throw new ArgumentException("Choose a new .sqlite or .db file.");
        string local = Path.Combine(Path.GetDirectoryName(source.DatabasePath), "library-copy-" + Guid.NewGuid().ToString("N") + ".sqlite");
        string stage = Path.Combine(Path.GetDirectoryName(destination), ".template-library-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            source.BackupTo(local); new SqliteWorkingLibrary(local).Verify();
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using var lease = new FileStream(destination + ".checkout.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (File.Exists(destination)) throw new IOException("Choose a new file. Existing working libraries are never overwritten by Save copy.");
            using (var input = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { input.CopyTo(output); output.Flush(true); }
            if (Hash(stage) != Hash(local)) throw new IOException("The library copy failed verification.");
            File.Move(stage, destination, overwrite: false);
        }
        finally { if (File.Exists(local)) File.Delete(local); try { if (File.Exists(stage)) File.Delete(stage); } catch (IOException) { } }
    }
    public string Status()
    {
        if (IsCheckedOut) return "Checked out by you: " + ReadState().Owner + ".\nChanges are local until Check in. Production changes only through Publish.\nClosing ArcGIS Pro releases the shared lock and retains this local checkout for Resume. Another administrator may check out the master after you close Pro.";
        if (HasRecovery) return "Retained local checkout. Resume it, or save and release a recovery copy. Local edits have not been discarded.";
        if (!File.Exists(LockPath)) return "Read-only local snapshot. Checkout availability will be checked when you request it. Use Refresh snapshot to retrieve the latest shared library.";
        try { using var available = new FileStream(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); return "Read-only local snapshot. The shared library is available for checkout. Use Refresh snapshot for the latest shared state."; }
        catch (IOException) { return "Read-only local snapshot. The library is checked out or unavailable. " + ReadOwner(); }
        catch (UnauthorizedAccessException) { return "Read-only local snapshot. You do not have checkout permission on the shared library."; }
    }
    public void Dispose()
    {
        var lease = _lease; _lease = null;
        try { lease?.Dispose(); }
        finally { lock (Gate) if (Writers.TryGetValue(LocalPath, out var writer) && writer == this) Writers.Remove(LocalPath); }
    }
}
