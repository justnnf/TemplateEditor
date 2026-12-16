using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateLibraryMaintenanceTests
{
    private const string Config = """
        {
          "SimpleTemplates" : [
            { "Name" : "Anchor", "TemplateType" : "Points", "GroupLayer":"ElectricDevice", "DefaultFieldValues":{"n":1.00e+0}, "unknown":{"flag":true} },
            { "Name" : "Same", "TemplateType" : "Switches", "DefaultFieldValues":{"n":2} },
            { "Name" : "Same", "TemplateType" : "Switches", "DefaultFieldValues":{"n":3} },
            { "Name" : "Standalone", "DefaultFieldValues":{"n":4.00}, "Geometry":[[1.00,2.00],[3.0,4.0],[5,6]], "unknown":"retain" }
          ],
          "GroupTemplates" : [
            { "Name":"G", "TemplateType":"Assemblies", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]},{"Name":"Same","FeatureId":2,"Location":[2.00,0],"unknown":7},{"Name":"Same","FeatureId":3,"SketchType":"Line"}],"Associations":[{"Type":"Containment","FromFeatureId":1,"ToFeatureId":3,"FromTerminal":7,"ToTerminal":8,"unknown":true}],"unknown":"group" },
            { "Name":"H", "TemplateType":"Assemblies", "SimpleTemplates":[{"Name":"Anchor","FeatureId":1,"Location":[0,0]}] }
          ],
          "unknownRoot":"retain"
        }
        """;
    private static TemplateConfigDocument Document() => TemplateConfigDocument.FromUtf8(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\r\n"))).ToArray());
    private static TemplateLibraryEntry Entry(TemplateConfigDocument document, string name) => TemplateLibraryMaintenance.ResolveTarget(document, new DisplayTemplate { Name = name });

    [Fact]
    public void GroupCopyClonesResolvedOccurrencesAndRetainsGeometrySketchesAndAssociations()
    {
        var document = Document();
        var result = TemplateLibraryMaintenance.Duplicate(document, Entry(document, "G"), "G Copy", "New assemblies");
        Assert.False(document.HasChanges);
        var config = result.Proposed.ReadConfig();
        Assert.Equal(7, config.SimpleTemplates.Count);
        var group = config.GroupTemplates[2];
        Assert.Equal("G Copy", group.Name);
        Assert.Equal("New assemblies", group.TemplateType);
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        Assert.Equal(new[] { 1d, 2d, 3d }, group.SimpleTemplates.Select(part => ((JsonElement)resolved[part].DefaultFieldValues["n"]).GetDouble()));
        Assert.All(group.SimpleTemplates, part => Assert.True(config.SimpleTemplates.IndexOf(resolved[part]) >= 4));
        Assert.Equal("Points", resolved[group.SimpleTemplates[0]].TemplateType);
        Assert.Equal("Line", group.SimpleTemplates[2].SketchType);
        Assert.Equal(7, Assert.Single(group.Associations).FromTerminal);
        Assert.Equal(8, Assert.Single(group.Associations).ToTerminal);
        string text = Encoding.UTF8.GetString(result.Proposed.GetUtf8());
        Assert.Contains("2.00", text); Assert.Contains("1.00e+0", text); Assert.Contains("\"unknown\"", text);
        Assert.Equal(4, result.Changes.Count);
        result.Proposed.SetValue("/SimpleTemplates/4/DefaultFieldValues/n", 99);
        Assert.Equal(1d, ((JsonElement)result.Proposed.ReadConfig().SimpleTemplates[0].DefaultFieldValues["n"]).GetDouble());
    }

    [Fact]
    public void SimpleCopyAddsCategoryWithoutDroppingUnknownDataAndKeepsOriginalEntriesExact()
    {
        var document = Document();
        var result = TemplateLibraryMaintenance.Duplicate(document, Entry(document, "Standalone"), "Standalone copy", "Misc");
        var config = result.Proposed.ReadConfig();
        Assert.Equal("Standalone copy", config.SimpleTemplates[4].Name);
        Assert.Equal("Misc", config.SimpleTemplates[4].TemplateType);
        Assert.Equal(2, config.GroupTemplates.Count);
        AssertOriginalEntriesUnchanged(document, result.Proposed);
        string text = Encoding.UTF8.GetString(result.Proposed.GetUtf8());
        Assert.Contains("4.00", text); Assert.Contains("1.00", text);
    }

    [Fact]
    public void ExactGroupChildCanBeDuplicatedAsAStandaloneTemplate()
    {
        var document = Document();
        var source = TemplateLibraryMaintenance.ResolveTarget(document, new DisplayTemplate { Name = "Same", IsGroupChild = true, ParentTemplateName = "G", FeatureId = 3 });
        Assert.Equal(2, source.Index);
        var result = TemplateLibraryMaintenance.Duplicate(document, source, "Second switch", "Switches");
        Assert.Equal(3, ((JsonElement)result.Proposed.ReadConfig().SimpleTemplates[4].DefaultFieldValues["n"]).GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("g")]
    [InlineData("Anchor")]
    public void DuplicateRejectsBlankOrExistingNamesWithoutMutatingTheSource(string name)
    {
        var document = Document();
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.Duplicate(document, Entry(document, "G"), name, "Type"));
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void DuplicateCannotResolveAnUnrelatedDanglingReference()
    {
        var document = Document(); document.SetValue("/GroupTemplates/1/SimpleTemplates/0/Name", "Missing");
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.Duplicate(document, Entry(document, "Standalone"), "Missing", "Type"));
    }

    [Fact]
    public void ReusedDefinitionInsideASourceGroupGetsOneIndependentCopy()
    {
        var document = Document();
        document.SetValue("/GroupTemplates/0/SimpleTemplates/1/Name", "Anchor"); document.SetValue("/GroupTemplates/0/SimpleTemplates/2/Name", "Anchor");
        var result = TemplateLibraryMaintenance.Duplicate(document, Entry(document, "G"), "Shared copy", "Type");
        var config = result.Proposed.ReadConfig();
        Assert.Equal(5, config.SimpleTemplates.Count);
        Assert.Single(config.GroupTemplates[2].SimpleTemplates.Select(part => part.Name).Distinct());
        Assert.NotEqual("Anchor", config.GroupTemplates[2].SimpleTemplates[0].Name);
    }

    [Fact]
    public void CategoriesPatchOnlySelectedOccurrencesAndCanAddMissingMetadata()
    {
        var document = Document(); var catalog = TemplateLibraryMaintenance.Catalog(document);
        var result = TemplateLibraryMaintenance.AssignCategory(document, new[] { catalog.Single(entry => entry.Kind == "Simple" && entry.Index == 2), Entry(document, "Standalone"), Entry(document, "G") }, " Updated ");
        var config = result.Proposed.ReadConfig();
        Assert.Equal("Switches", config.SimpleTemplates[1].TemplateType);
        Assert.Equal("Updated", config.SimpleTemplates[2].TemplateType);
        Assert.Equal("Updated", config.SimpleTemplates[3].TemplateType);
        Assert.Equal("Updated", config.GroupTemplates[0].TemplateType);
        Assert.Equal("Assemblies", config.GroupTemplates[1].TemplateType);
        Assert.Equal(3, result.Changes.Count);
        string originalItem = RawEntries(document, "SimpleTemplates")[3];
        string editedItem = RawEntries(result.Proposed, "SimpleTemplates")[3];
        Assert.Contains("\"n\":4.00", editedItem); Assert.Contains("\"unknown\":\"retain\"", editedItem);
        Assert.Equal(RawEntries(document, "SimpleTemplates")[0], RawEntries(result.Proposed, "SimpleTemplates")[0]);
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void NoOpCategoriesPreserveEveryByteAndInvalidSelectionsAreRejected()
    {
        var document = Document(); var source = Entry(document, "G");
        var plan = TemplateLibraryMaintenance.AssignCategory(document, new[] { source, source }, "Assemblies");
        Assert.False(plan.Proposed.HasChanges); Assert.Empty(plan.Changes); Assert.Equal(document.GetUtf8(), plan.Proposed.GetUtf8());
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.AssignCategory(document, Array.Empty<TemplateLibraryEntry>(), "Type"));
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.AssignCategory(document, new[] { source }, " "));
        Assert.Throws<ArgumentException>(() => TemplateLibraryMaintenance.AssignCategory(document, new[] { source with { Name = "stale" } }, "Type"));
    }

    [Fact]
    public void CategorySelectionPersistsAcrossFiltersAndWholeCategoryIgnoresSearchAndKind()
    {
        var model = new TemplateCategoryViewModel(Document());
        model.Kind = "Group"; model.SelectVisible(); Assert.Equal(2, model.CheckedEntries.Count());
        model.Search = "no results"; Assert.Empty(model.VisibleRows); Assert.Contains("2 not currently shown", model.SelectionStatus);
        model.CategoryFilter = model.CategoryFilters.Single(filter => filter.Value == "Switches");
        model.SelectWholeCategory();
        Assert.Equal(new[] { 1, 2 }, model.CheckedEntries.Select(entry => entry.Index));
        model.ClearSelection(); Assert.Empty(model.CheckedEntries);
        model.Kind = "All"; model.Search = ""; model.CategoryFilter = model.CategoryFilters[0];
        model.SelectVisible(); Assert.Equal(3, model.CheckedEntries.Count());
    }

    [Fact]
    public void CategoryRenameMergeAndCaseChangesUseTheExistingTemplateTypeFieldOnly()
    {
        var document = Document(); var model = new TemplateCategoryViewModel(document);
        model.CategoryFilter = model.CategoryFilters.Single(filter => filter.Value == "Assemblies"); model.SelectWholeCategory();
        var result = TemplateLibraryMaintenance.AssignCategory(document, model.CheckedEntries, "Switches");
        Assert.DoesNotContain("Assemblies", TemplateLibraryMaintenance.Categories(result.Proposed));
        Assert.All(result.Proposed.ReadConfig().GroupTemplates, group => Assert.Equal("Switches", group.TemplateType));
        var casing = TemplateLibraryMaintenance.AssignCategory(document, model.CheckedEntries, "ASSEMBLIES");
        Assert.All(casing.Proposed.ReadConfig().GroupTemplates, group => Assert.Equal("ASSEMBLIES", group.TemplateType));
    }

    [Fact]
    public void SuppliedLibraryDuplicationRetainsAllOriginalEntries()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json"); if (!File.Exists(path)) return;
        var document = TemplateConfigDocument.Load(path);
        var group = TemplateLibraryMaintenance.Catalog(document).First(entry => entry.Kind == "Group");
        var plan = TemplateLibraryMaintenance.Duplicate(document, group, "Maintenance test copy", string.IsNullOrWhiteSpace(group.Category) ? "Test" : group.Category);
        AssertOriginalEntriesUnchanged(document, plan.Proposed);
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void SuppliedLibraryCanUpdateAllCategoriesAsOneDetachedPlan()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json"); if (!File.Exists(path)) return;
        var document = TemplateConfigDocument.Load(path); var selected = TemplateLibraryMaintenance.Catalog(document);
        var plan = TemplateLibraryMaintenance.AssignCategory(document, selected, "Bulk maintenance test");
        Assert.Equal(selected.Count, plan.Changes.Count);
        Assert.All(TemplateLibraryMaintenance.Catalog(plan.Proposed), entry => Assert.Equal("Bulk maintenance test", entry.Category));
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void BulkCategoryPatchesKeepMixedWhitespaceAndEveryUnselectedByte()
    {
        string text = Config.ReplaceLineEndings("\r\n").Replace("\r\n    {", "\r\n\t{");
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(text));
        var selected = TemplateLibraryMaintenance.Catalog(document).Where(entry => entry.Category == "Switches");
        var plan = TemplateLibraryMaintenance.AssignCategory(document, selected, "New");
        Assert.Equal(text.Replace("\"TemplateType\" : \"Switches\"", "\"TemplateType\" : \"New\""), Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
    }

    [Fact]
    public void StringPropertyInsertionPreservesRawTokensAndExistingCategoryNoOps()
    {
        var document = Document();
        string text = Encoding.UTF8.GetString(document.GetUtf8());
        document.SetStringProperty("/SimpleTemplates/0", "TemplateType", "Points"); Assert.False(document.HasChanges);
        document.SetStringProperty("/SimpleTemplates/3", "TemplateType", "New");
        Assert.Equal(text.Replace("\"unknown\":\"retain\" }", "\"unknown\":\"retain\", \"TemplateType\" : \"New\" }"), Encoding.UTF8.GetString(document.GetUtf8()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaintenanceUsesOneBackupAndRejectsExternalChanges(bool duplicate)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TemplateMaintenanceTests", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "library.json"); byte[] before = Document().GetUtf8(); File.WriteAllBytes(path, before);
            var document = TemplateConfigDocument.Load(path);
            TemplateMaintenancePlan Plan(TemplateConfigDocument source) => duplicate ? TemplateLibraryMaintenance.Duplicate(source, Entry(source, "G"), "Copy", "Type") : TemplateLibraryMaintenance.AssignCategory(source, TemplateLibraryMaintenance.Catalog(source), "Type");
            var plan = Plan(document); plan.Proposed.Save();
            Assert.Equal(before, File.ReadAllBytes(plan.Proposed.LastBackupPath));
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "Backups")));
            var current = TemplateConfigDocument.Load(path);
            var stale = duplicate ? TemplateLibraryMaintenance.Duplicate(current, Entry(current, "G"), "Another copy", "Type") : TemplateLibraryMaintenance.AssignCategory(current, TemplateLibraryMaintenance.Catalog(current), "Changed");
            File.AppendAllText(path, " "); byte[] external = File.ReadAllBytes(path);
            Assert.Throws<IOException>(() => stale.Proposed.Save());
            Assert.Equal(external, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string[] RawEntries(TemplateConfigDocument document, string name)
    {
        byte[] bytes = document.GetUtf8(); using var parsed = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
        return parsed.RootElement.GetProperty(name).EnumerateArray().Select(item => item.GetRawText()).ToArray();
    }
    private static void AssertOriginalEntriesUnchanged(TemplateConfigDocument before, TemplateConfigDocument after)
    {
        foreach (string array in new[] { "SimpleTemplates", "GroupTemplates" }) Assert.Equal(RawEntries(before, array), RawEntries(after, array).Take(RawEntries(before, array).Length));
    }
    [Fact]
    public void CategoryGroupsStartCollapsedAndSharedPartsUseTheSameSelection()
    {
        var model = new TemplateCategoryViewModel(Document());
        Assert.Equal(new[] { "G", "H", "Standalone" }, model.VisibleRows.Select(row => row.Name));
        var group = model.Rows.Single(row => row.Kind == "Group" && row.Name == "G");
        group.IsChecked = true; Assert.Single(model.CheckedEntries);
        group.IsExpanded = true;
        Assert.Equal(3, model.VisibleRows.Count(row => row.IsPart));
        group.Children[0].IsChecked = true;
        var other = model.Rows.Single(row => row.Kind == "Group" && row.Name == "H");
        Assert.True(other.Children[0].IsChecked);
        Assert.Equal(2, model.CheckedEntries.Count());
        group.IsExpanded = false; Assert.DoesNotContain(model.VisibleRows, row => row.IsPart);
        Assert.Contains("1 not currently shown", model.SelectionStatus);
        model.Kind = "Simple"; model.Search = "Same";
        Assert.Equal(3, model.VisibleRows.Count()); // contextual group and two occurrences
        Assert.False(model.VisibleRows.First().MatchesFilter);
        model.ClearSelection(); model.SelectVisible();
        Assert.Equal(2, model.CheckedEntries.Count());
        Assert.All(model.CheckedEntries, entry => Assert.Equal("Simple", entry.Kind));
    }

    [Fact]
    public void BulkGroupStatusCascadesOnlyToResolvedParts()
    {
        var document=Document();var selected=Entry(document,"G");var plan=TemplateLibraryMaintenance.AssignStatus(document,new[]{selected,selected},"Obsolete");
        Assert.Equal(4,plan.Changes.Count);Assert.Equal("Obsolete",plan.Proposed.ReadConfig().GroupTemplates[0].Status);
        Assert.All(plan.Proposed.ReadConfig().SimpleTemplates.Take(3),item=>Assert.Equal("Obsolete",item.Status));
        Assert.Equal(RawEntries(document,"SimpleTemplates")[3],RawEntries(plan.Proposed,"SimpleTemplates")[3]);
        Assert.Equal(RawEntries(document,"GroupTemplates")[1],RawEntries(plan.Proposed,"GroupTemplates")[1]);Assert.Contains("H",plan.Explanation);
        Assert.True(plan.Proposed.GetUtf8().AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf}));Assert.Contains("2.00",Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));Assert.False(document.HasChanges);
    }
    [Fact]
    public void BulkSharedDefinitionStatusReviewsEveryOwnerAndResolvesRepeatedNamesExactly()
    {
        var document=Document();var catalog=TemplateLibraryMaintenance.Catalog(document);var shared=catalog.Single(item=>item.Kind=="Simple"&&item.Index==0);var repeated=catalog.Single(item=>item.Kind=="Simple"&&item.Index==2);
        var plan=TemplateLibraryMaintenance.AssignStatus(document,new[]{shared,repeated},"Obsolete");Assert.Equal(2,plan.Changes.Count);Assert.Contains("G",plan.Explanation);Assert.Contains("H",plan.Explanation);
        var config=plan.Proposed.ReadConfig();Assert.Equal("Obsolete",config.SimpleTemplates[0].Status);Assert.Equal("Active",config.SimpleTemplates[1].Status);Assert.Equal("Obsolete",config.SimpleTemplates[2].Status);
        Assert.All(config.GroupTemplates,item=>Assert.Equal("Active",item.Status));Assert.Equal(RawEntries(document,"GroupTemplates"),RawEntries(plan.Proposed,"GroupTemplates"));Assert.Contains("1.00e+0",Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
    }
    [Fact]
    public void BulkStatusNoOpsAndInvalidTargetsDoNotChangeLegacyBytes()
    {
        var doc=Document();var entries=TemplateLibraryMaintenance.Catalog(doc);var noop=TemplateLibraryMaintenance.AssignStatus(doc,entries,"Active");Assert.Empty(noop.Changes);Assert.Equal(doc.GetUtf8(),noop.Proposed.GetUtf8());
        Assert.Throws<ArgumentException>(()=>TemplateLibraryMaintenance.AssignStatus(doc,entries,null));Assert.Throws<ArgumentException>(()=>TemplateLibraryMaintenance.AssignStatus(doc,entries,"Working"));Assert.Throws<ArgumentException>(()=>TemplateLibraryMaintenance.AssignStatus(doc,Array.Empty<TemplateLibraryEntry>(),"Obsolete"));
        Assert.Throws<ArgumentException>(()=>TemplateLibraryMaintenance.AssignStatus(doc,new[]{entries[0] with{Status="Obsolete"}},"Active"));Assert.False(doc.HasChanges);
    }
    [Fact]
    public void BulkStatusFiltersPreserveSelectionAndWholeCategoryIncludesCollapsedDefinitions()
    {
        var doc=Document();doc.SetStringProperty("/GroupTemplates/0","Status","Obsolete");var model=new TemplateCategoryViewModel(doc){StatusFilter="Obsolete",ChangeAction="Template status",TargetStatus="Active"};
        Assert.Equal("G",Assert.Single(model.VisibleRows).Name);model.SelectVisible();Assert.Equal("G",Assert.Single(model.CheckedEntries).Name);Assert.True(model.IsStatusAction);Assert.False(model.IsCategoryAction);
        model.StatusFilter="Active";Assert.Single(model.CheckedEntries);Assert.False(model.VisibleRows.First(row=>row.Name=="G").MatchesFilter);
        model.Search="no matching template";Assert.Contains("1 not currently shown",model.SelectionStatus);
        model.CategoryFilter=model.CategoryFilters.Single(filter=>filter.Value=="Switches");model.SelectWholeCategory();Assert.Equal(new[]{1,2},model.CheckedEntries.Select(item=>item.Index));
        model.ChangeAction="Category";Assert.True(model.IsCategoryAction);Assert.False(model.IsStatusAction);
    }

}
