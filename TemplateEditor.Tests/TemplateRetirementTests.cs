using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateRetirementTests
{
    private const string Config = """
        {
          "SimpleTemplates" : [
            { "Name" : "Shared", "GroupLayer":"ElectricDevice", "DefaultFieldValues":{"n":1.00},"extra":"retain" },
            { "Name" : "Same", "DefaultFieldValues":{"n":2} },
            { "Name" : "Same", "DefaultFieldValues":{"n":3} },
            { "Name" : "Standalone", "DefaultFieldValues":{"n":4} }
          ],
          "GroupTemplates" : [
            { "Name":"G", "SimpleTemplates":[{"Name":"Shared","FeatureId":1,"Location":[0,0]},{"Name":"Same","FeatureId":2,"Location":[2.00,0]},{"Name":"Same","FeatureId":3,"Location":[4,0]}],"Associations":[{"Type":"Containment","FromFeatureId":1,"ToFeatureId":3,"FromTerminal":7,"ToTerminal":8}],"custom":true },
            { "Name":"H", "SimpleTemplates":[{"Name":"Shared","FeatureId":1,"Location":[0,0]}] }
          ],
          "customRoot" : "preserve"
        }
        """;
    private static TemplateConfigDocument Document() => TemplateConfigDocument.FromUtf8(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\r\n"))).ToArray());
    private static DisplayTemplate Target(string name) => new() { Name = name };

    [Theory]
    [InlineData("G")]
    [InlineData("Standalone")]
    public void RetirementAndImmediateRestorePreserveEveryOriginalByte(string name)
    {
        var original = Document();
        var plan = TemplateRetirement.Prepare(original, Target(name));
        Assert.False(original.HasChanges);
        var restored = TemplateRetirement.PrepareRestore(plan.Proposed, plan.Record);
        Assert.Equal(original.GetUtf8(), restored.Proposed.GetUtf8());
        Assert.DoesNotContain("RetiredAt", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
    }

    [Fact]
    public void GroupRetirementKeepsSharedDefinitionsAndRemovesItsExclusiveOccurrences()
    {
        var plan = TemplateRetirement.Prepare(Document(), Target("G"));
        var config = plan.Proposed.ReadConfig();
        Assert.Equal(new[] { "Shared", "Standalone" }, config.SimpleTemplates.Select(item => item.Name));
        Assert.Equal("H", Assert.Single(config.GroupTemplates).Name);
        Assert.Equal(new[] { 1, 2 }, plan.Record.RemovedDefinitions);
        Assert.Contains("1.00", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
        Assert.Contains("customRoot", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
        var review = TemplateRetirement.ReviewChanges(plan.Record, restoring: false);
        Assert.Equal(3, review.Count);
        Assert.All(review, item => Assert.Equal("Retire", item.Action));
        Assert.DoesNotContain(review, item => item.Field.Contains("Standalone") || item.Field.Contains("Shared"));
        Assert.All(TemplateRetirement.ReviewChanges(plan.Record, restoring: true), item => Assert.Equal("Restore", item.Action));
    }

    [Theory]
    [InlineData("Shared")]
    [InlineData("Same")]
    public void ReferencedOrAmbiguousSimpleTemplatesCannotBeRetired(string name)
    {
        var document = Document();
        Assert.Throws<ArgumentException>(() => TemplateRetirement.Prepare(document, Target(name)));
        Assert.False(document.HasChanges);
        Assert.Throws<ArgumentException>(() => TemplateRetirement.Prepare(document, new DisplayTemplate { Name = "Shared", IsGroupChild = true, ParentTemplateName = "G" }));
    }

    [Fact]
    public void RestoreMergesUnrelatedEditsAndUsesTheCurrentSharedDefinition()
    {
        var plan = TemplateRetirement.Prepare(Document(), Target("G"));
        var current = plan.Proposed.Fork();
        current.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 99);
        current.SetValue("/customRoot", "edited while retired");
        var restored = TemplateRetirement.PrepareRestore(current, plan.Record).Proposed;
        var config = restored.ReadConfig();
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        var group = config.GroupTemplates.Single(item => item.Name == "G");
        Assert.Equal(new[] { 99, 2, 3 }, group.SimpleTemplates.Select(part => ((JsonElement)resolved[part].DefaultFieldValues["n"]).GetInt32()));
        Assert.Equal(7, Assert.Single(group.Associations).FromTerminal);
        Assert.Equal(8, Assert.Single(group.Associations).ToTerminal);
        Assert.Contains("edited while retired", Encoding.UTF8.GetString(restored.GetUtf8()));
        Assert.Contains("2.00", Encoding.UTF8.GetString(restored.GetUtf8()));
    }

    [Fact]
    public void RestoreDoesNotOverwriteAnActiveNameOrResolveNewDanglingReferences()
    {
        var plan = TemplateRetirement.Prepare(Document(), Target("G"));
        var collision = plan.Proposed.Fork();
        collision.SetValue("/SimpleTemplates/1/Name", "Same");
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(collision, plan.Record));
        var simplePlan = TemplateRetirement.Prepare(Document(), Target("Standalone"));
        var dangling = simplePlan.Proposed.Fork();
        dangling.SetValue("/GroupTemplates/1/SimpleTemplates/0/Name", "Standalone");
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(dangling, simplePlan.Record));
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(Document(), plan.Record));
    }

    [Fact]
    public void MissingSharedDependenciesMustBeRestoredFirst()
    {
        var first = TemplateRetirement.Prepare(Document(), Target("G"));
        var second = TemplateRetirement.Prepare(first.Proposed, Target("H"));
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(second.Proposed, first.Record));
        var restoredH = TemplateRetirement.PrepareRestore(second.Proposed, second.Record).Proposed;
        Assert.Equal(Document().GetUtf8(), TemplateRetirement.PrepareRestore(restoredH, first.Record).Proposed.GetUtf8());
    }

    [Fact]
    public void RestoreReinsertsRepeatedDefinitionsAheadOfTheirActiveOccurrences()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Config)!;
        root["GroupTemplates"]![0]!["SimpleTemplates"]!.AsArray().RemoveAt(2);
        root["GroupTemplates"]![0]!["Associations"]![0]!["ToFeatureId"] = 2;
        root["GroupTemplates"]![1]!["SimpleTemplates"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"Name\":\"Same\",\"FeatureId\":2,\"Location\":[8,0]}"));
        var original = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(root.ToJsonString()));
        var retired = TemplateRetirement.Prepare(original, Target("G"));
        Assert.Equal(new[] { 1 }, retired.Record.RemovedDefinitions);
        retired.Proposed.SetValue("/customRoot", "unrelated edit");
        var restored = TemplateRetirement.PrepareRestore(retired.Proposed, retired.Record).Proposed.ReadConfig();
        var resolved = TemplateCache.ResolveGroupParts(restored.SimpleTemplates, restored.GroupTemplates);
        Assert.Equal(2, ((JsonElement)resolved[restored.GroupTemplates[0].SimpleTemplates[1]].DefaultFieldValues["n"]).GetInt32());
        Assert.Equal(3, ((JsonElement)resolved[restored.GroupTemplates[1].SimpleTemplates[1]].DefaultFieldValues["n"]).GetInt32());
    }

    [Fact]
    public void SuppliedLibraryGroupRoundTripsWithoutChangingLegacyBytes()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json");
        if (!File.Exists(path)) return;
        var document = TemplateConfigDocument.Load(path);
        var config = document.ReadConfig();
        foreach (string name in config.GroupTemplates.Where(group => group?.Name != null).Take(3).Select(group => group.Name))
        {
            var retired = TemplateRetirement.Prepare(document, Target(name));
            Assert.Equal(document.GetUtf8(), TemplateRetirement.PrepareRestore(retired.Proposed, retired.Record).Proposed.GetUtf8());
        }
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void SnapshotMismatchIsRejectedWithoutChangingTheCurrentLibrary()
    {
        var plan = TemplateRetirement.Prepare(Document(), Target("G"));
        plan.Record.RemovedDefinitions = Array.Empty<int>();
        byte[] current = plan.Proposed.GetUtf8();
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(plan.Proposed, plan.Record));
        Assert.Equal(current, plan.Proposed.GetUtf8());
    }

    [Fact]
    public void ArchiveFailurePreventsRetirementAndSaveFailuresLeaveARecoveryRecord()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("library.json");
        File.WriteAllBytes(path, Document().GetUtf8());
        File.WriteAllText(directory.PathFor("RetiredTemplates"), "blocks directory");
        var plan = TemplateRetirement.Prepare(TemplateConfigDocument.Load(path), Target("G"));
        Assert.Throws<IOException>(() => TemplateRetirementStore.Retire(plan));
        Assert.Equal(Document().GetUtf8(), File.ReadAllBytes(path));
        File.Delete(directory.PathFor("RetiredTemplates"));
        File.WriteAllText(directory.PathFor("Backups"), "blocks backups");
        Assert.Throws<IOException>(() => TemplateRetirementStore.Retire(plan));
        Assert.Equal(Document().GetUtf8(), File.ReadAllBytes(path));
        var entry = Assert.Single(TemplateRetirementStore.List(path));
        Assert.Equal("Prepared", entry.Record.State);
        Assert.False(entry.CanRestore);
        Assert.Equal("Retirement not applied", entry.Status);
        Assert.Throws<ArgumentException>(() => TemplateRetirement.PrepareRestore(TemplateConfigDocument.Load(path), entry.Record));
    }

    [Fact]
    public void SavedRetirementAndRestoreArchiveBothWritesAndKeepAnAuditRecord()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("library.json");
        File.WriteAllBytes(path, Document().GetUtf8());
        var plan = TemplateRetirement.Prepare(TemplateConfigDocument.Load(path), Target("G"));
        Assert.Null(TemplateRetirementStore.Retire(plan));
        var entry = Assert.Single(TemplateRetirementStore.List(path));
        Assert.Equal("Retired", entry.Record.State);
        var restored = TemplateRetirement.PrepareRestore(TemplateConfigDocument.Load(path), entry.Record);
        Assert.Null(TemplateRetirementStore.Restore(entry, restored));
        Assert.Equal(Document().GetUtf8(), File.ReadAllBytes(path));
        Assert.Equal(2, Directory.GetFiles(directory.PathFor("Backups")).Length);
        Assert.NotNull(Assert.Single(TemplateRetirementStore.List(path)).Record.RestoredAt);
    }

    [Fact]
    public void ChangedArchiveOrConfigPreventsAStaleRestore()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("library.json"); File.WriteAllBytes(path, Document().GetUtf8());
        TemplateRetirementStore.Retire(TemplateRetirement.Prepare(TemplateConfigDocument.Load(path), Target("Standalone")));
        var entry = Assert.Single(TemplateRetirementStore.List(path));
        var restore = TemplateRetirement.PrepareRestore(TemplateConfigDocument.Load(path), entry.Record);
        File.AppendAllText(entry.Path, " ");
        Assert.Throws<IOException>(() => TemplateRetirementStore.Restore(entry, restore));
        entry = Assert.Single(TemplateRetirementStore.List(path));
        File.AppendAllText(path, " ");
        Assert.Throws<IOException>(() => TemplateRetirementStore.Restore(entry, restore));
    }

    [Fact]
    public void PreparedRecordCanRecoverASavedRetirementAfterAnInterruptedStatusUpdate()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("library.json"); File.WriteAllBytes(path, Document().GetUtf8());
        TemplateRetirementStore.Retire(TemplateRetirement.Prepare(TemplateConfigDocument.Load(path), Target("Standalone")));
        var entry = Assert.Single(TemplateRetirementStore.List(path));
        entry.Record.State = "Prepared";
        File.WriteAllBytes(entry.Path, JsonSerializer.SerializeToUtf8Bytes(entry.Record));
        entry = Assert.Single(TemplateRetirementStore.List(path));
        Assert.True(entry.CanRestore);
        var restored = TemplateRetirement.PrepareRestore(TemplateConfigDocument.Load(path), entry.Record);
        Assert.Null(TemplateRetirementStore.Restore(entry, restored));
        Assert.Equal(Document().GetUtf8(), File.ReadAllBytes(path));
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "TemplateRetirementTests", Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(_path);
        public string PathFor(string name) => Path.Combine(_path, name);
        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
