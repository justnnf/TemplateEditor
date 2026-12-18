using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateEditSessionTests
{
    private const string Config = """
        {
           "SimpleTemplates" : [
              { "Name" : "Anchor", "Description" : "Anchor description", "TemplateType" : "Points", "GroupLayer" : "ElectricDevice", "DefaultFieldValues" : { "value" : 1.00e+0 } },
              { "Name" : "Same", "GroupLayer" : "ElectricDevice", "DefaultFieldValues" : { "value" : 2 } },
              { "Name" : "Same", "GroupLayer" : "ElectricDevice", "DefaultFieldValues" : { "value" : 3 } }
           ],
           "GroupTemplates" : [
              { "Name" : "G", "Description" : "Original", "TemplateType" : "Group", "SimpleTemplates" : [
                 { "Name" : "Anchor", "FeatureId" : 1, "Location" : [0, 0], "unknown" : "preserve anchor" },
                 { "Name" : "Same", "FeatureId" : 2, "Location" : [2.00, 0], "unknown" : "first occurrence" },
                 { "Name" : "Same", "FeatureId" : 3, "Location" : [4, 0], "unknown" : "second occurrence" }
              ], "Associations" : [{ "Type" : "Containment", "FromFeatureId" : 1, "ToFeatureId" : 2, "FromTerminal" : 7, "ToTerminal" : 6, "unknown" : true }] },
              { "Name" : "H", "Description" : "Other group", "TemplateType" : "Group", "SimpleTemplates" : [{ "Name" : "Anchor", "FeatureId" : 1, "Location" : [0, 0] }], "Associations" : [] }
           ],
           "UnknownRoot" : "retain"
        }
        """;

    [Fact]
    public void OpeningAndSavingWithoutEditsPreservesEveryByte()
    {
        var document = Document();
        var session = new TemplateEditSession(document, Group());
        Assert.False(session.Draft.HasEdits);
        Assert.Equal(Encoding.UTF8.GetBytes(Config), session.Apply().GetUtf8());
        Assert.False(document.HasChanges);
        Assert.Null(session.SharedChangesMessage());
    }

    [Fact]
    public void MetadataEditChangesOnlyTheSelectedTemplateValue()
    {
        var session = new TemplateEditSession(Document(), Group());
        session.Draft.Description = "Updated";
        Assert.Equal(Config.Replace("\"Original\"", "\"Updated\""), Encoding.UTF8.GetString(session.Apply().GetUtf8()));
    }

    [Fact]
    public void ReorderingRepeatedNamesKeepsTheirAttributesWithTheirGeometry()
    {
        var session = new TemplateEditSession(Document(), Group());
        session.Draft.SelectedPart = session.Draft.Parts[1];
        session.Draft.MoveDownCommand.Execute(null);
        var edited = session.Apply();
        var config = edited.ReadConfig();
        var group = config.GroupTemplates[0];
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        Assert.Equal(4, group.SimpleTemplates[1].Location[0]);
        Assert.Equal(3, ((JsonElement)resolved[group.SimpleTemplates[1]].DefaultFieldValues["value"]).GetInt32());
        Assert.Equal(2, group.SimpleTemplates[2].Location[0]);
        Assert.Equal(2, ((JsonElement)resolved[group.SimpleTemplates[2]].DefaultFieldValues["value"]).GetInt32());
        Assert.Equal(3, group.Associations[0].ToFeatureId);
        Assert.Equal(7, group.Associations[0].FromTerminal);
        Assert.Equal(6, group.Associations[0].ToTerminal);
        string text = Encoding.UTF8.GetString(edited.GetUtf8());
        Assert.Contains("[2.00, 0]", text);
        Assert.Contains("\"unknown\" : \"first occurrence\"", text);
        Assert.Contains("\"unknown\" : true", text);
    }

    [Fact]
    public void ChangingOriginRebasesGeometryAndRemapsAssociations()
    {
        var session = new TemplateEditSession(Document(), Group());
        session.Draft.SetOrigin(session.Draft.Parts[2]);
        var config = session.Apply().ReadConfig();
        var group = config.GroupTemplates[0];
        Assert.Equal(new[] { 0d, 0d }, group.SimpleTemplates[0].Location);
        Assert.Equal(new[] { -4d, 0d }, group.SimpleTemplates[1].Location);
        Assert.Equal(new[] { -2d, 0d }, group.SimpleTemplates[2].Location);
        Assert.Equal(2, group.Associations[0].FromFeatureId);
        Assert.Equal(3, group.Associations[0].ToFeatureId);
        Assert.Equal(new[] { 0d, 0d }, config.GroupTemplates[1].SimpleTemplates[0].Location);
    }

    [Fact]
    public void ReorderingDoesNotReassignRepeatedDefinitionsInAnotherGroup()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Config)!;
        root["SimpleTemplates"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"Name\":\"Same\",\"DefaultFieldValues\":{\"value\":4}}"));
        root["GroupTemplates"]![1]!["SimpleTemplates"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"Name\":\"Same\",\"FeatureId\":2,\"Location\":[8,0]}"));
        string otherGroup = root["GroupTemplates"]![1]!.ToJsonString();
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(root.ToJsonString()));
        var session = new TemplateEditSession(document, Group());
        session.Draft.SelectedPart = session.Draft.Parts[1];
        session.Draft.MoveDownCommand.Execute(null);
        var edited = session.Apply();
        var config = edited.ReadConfig();
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        Assert.Equal(4, ((JsonElement)resolved[config.GroupTemplates[1].SimpleTemplates[1]].DefaultFieldValues["value"]).GetInt32());
        using var parsed = JsonDocument.Parse(edited.GetUtf8());
        Assert.Equal(otherGroup, parsed.RootElement.GetProperty("GroupTemplates")[1].GetRawText());
    }

    [Fact]
    public void RightClickingAChildTargetsItsExactDefinitionOccurrence()
    {
        var session = new TemplateEditSession(Document(), new DisplayTemplate { Name = "Same", IsGroupChild = true, ParentTemplateName = "G", FeatureId = 3 });
        Assert.Equal(3, session.Draft.SelectedPart!.OriginalFeatureId);
        session.Draft.SelectedPart.DefaultsJson = "{\"value\":99}";
        var config = session.Apply().ReadConfig();
        Assert.Equal(2, ((JsonElement)config.SimpleTemplates[1].DefaultFieldValues["value"]).GetInt32());
        Assert.Equal(99, ((JsonElement)config.SimpleTemplates[2].DefaultFieldValues["value"]).GetInt32());
    }

    [Fact]
    public void SharedAttributeChangesIdentifyTheOtherAffectedTemplates()
    {
        var session = new TemplateEditSession(Document(), Group());
        session.Draft.Parts[0].DefaultsJson = "{\"value\":20}";
        Assert.Contains("H", session.SharedChangesMessage());
        Assert.Equal(20, ((JsonElement)session.Apply().ReadConfig().SimpleTemplates[0].DefaultFieldValues["value"]).GetInt32());
    }

    [Fact]
    public void SimpleTemplatesOpenWithoutAMapAndUpdateGroupReferencesWhenRenamed()
    {
        var session = new TemplateEditSession(Document(), new DisplayTemplate { Name = "Anchor" });
        Assert.False(session.Draft.IsLayoutEditable);
        session.Draft.Description = "New description";
        Assert.Equal(Config.Replace("Anchor description", "New description"), Encoding.UTF8.GetString(session.Apply().GetUtf8()));
        session.Draft.Name = "Renamed";
        var renamed = session.Apply().ReadConfig();
        Assert.Equal("Renamed", renamed.SimpleTemplates[0].Name);
        Assert.All(renamed.GroupTemplates, group => Assert.Equal("Renamed", group.SimpleTemplates[0].Name));
        Assert.Contains("H", session.SharedChangesMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenamingOneRepeatedDefinitionPreservesEveryPartAssignment(bool reorder)
    {
        var session = new TemplateEditSession(Document(), Group());
        session.Draft.Parts[1].TemplatePartName = "Custom switch";
        if (reorder) { session.Draft.SelectedPart = session.Draft.Parts[1]; session.Draft.MoveDownCommand.Execute(null); }
        var config = session.Apply().ReadConfig();
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        foreach (var reference in config.GroupTemplates[0].SimpleTemplates)
        {
            var part = resolved[reference];
            int expected = reference.Location[0] == 0 ? 1 : reference.Location[0] == 2 ? 2 : 3;
            Assert.Equal((double)expected, ((JsonElement)part.DefaultFieldValues["value"]).GetDouble());
            if (expected == 2) Assert.Equal("Custom switch", reference.Name);
        }
        Assert.Equal("Anchor", config.GroupTemplates[1].SimpleTemplates[0].Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Same")]
    [InlineData("G")]
    public void RenamingRejectsEmptyOrCollidingNamesWithoutChangingTheDocument(string name)
    {
        var document = Document();
        var session = new TemplateEditSession(document, new DisplayTemplate { Name = "Anchor" });
        session.Draft.Name = name;
        Assert.Throws<ArgumentException>(() => session.Apply());
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void RenamingCannotMakeAnUnresolvedRepeatedReferenceResolveToAnotherDefinition()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Config)!;
        root["GroupTemplates"]![1]!["SimpleTemplates"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"Name\":\"Same\",\"FeatureId\":2,\"Location\":[9,0]}"));
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(root.ToJsonString()));
        var session = new TemplateEditSession(document, Group());
        session.Draft.Parts[1].TemplatePartName = "Custom";
        Assert.Throws<ArgumentException>(() => session.Apply());
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void MissingMetadataCanBeAddedWithoutDroppingUnknownFields()
    {
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Config.Replace("\"Description\" : \"Original\", \"TemplateType\" : \"Group\", ", "\"Extra\" : 1.000, ")));
        var session = new TemplateEditSession(document, Group());
        session.Draft.Description = "Added";
        session.Draft.Category = "New category";
        var result = session.Apply();
        Assert.Equal("Added", result.ReadConfig().GroupTemplates[0].Description);
        Assert.Equal("New category", result.ReadConfig().GroupTemplates[0].TemplateType);
        Assert.Contains("\"Extra\" : 1.000", Encoding.UTF8.GetString(result.GetUtf8()));
    }

    [Fact]
    public void SaveArchivesTheExactPreviousBytesAndUsesUniqueDatedNames()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("config.json");
        byte[] original = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.ReplaceLineEndings("\r\n"))).ToArray();
        File.WriteAllBytes(path, original);
        var document = TemplateConfigDocument.Load(path);
        document.SetValue("/GroupTemplates/0/Description", "First edit");
        document.Save();
        string firstArchive = document.LastBackupPath;
        Assert.Equal(original, File.ReadAllBytes(firstArchive));
        Assert.Matches(@"config_\d{4}-\d{2}-\d{2}_\d{6}_\d{3}[+-]\d{4}_[0-9a-f]{8}\.json", Path.GetFileName(firstArchive));
        byte[] firstSave = File.ReadAllBytes(path);
        document.SetValue("/GroupTemplates/0/Description", "Second edit");
        document.Save();
        Assert.NotEqual(firstArchive, document.LastBackupPath);
        Assert.Equal(firstSave, File.ReadAllBytes(document.LastBackupPath));
        Assert.Equal(2, Directory.GetFiles(directory.PathFor("Backups")).Length);
    }

    [Fact]
    public void AttributeGridLoadsWithoutReformattingAndKeepsNumericTypes()
    {
        var document = Document();
        var session = new TemplateEditSession(document, new DisplayTemplate { Name = "Anchor" });
        var row = Assert.Single(session.Draft.Parts[0].AttributeRows);
        Assert.Equal("Number", row.ValueType);
        Assert.Equal("1.00e+0", row.Value);
        Assert.Equal(Encoding.UTF8.GetBytes(Config), session.Apply().GetUtf8());
        row.Value = "1234.5";
        Assert.True(session.Draft.HasEdits);
        var value = (JsonElement)session.Apply().ReadConfig().SimpleTemplates[0].DefaultFieldValues["value"];
        Assert.Equal(JsonValueKind.Number, value.ValueKind);
        Assert.Equal(1234.5, value.GetDouble());
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void AttributeGridPreservesTextIdentifiersAndRejectsInvalidNumbers()
    {
        var session = new TemplateEditSession(Document(), new DisplayTemplate { Name = "Anchor" });
        var row = session.Draft.Parts[0].AttributeRows[0];
        row.ValueType = "Text";
        row.Value = "000123";
        Assert.Equal("000123", ((JsonElement)session.Apply().ReadConfig().SimpleTemplates[0].DefaultFieldValues["value"]).GetString());
        row = session.Draft.Parts[0].AttributeRows[0];
        row.ValueType = "Number";
        row.Value = "not a number";
        Assert.NotEmpty(row.Error);
        Assert.Throws<FormatException>(() => session.Apply());
    }

    [Fact]
    public void AttributeGridRetainsBooleanAndNullValues()
    {
        var part = new CapturedTemplatePart { DefaultsJson = "{\"active\":true,\"optional\":null}" };
        Assert.Equal(new[] { "Boolean", "Null" }, part.AttributeRows.Select(row => row.ValueType));
        part.AttributeRows[0].Value = "false";
        part.CommitAttributeEdits();
        using var parsed = JsonDocument.Parse(part.DefaultsJson);
        Assert.False(parsed.RootElement.GetProperty("active").GetBoolean());
        Assert.Equal(JsonValueKind.Null, parsed.RootElement.GetProperty("optional").ValueKind);
    }

    [Fact]
    public void BackupFailureAbortsSaveAndLeavesTheConfigUntouched()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("config.json");
        File.WriteAllText(path, Config);
        File.WriteAllText(directory.PathFor("Backups"), "A file prevents archive directory creation");
        var document = TemplateConfigDocument.Load(path);
        document.SetValue("/GroupTemplates/0/Description", "Edit");
        Assert.Throws<IOException>(() => document.Save());
        Assert.Equal(Config, File.ReadAllText(path));
        Assert.True(document.HasChanges);
    }

    [Fact]
    public void ForkRetainsTheOriginalSaveBaselineAndNoOpSavesDoNotArchive()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("config.json");
        File.WriteAllText(path, Config);
        var document = TemplateConfigDocument.Load(path);
        document.Save();
        Assert.False(Directory.Exists(directory.PathFor("Backups")));
        document.SetValue("/GroupTemplates/0/Description", "Edited");
        var fork = document.Fork();
        Assert.True(fork.HasChanges);
        fork.Save();
        Assert.Equal(Config, File.ReadAllText(fork.LastBackupPath));
        Assert.True(document.HasChanges);
        Assert.Throws<IOException>(() => document.Save());
    }

    [Fact]
    public void SaveAsArchivesAnExistingDestinationBeforeOverwritingIt()
    {
        using var directory = new TestDirectory();
        string path = directory.PathFor("destination.json");
        File.WriteAllText(path, "previous contents");
        var document = Document();
        document.SaveAs(path, overwrite: true);
        Assert.Equal("previous contents", File.ReadAllText(document.LastBackupPath));
        Assert.Equal(Config, File.ReadAllText(path));
    }


    [Fact]
    public void RemovingRepeatedPartDropsItsDefinitionAndKeepsSurvivingAssignments()
    {
        var original = Document(); var session = new TemplateEditSession(original, Group());
        session.Draft.SelectedPart = session.Draft.Parts[1]; Assert.True(session.Draft.CanRemove);
        session.Draft.RemoveCommand.Execute(null);
        var (result, changes) = session.ApplyForReview(); var config = result.ReadConfig();
        Assert.Equal(new[] { 1, 3 }, config.GroupTemplates[0].SimpleTemplates.Select(part => part.FeatureId));
        Assert.Empty(config.GroupTemplates[0].Associations);
        Assert.Equal(2, config.SimpleTemplates.Count);
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        Assert.Equal(3, ((JsonElement)resolved[config.GroupTemplates[0].SimpleTemplates[1]].DefaultFieldValues["value"]).GetInt32());
        Assert.Equal("Anchor", resolved[config.GroupTemplates[1].SimpleTemplates[0]].Name);
        Assert.Collection(changes,
            change => { Assert.Equal("Removed", change.Action); Assert.Equal("Library / SimpleTemplates [2] Same", change.Field); },
            change => { Assert.Equal("Removed", change.Action); Assert.Equal("Library / GroupTemplates [1] G / SimpleTemplates [2] Same", change.Field); },
            change => { Assert.Equal("Removed", change.Action); Assert.Equal("Library / GroupTemplates [1] G / Associations [1]", change.Field); });
        Assert.Contains("Related associations removed: 1", session.SharedChangesMessage());
        Assert.Contains("Simple definitions no longer used", session.SharedChangesMessage());
        Assert.Contains("1.00e+0", Encoding.UTF8.GetString(result.GetUtf8())); Assert.False(original.HasChanges);
    }
    [Fact]
    public void RemovingFixedOriginRebasesRemainingGeometryAndRemapsSurvivingAssociations()
    {
        var doc = Document();
        doc.SetJsonValue("/GroupTemplates/0/Associations", JsonSerializer.SerializeToElement(new[] {
            new { Type="Containment", FromFeatureId=1, ToFeatureId=2, FromTerminal=7, ToTerminal=6, extra="removed" },
            new { Type="Connectivity", FromFeatureId=2, ToFeatureId=3, FromTerminal=3, ToTerminal=4, extra="keep" }
        }));
        var session = new TemplateEditSession(doc, Group());
        session.Draft.SelectedPart = session.Draft.Parts[0]; Assert.True(session.Draft.CanRemove);
        session.Draft.RemoveCommand.Execute(null);
        var (result, changes) = session.ApplyForReview();
        var config = result.ReadConfig(); var group = config.GroupTemplates[0];
        Assert.Equal(new[] { 1, 2 }, group.SimpleTemplates.Select(part => part.FeatureId));
        Assert.Equal(new[] { 0d, 0d }, group.SimpleTemplates[0].Location);
        Assert.Equal(new[] { 2d, 0d }, group.SimpleTemplates[1].Location);
        var association = Assert.Single(group.Associations);
        Assert.Equal(1, association.FromFeatureId); Assert.Equal(2, association.ToFeatureId);
        Assert.Equal(3, association.FromTerminal); Assert.Equal(4, association.ToTerminal);
        Assert.Single(changes, change => change.Action == "Removed" && change.Field.EndsWith("Associations [1]"));
        Assert.Contains(changes, change => change.Action == "Changed" && change.Field.EndsWith("Associations [2] / FromFeatureId") && change.Before == "2" && change.After == "1");
        Assert.DoesNotContain(changes, change => change.Field.Contains(" / FromTerminal") || change.Field.Contains(" / ToTerminal"));
        Assert.Contains("new origin", session.SharedChangesMessage());
        Assert.Equal(new[] { 0d, 0d }, config.GroupTemplates[1].SimpleTemplates[0].Location);
        Assert.Contains(config.SimpleTemplates, definition => definition.Name == "Anchor");
        Assert.DoesNotContain("Simple definitions no longer used", session.SharedChangesMessage());
    }
    [Fact]
    public void SketchDriverAndLastPartCannotBeRemovedButOtherSketchPartsCan()
    {
        var doc = Document(); doc.SetJsonValue("/GroupTemplates/0/SimpleTemplates/0", JsonSerializer.SerializeToElement(new { Name="Anchor", FeatureId=1, SketchType="Point" }));
        var session = new TemplateEditSession(doc, Group());
        session.Draft.SelectedPart = session.Draft.Parts[0]; Assert.False(session.Draft.CanRemove);
        session.Draft.RemoveCommand.Execute(null); Assert.Equal(3, session.Draft.Parts.Count);
        session.Draft.SelectedPart = session.Draft.Parts[1]; Assert.True(session.Draft.CanRemove);
        session.Draft.RemoveCommand.Execute(null);
        Assert.Empty(session.Apply().ReadConfig().GroupTemplates[0].Associations);
        session.Draft.SelectedPart = session.Draft.Parts[1]; session.Draft.RemoveCommand.Execute(null);
        Assert.Single(session.Draft.Parts); Assert.False(session.Draft.CanRemove);
        Assert.Single(session.Apply().ReadConfig().GroupTemplates[0].SimpleTemplates);
        var simple = new TemplateEditSession(Document(), new DisplayTemplate { Name="Anchor" });
        Assert.False(simple.Draft.CanRemove);
    }
    [Fact]
    public void SuppliedCubicleFoundationRemovalPreservesOtherGroupsAndLeavesNoDanglingAssociations()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json");
        var doc = TemplateConfigDocument.Load(path);
        var session = new TemplateEditSession(doc, new DisplayTemplate { Name="SS13106", ChildTemplates=new() { new() { Name="part" } } });
        Assert.Equal(32, session.Draft.Parts.Count);
        session.Draft.SelectedPart = session.Draft.Parts.Single(part => part.TemplatePartName.Contains("Foundation Boundary"));
        string foundationName = session.Draft.SelectedPart.TemplatePartName;
        Assert.True(session.Draft.CanRemove); session.Draft.RemoveCommand.Execute(null);
        var result = session.Apply().ReadConfig(); var group = result.GroupTemplates.Single(item => item.Name=="SS13106");
        Assert.Equal(31, group.SimpleTemplates.Count);
        var ids = group.SimpleTemplates.Select(part => part.FeatureId).ToHashSet();
        Assert.All(group.Associations, item => { Assert.Contains(item.FromFeatureId, ids); Assert.Contains(item.ToFeatureId, ids); });
        Assert.Equal(doc.ReadConfig().SimpleTemplates.Count - 1, result.SimpleTemplates.Count);
        Assert.DoesNotContain(result.SimpleTemplates, item => item.Name == foundationName);
        var originals = doc.ReadConfig().GroupTemplates.ToDictionary(item => item.Name);
        Assert.All(result.GroupTemplates.Where(item=>item.Name!="SS13106"), item => Assert.Equal(JsonSerializer.Serialize(originals[item.Name]), JsonSerializer.Serialize(item)));
    }

    [Fact]
    public void GroupPublicationFlagCascadesToPartsAndSurfacesSharedImpact()
    {
        var doc=Document();var session=new TemplateEditSession(doc,Group());session.Draft.TemplateStatus="Obsolete";
        var result=session.Apply();var config=result.ReadConfig();Assert.Equal("Obsolete",config.GroupTemplates[0].Status);
        Assert.All(config.SimpleTemplates,item=>Assert.Equal("Obsolete",item.Status));Assert.Equal("Active",config.GroupTemplates[1].Status);
        Assert.Contains("H", session.SharedChangesMessage());
        Assert.Contains("1.00e+0",Encoding.UTF8.GetString(result.GetUtf8()));Assert.Contains("2.00",Encoding.UTF8.GetString(result.GetUtf8()));Assert.False(doc.HasChanges);
        using var parsed=JsonDocument.Parse(result.GetUtf8());Assert.Equal("Obsolete",parsed.RootElement.GetProperty("GroupTemplates")[0].GetProperty("Status").GetString());
    }
    [Fact]
    public void OpeningAMixedStatusGroupKeepsItsFlagsUntilTheUserMatchesThem()
    {
        var document = Document();
        document.SetStringProperty("/GroupTemplates/0", "Status", "Obsolete");
        var session = new TemplateEditSession(document, Group());
        Assert.True(session.Draft.CanMatchPartStatus);
        Assert.Equal(document.GetUtf8(), session.Apply().GetUtf8());
        session.Draft.MatchPartStatus();
        Assert.False(session.Draft.CanMatchPartStatus);
        Assert.All(session.Apply().ReadConfig().SimpleTemplates, part => Assert.Equal("Obsolete", part.Status));
        session.Draft.TemplateStatus = "Active";
        Assert.All(session.Apply().ReadConfig().SimpleTemplates, part => Assert.Equal("Active", part.Status));
    }

    [Fact]
    public void MultiPartDefaultsSetAddAndRemoveWithDomainStorageAndSharedReview()
    {
        var doc = Document();
        doc.SetStringProperty("/SimpleTemplates/1", "GroupLayer", "ElectricDevice");
        var session = new TemplateEditSession(doc, Group());
        var selected = session.Draft.Parts.Take(2).ToArray();
        TemplateFieldSchema Domain(string name) => new()
        {
            Name = name, DataType = "Integer",
            Choices = new() { new(JsonSerializer.SerializeToElement(3), "Closed") }
        };
        var schemas = new[] { Domain("value"), Domain("switchstate") }.ToDictionary(schema => schema.Name);
        foreach (var part in selected) part.ApplyFieldSchemas(schemas);
        var input = JsonSerializer.SerializeToElement(3);
        TemplatePartAttributes.Apply(session.Draft.Parts, selected, "value", input);
        TemplatePartAttributes.Apply(session.Draft.Parts, selected, "switchstate", input);
        var edited = session.Apply().ReadConfig().SimpleTemplates;
        Assert.All(edited.Take(2), definition =>
        {
            Assert.Equal(3, ((JsonElement)definition.DefaultFieldValues["value"]).GetInt32());
            Assert.Equal("Closed", ((JsonElement)definition.DefaultFieldValues["switchstate"]).GetString());
        });
        Assert.False(edited[2].DefaultFieldValues.ContainsKey("switchstate"));
        Assert.Contains("H", session.SharedChangesMessage());

        TemplatePartAttributes.Apply(session.Draft.Parts, selected, "value", null);
        edited = session.Apply().ReadConfig().SimpleTemplates;
        Assert.All(edited.Take(2), definition => Assert.False(definition.DefaultFieldValues.ContainsKey("value")));
        Assert.Equal(3, ((JsonElement)edited[2].DefaultFieldValues["value"]).GetInt32());
    }

    [Fact]
    public void MultiPartDefaultsRejectIncompatibleSchemasBeforeChangingAnyPart()
    {
        var doc = Document();
        doc.SetStringProperty("/SimpleTemplates/1", "GroupLayer", "ElectricDevice");
        var session = new TemplateEditSession(doc, Group());
        var selected = session.Draft.Parts.Take(2).ToArray();
        selected[0].ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["value"] = new() { Name = "value", DataType = "Integer" } });
        selected[1].ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["value"] = new() { Name = "value", DataType = "String" } });
        Assert.Throws<ArgumentException>(() => TemplatePartAttributes.Apply(session.Draft.Parts, selected, "value", JsonSerializer.SerializeToElement(9)));
        Assert.Equal(doc.GetUtf8(), session.Apply().GetUtf8());
    }

    [Fact]
    public void InlineMultiPartRowsStageOnlyEditedDefaultsForTheSameSubtype()
    {
        var doc = Document();
        doc.SetStringProperty("/SimpleTemplates/0", "SubtypeLayer", "Switch");
        doc.SetStringProperty("/SimpleTemplates/1", "GroupLayer", "ElectricDevice");
        doc.SetStringProperty("/SimpleTemplates/1", "SubtypeLayer", "Switch");
        var session = new TemplateEditSession(doc, Group());
        var selected = session.Draft.Parts.Take(2).ToArray();
        var fields = new[] { new TemplateFieldSchema { Name = "value", DataType = "Integer" }, new TemplateFieldSchema { Name = "rating", DataType = "Integer" } }
            .ToDictionary(field => field.Name);
        foreach (var part in selected) part.ApplyFieldSchemas(fields);
        var batch = new TemplatePartAttributeSelection(session.Draft.Parts, selected);
        var row = Assert.Single(batch.AttributeRows);
        Assert.True(row.ShowMixedValue);
        batch.Commit();
        Assert.Equal(doc.GetUtf8(), session.Apply().GetUtf8());
        row.Value = "8";
        batch.Commit(new("rating", null, AddOnly: true));
        batch = new TemplatePartAttributeSelection(session.Draft.Parts, selected);
        batch.AttributeRows.Single(item => item.Field == "rating").Value = "600";
        batch.Commit();
        var saved = session.Apply().ReadConfig().SimpleTemplates;
        Assert.All(saved.Take(2), item =>
        {
            Assert.Equal(8, ((JsonElement)item.DefaultFieldValues["value"]).GetInt32());
            Assert.Equal(600, ((JsonElement)item.DefaultFieldValues["rating"]).GetInt32());
        });
        Assert.False(saved[2].DefaultFieldValues.ContainsKey("rating"));
    }

    [Fact]
    public void MultiPartAssetGroupAndTypeUseTheNewDomainAndPreserveThePlacementTarget()
    {
        var doc = Document();
        for (int index = 0; index < 3; index++)
        {
            string path = $"/SimpleTemplates/{index}";
            doc.SetStringProperty(path, "SubtypeLayer", "Old group");
            using var defaults = JsonDocument.Parse(index == 1
                ? """{"ASSETGROUP":1,"ASSETTYPE":10}"""
                : """{"ASSETGROUP":"Old group","ASSETTYPE":"Old type"}""");
            doc.SetJsonValue(path + "/DefaultFieldValues", defaults.RootElement);
        }
        var session = new TemplateEditSession(doc, Group());
        var parts = session.Draft.Parts;
        var selected = parts.Take(2).ToArray();
        TemplateFieldSchema Choice(string name, bool isSubtype, params (int Code, string Label)[] values) => new()
        {
            Name = name, DataType = "Integer", IsSubtype = isSubtype,
            Choices = values.Select(value => new TemplateDomainChoice(JsonSerializer.SerializeToElement(value.Code), value.Label)).ToList()
        };
        var groups = Choice("ASSETGROUP", true, (1, "Old group"), (2, "New group"));
        void LoadSchemas(CapturedTemplatePart part, TemplateFieldSchema type) =>
            part.ApplyFieldSchemas(new[] { groups, type }.ToDictionary(field => field.Name));
        foreach (var part in parts) LoadSchemas(part, Choice("ASSETTYPE", false, (10, "Old type"), (11, "Another old type")));

        var batch = new TemplatePartAttributeSelection(parts, selected);
        var typeRow = batch.AttributeRows.Single(row => row.Field == "ASSETTYPE");
        typeRow.SelectedChoice = typeRow.Choices.Single(choice => choice.Description == "Another old type");
        batch.Commit();
        Assert.All(selected, part => Assert.False(part.RequiresSubtypeRefresh));
        Assert.Empty(TemplatePartAttributes.RemovableFields(selected));

        batch = new TemplatePartAttributeSelection(parts, selected);
        var groupRow = batch.AttributeRows.Single(row => row.IsSubtype);
        groupRow.SelectedChoice = groupRow.Choices.Single(choice => choice.Description == "New group");
        batch.Commit();
        Assert.All(selected, part => Assert.True(part.RequiresSubtypeRefresh));
        foreach (var part in selected) LoadSchemas(part, Choice("ASSETTYPE", false, (20, "New type")));
        Assert.Throws<FormatException>(() => session.Apply());

        batch = new TemplatePartAttributeSelection(parts, selected);
        typeRow = batch.AttributeRows.Single(row => row.Field == "ASSETTYPE");
        Assert.DoesNotContain(typeRow.Choices, choice => choice.Description == "Another old type");
        typeRow.SelectedChoice = typeRow.Choices.Single(choice => choice.Description == "New type");
        batch.Commit();
        var saved = session.Apply().ReadConfig();
        Assert.All(saved.SimpleTemplates.Take(2), item => Assert.Equal("New group", item.SubtypeLayer));
        Assert.Equal("New type", ((JsonElement)saved.SimpleTemplates[0].DefaultFieldValues["ASSETTYPE"]).GetString());
        Assert.Equal(20, ((JsonElement)saved.SimpleTemplates[1].DefaultFieldValues["ASSETTYPE"]).GetInt32());
        Assert.Equal("Old group", saved.SimpleTemplates[2].SubtypeLayer);
        Assert.Equal("Old type", ((JsonElement)saved.SimpleTemplates[2].DefaultFieldValues["ASSETTYPE"]).GetString());
        Assert.Single(saved.GroupTemplates[0].Associations);
        Assert.Contains("H", session.SharedChangesMessage());
    }

    [Fact]
    public void InlineMultiPartEditingBlocksDifferentSubtypesWithIdenticalFieldSchemas()
    {
        var first = new CapturedTemplatePart { Dataset = "ElectricDevice", SubtypeLayer = "Switch", DefaultsJson = "{\"value\":1}" };
        var second = new CapturedTemplatePart { Dataset = "ElectricDevice", SubtypeLayer = "Transformer", DefaultsJson = "{\"value\":2}" };
        var parts = new[] { first, second };
        foreach (var part in parts)
            part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["value"] = new() { Name = "value", DataType = "Integer" } });
        var batch = new TemplatePartAttributeSelection(parts, parts);
        Assert.Empty(batch.AttributeRows);
        Assert.Empty(batch.AvailableFields);
        Assert.Throws<ArgumentException>(() => TemplatePartAttributes.Apply(parts, parts, "value", JsonSerializer.SerializeToElement(3)));
    }

    [Fact]
    public void SimpleFlagEditingSynchronizesTheRootAndReviewsSharedImpact()
    {
        var session=new TemplateEditSession(Document(),new DisplayTemplate{Name="Anchor"});session.Draft.TemplateStatus="Obsolete";
        Assert.Equal("Obsolete",session.Draft.Parts[0].Status);Assert.Contains("G",session.SharedChangesMessage());Assert.Contains("H",session.SharedChangesMessage());
        var config=session.Apply().ReadConfig();Assert.Equal("Obsolete",config.SimpleTemplates[0].Status);Assert.All(config.GroupTemplates,item=>Assert.Equal("Active",item.Status));
        session.Draft.Parts[0].Status="Active";Assert.Equal("Active",session.Draft.TemplateStatus);Assert.Equal(Document().GetUtf8(),session.Apply().GetUtf8());
    }
    [Fact]
    public void GroupPartFlagsEditTheResolvedDefinitionAndPreserveUnknownLegacyFlags()
    {
        var session=new TemplateEditSession(Document(),Group());session.Draft.Parts[2].Status="Obsolete";Assert.Equal("Obsolete",session.Apply().ReadConfig().SimpleTemplates[2].Status);Assert.Equal("Active",session.Draft.TemplateStatus);
        var doc=Document();doc.SetStringProperty("/GroupTemplates/0","Status","Future flag");var untouched=new TemplateEditSession(doc,Group());Assert.Equal(doc.GetUtf8(),untouched.Apply().GetUtf8());
        untouched.Draft.TemplateStatus="Invalid new flag";Assert.Throws<ArgumentException>(()=>untouched.Apply());
    }
    private static TemplateConfigDocument Document() => TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(Config));
    private static DisplayTemplate Group() => new() { Name = "G", ChildTemplates = new() { new() { Name = "Anchor" } } };
    private sealed class TestDirectory : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "TemplateEditorTests", Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(_path);
        public string PathFor(string name) => Path.Combine(_path, name);
        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
