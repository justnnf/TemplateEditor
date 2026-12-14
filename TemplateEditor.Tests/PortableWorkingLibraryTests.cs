using System.Text;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class PortableWorkingLibraryTests
{
    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "PortableTemplateTests", Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root, "production.json");
        public string Master => Path.Combine(Root, "shared", "templates.sqlite");
        public SqliteWorkingLibrary Original { get; }
        public Files()
        {
            Directory.CreateDirectory(Root); File.WriteAllText(Source, "{\"SimpleTemplates\":[{\"Name\":\"Original\",\"TemplateType\":\"Test\",\"DefaultFieldValues\":{\"n\":1.00e+0}}],\"GroupTemplates\":[],\"extra\":true}", new UTF8Encoding(true));
            Original = SqliteWorkingLibrary.Import(Source, Path.Combine(Root, "original.sqlite")); PortableWorkingLibrary.CopyLibrary(Original, Master);
        }
        public PortableWorkingLibrary Client(string name) => new(Master, Path.Combine(Root, name));
        public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true); }
    }
    private static string Hash(string path) => WorkingSnapshot.HashBytes(File.ReadAllBytes(path));
    private static void Edit(PortableWorkingLibrary client, string name) { var doc = new SqliteWorkingLibrary(client.LocalPath).ReadDocument(); doc.SetValue("/SimpleTemplates/0/Name", name); doc.Save(); }
    [Fact]
    public void SnapshotIsReadOnlyAndSavesNeverTouchMasterUntilCheckIn()
    {
        using var files = new Files(); using var first = files.Client("first"); using var second = files.Client("second");
        first.Refresh(); var repo = new SqliteWorkingLibrary(first.LocalPath); Assert.Equal(files.Original.ReadDocument().GetUtf8(), repo.ReadDocument().GetUtf8());
        var blocked = repo.ReadDocument(); blocked.SetValue("/SimpleTemplates/0/Name", "blocked"); Assert.Throws<IOException>(() => blocked.Save());
        Assert.Throws<IOException>(() => repo.Releases()); string master = Hash(files.Master), production = Hash(files.Source);
        first.CheckOut(); Edit(first, "Changed"); Assert.Equal(master, Hash(files.Master)); Assert.Equal(production, Hash(files.Source));
        second.Refresh(); Assert.Equal("Original", new SqliteWorkingLibrary(second.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
        Assert.Throws<IOException>(() => second.CheckOut()); Assert.Contains("@", second.Status());
        first.CheckIn(); Assert.False(first.HasRecovery); Assert.False(first.IsCheckedOut); Assert.NotEqual(master, Hash(files.Master));
        second.Refresh(); Assert.Equal("Changed", new SqliteWorkingLibrary(second.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name); Assert.Equal(production, Hash(files.Source));
        Assert.Throws<IOException>(() => Edit(first, "No checkout")); Assert.True(File.Exists(files.Master + ".previous.sqlite"));
    }
    [Fact]
    public void RestartCanResumeLocalEditsWithoutReplacingThem()
    {
        using var files = new Files(); string master = Hash(files.Master);
        using (var first = files.Client("first")) { first.CheckOut(); Edit(first, "Retained edit"); }
        using var resumed = files.Client("first"); Assert.True(resumed.HasRecovery); Assert.Throws<IOException>(() => resumed.Refresh());
        Assert.Throws<IOException>(() => Edit(resumed, "Not resumed")); resumed.Resume(); Assert.Equal("Retained edit", new SqliteWorkingLibrary(resumed.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
        Assert.Equal(master, Hash(files.Master)); resumed.CheckIn();
        using var reader = files.Client("reader"); reader.Refresh(); Assert.Equal("Retained edit", new SqliteWorkingLibrary(reader.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
    }
    [Fact]
    public void ChangedMasterBlocksResumeAndRecoveryCopyRetainsAllEdits()
    {
        using var files = new Files();
        using (var first = files.Client("first")) { first.CheckOut(); Edit(first, "Unsynchronized"); }
        using (var second = files.Client("second")) { second.CheckOut(); Edit(second, "Other administrator"); second.CheckIn(); }
        string master = Hash(files.Master); using var recover = files.Client("first"); Assert.Throws<IOException>(() => recover.Resume()); Assert.True(recover.HasRecovery);
        string recovery = Path.Combine(files.Root, "recovered.sqlite"); recover.SaveAndReleaseRecovery(recovery);
        Assert.False(recover.HasRecovery); Assert.Equal(master, Hash(files.Master));
        Assert.Equal("Unsynchronized", new SqliteWorkingLibrary(recovery).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
        recover.Refresh(); Assert.Equal("Other administrator", new SqliteWorkingLibrary(recover.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
    }
    [Fact]
    public void ExternalChangesBlockCheckInAndKeepLocalDraft()
    {
        using var files = new Files(); using var client = files.Client("first"); client.CheckOut(); Edit(client, "Local draft");
        File.AppendAllText(files.Master, "external bytes"); string external = Hash(files.Master);
        Assert.Throws<IOException>(() => client.CheckIn()); Assert.Equal(external, Hash(files.Master)); Assert.True(client.HasRecovery);
        Assert.Equal("Local draft", new SqliteWorkingLibrary(client.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
    }
    [Fact]
    public void RefreshRejectsInvalidOrActiveDatabaseAndPreservesLastSnapshot()
    {
        using var files = new Files(); using var client = files.Client("first"); client.Refresh(); string snapshot = Hash(client.LocalPath);
        File.WriteAllText(files.Master + "-wal", "active"); Assert.Throws<IOException>(() => client.Refresh()); Assert.Equal(snapshot, Hash(client.LocalPath)); File.Delete(files.Master + "-wal");
        File.WriteAllText(files.Master, "not a template database"); Assert.ThrowsAny<Exception>(() => client.Refresh()); Assert.Equal(snapshot, Hash(client.LocalPath));
        File.Delete(files.Master); Assert.Equal(client.LocalPath, client.EnsureSnapshot()); Assert.Contains("snapshot", client.Status());
    }
    [Fact]
    public void PortabilityKeepsHistoryAndPublishingUsesOnlyConfiguredDestination()
    {
        using var files = new Files(); using var client = files.Client("first"); client.CheckOut();
        var offline = new SqliteWorkingLibrary(client.LocalPath, useConfiguredDestination: true); Assert.Null(offline.Info().SourcePath); Assert.Throws<IOException>(() => offline.PreparePublication("no destination", ""));
        string target = Path.Combine(files.Root, "new-production.json"); File.Copy(files.Source, target); string original = Hash(files.Source);
        Edit(client, "Published value"); var repo = new SqliteWorkingLibrary(client.LocalPath, target); var plan = repo.PreparePublication("1.0", "Portable release");
        Assert.Equal(original, Hash(target));
        Assert.Throws<IOException>(() => new SqliteWorkingLibrary(client.LocalPath, files.Source).Publish(plan));
        repo.Publish(plan); Assert.NotEqual(original, Hash(target)); Assert.Equal(original, Hash(files.Source)); client.CheckIn();
        using var reader = files.Client("reader"); reader.Refresh(); var history = new SqliteWorkingLibrary(reader.LocalPath).Releases(); Assert.Equal(2, history.Count); Assert.Equal("1.0", history[0].Label); Assert.True(history[0].IsCurrent);
        Assert.Throws<IOException>(() => new SqliteWorkingLibrary(reader.LocalPath).PreparePublication("needs checkout", ""));
    }
    [Fact]
    public void SaveCopyNeverOverwritesAnExistingFile()
    {
        using var files = new Files(); string before = Hash(files.Master); Assert.Throws<IOException>(() => PortableWorkingLibrary.CopyLibrary(files.Original, files.Master)); Assert.Equal(before, Hash(files.Master));
    }
    [Fact]
    public void UnavailableMasterDuringCheckInRetainsDraftAndCanRetry()
    {
        using var files = new Files(); using var client = files.Client("first"); client.CheckOut(); Edit(client, "Offline draft");
        string unavailable = files.Master + ".offline"; File.Move(files.Master, unavailable);
		Assert.ThrowsAny<IOException>(() => client.CheckIn()); Assert.True(client.HasRecovery); Assert.False(File.Exists(files.Master));
        Assert.Equal("Offline draft", new SqliteWorkingLibrary(client.LocalPath).ReadDocument().ReadConfig().SimpleTemplates[0].Name);
        File.Move(unavailable, files.Master); client.CheckIn(); Assert.False(client.HasRecovery);
    }
    [Fact]
    public void LibraryCopyPreservesRetirementHistoryAndRestorationDependencies()
    {
        using var files = new Files(); var edit = files.Original.ReadDocument(); edit.SetValue("/SimpleTemplates/0/Name", "Retired version"); edit.Save();
        var retirement = TemplateRetirement.Prepare(files.Original.ReadDocument(), new TemplateEditor.DisplayTemplate { Name = "Retired version" }); TemplateRetirementStore.Retire(retirement);
        string portable = Path.Combine(files.Root, "with-history.sqlite"); PortableWorkingLibrary.CopyLibrary(files.Original, portable);
        using var client = new PortableWorkingLibrary(portable, Path.Combine(files.Root, "history-client")); client.CheckOut();
        var repo = new SqliteWorkingLibrary(client.LocalPath); Assert.Equal(files.Original.Info().CommitId, repo.Info().CommitId); Assert.Equal(files.Original.Verify().Snapshots, repo.Verify().Snapshots);
        var entry = repo.Hydrate(Assert.Single(repo.Retirements())); var restored = TemplateRetirement.PrepareRestore(repo.ReadDocument(), entry.Record); TemplateRetirementStore.Restore(entry, restored);
        Assert.Equal("Retired version", repo.ReadDocument().ReadConfig().SimpleTemplates[0].Name); client.CheckIn();
        Assert.Null(Assert.Single(files.Original.Retirements()).Record.RestoredAt);
    }
}
