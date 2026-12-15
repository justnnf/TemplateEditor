using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateRevisionHistoryTests
{
    [Fact]
    public void WorkingRestoreCreatesANewSaveAndKeepsLaterEditsAvailableWithoutPublishing()
    {
        using var files = new Files();
        var initial = Assert.Single(files.Library.WorkingRevisions());
        files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 9);
        var changed = files.Library.ReadDocument();
        var later = files.Library.WorkingRevisions()[0];
        var releases = files.Library.Releases().ToArray();
        var plan = files.Library.PrepareWorkingRestore(changed, initial);
        Assert.NotEmpty(plan.Changes);
        Assert.Equal(later.Commit, files.Library.Info().CommitId);
        plan.Proposed.Save("Restore first working save");
        Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8());
        Assert.Equal(later.Commit + 1, files.Library.WorkingRevisions()[0].Commit);
        Assert.Equal(releases, files.Library.Releases());
        Assert.Equal(files.Initial, File.ReadAllBytes(files.Source));
        var redo = files.Library.PrepareWorkingRestore(files.Library.ReadDocument(), later);
        redo.Proposed.Save("Restore later working save");
        Assert.Equal(changed.GetUtf8(), files.Library.ReadDocument().GetUtf8());
        Assert.Equal(changed.WorkingState.EntryIds["SimpleTemplates"], files.Library.ReadDocument().WorkingState.EntryIds["SimpleTemplates"]);
        files.Library.Verify();
    }

    [Fact]
    public void WorkingRestoreRejectsAStaleReviewAndCrossingARetirement()
    {
        using var files = new Files();
        var initial = Assert.Single(files.Library.WorkingRevisions());
        files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 9);
        var plan = files.Library.PrepareWorkingRestore(files.Library.ReadDocument(), initial);
        var retirement = TemplateRetirement.Prepare(files.Library.ReadDocument(), new DisplayTemplate { Name = "Standalone" });
        TemplateRetirementStore.Retire(retirement);
        Assert.Throws<IOException>(() => plan.Proposed.Save("Stale restore"));
        var error = Assert.Throws<InvalidOperationException>(() => files.Library.PrepareWorkingRestore(files.Library.ReadDocument(), initial));
        Assert.Contains("Standalone", error.Message);
        Assert.Equal(files.Initial, File.ReadAllBytes(files.Source));
    }

    private const string Config = """
        {
          "SimpleTemplates" : [
            { "Name":"Anchor", "TemplateType":"Points", "DefaultFieldValues":{"n":1.00e+0},"extra":{"keep":true} },
            { "Name":"Same", "TemplateType":"Parts", "DefaultFieldValues":{"n":2} },
            { "Name":"Same", "TemplateType":"Parts", "DefaultFieldValues":{"n":3} },
            { "Name":"Standalone", "TemplateType":"Parts", "DefaultFieldValues":{"n":4} }
          ],
          "GroupTemplates" : [
            { "Name":"G", "TemplateType":"Groups", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]},{"Name":"Same","FeatureId":2,"Location":[2.00,0]},{"Name":"Same","FeatureId":3,"Location":[4,0]}],"Associations":[{"Type":"Containment","FromFeatureId":1,"ToFeatureId":3,"FromTerminal":7,"ToTerminal":8}],"unknown":"keep" },
            { "Name":"H", "TemplateType":"Groups", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]}] }
          ],
          "unknownRoot":{"keep":"literal"}
        }
        """;
    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "TemplateHistoryTests", Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root, "production.json");
        public SqliteWorkingLibrary Library { get; }
        public byte[] Initial { get; }
        public Files()
        {
            Directory.CreateDirectory(Root); Initial = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\r\n"))).ToArray(); File.WriteAllBytes(Source, Initial);
            Library = SqliteWorkingLibrary.Import(Source, Path.Combine(Root, "working.sqlite"));
        }
        public string Identity(string name) => Library.HistoryIdentity(Library.ReadDocument(), new DisplayTemplate { Name = name, ChildTemplates = name is "G" or "H" ? new() { new() { Name = "part" } } : new() });
        public void Edit(string path, object value) { var document = Library.ReadDocument(); document.SetValue(path, value); document.Save("Edit " + path); }
        public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true); }
    }
    [Fact]
    public void HistoryIsReadOnlyTracksStableIdentityAndSkipsUnrelatedChanges()
    {
        using var files = new Files(); string id = files.Identity("Anchor"); var info = files.Library.Info(); var imported = Assert.Single(files.Library.TemplateHistory(id));
        Assert.Equal("Imported", imported.Change); Assert.True(imported.IsCurrent); Assert.False(imported.CanRestore); Assert.Equal("Imported", imported.Author);
        Assert.Empty(files.Library.CompareTemplateHistory(imported)); Assert.Equal(info, files.Library.Info());
        files.Edit("/SimpleTemplates/3/DefaultFieldValues/n", 10); Assert.Single(files.Library.TemplateHistory(id));
        files.Edit("/SimpleTemplates/0/TemplateType", "Updated category"); Assert.Equal(2, files.Library.TemplateHistory(id).Count); Assert.Equal(files.Initial, File.ReadAllBytes(files.Source));
    }
    [Fact]
    public void RestoreIsANewOccurrenceAndPreservesExactBytesAndProduction()
    {
        using var files = new Files(); string id = files.Identity("Anchor"); var original = Assert.Single(files.Library.TemplateHistory(id));
        files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 99);
        var before = files.Library.Info(); var rows = files.Library.TemplateHistory(id); Assert.Equal(2, rows.Count); Assert.Equal(Environment.UserName, rows[0].Author);
        Assert.Contains(files.Library.CompareTemplateHistory(rows[0], original), item => item.Field.Contains("n") && item.Before.Contains("1.00e+0") && item.After == "99");
        var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original); Assert.Contains("H", plan.Explanation); Assert.Equal(before, files.Library.Info());
        plan.Proposed.Save("Restore template revision 1: Anchor"); Assert.Equal(before.CommitId + 1, files.Library.Info().CommitId);
        Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8()); Assert.Equal(files.Initial, File.ReadAllBytes(files.Source));
        rows = files.Library.TemplateHistory(id); Assert.Equal(3, rows.Count); Assert.True(rows[0].IsCurrent); Assert.False(rows[^1].CanRestore); Assert.True(rows[1].CanRestore);
        Assert.Equal("Restore template revision 1: Anchor", rows[0].Note); Assert.Equal("Revision restored", rows[0].Change); files.Library.Verify();
    }
    [Fact]
    public void GroupHistoryIncludesDefinitionOnlyChangesAndRestoreKeepsUnrelatedEdits()
    {
        using var files = new Files(); string id = files.Identity("G"); var original = files.Library.TemplateHistory(id)[0];
        files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 15); files.Edit("/SimpleTemplates/3/DefaultFieldValues/n", 88);
        var rows = files.Library.TemplateHistory(id); Assert.Equal(2, rows.Count); Assert.Equal("Shared definitions changed", rows[0].Change);
        var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original); Assert.Contains("Shared-definition impact", plan.Explanation); Assert.Contains("H", plan.Explanation);
        plan.Proposed.Save("Restore group revision"); var config = files.Library.ReadDocument().ReadConfig(); Assert.Equal(1, ((JsonElement)config.SimpleTemplates[0].DefaultFieldValues["n"]).GetDouble()); Assert.Equal(88, ((JsonElement)config.SimpleTemplates[3].DefaultFieldValues["n"]).GetInt32());
        Assert.Equal(2, ((JsonElement)config.SimpleTemplates[1].DefaultFieldValues["n"]).GetInt32()); Assert.Equal(3, ((JsonElement)config.SimpleTemplates[2].DefaultFieldValues["n"]).GetInt32()); files.Library.Verify();
    }
    [Fact]
    public void RenamedSimpleRestoresNameAndReferencesWithoutChangingIdentity()
    {
        using var files = new Files(); string id = files.Identity("Anchor"); var original = files.Library.TemplateHistory(id)[0];
        var session = new TemplateEditSession(files.Library.ReadDocument(), new DisplayTemplate { Name = "Anchor" }); session.Draft.SelectedPart.TemplatePartName = "Renamed anchor"; session.Apply().Save("Rename Anchor");
        Assert.Equal(id, files.Identity("Renamed anchor")); var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original); plan.Proposed.Save("Restore name");
        Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8()); Assert.Equal(id, files.Identity("Anchor")); files.Library.Verify();
    }
    [Fact]
    public void GroupRestoreRetainsGeometryAssociationsAndDuplicateDefinitionAssignments()
    {
        using var files = new Files(); string id = files.Identity("G"); var original = files.Library.TemplateHistory(id)[0];
        var doc = files.Library.ReadDocument(); doc.SetValue("/GroupTemplates/0/SimpleTemplates/1/Location/0", 22); doc.SetValue("/GroupTemplates/0/Associations/0/ToTerminal", 90); doc.SetValue("/SimpleTemplates/2/DefaultFieldValues/n", 77); doc.Save();
        var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original); Assert.Contains(plan.Changes, item => item.Field.Contains("Associations"));
        plan.Proposed.Save("Restore G"); Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8()); files.Library.Verify();
    }
    [Fact]
    public void ExactGroupPartHasIndependentHistoryEvenWhenNamesRepeat()
    {
        using var files = new Files(); var doc = files.Library.ReadDocument();
        string first = files.Library.HistoryIdentity(doc, new DisplayTemplate { Name = "Same", ParentTemplateName = "G", IsGroupChild = true, FeatureId = 2 });
        string second = files.Library.HistoryIdentity(doc, new DisplayTemplate { Name = "Same", ParentTemplateName = "G", IsGroupChild = true, FeatureId = 3 }); Assert.NotEqual(first, second);
        files.Edit("/SimpleTemplates/2/DefaultFieldValues/n", 42); Assert.Single(files.Library.TemplateHistory(first)); Assert.Equal(2, files.Library.TemplateHistory(second).Count);
    }
    [Fact]
    public void NameConflictsBlockRestoreWithoutMutations()
    {
        using var files = new Files(); var original = files.Library.TemplateHistory(files.Identity("Anchor"))[0];
        var session = new TemplateEditSession(files.Library.ReadDocument(), new DisplayTemplate { Name = "Anchor" }); session.Draft.SelectedPart.TemplatePartName = "Renamed"; session.Apply().Save();
        var doc = files.Library.ReadDocument(); var entry = TemplateLibraryMaintenance.Catalog(doc).Single(item => item.Name == "Standalone"); TemplateLibraryMaintenance.Duplicate(doc, entry, "Anchor", "Test").Proposed.Save();
        var info = files.Library.Info(); Assert.Throws<ArgumentException>(() => files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original)); Assert.Equal(info, files.Library.Info());
    }
    [Fact]
    public void StaleReviewAndForeignHistoryAreRejected()
    {
        using var files = new Files(); var original = files.Library.TemplateHistory(files.Identity("Anchor"))[0]; files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 5);
        var current = files.Library.ReadDocument(); var plan = files.Library.PrepareTemplateRevisionRestore(current, original); files.Edit("/SimpleTemplates/3/DefaultFieldValues/n", 7);
        Assert.Throws<IOException>(() => plan.Proposed.Save()); Assert.Throws<IOException>(() => files.Library.PrepareTemplateRevisionRestore(current, original));
        Assert.Throws<IOException>(() => files.Library.CompareTemplateHistory(original with { SnapshotId = "foreign" }));
        Assert.Throws<ArgumentException>(() => files.Library.CompareTemplateHistory(original, files.Library.TemplateHistory(files.Identity("G"))[0]));
    }
    [Fact]
    public void RetirementEventsAppearButRevisionRestoreDoesNotReactivateDependencies()
    {
        using var files = new Files(); string groupId = files.Identity("G"); var original = files.Library.TemplateHistory(groupId)[0];
        var retirement = TemplateRetirement.Prepare(files.Library.ReadDocument(), new DisplayTemplate { Name = "G" }); TemplateRetirementStore.Retire(retirement);
        var rows = files.Library.TemplateHistory(groupId); Assert.Equal("Retired", rows[0].Change); Assert.False(rows[0].IsPresent); Assert.All(rows, row => Assert.False(row.CanRestore));
        Assert.Throws<ArgumentException>(() => files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original));
        var retired = files.Library.Hydrate(Assert.Single(files.Library.Retirements())); var restore = TemplateRetirement.PrepareRestore(files.Library.ReadDocument(), retired.Record); TemplateRetirementStore.Restore(retired, restore);
        rows = files.Library.TemplateHistory(groupId); Assert.Equal("Restored", rows[0].Change); Assert.Equal(3, rows.Count); Assert.True(rows[0].IsCurrent);
    }
    [Fact]
    public void PortableReadOnlyHistoryCanBeComparedButRestoreSaveNeedsCheckout()
    {
        using var files = new Files(); string id = files.Identity("Anchor"); files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 9);
        string master = Path.Combine(files.Root, "master.sqlite"); PortableWorkingLibrary.CopyLibrary(files.Library, master); using var portable = new PortableWorkingLibrary(master, Path.Combine(files.Root, "cache")); portable.Refresh();
        var repo = new SqliteWorkingLibrary(portable.LocalPath); var rows = repo.TemplateHistory(id); Assert.Equal(2, rows.Count); Assert.NotEmpty(repo.CompareTemplateHistory(rows[^1]));
        var plan = repo.PrepareTemplateRevisionRestore(repo.ReadDocument(), rows[^1]); Assert.Throws<IOException>(() => plan.Proposed.Save());
        portable.CheckOut(); plan = repo.PrepareTemplateRevisionRestore(repo.ReadDocument(), rows[^1]); plan.Proposed.Save("Restore portable revision"); portable.CheckIn();
        Assert.Equal(files.Initial, File.ReadAllBytes(files.Source)); Assert.Equal(9, ((JsonElement)files.Library.ReadDocument().ReadConfig().SimpleTemplates[0].DefaultFieldValues["n"]).GetInt32());
    }
    [Fact]
    public void ReorderedRepeatedNamePartsRestoreTheirOriginalDefinitions()
    {
        using var files = new Files(); var original = files.Library.TemplateHistory(files.Identity("G"))[0];
        var session = new TemplateEditSession(files.Library.ReadDocument(), new DisplayTemplate { Name = "G", ChildTemplates = new() { new() { Name = "part" } } });
        session.Draft.SelectedPart = session.Draft.Parts[1]; session.Draft.MoveDownCommand.Execute(null); session.Apply().Save("Reorder G");
        var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original); plan.Proposed.Save("Restore order");
        Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8()); files.Library.Verify();
    }
    [Fact]
    public void MissingHistoricalDependenciesBlockGroupRestore()
    {
        using var files = new Files(); var original = files.Library.TemplateHistory(files.Identity("G"))[0];
        var current = files.Library.ReadDocument(); var edited = current.Fork();
        using var parts = JsonDocument.Parse("[{\"Name\":\"Anchor\",\"FeatureId\":1,\"Location\":[0,0]}]"); using var empty = JsonDocument.Parse("[]");
        edited.SetJsonValue("/GroupTemplates/0/SimpleTemplates", parts.RootElement); edited.SetJsonValue("/GroupTemplates/0/Associations", empty.RootElement);
        var snapshot = new WorkingSnapshot(current.GetUtf8()); edited.ReplaceLibraryEntries("SimpleTemplates", snapshot.Entries.Where(item => item.Array == "SimpleTemplates" && item.Ordinal is 0 or 3).Select(item => JsonSerializer.Deserialize<JsonElement>(item.Bytes)).ToArray());
        edited.CopyWorkingIds(current, new[] { 0, 3 }, new[] { 0, 1 }); edited.Save("Remove dependencies in test");
        var info = files.Library.Info(); var error = Assert.Throws<ArgumentException>(() => files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original)); Assert.Contains("no longer active", error.Message); Assert.Equal(info, files.Library.Info());
    }
    [Fact]
    public void RestoreNeverSilentlyResolvesAnUnrelatedBrokenReference()
    {
        using var files = new Files(); var original = files.Library.TemplateHistory(files.Identity("Anchor"))[0];
        var session = new TemplateEditSession(files.Library.ReadDocument(), new DisplayTemplate { Name = "Anchor" }); session.Draft.SelectedPart.TemplatePartName = "Renamed"; session.Apply().Save();
        var document = files.Library.ReadDocument(); using var parts = JsonDocument.Parse("[{\"Name\":\"Renamed\",\"FeatureId\":1,\"Location\":[0,0]},{\"Name\":\"Anchor\",\"FeatureId\":2,\"Location\":[0,0]}]");
        document.SetJsonValue("/GroupTemplates/1/SimpleTemplates", parts.RootElement); document.Save("Add unresolved reference in test");
        Assert.Throws<ArgumentException>(() => files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original));
    }
    [Fact]
    public void SnapshotIdentityRejectsAReplacedDatabaseWithTheSameCommitNumber()
    {
        using var files = new Files(); string branch = Path.Combine(files.Root, "branch.sqlite"); files.Library.BackupTo(branch);
        files.Edit("/SimpleTemplates/0/DefaultFieldValues/n", 2); var stale = files.Library.ReadDocument();
        var other = new SqliteWorkingLibrary(branch).ReadDocument(); other.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 3); other.Save();
        File.Copy(branch, files.Library.DatabasePath, true); Assert.Equal(stale.WorkingState.CommitId, files.Library.Info().CommitId);
        stale.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 4); Assert.Throws<IOException>(() => stale.Save());
        Assert.Equal(3, ((JsonElement)files.Library.ReadDocument().ReadConfig().SimpleTemplates[0].DefaultFieldValues["n"]).GetInt32());
    }
    [Fact]
    public void GroupIdentityIsSelectedEvenWhenASimpleDefinitionUsesItsName()
    {
        using var files = new Files(); files.Edit("/SimpleTemplates/3/Name", "G"); var document = files.Library.ReadDocument();
        Assert.Equal(document.WorkingState.EntryIds["GroupTemplates"][0], files.Library.HistoryIdentity(document, new DisplayTemplate { Name = "G", ChildTemplates = new() { new() { Name = "part" } } }));
    }
    [Fact]
    public void SuppliedLibraryGroupHistoryRestoresWithoutChangingLegacyExport()
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json"); if (!File.Exists(sample)) return;
        using var files = new Files(); byte[] bytes = File.ReadAllBytes(sample); string source = Path.Combine(files.Root, "supplied.json"); File.WriteAllBytes(source, bytes);
        var repo = SqliteWorkingLibrary.Import(source, Path.Combine(files.Root, "supplied.sqlite")); var document = repo.ReadDocument(); var config = document.ReadConfig();
        int group = config.GroupTemplates.FindIndex(item => item.Name == "SS13106"); Assert.True(group >= 0); string id = document.WorkingState.EntryIds["GroupTemplates"][group]; var original = repo.TemplateHistory(id)[0];
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates); int definition = config.SimpleTemplates.IndexOf(resolved[config.GroupTemplates[group].SimpleTemplates[0]]);
        document.SetStringProperty("/SimpleTemplates/" + definition, "TemplateType", "History verification"); document.Save("Change shared category");
        var plan = repo.PrepareTemplateRevisionRestore(repo.ReadDocument(), original); plan.Proposed.Save("Restore supplied group");
        Assert.Equal(bytes, repo.ReadDocument().GetUtf8()); Assert.Equal(bytes, File.ReadAllBytes(source)); repo.Verify();
    }
    [Fact]
    public void RemovedGroupPartAndAssociationsCanBeRestoredWithoutPublishing()
    {
        using var files = new Files();
        string id = files.Identity("G"); var original = files.Library.TemplateHistory(id)[0];
        var session = new TemplateEditSession(files.Library.ReadDocument(), new DisplayTemplate { Name="G", ChildTemplates=new() { new() { Name="part" } } });
        session.Draft.SelectedPart = session.Draft.Parts[2]; session.Draft.RemoveCommand.Execute(null);
        session.Apply().Save(session.RevisionNote);
        Assert.Equal(2, files.Library.ReadDocument().ReadConfig().GroupTemplates[0].SimpleTemplates.Count);
        Assert.Equal(new[] { "Anchor", "Same", "Standalone" }, files.Library.ReadDocument().ReadConfig().SimpleTemplates.Select(item => item.Name));
        Assert.Empty(files.Library.ReadDocument().ReadConfig().GroupTemplates[0].Associations);
        Assert.Equal(2, files.Library.TemplateHistory(id).Count);
        var plan = files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original);
        plan.Proposed.Save("Restore group membership");
        Assert.Equal(files.Initial, files.Library.ReadDocument().GetUtf8());
        Assert.Equal(files.Initial, File.ReadAllBytes(files.Source)); files.Library.Verify();
    }

    [Fact]
    public void RestoringAnActiveGroupDoesNotRecoverAnExplicitlyRetiredPart()
    {
        using var files = new Files();
        var target = new DisplayTemplate { Name = "G", ChildTemplates = new() { new() { Name = "part" } } };
        var session = new TemplateEditSession(files.Library.ReadDocument(), target);
        session.Draft.Parts[2].TemplatePartName = "Detachable";
        session.Apply().Save("Name the detachable part");
        var original = files.Library.TemplateHistory(files.Identity("G"))[0];

        // Simulate a removal saved by the older editor, which left the definition in the library.
        var detached = files.Library.ReadDocument();
        detached.RetainArrayEntries("/GroupTemplates/0/SimpleTemplates", new[] { 0, 1 });
        detached.RetainArrayEntries("/GroupTemplates/0/Associations", Array.Empty<int>());
        detached.Save("Detach the part");
        var retired = TemplateRetirement.Prepare(files.Library.ReadDocument(), new DisplayTemplate { Name = "Detachable" });
        TemplateRetirementStore.Retire(retired);

        var error = Assert.Throws<ArgumentException>(() => files.Library.PrepareTemplateRevisionRestore(files.Library.ReadDocument(), original));
        Assert.Contains("Retired Templates", error.Message);
    }

}
