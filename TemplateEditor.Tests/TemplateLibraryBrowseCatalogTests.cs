using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateLibraryBrowseCatalogTests
{
    private const string Config = """
        {"SimpleTemplates":[
          {"Name":"Point","GroupLayer":"ElectricDevice","DefaultFieldValues":{"n":1.00e+0}},
          {"Name":"Record","GroupLayer":"ElectricJunctionObject"},
          {"Name":"Line","GroupLayer":"ElectricLine"},
          {"Name":"Standalone","GroupLayer":"StructureBoundary"}],
         "GroupTemplates":[
          {"Name":"G","SimpleTemplates":[{"Name":"Point","FeatureId":1,"Location":[0,0]},{"Name":"Record","FeatureId":2},{"Name":"Line","FeatureId":3,"Line":[[0,0],[1,1]]}],"Associations":[]},
          {"Name":"H","SimpleTemplates":[{"Name":"Point","FeatureId":1,"Location":[0,0]}],"Associations":[]}],"extra":true}
        """;
    private sealed class Files : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "TemplateBrowseTests", Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root,"production.json");
        public SqliteWorkingLibrary Library { get; }
        public Files(bool archived = false)
        {
            Directory.CreateDirectory(Root); File.WriteAllText(Source,Config,new UTF8Encoding(true));
            if(archived) TemplateRetirementStore.Retire(TemplateRetirement.Prepare(TemplateConfigDocument.Load(Source),new DisplayTemplate {Name="G"}));
            Library=SqliteWorkingLibrary.Import(Source,Path.Combine(Root,"working.sqlite"));
        }
        public TemplateLibraryBrowseCatalog Catalog() => Library.ReadBrowseCatalog(Library.ReadDocument());
        public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(Root,true); }
    }
    [Fact]
    public void BrowsingIsReadOnlyAndDoesNotInitializePublishingOrUpgradeTheSchema()
    {
        using var files=new Files();var original=File.ReadAllBytes(files.Source);var info=files.Library.Info();var db=File.ReadAllBytes(files.Library.DatabasePath);
        var catalog=files.Catalog(); Assert.All(catalog.Current.Values,item=>Assert.Equal("Active",item.Status));Assert.Empty(catalog.Retired);
        Assert.Equal(info,files.Library.Info()); Assert.Equal(db,File.ReadAllBytes(files.Library.DatabasePath));Assert.Equal(original,File.ReadAllBytes(files.Source));Assert.False(File.Exists(files.Library.DatabasePath+".before-publishing.sqlite"));
    }
    [Fact]
    public void SharedDefinitionChangesMarkEveryDependentGroupWorkingAndKeepStableIdentity()
    {
        using var files=new Files();string id=files.Catalog().Current["/SimpleTemplates/0"].TemplateId;
        var doc=files.Library.ReadDocument();doc.SetValue("/SimpleTemplates/0/DefaultFieldValues/n",2);doc.Save("Edit shared default");
        var catalog=files.Catalog();Assert.Equal(id,catalog.Current["/SimpleTemplates/0"].TemplateId);Assert.Equal("Working",catalog.Current["/SimpleTemplates/0"].Status);
        Assert.Equal("Working",catalog.Current["/GroupTemplates/0"].Status);Assert.Equal("Working",catalog.Current["/GroupTemplates/1"].Status);Assert.Equal("Active",catalog.Current["/SimpleTemplates/3"].Status);
        Assert.Contains("published version",catalog.Current["/GroupTemplates/0"].Detail);
    }
    [Fact]
    public void NewTemplatesAreWorkingAndPublishingThenRollbackUsesTheCurrentRelease()
    {
        using var files=new Files();var baseline=files.Library.Releases().Single();
        var doc=files.Library.ReadDocument();doc.AppendLibraryEntries("SimpleTemplates",new[]{JsonSerializer.SerializeToElement(new SimpleTemplate{Name="New",GroupLayer="ElectricDevice"})});doc.Save("New template");
        Assert.Equal("Working",files.Catalog().Current["/SimpleTemplates/4"].Status);Assert.Contains("not published",files.Catalog().Current["/SimpleTemplates/4"].Detail);
        files.Library.Publish(files.Library.PreparePublication("one",""));Assert.All(files.Catalog().Current.Values,item=>Assert.Equal("Active",item.Status));
        files.Library.Publish(files.Library.PreparePublication("rollback","",baseline.Id));Assert.Equal("Working",files.Catalog().Current["/SimpleTemplates/4"].Status);
    }
    [Fact]
    public void RetirementKeepsOneArchivedRootAndDoesNotReinsertItIntoExport()
    {
        using var files=new Files();byte[] production=File.ReadAllBytes(files.Source);
        var plan=TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="G"});TemplateRetirementStore.Retire(plan);
        var catalog=files.Catalog();var root=Assert.Single(catalog.Retired);Assert.Equal("G",root.Name);Assert.False(root.CanPlace);Assert.Contains("Still published",root.LibraryStatusDetail);
        Assert.Equal(3,root.ChildTemplates.Count);Assert.Equal(TemplatePlacementContents.Points|TemplatePlacementContents.Lines|TemplatePlacementContents.Records,root.PlacementContents);
        Assert.All(root.ChildTemplates,item=>Assert.Equal("Retired",item.LibraryStatus));Assert.Single(files.Library.ReadDocument().ReadConfig().GroupTemplates);
        Assert.Equal("Active",catalog.Current["/GroupTemplates/0"].Status);Assert.Equal(production,File.ReadAllBytes(files.Source));
        Assert.Equal(root.LibraryTemplateId,files.Library.HistoryIdentity(files.Library.ReadDocument(),root));Assert.Contains(files.Library.TemplateHistory(root.LibraryTemplateId),row=>row.IsCurrent&&!row.IsPresent);
        files.Library.Publish(files.Library.PreparePublication("retired",""));Assert.Contains("not in the current",Assert.Single(files.Catalog().Retired).LibraryStatusDetail);
    }
    [Fact]
    public void RestoreRemovesArchivedRowAndMatchesPublishedBaselineWithoutDuplicateRows()
    {
        using var files=new Files();var plan=TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="G"});TemplateRetirementStore.Retire(plan);
        var entry=files.Library.Hydrate(Assert.Single(files.Library.Retirements()));var restore=TemplateRetirement.PrepareRestore(files.Library.ReadDocument(),entry.Record);TemplateRetirementStore.Restore(entry,restore);
        Assert.Empty(files.Catalog().Retired);Assert.All(files.Catalog().Current.Values,item=>Assert.Equal("Active",item.Status));
        TemplateRetirementStore.Retire(TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="G"}));Assert.Single(files.Catalog().Retired);
    }
    [Fact]
    public void ImportedRetirementHasArchivedPartsAndReadOnlyHistoryBeforeTheFirstCommit()
    {
        using var files=new Files(archived:true);var root=Assert.Single(files.Catalog().Retired);Assert.Equal("G",root.Name);Assert.Equal(3,root.ChildTemplates.Count);
        var history=files.Library.TemplateHistory(root.LibraryTemplateId);Assert.Equal(2,history.Count);var archive=Assert.Single(history,item=>item.CommitId==0);Assert.False(archive.CanRestore);
        Assert.NotEmpty(files.Library.CompareTemplateHistory(archive));Assert.Equal("Retired",root.LibraryStatus);Assert.All(files.Catalog().Current.Values,item=>Assert.Equal("Active",item.Status));
    }
    [Fact]
    public void ActiveAndRetiredTemplatesWithTheSameNameDoNotShareBrowseKeys()
    {
        using var files=new Files();TemplateRetirementStore.Retire(TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="Standalone"}));
        var doc=files.Library.ReadDocument();doc.AppendLibraryEntries("SimpleTemplates",new[]{JsonSerializer.SerializeToElement(new SimpleTemplate{Name="Standalone",GroupLayer="ElectricDevice"})});doc.Save();
        var catalog=files.Catalog();var retired=Assert.Single(catalog.Retired);Assert.NotEqual(new DisplayTemplate{Name="Standalone"}.UniqueKey,retired.UniqueKey);Assert.False(retired.CanPlace);
        Assert.NotEqual(retired.LibraryTemplateId,catalog.Current["/SimpleTemplates/3"].TemplateId);
    }
    [Fact]
    public void StaleBrowseDocumentIsRejectedAndStatusMetadataNeverAppearsInJson()
    {
        using var files=new Files();var stale=files.Library.ReadDocument();var doc=files.Library.ReadDocument();doc.SetValue("/SimpleTemplates/0/Name","Renamed");doc.Save();
        Assert.Throws<IOException>(()=>files.Library.ReadBrowseCatalog(stale));var config=files.Library.ReadDocument().ReadConfig();config.BrowseCatalog=files.Catalog();Assert.DoesNotContain("BrowseCatalog",JsonSerializer.Serialize(config));
    }
    [Fact]
    public void RestoreAfterPublishedRetirementIsWorkingUntilRepublished()
    {
        using var files=new Files();TemplateRetirementStore.Retire(TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="G"}));
        files.Library.Publish(files.Library.PreparePublication("retirement",""));
        var entry=files.Library.Hydrate(Assert.Single(files.Library.Retirements()));TemplateRetirementStore.Restore(entry,TemplateRetirement.PrepareRestore(files.Library.ReadDocument(),entry.Record));
        var catalog=files.Catalog();Assert.Empty(catalog.Retired);var doc=files.Library.ReadDocument();var group=doc.ReadConfig().GroupTemplates.FindIndex(item=>item.Name=="G");
        Assert.Equal("Working",catalog.Current["/GroupTemplates/"+group].Status);
        files.Library.Publish(files.Library.PreparePublication("restored",""));Assert.All(files.Catalog().Current.Values,item=>Assert.Equal("Active",item.Status));
    }
    [Fact]
    public void MovingDefinitionOrderDoesNotMarkUnchangedTemplatesWorking()
    {
        using var files=new Files();var doc=files.Library.ReadDocument();doc.ReorderArray("/SimpleTemplates",new[]{3,0,1,2});doc.Save("Reorder definitions");
        Assert.All(files.Catalog().Current.Values,item=>Assert.Equal("Active",item.Status));
    }

    [Fact]
    public void StatusChangesUseWorkingReviewAndExplicitPublicationWithRollback()
    {
        using var files=new Files();var production=File.ReadAllBytes(files.Source);var baseline=files.Library.Releases().Single();
        var session=new TemplateEditSession(files.Library.ReadDocument(),new DisplayTemplate{Name="Standalone"});session.Draft.TemplateStatus="Obsolete";session.Apply().Save("Mark obsolete");
        Assert.Equal(production,File.ReadAllBytes(files.Source));Assert.Equal("Working",files.Catalog().Current["/SimpleTemplates/3"].Status);
        var plan=files.Library.PreparePublication("obsolete flag","");Assert.Contains(plan.Changes,item=>item.Field.Contains("Status"));files.Library.Publish(plan);
        using(var json=JsonDocument.Parse(File.ReadAllBytes(files.Source).AsMemory(3)))Assert.Equal("Obsolete",json.RootElement.GetProperty("SimpleTemplates")[3].GetProperty("Status").GetString());
        Assert.Equal("Active",files.Catalog().Current["/SimpleTemplates/3"].Status);
        TemplateRetirementStore.Retire(TemplateRetirement.Prepare(files.Library.ReadDocument(),new DisplayTemplate{Name="Standalone"}));Assert.Equal("Obsolete",Assert.Single(files.Catalog().Retired).PublicationStatus);
        files.Library.Publish(files.Library.PreparePublication("rollback flags","",baseline.Id));Assert.Equal(production,File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void BulkStatusSavesOneWorkingRevisionAndOnlyPublishesOnExplicitRequest()
    {
        using var files=new Files();var original=File.ReadAllBytes(files.Source);var doc=files.Library.ReadDocument();var head=files.Library.Info().CommitId;var entries=TemplateLibraryMaintenance.Catalog(doc).Where(item=>item.Name is "G" or "Standalone").ToArray();
        var plan=TemplateLibraryMaintenance.AssignStatus(doc,entries,"Obsolete");Assert.Equal(2,plan.Changes.Count);plan.Proposed.Save("Bulk status: Obsolete");Assert.Equal(head+1,files.Library.Info().CommitId);Assert.Equal(original,File.ReadAllBytes(files.Source));
        var working=files.Library.ReadDocument();Assert.Equal("Obsolete",working.ReadConfig().GroupTemplates[0].Status);Assert.Equal("Active",working.ReadConfig().SimpleTemplates[0].Status);
        var noop=TemplateLibraryMaintenance.AssignStatus(working,TemplateLibraryMaintenance.Catalog(working).Where(item=>item.Name is "G" or "Standalone"),"Obsolete");noop.Proposed.Save();Assert.Equal(head+1,files.Library.Info().CommitId);
        var release=files.Library.PreparePublication("bulk statuses","");Assert.Equal(original,File.ReadAllBytes(files.Source));Assert.Equal(2,release.Changes.Count(item=>item.Field.Contains("Status")));files.Library.Publish(release);
        Assert.Equal(plan.Proposed.GetUtf8(),File.ReadAllBytes(files.Source));files.Library.Verify();
        var active=TemplateLibraryMaintenance.AssignStatus(files.Library.ReadDocument(),TemplateLibraryMaintenance.Catalog(files.Library.ReadDocument()).Where(item=>item.Name is "G" or "Standalone"),"Active");active.Proposed.Save("Bulk status: Active");Assert.Equal(plan.Proposed.GetUtf8(),File.ReadAllBytes(files.Source));
    }

    [Fact]
    public void FreeDrawCaptureStaysInWorkingLibraryUntilPublishedAndHistoryRetainsItsSketch()
    {
        using var files=new Files();var production=File.ReadAllBytes(files.Source);var capture=new TemplateCapture{Units="metres"};
        capture.Parts.Add(new CapturedTemplatePart{Key="line",TemplatePartName="Free line definition",Dataset="ElectricLine",GeometryKind="Line",Coordinates=new(){new[]{100d,200d},new[]{104d,200d}},Anchor=new[]{102d,200d},AllowedFields=new(StringComparer.OrdinalIgnoreCase){"n"},DefaultsJson="{\"n\":42}"});
        capture.Parts.Add(new CapturedTemplatePart{Key="record",TemplatePartName="Free line record",Dataset="ElectricEdgeObject",GeometryKind="Table",AllowedFields=new(StringComparer.OrdinalIgnoreCase){"n"},DefaultsJson="{\"n\":7}"});capture.Associations.Add(new CapturedTemplateAssociation("Containment","line","record",7,8));
        var draft=new TemplateCompositionViewModel(capture){Name="Free line group",Category="Lines",GeometryMode="Free draw"};var built=draft.Build();var doc=files.Library.ReadDocument();doc.AppendGroup(built.Definitions,built.Group);doc.Save("Create free draw");
        Assert.Equal(production,File.ReadAllBytes(files.Source));var current=files.Library.ReadDocument().ReadConfig().GroupTemplates.Last();Assert.Equal("Line",current.SimpleTemplates[0].SketchType);Assert.Null(current.SimpleTemplates[0].Line);Assert.Equal(8,Assert.Single(current.Associations).ToTerminal);
        string id=files.Library.HistoryIdentity(files.Library.ReadDocument(),new DisplayTemplate{Name="Free line group",ChildTemplates=new(){new(){Name="Free line definition"}}});Assert.Single(files.Library.TemplateHistory(id));
        files.Library.Publish(files.Library.PreparePublication("free draw", ""));using var json=JsonDocument.Parse(File.ReadAllBytes(files.Source).AsMemory(3));var raw=json.RootElement.GetProperty("GroupTemplates").EnumerateArray().Last().GetProperty("SimpleTemplates")[0];Assert.Equal("Line",raw.GetProperty("SketchType").GetString());Assert.False(raw.TryGetProperty("Line",out _));files.Library.Verify();
    }

}
