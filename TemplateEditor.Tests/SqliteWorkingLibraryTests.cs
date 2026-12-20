using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class SqliteWorkingLibraryTests
{
    private const string Config = """
        {
          "SimpleTemplates" : [
            { "Name":"Anchor", "TemplateType":"Points", "DefaultFieldValues":{"n":1.00e+0},"extra":{"keep":true} },
            { "Name":"Same", "TemplateType":"Parts", "DefaultFieldValues":{"n":2} },
            { "Name":"Same", "TemplateType":"Parts", "DefaultFieldValues":{"n":3} },
            { "Name":"Standalone", "TemplateType":"Parts", "DefaultFieldValues":{"n":4} }
          ],
          "GroupTemplates" : [
            { "Name":"G", "TemplateType":"Groups", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]},{"Name":"Same","FeatureId":2,"Location":[2.00,0]},{"Name":"Same","FeatureId":3,"Location":[4,0]}],"Associations":[{"Type":"Containment","FromFeatureId":1,"ToFeatureId":3,"FromTerminal":7,"ToTerminal":8}] },
            { "Name":"H", "TemplateType":"Groups", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]}] }
          ],
          "unknownRoot":{"keep":"literal"}
        }
        """;
    private static byte[] SourceBytes() => new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\r\n"))).ToArray();

    [Fact]
    public void ImportAndPreviewExportRecoverEveryByteAndNeverWriteProduction()
    {
        using var files = new Files(); var repo = files.Import();
        Assert.Equal(SourceBytes(), repo.ReadDocument().GetUtf8());
        var report = repo.Verify(); Assert.True(report.ImportedBytesMatch); Assert.True(report.ProductionMatchesImport); Assert.Equal(4, report.Links);
        repo.ExportPreview(files.PathFor("preview.json")); Assert.Equal(SourceBytes(), File.ReadAllBytes(files.PathFor("preview.json")));
        Assert.Throws<IOException>(() => repo.ExportPreview(files.Source));
        Assert.Throws<IOException>(() => repo.ExportPreview(files.PathFor("preview.json")));
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
        Assert.False(Directory.Exists(files.PathFor("Backups")));
    }

    [Fact]
    public void ChangedPlacementTestsIncludeGroupsThatUseAnUpdatedPartAndExcludeRemovedTemplates()
    {
        using var files = new Files();
        var repo = files.Import();
        var working = repo.ReadDocument();
        working.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 42);
        working = TemplateLibraryMaintenance.Delete(working, new DisplayTemplate { Name = "Standalone" }).Proposed;
        working.AppendGroup(new[] { new SimpleTemplate { Name = "New part", GroupLayer = "ElectricDevice" } },
            new GroupTemplate { Name = "New group", SimpleTemplates = new() { new() { Name = "New part", FeatureId = 1 } } });

        var tests = PublicationSummaries.ChangedPlacementTests(repo.ReadPublishedBaseline(), working);
        Assert.Equal(new[] { "G", "H", "New group" }, tests.Select(test => test.Name));
        var shared = tests[1].Targets.Single();
        Assert.Equal(42, ((JsonElement)shared.DefaultFieldValues["n"]).GetInt32());
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void PlacementTestWorkspaceRejectsSimilarSiblingPaths()
    {
        string gdb = Path.Combine(Path.GetTempPath(), "PlacementTest.gdb");
        Assert.True(PlacementTestCase.IsInWorkspace(Path.Combine(gdb, "Electric", "Device"), gdb));
        Assert.False(PlacementTestCase.IsInWorkspace(Path.Combine(gdb + "-other", "Electric", "Device"), gdb));
        Assert.False(PlacementTestCase.IsInWorkspace(Path.Combine(gdb, "..", "Production.gdb", "Device"), gdb));
    }

    [Fact]
    public void PreviewCanReplaceAnApprovedExportAndProtectsBothProductionPaths()
    {
        using var files = new Files();
        var repo = files.Import();
        string preview = files.PathFor("preview.json");
        string otherProduction = files.PathFor("configured-production.json");
        File.WriteAllText(preview, "previous preview");
        File.WriteAllText(otherProduction, "configured production");
        Assert.Throws<IOException>(() => repo.ExportPreview(preview));
        Assert.Equal("previous preview", File.ReadAllText(preview));
        repo.ExportPreview(preview, overwrite: true);
        Assert.Equal(SourceBytes(), File.ReadAllBytes(preview));
        Assert.Throws<IOException>(() => repo.ExportPreview(files.Source, overwrite: true));
        var configured = new SqliteWorkingLibrary(files.Database, otherProduction);
        Assert.Throws<IOException>(() => configured.ExportPreview(otherProduction, overwrite: true));
        Assert.Throws<IOException>(() => configured.ExportPreview(files.Source, overwrite: true));
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
        Assert.Equal("configured production", File.ReadAllText(otherProduction));
    }

    [Fact]
    public void RepairCorrectsNumberedLayersAndSharedPartReferencesInTheWorkingLibrary()
    {
        using var files = new Files();
        var repo = files.Import();
        var draft = repo.ReadDocument();
        const string capturedName = "L0ElectricDevice | L0ElectricDevice | Switch";
        draft.SetStringProperty("/SimpleTemplates/0", "Name", capturedName);
        draft.SetStringProperty("/SimpleTemplates/0", "GroupLayer", "L0ElectricDevice");
        draft.SetStringProperty("/GroupTemplates/0", "Name", "L0ElectricDevice");
        draft.SetStringProperty("/GroupTemplates/0/SimpleTemplates/0", "Name", capturedName);
        draft.SetStringProperty("/GroupTemplates/1/SimpleTemplates/0", "Name", capturedName);
        draft.Save();
        var original = repo.ReadDocument();
        var session = new TemplateEditSession(original, new DisplayTemplate { Name = "L0ElectricDevice" });
        Assert.True(session.Draft.CanRepairLayerNames);
        session.Draft.RepairLayerNames();
        Assert.False(session.Draft.CanRepairLayerNames);
        Assert.Contains("H", session.SharedChangesMessage());
        var (edited, changes) = session.ApplyForReview();
        Assert.Contains(changes, change => change.Field.EndsWith(" / GroupLayer") && change.After == "\"ElectricDevice\"");
        edited.Save();

        var saved = repo.ReadDocument();
        var config = saved.ReadConfig();
        Assert.Equal("ElectricDevice", config.SimpleTemplates[0].GroupLayer);
        Assert.Equal("ElectricDevice | ED | Switch", config.SimpleTemplates[0].Name);
        Assert.Equal("ElectricDevice", config.GroupTemplates[0].Name);
        Assert.All(config.GroupTemplates, group => Assert.Equal(config.SimpleTemplates[0].Name, group.SimpleTemplates[0].Name));
        Assert.Equal(original.WorkingState.EntryIds["SimpleTemplates"], saved.WorkingState.EntryIds["SimpleTemplates"]);
        Assert.Equal(original.WorkingState.EntryIds["GroupTemplates"], saved.WorkingState.EntryIds["GroupTemplates"]);
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void ReplaceGroupKeepsItsIdentityAndSharedDefinitionsInWorkingHistory()
    {
        using var files = new Files();
        var repo = files.Import();
        var original = repo.ReadDocument();
        original.SetStringProperty("/GroupTemplates/0", "CustomProperty", "Keep this");
        original.SetStringProperty("/SimpleTemplates/1", "Name", "Existing");
        original.SetStringProperty("/GroupTemplates/0/SimpleTemplates/1", "Name", "Existing");
        original.Save();
        var before = repo.ReadDocument();
        var replacement = new GroupTemplate
        {
            Name = "G", TemplateType = "Groups",
            SimpleTemplates = new()
            {
                new() { Name = "Anchor", FeatureId = 1, Location = new() { 0, 0 } },
                new() { Name = "Pad", FeatureId = 2, Polygon = new() { new() { 0, 0 }, new() { 0, 1 }, new() { 1, 0 } } },
                new() { Name = "Existing", FeatureId = 3, Location = new() { 2, 1 } }
            },
            Associations = new() { new() { Type = "Containment", FromFeatureId = 2, ToFeatureId = 1 } }
        };
        var plan = TemplateLibraryMaintenance.ReplaceGroup(before, new DisplayTemplate { Name = "G" }, new[]
        {
            new SimpleTemplate { Name = "Anchor", GroupLayer = "ElectricDevice" },
            new SimpleTemplate { Name = "Pad", GroupLayer = "StructureBoundary" },
            new SimpleTemplate { Name = "Existing", GroupLayer = "ElectricDevice" }
        }, replacement);
        plan.Proposed.Save("Replace group: G");

        var saved = repo.ReadDocument();
        var config = saved.ReadConfig();
        Assert.Equal(new[] { "G", "H" }, config.GroupTemplates.Select(group => group.Name));
        Assert.Equal(new[] { "Anchor (2)", "Pad", "Existing" }, config.GroupTemplates[0].SimpleTemplates.Select(part => part.Name));
        var link = Assert.Single(config.GroupTemplates[0].Associations);
        Assert.Equal((2, 1), (link.FromFeatureId, link.ToFeatureId));
        Assert.Equal("Anchor", Assert.Single(config.GroupTemplates[1].SimpleTemplates).Name);
        Assert.DoesNotContain(config.SimpleTemplates, part => part.Name == "Same");
        Assert.Equal(before.WorkingState.EntryIds["GroupTemplates"], saved.WorkingState.EntryIds["GroupTemplates"]);
        Assert.Equal(before.WorkingState.EntryIds["SimpleTemplates"][0], saved.WorkingState.EntryIds["SimpleTemplates"][0]);
        Assert.Equal(before.WorkingState.EntryIds["SimpleTemplates"][1], saved.WorkingState.EntryIds["SimpleTemplates"][^1]);
        Assert.Contains("Keep this", Encoding.UTF8.GetString(saved.GetUtf8()));
        Assert.Empty(repo.Retirements());
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void RenameAndDeleteKeepHistoryAndLeavePublicationForLater()
    {
        using var files = new Files();
        var repo = files.Import();
        var before = repo.ReadDocument();
        var session = new TemplateEditSession(before, new DisplayTemplate { Name = "G" });
        session.Draft.Name = "H";
        Assert.Throws<ArgumentException>(() => session.Apply());
        session.Draft.Name = "New group";
        session.Apply().Save(session.RevisionNote);
        var renamed = repo.ReadDocument();
        Assert.Equal("New group", renamed.ReadConfig().GroupTemplates[0].Name);
        Assert.Equal(before.WorkingState.EntryIds["GroupTemplates"], renamed.WorkingState.EntryIds["GroupTemplates"]);
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.Delete(renamed, new DisplayTemplate { Name = "Anchor" }));
        var plan = TemplateLibraryMaintenance.Delete(renamed, new DisplayTemplate { Name = "New group" });
        plan.Proposed.Save("Delete template: New group");
        var after = repo.ReadDocument();
        Assert.Equal("H", Assert.Single(after.ReadConfig().GroupTemplates).Name);
        Assert.Equal(new[] { "Anchor", "Standalone" }, after.ReadConfig().SimpleTemplates.Select(part => part.Name));
        Assert.Empty(repo.Retirements());
        Assert.Contains(repo.WorkingRevisions(), revision => revision.Note == "Delete template: New group");
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void DomainDescriptionsStayReadableInTemplateEditsAndPreviewExports()
    {
        using var files = new Files();
        var repo = files.Import();
        var session = new TemplateEditSession(repo.ReadDocument(), new DisplayTemplate { Name = "Standalone" });
        var part = Assert.Single(session.Draft.Parts);
        const string manufacturer = """G&W ELECTRIC "Québec" \ Distribution""";
        var schema = new TemplateFieldSchema
        {
            Name = "MANUFACTURER", DataType = "Integer",
            Choices = new() { new(JsonSerializer.SerializeToElement(1), manufacturer) }
        };
        part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { [schema.Name] = schema });
        part.AddAttribute(schema);
        var row = Assert.Single(part.AttributeRows, item => item.Field == schema.Name);
        row.SelectedChoice = Assert.Single(row.Choices, choice => choice.Description == manufacturer);

        var edited = session.Apply();
        Assert.Contains("G&W ELECTRIC", part.DefaultsJson);
        Assert.Contains(TemplateChangeReview.Compare(repo.ReadDocument(), edited),
            change => change.Field.EndsWith("MANUFACTURER", StringComparison.Ordinal) && change.After.Contains("G&W ELECTRIC"));
        edited.Save();
        const string preview = "preview.json";
        repo.ExportPreview(files.PathFor(preview));
        string json = File.ReadAllText(files.PathFor(preview));
        Assert.Contains("G&W ELECTRIC", json);
        Assert.DoesNotContain(@"G\u0026W", json);
        using var exported = JsonDocument.Parse(json);
        Assert.Equal(manufacturer, exported.RootElement.GetProperty("SimpleTemplates")[3]
            .GetProperty("DefaultFieldValues").GetProperty(schema.Name).GetString());
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void WorkingSavesCreateRevisionsAndRejectStaleDocumentsWithoutProductionChanges()
    {
        using var files = new Files(); var repo = files.Import(); var first = repo.ReadDocument(); var stale = repo.ReadDocument();
        string identity = first.WorkingState.EntryIds["SimpleTemplates"][0];
        first.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 99); first.Save();
        Assert.Equal(2, repo.Info().CommitId); Assert.False(first.HasChanges);
        Assert.Equal(identity, repo.ReadDocument().WorkingState.EntryIds["SimpleTemplates"][0]);
        stale.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 77); Assert.Throws<IOException>(() => stale.Save());
        Assert.Equal(99, ((JsonElement)repo.ReadDocument().ReadConfig().SimpleTemplates[0].DefaultFieldValues["n"]).GetInt32());
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
        Assert.Throws<InvalidOperationException>(() => first.SaveAs(files.Source, overwrite: true));
        repo.Verify();
    }

    [Fact]
    public void NoOpSaveKeepsTheCommitAndImportIsIdempotent()
    {
        using var files = new Files(); var repo = files.Import(); repo.ReadDocument().Save();
        Assert.Equal(1, repo.Info().CommitId);
        Assert.Equal(repo.Info(), SqliteWorkingLibrary.Import(files.Source, files.Database).Info());
    }

    [Fact]
    public void ImportedRetirementsRemainRecoverableInsideTheWorkingDatabase()
    {
        using var files = new Files();
        var plan = TemplateRetirement.Prepare(TemplateConfigDocument.Load(files.Source), new DisplayTemplate { Name = "G" }); TemplateRetirementStore.Retire(plan);
        byte[] production = File.ReadAllBytes(files.Source); var archive = Assert.Single(Directory.GetFiles(TemplateRetirementStore.ArchiveDirectory(files.Source), "*.json")); byte[] archiveBytes = File.ReadAllBytes(archive);
        var repo = files.Import(); var record = repo.Hydrate(Assert.Single(repo.Retirements()));
        var restore = TemplateRetirement.PrepareRestore(repo.ReadDocument(), record.Record); TemplateRetirementStore.Restore(record, restore);
        Assert.Equal(SourceBytes(), repo.ReadDocument().GetUtf8()); Assert.NotNull(Assert.Single(repo.Retirements()).Record.RestoredAt);
        Assert.Equal(production, File.ReadAllBytes(files.Source)); Assert.Equal(archiveBytes, File.ReadAllBytes(archive));
        Assert.True(repo.Verify().ImportedBytesMatch);
    }

    [Fact]
    public void WorkingRetirementAndRestoreAreAtomicAndKeepTemplateIdentities()
    {
        using var files = new Files(); var repo = files.Import(); var original = repo.ReadDocument(); var ids = original.WorkingState.EntryIds["SimpleTemplates"].ToArray();
        var retired = TemplateRetirement.Prepare(original, new DisplayTemplate { Name = "G" }); TemplateRetirementStore.Retire(retired);
        Assert.Equal(new[] { ids[0], ids[3] }, repo.ReadDocument().WorkingState.EntryIds["SimpleTemplates"]);
        Assert.False(Directory.Exists(TemplateRetirementStore.ArchiveDirectory(files.Source)));
        var record = repo.Hydrate(Assert.Single(repo.Retirements()));
        var current = repo.ReadDocument(); current.SetValue("/unknownRoot/keep", "working edit"); current.Save();
        var restore = TemplateRetirement.PrepareRestore(repo.ReadDocument(), record.Record); TemplateRetirementStore.Restore(record, restore);
        Assert.Equal(ids, repo.ReadDocument().WorkingState.EntryIds["SimpleTemplates"]);
        Assert.Contains("working edit", Encoding.UTF8.GetString(repo.ReadDocument().GetUtf8()));
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source)); repo.Verify();
    }

    [Fact]
    public void EditorReorderingDuplicationAndBulkCategoriesRetainWorkingIdentityMaps()
    {
        using var files = new Files(); var repo = files.Import(); var original = repo.ReadDocument();
        var session = new TemplateEditSession(original, new DisplayTemplate { Name = "G", ChildTemplates = new() { new() { Name = "Anchor" } } });
        string second = original.WorkingState.EntryIds["SimpleTemplates"][1];
        session.Draft.Parts[1].DefaultsJson = "{\"n\":200}"; session.Draft.Parts[2].DefaultsJson = "{\"n\":300}";
        session.Draft.SelectedPart = session.Draft.Parts[1]; session.Draft.MoveDownCommand.Execute(null); var edited = session.Apply(); edited.Save();
        Assert.Equal(second, repo.ReadDocument().WorkingState.EntryIds["SimpleTemplates"][2]);
        var document = repo.ReadDocument(); var source = TemplateLibraryMaintenance.ResolveTarget(document, new DisplayTemplate { Name = "G" }); var duplicate = TemplateLibraryMaintenance.Duplicate(document, source, "Copy", "New"); duplicate.Proposed.Save();
        document = repo.ReadDocument(); var categories = TemplateLibraryMaintenance.AssignCategory(document, TemplateLibraryMaintenance.Catalog(document), "New category"); categories.Proposed.Save();
        Assert.Equal(7, repo.ReadDocument().ReadConfig().SimpleTemplates.Count);
        Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source)); repo.Verify();
    }

    [Fact]
    public void InvalidArchiveRollsBackTheWholeImport()
    {
        using var files = new Files(); string directory = TemplateRetirementStore.ArchiveDirectory(files.Source); Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json"), "{}");
        Assert.Throws<InvalidDataException>(() => files.Import()); Assert.False(File.Exists(files.Database)); Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void UnchangedContentBlocksAreReusedAcrossWorkingRevisions()
    {
        using var files = new Files(); var repo = files.Import();
        var initial = repo.ReadDocument(); initial.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 22); initial.Save();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = files.Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM revisions"; Assert.Equal(7L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM snapshots"; Assert.Equal(2L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM contents WHERE length(bytes)>1000"; Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public void LegacySourceFilesAreNotNeededAfterImportAndCannotBeRecreatedByPreviewExport()
    {
        using var files = new Files(); var repo = files.Import(); File.Delete(files.Source);
        var document = SqliteWorkingLibrary.Import(files.Source, files.Database).ReadDocument(); document.SetValue("/unknownRoot/keep", "offline working edit"); document.Save();
        Assert.False(repo.Verify().ProductionMatchesImport);
        Assert.Throws<IOException>(() => repo.ExportPreview(files.Source)); Assert.False(File.Exists(files.Source));
        repo.ExportPreview(files.PathFor("offline-preview.json")); Assert.True(File.Exists(files.PathFor("offline-preview.json")));
    }

    [Fact]
    public void VerificationDetectsAChangedRelationalPartAssignment()
    {
        using var files = new Files(); var repo = files.Import();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = files.Database, Pooling = false }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "UPDATE group_parts SET definition_ordinal=2 WHERE group_ordinal=0 AND part_ordinal=1"; command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => repo.Verify()); Assert.Equal(SourceBytes(), File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void ImportUsesRetirementIndicesToKeepIdenticalDefinitionOccurrencesDistinct()
    {
        using var files = new Files();
        var root = System.Text.Json.Nodes.JsonNode.Parse(Config)!;
        root["SimpleTemplates"]![2] = root["SimpleTemplates"]![1]!.DeepClone();
        root["GroupTemplates"]![0]!["SimpleTemplates"]!.AsArray().RemoveAt(2);
        root["GroupTemplates"]![0]!["Associations"]![0]!["ToFeatureId"] = 2;
        root["GroupTemplates"]![1]!["SimpleTemplates"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"Name\":\"Same\",\"FeatureId\":2,\"Location\":[4,0]}"));
        File.WriteAllText(files.Source, root.ToJsonString());
        var original = TemplateConfigDocument.Load(files.Source);
        var retired = TemplateRetirement.Prepare(original, new DisplayTemplate { Name = "G" });
        retired.Record.LibraryFileName = Path.GetFileName(files.Source); retired.Record.State = "Restored"; retired.Record.RestoredAt = DateTimeOffset.Now;
        string folder = TemplateRetirementStore.ArchiveDirectory(files.Source); Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, retired.Record.Id + ".json"), JsonSerializer.SerializeToUtf8Bytes(retired.Record));
        var repo = files.Import(); var ids = repo.ReadDocument().WorkingState.EntryIds;
        var history = repo.Hydrate(Assert.Single(repo.Retirements()));
        var archivedAfter = repo.SnapshotIds(history.Record.WorkingAfterSnapshotId);
        Assert.Equal(ids["SimpleTemplates"][2], archivedAfter["SimpleTemplates"][1]);
        Assert.NotEqual(ids["SimpleTemplates"][1], archivedAfter["SimpleTemplates"][1]); repo.Verify();
    }

    [Fact]
    public void SuppliedLibrarySizedWorkingEditVerifiesAndLeavesItsImportUntouched()
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json"); if (!File.Exists(sample)) return;
        using var files = new Files(); byte[] source = File.ReadAllBytes(sample); File.WriteAllBytes(files.Source, source);
        var repo = files.Import(); var document = repo.ReadDocument(); var ids = document.WorkingState.EntryIds["SimpleTemplates"].ToArray();
        document.SetStringProperty("/SimpleTemplates/0", "TemplateType", "Working only test"); document.Save();
        Assert.Equal(ids, repo.ReadDocument().WorkingState.EntryIds["SimpleTemplates"]);
        Assert.Equal(source, File.ReadAllBytes(files.Source)); Assert.True(repo.Verify().ImportedBytesMatch);
    }

    private sealed class Files : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "WorkingLibraryTests", Guid.NewGuid().ToString("N"));
        public string Source => PathFor("production.json"); public string Database => PathFor("working.sqlite");
        public Files() { Directory.CreateDirectory(_directory); File.WriteAllBytes(Source, SourceBytes()); }
        public string PathFor(string name) => Path.Combine(_directory, name);
        public SqliteWorkingLibrary Import() => SqliteWorkingLibrary.Import(Source, Database);
        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
