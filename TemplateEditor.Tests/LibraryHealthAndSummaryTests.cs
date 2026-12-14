using System.Text;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class LibraryHealthAndSummaryTests
{
    private const string Json = """
        {"SimpleTemplates":[{"Name":"Part","TemplateType":"Units","GroupLayer":"ElectricDevice","DefaultFieldValues":{"n":1}}],"GroupTemplates":[{"Name":"Unit","Description":"","Status":"Active","TemplateType":"Units","SimpleTemplates":[{"Name":"Part","FeatureId":1,"Location":[0,0]}],"Associations":[]}]}
        """;
    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LibraryHealthTests", Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root, "production.json");
        public SqliteWorkingLibrary Library { get; }
        public Files() { Directory.CreateDirectory(Root); File.WriteAllText(Source, Json); Library = SqliteWorkingLibrary.Import(Source, Path.Combine(Root, "working.sqlite")); }
        public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true); }
    }
    [Fact]
    public void BaselineAndHealthComparisonAreReadOnlyAndUseStableIdentity()
    {
        using var files = new Files(); byte[] original = File.ReadAllBytes(files.Source), database = File.ReadAllBytes(files.Library.DatabasePath);
        var initial = files.Library.ReadPublishedBaseline();
        Assert.Equal(database, File.ReadAllBytes(files.Library.DatabasePath)); // Does not initialize publishing schema.
        var doc = files.Library.ReadDocument(); doc.SetValue("/SimpleTemplates/0/Name", "Renamed"); doc.Save();
        var issue = new ConfigurationHealthFinding("Warning", "Default value", "n: invalid domain", "Simple", 0);
        var report = LibraryHealthReports.Compare(doc, new[] { issue, new ConfigurationHealthFinding("Error", "Missing origin", "No part 1", "Group", 0) }, initial, new[] { issue, new ConfigurationHealthFinding("Warning", "Old issue", "fixed", "Group", 0) }, "Test");
        Assert.Equal("Existing", report.Items.Single(item => item.Check == "Default value").State);
        Assert.Equal("Renamed", report.Items.Single(item => item.Check == "Default value").Name);
        Assert.Equal("New", report.Items.Single(item => item.Check == "Missing origin").State);
        Assert.Equal("Resolved", report.Items.Single(item => item.Check == "Old issue").State);
        Assert.Null(report.Items.Single(item => item.State == "Resolved").Target);
        Assert.Equal(original, File.ReadAllBytes(files.Source));
    }
    [Fact]
    public void CoverageIsNeverReportedAsNewAndUnknownBaselineIsExplicit()
    {
        var doc = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Json));
        var findings = new[] { new ConfigurationHealthFinding("Not checked", "Coverage", "Open a map"), new ConfigurationHealthFinding("Warning", "Field", "n is absent", "Simple", 0) };
        var report = LibraryHealthReports.Compare(doc, findings, null!, null!, "No comparison");
        Assert.All(report.Items, item => Assert.Equal("Not compared", item.State));
    }
    [Fact]
    public void StructuralFindingsCoverReferencesAssociationsIdsAndCoordinates()
    {
        var config = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Json)).ReadConfig();
        var group = config.GroupTemplates[0]; group.SimpleTemplates[0].FeatureId = 2; group.SimpleTemplates[0].Name = "Missing";
        group.SimpleTemplates[0].Location = new() { 0 }; group.SimpleTemplates.Add(new() { Name = "Part", FeatureId = 2 });
        group.Associations.Add(new() { Type = "Containment", FromFeatureId = 2, ToFeatureId = 3 });
        var findings = TemplateStructureHealth.Check(config);
        foreach (string check in new[] { "Missing origin", "Duplicate part ID", "Unresolved part", "Invalid coordinates", "Broken association" }) Assert.Contains(findings, finding => finding.Check == check && finding.Kind == "Group" && finding.Index == 0);
    }
    [Fact]
    public void NavigationSelectsTheCorrectPartAndDoesNotGuessDuplicateGroupNames()
    {
        var config = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Json)).ReadConfig();
        var target = LibraryHealthReports.Target(config, new("Warning", "Field", "bad", "Simple", 0));
        Assert.NotNull(target); Assert.True(target.IsGroupChild); Assert.Equal("Unit", target.ParentTemplateName); Assert.Equal(1, target.FeatureId);
        config.GroupTemplates.Add(new() { Name = "UNIT", SimpleTemplates = new() });
        Assert.Null(LibraryHealthReports.Target(config, new("Error", "Name", "bad", "Group", 0)));
    }
    [Fact]
    public void SummaryIncludesSharedPartChangesAndStatusTransitionsWithoutWritingProduction()
    {
        using var files = new Files(); byte[] original = File.ReadAllBytes(files.Source);
        var doc = files.Library.ReadDocument(); doc.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 2); doc.SetValue("/GroupTemplates/0/Status", "Obsolete"); doc.Save();
        var plan = files.Library.PreparePublication("Candidate", "");
        var group = Assert.Single(plan.Summary.Items, item => item.Kind == "Group");
        Assert.Equal("Updated", group.Action); Assert.Contains("Active to Obsolete", group.Details); Assert.Contains("Referenced part definitions", group.Details);
        Assert.Contains(plan.Summary.Items, item => item.Kind == "Simple" && item.IsPartDefinition && item.Details.Contains("Default attributes"));
        Assert.Contains("1 updated", plan.Summary.Caption); Assert.Equal(original, File.ReadAllBytes(files.Source)); Assert.Single(files.Library.Releases());
    }
    [Fact]
    public void RenameIsOneUpdateAndRollbackSummaryUsesItsCandidateNotTheCurrentDraft()
    {
        using var files = new Files(); var baseline = files.Library.Releases().Single();
        var doc = files.Library.ReadDocument(); doc.SetValue("/GroupTemplates/0/Name", "Renamed unit"); doc.Save();
        var plan = files.Library.PreparePublication("First", ""); var row = Assert.Single(plan.Summary.Items);
        Assert.Equal("Updated", row.Action); Assert.Equal("Unit", row.PreviousName); Assert.Equal("Renamed unit", row.Name);
        files.Library.Publish(plan); doc = files.Library.ReadDocument(); doc.SetValue("/GroupTemplates/0/Description", "Future draft"); doc.Save();
        var rollback = files.Library.PreparePublication("Rollback", "", baseline.Id);
        var change = Assert.Single(rollback.Summary.Items); Assert.Equal("Unit", change.Name); Assert.DoesNotContain("Description", change.Details);
        Assert.Equal("Future draft", files.Library.ReadDocument().ReadConfig().GroupTemplates[0].Description);
    }
    [Fact]
    public void RetirementAndRestoreHaveDistinctSummaryActions()
    {
        using var files = new Files();
        var retirement = TemplateRetirement.Prepare(files.Library.ReadDocument(), new DisplayTemplate { Name = "Unit", ChildTemplates = new() { new() } });
        TemplateRetirementStore.Retire(retirement);
        var retired = files.Library.PreparePublication("Retire", ""); Assert.Contains(retired.Summary.Items, item => item.Action == "Retired" && item.Kind == "Group"); files.Library.Publish(retired);
        var entry = files.Library.Retirements().Single(); var hydrated = files.Library.Hydrate(entry);
        var restore = TemplateRetirement.PrepareRestore(files.Library.ReadDocument(), hydrated.Record); TemplateRetirementStore.Restore(hydrated, restore);
        var restored = files.Library.PreparePublication("Restore", ""); Assert.Contains(restored.Summary.Items, item => item.Action == "Restored" && item.Kind == "Group");
    }

    [Fact]
    public void RollbackCanRestoreRetiredTemplatesWithoutRestoringTheWorkingDraft()
    {
        using var files = new Files(); var baseline = files.Library.Releases().Single();
        var retirement = TemplateRetirement.Prepare(files.Library.ReadDocument(), new DisplayTemplate { Name = "Unit", ChildTemplates = new() { new() } });
        TemplateRetirementStore.Retire(retirement); files.Library.Publish(files.Library.PreparePublication("Retire", ""));
        byte[] working = files.Library.ReadDocument().GetUtf8();
        var rollback = files.Library.PreparePublication("Rollback", "", baseline.Id);
        Assert.Contains(rollback.Summary.Items, item => item.Kind == "Group" && item.Action == "Restored");
        Assert.Equal(working, files.Library.ReadDocument().GetUtf8());
    }

    [Fact]
    public void UnchangedLegacyFixtureHasNoSpuriousTemplateUpdates()
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json");
        if (!File.Exists(sample)) return;
        using var files = new Files();
        string source = Path.Combine(files.Root, "fixture.json"), database = Path.Combine(files.Root, "fixture.sqlite");
        byte[] original = File.ReadAllBytes(sample); File.WriteAllBytes(source, original);
        var library = SqliteWorkingLibrary.Import(source, database);
        var plan = library.PreparePublication("Unchanged fixture", "");
        Assert.Empty(plan.Summary.Items); Assert.Equal(original, File.ReadAllBytes(source));
        Assert.DoesNotContain(TemplateStructureHealth.Check(library.ReadDocument().ReadConfig()), finding => finding.Check == "Duplicate name" && finding.Kind == "Simple");
    }

    [Fact]
    public void UnknownFieldAddedAsNullIsIncludedInSummaryDetails()
    {
        var first = new WorkingSnapshot(Encoding.UTF8.GetBytes(Json));
        var second = new WorkingSnapshot(Encoding.UTF8.GetBytes(Json.Replace("\"Name\":\"Unit\"", "\"Name\":\"Unit\",\"extra\":null")));
        var ids = new Dictionary<string, List<string>> { ["SimpleTemplates"] = new() { "part" }, ["GroupTemplates"] = new() { "group" } };
        var summary = PublicationSummaries.Compare(first, ids, second, ids, new HashSet<string>(), new HashSet<string>());
        Assert.Equal("extra", Assert.Single(summary.Items).Details);
    }

    [Fact]
    public void SkippedMapChecksDoNotFalselyResolvePreviousMapWarnings()
    {
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Json));
        var previous = new[] { new ConfigurationHealthFinding("Warning", "Default value / field", "bad domain", "Simple", 0) };
        var current = new[] { new ConfigurationHealthFinding("Not checked", "Coverage", "Could not inspect the schema of ElectricDevice.") };
        var report = LibraryHealthReports.Compare(document, current, document, previous, "Incomplete map coverage");
        Assert.DoesNotContain(report.Items, item => item.State == "Resolved");
    }
}
