using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateBulkAttributeTests
{
    private const string Json = """
        {
          "SimpleTemplates" : [
            {"Name":"Shared","GroupLayer":"ElectricDevice","SubtypeLayer":"Devices","DefaultFieldValues":{"n":1.00e+0,"flag":0},"unknown":{"n":1.2300}},
            {"Name":"Same","GroupLayer":"ElectricDevice","SubtypeLayer":"Devices","DefaultFieldValues":{"n":2,"flag":"Closed"}},
            {"Name":"Same","GroupLayer":"ElectricDevice","SubtypeLayer":"Devices","DefaultFieldValues":{"n":3,"flag":"0"}},
            {"Name":"Standalone","GroupLayer":"ElectricDevice"},
            {"Name":"Other","GroupLayer":"OtherDataset","DefaultFieldValues":{"n":5}}
          ],
          "GroupTemplates" : [
            {"Name":"G","SimpleTemplates":[{"Name":"Shared","FeatureId":1,"Location":[0.00,0]},{"Name":"Same","FeatureId":2,"SketchType":"Line"}],"Associations":[{"Type":"Containment","FromFeatureId":1,"ToFeatureId":2,"FromTerminal":3,"ToTerminal":4}]},
            {"Name":"H","SimpleTemplates":[{"Name":"Shared","FeatureId":1,"Location":[0,0]},{"Name":"Same","FeatureId":2,"Location":[1,0]}]}
          ],
          "extra" : 9.000e+0
        }
        """;
    private static JsonElement Value<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static TemplateConfigDocument Document(string? json = null) => TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(json ?? Json));
    private static TemplateFieldSchema Number(bool editable = true) => new() { Name = "n", Alias = "Rating", DataType = "Double", IsEditable = editable, Minimum = 0, Maximum = 100 };
    private static TemplateFieldSchema Domain(int open = 1) => new() { Name = "flag", Alias = "Normal status", DataType = "SmallInteger", IsCodedDomain = true, Choices = new() { new(Value(0), "Closed"), new(Value(open), "Open") } };
    private static TemplateLibraryEntry[] Select(TemplateConfigDocument doc, params string[] names) => TemplateLibraryMaintenance.Catalog(doc).Where(entry => names.Contains(entry.Name)).ToArray();
    private static IReadOnlyList<BulkAttributeTarget> Targets(TemplateConfigDocument doc, TemplateLibraryEntry[] selected, params TemplateFieldSchema[] schemas)
    {
        var targets = TemplateBulkAttributes.Resolve(doc, selected);
        foreach (var target in targets) target.Part.ApplyFieldSchemas(schemas.ToDictionary(schema => schema.Name, StringComparer.OrdinalIgnoreCase));
        return targets;
    }
    private static BulkAttributeRequest Request(BulkAttributeTarget target, TemplateFieldSchema schema, JsonElement value) => new(target.Entry.Index, schema.Name, TemplateBulkAttributes.SchemaSignature(schema), value);

    [Fact]
    public void GroupSelectionResolvesOccurrencesAndDeduplicatesSharedDefinitions()
    {
        var doc = Document(); var selected = Select(doc, "G", "H", "Shared");
        Assert.Equal(new[] { 0, 1, 2 }, TemplateBulkAttributes.Resolve(doc, selected).Select(target => target.Entry.Index));
        Assert.Equal(new[] { 0, 1 }, TemplateBulkAttributes.Resolve(doc, Select(doc, "G")).Select(target => target.Entry.Index));
    }
    [Fact]
    public void BulkPatchesOnlyChosenDefaultsAndReviewsUncheckedGroupImpacts()
    {
        var doc = Document(Json.ReplaceLineEndings("\r\n")); var selection = Select(doc, "G"); var schema = Number(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", targets.Select(target => Request(target, schema, Value(7))).ToArray());
        Assert.Equal(2, plan.Updated); Assert.True(plan.HasSharedImpact);
        Assert.Contains(plan.Changes, item => item.Action == "Shared impact" && item.Field.Contains("H") && item.After.Contains("not checked"));
        string original = Encoding.UTF8.GetString(doc.GetUtf8()), edited = Encoding.UTF8.GetString(plan.Proposed.GetUtf8());
        Assert.Equal(original.Replace("\"n\":1.00e+0,\"flag\"", "\"n\":7,\"flag\"").Replace("\"n\":2,", "\"n\":7,"), edited);
        Assert.False(doc.HasChanges); Assert.Equal("3", plan.Proposed.ReadConfig().SimpleTemplates[2].DefaultFieldValues["n"].ToString());
    }
    [Fact]
    public void DomainInputPreservesDescriptionNumberAndStringCodeStoragePerDefinition()
    {
        var doc = Document(); var selection = Select(doc, "G", "H"); var schema = Domain(); var targets = Targets(doc, selection, schema);
        var model = new TemplateBulkAttributeViewModel(targets, "Loaded"); model.Field = Assert.Single(model.Fields);
        var scope = Assert.Single(model.Scopes); Assert.False(scope.IsIncluded);
        scope.Editor.SelectedChoice = scope.Editor.Choices.Single(choice => choice.Description == "Open"); Assert.True(scope.IsIncluded);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", model.Requests());
        var raw = new WorkingSnapshot(plan.Proposed.GetUtf8()).Entries.Where(entry => entry.Array == "SimpleTemplates").ToArray();
        using var first = JsonDocument.Parse(raw[0].Bytes); using var second = JsonDocument.Parse(raw[1].Bytes); using var third = JsonDocument.Parse(raw[2].Bytes);
        Assert.Equal(1, first.RootElement.GetProperty("DefaultFieldValues").GetProperty("flag").GetInt32());
        Assert.Equal("Open", second.RootElement.GetProperty("DefaultFieldValues").GetProperty("flag").GetString());
        Assert.Equal("1", third.RootElement.GetProperty("DefaultFieldValues").GetProperty("flag").GetString());
    }
    [Fact]
    public void DifferentSubtypeDomainsHaveSeparateInputsAndUnchosenContextsAreSkipped()
    {
        var doc = Document(); var selection = Select(doc, "G"); var targets = Targets(doc, selection, Domain());
        targets[1].Part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["flag"] = Domain(7) });
        var model = new TemplateBulkAttributeViewModel(targets, "Loaded"); model.Field = Assert.Single(model.Fields); Assert.Equal(2, model.Scopes.Count);
        var scope = model.Scopes[0]; scope.Editor.SelectedChoice = scope.Editor.Choices.Single(choice => choice.Description == "Open");
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", model.Requests());
        Assert.Equal(1, plan.Updated); Assert.Equal(1, plan.Skipped); Assert.Contains(plan.Changes, item => item.Action == "Skipped");
    }
    [Theory]
    [InlineData("")]
    [InlineData(",\"DefaultFieldValues\":null")]
    [InlineData(",\"DefaultFieldValues\":{}")]
    public void NewDefaultCanBeAddedWhenTheFieldOrDefaultsObjectIsAbsent(string fragment)
    {
        var doc = Document("{\"SimpleTemplates\":[{\"Name\":\"S\",\"GroupLayer\":\"D\"" + fragment + ",\"other\":9.00}],\"GroupTemplates\":[]}"); var selection = Select(doc, "S"); var schema = Domain(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", new[] { Request(targets[0], schema, Value(1)) });
        Assert.Equal(1, plan.Updated); Assert.Contains("\"other\":9.00", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
        Assert.Equal("Open", plan.Proposed.ReadConfig().SimpleTemplates[0].DefaultFieldValues["flag"].ToString());
        Assert.Contains(plan.Changes, change => change.Action == "Add default" && change.Before == "(absent)");
    }
    [Fact]
    public void MissingReadOnlyAndSubtypeSchemasAreNotBulkEditable()
    {
        var doc = Document(); var selection = Select(doc, "G"); var targets = Targets(doc, selection, Number(false), new TemplateFieldSchema { Name = "ASSETGROUP", IsSubtype = true, DataType = "Integer" });
        var model = new TemplateBulkAttributeViewModel(targets, "Loaded"); Assert.Empty(model.Fields);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", targets.Select(target => Request(target, Number(false), Value(7))).ToArray());
        Assert.Equal(0, plan.Updated); Assert.Equal(2, plan.Skipped); Assert.False(plan.Proposed.HasChanges);
    }
    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void InvalidValuesAreSkippedWithNoPartialEditsToThoseDefinitions(int value)
    {
        var doc = Document(); var selection = Select(doc, "G"); var schema = Number(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(value)), Request(targets[1], schema, Value(8)) });
        Assert.Equal(1, plan.Updated); Assert.Equal(1, plan.Skipped); using var unchanged = JsonDocument.Parse(new WorkingSnapshot(plan.Proposed.GetUtf8()).Entries.First().Bytes); Assert.Equal("1.00e+0", unchanged.RootElement.GetProperty("DefaultFieldValues").GetProperty("n").GetRawText());
    }
    [Fact]
    public void ChangedDomainsAreRejectedAndNoLongerLoadedSchemasCannotBeReused()
    {
        var doc = Document(); var selection = Select(doc, "G"); var schema = Domain(); var targets = Targets(doc, selection, schema); var request = Request(targets[0], schema, Value(1));
        targets[0].Part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["flag"] = Domain(7) });
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", new[] { request });
        Assert.False(plan.Proposed.HasChanges); Assert.Contains(plan.Changes, change => change.After.Contains("schema changed"));
        targets[0].Part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema>());
        plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", new[] { request }); Assert.False(plan.Proposed.HasChanges);
    }
    [Fact]
    public void AlteredSelectionOrDefaultsCannotUsePreviouslyLoadedTargets()
    {
        var doc = Document(); var selection = Select(doc, "G"); var schema = Number(); var targets = Targets(doc, selection, schema);
        doc.SetValue("/SimpleTemplates/0/DefaultFieldValues/n", 9);
        Assert.Throws<ArgumentException>(() => TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(7)) }));
        Assert.Throws<ArgumentException>(() => TemplateBulkAttributes.Resolve(doc, new[] { selection[0] with { Name = "Foreign" } }));
    }
    [Fact]
    public void NoOpKeepsRawFormattingAndSelectionChangesDiscardLoadedInputs()
    {
        var doc = Document(); var selection = Select(doc, "Shared"); var schema = Number(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(1)) });
        Assert.Equal(doc.GetUtf8(), plan.Proposed.GetUtf8()); Assert.Equal(0, plan.Updated);
        var model = new TemplateCategoryViewModel(doc) { ChangeAction = "Default attributes", Bulk = new(targets, "Loaded") };
        model.Rows[0].IsChecked = true; Assert.Null(model.Bulk); Assert.False(model.IsCategoryAction); Assert.Contains("groups include", model.SelectionStatus);
    }
    [Fact]
    public void NullableValuesAreExplicitAndNumericInputForTextFieldsIsAccepted()
    {
        var doc = Document(); var selection = Select(doc, "Shared"); var schema = new TemplateFieldSchema { Name = "n", DataType = "String", IsNullable = true }; var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(5850620)) });
        Assert.Contains("\"n\":\"5850620\"", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
        plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value<object?>(null)) });
        Assert.Contains("\"n\":null", Encoding.UTF8.GetString(plan.Proposed.GetUtf8()));
    }
    [Fact]
    public void SavingManyChangesCreatesOneWorkingRevisionAndDoesNotTouchProduction()
    {
        string root = Path.Combine(Path.GetTempPath(), "BulkDefaultTests", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "production.json"); File.WriteAllText(source, Json); byte[] production = File.ReadAllBytes(source);
            var library = SqliteWorkingLibrary.Import(source, Path.Combine(root, "working.sqlite")); var doc = library.ReadDocument(); var ids = doc.WorkingState.EntryIds["SimpleTemplates"].ToArray(); var before = library.Info();
            var selection = Select(doc, "G", "H"); var schema = Number(); var targets = Targets(doc, selection, schema);
            var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", targets.Select(target => Request(target, schema, Value(42))).ToArray());
            plan.Proposed.Save("Bulk default attribute: n");
            Assert.Equal(before.CommitId + 1, library.Info().CommitId); Assert.Equal(ids, library.ReadDocument().WorkingState.EntryIds["SimpleTemplates"]); Assert.Equal(production, File.ReadAllBytes(source));
            Assert.Equal(3, plan.Updated); library.Verify();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public void DuplicateDomainDescriptionsDoNotSilentlyChooseAnotherCode()
    {
        var doc = Document(); var selection = Select(doc, "G", "H");
        var schema = new TemplateFieldSchema { Name = "flag", DataType = "SmallInteger", IsCodedDomain = true, Choices = new() { new(Value(0), "Closed"), new(Value(1), "Open"), new(Value(2), "Open") } };
        var targets = Targets(doc, selection, schema); var model = new TemplateBulkAttributeViewModel(targets, "Loaded"); model.Field = Assert.Single(model.Fields);
        var scope = Assert.Single(model.Scopes); scope.Editor.SelectedChoice = scope.Editor.Choices.Single(choice => choice.Code.ValueKind == JsonValueKind.Number && choice.Code.GetInt32() == 2);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "flag", model.Requests());
        Assert.Equal(2, plan.Updated); Assert.Equal(1, plan.Skipped);
        Assert.Contains(plan.Changes, change => change.Action == "Skipped" && change.After.Contains("ambiguous"));
        Assert.Equal("2", plan.Proposed.ReadConfig().SimpleTemplates[0].DefaultFieldValues["flag"].ToString());
        Assert.Equal("Closed", plan.Proposed.ReadConfig().SimpleTemplates[1].DefaultFieldValues["flag"].ToString());
    }
    [Fact]
    public void RequiredNullAndSingleOverflowAreRejected()
    {
        var doc = Document(); var selection = Select(doc, "Shared"); var schema = new TemplateFieldSchema { Name = "n", DataType = "Single", IsNullable = false }; var targets = Targets(doc, selection, schema);
        foreach (var input in new[] { Value<object?>(null), Value(1e100) })
        {
            var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, input) });
            Assert.False(plan.Proposed.HasChanges); Assert.Equal(1, plan.Skipped);
        }
    }
    [Fact]
    public void FieldCasingAndEscapedNamesDoNotCreateDuplicateDefaults()
    {
        var doc = Document(Json.Replace("\"n\":1.00e+0", "\"Rated/N~x\":1.00e+0")); var selection = Select(doc, "Shared");
        var schema = new TemplateFieldSchema { Name = "rated/n~X", DataType = "Double" }; var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, schema.Name, new[] { Request(targets[0], schema, Value(8)) });
        var values = plan.Proposed.ReadConfig().SimpleTemplates[0].DefaultFieldValues;
        Assert.Contains("Rated/N~x", values.Keys); Assert.DoesNotContain("rated/n~X", values.Keys); Assert.Equal("8", values["Rated/N~x"].ToString());
    }
    [Fact]
    public void DomainOrderDoesNotSplitIdenticalSchemasAndAliasesRemainVisible()
    {
        var doc = Document(); var selection = Select(doc, "G"); var first = Domain(); var targets = Targets(doc, selection, first);
        var reversed = Domain(); reversed.Choices.Reverse(); targets[1].Part.ApplyFieldSchemas(new Dictionary<string, TemplateFieldSchema> { ["flag"] = reversed });
        var model = new TemplateBulkAttributeViewModel(targets, "Loaded"); model.Field = Assert.Single(model.Fields);
        Assert.Contains("Normal status", model.Field.Label); Assert.Single(model.Scopes);
    }
    [Fact]
    public void ByteOrderMarkAndGroupGeometryRemainUntouched()
    {
        byte[] bytes = new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes(Json.ReplaceLineEndings("\r\n"))).ToArray();
        var doc = TemplateConfigDocument.FromUtf8(bytes); var selection = Select(doc, "G"); var schema = Number(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(9)) });
        Assert.Equal(bytes.Take(3), plan.Proposed.GetUtf8().Take(3));
        var oldGroups = new WorkingSnapshot(bytes).Entries.Where(entry => entry.Array == "GroupTemplates").Select(entry => entry.Bytes).ToArray();
        var nextGroups = new WorkingSnapshot(plan.Proposed.GetUtf8()).Entries.Where(entry => entry.Array == "GroupTemplates").Select(entry => entry.Bytes).ToArray();
        for (int index = 0; index < oldGroups.Length; index++) Assert.Equal(oldGroups[index], nextGroups[index]);
    }
    [Fact]
    public void UnresolvedGroupsAndAmbiguousDefaultCasingCannotBeAppliedSilently()
    {
        var invalid = Document(Json.Replace("\"Name\":\"Shared\",\"FeatureId\":1", "\"Name\":\"Missing\",\"FeatureId\":1"));
        Assert.Throws<ArgumentException>(() => TemplateBulkAttributes.Resolve(invalid, Select(invalid, "G")));
        var doc = Document(Json.Replace("\"n\":1.00e+0", "\"n\":1.00e+0,\"N\":2")); var selection = Select(doc, "Shared"); var schema = Number(); var targets = Targets(doc, selection, schema);
        var plan = TemplateBulkAttributes.Prepare(doc, selection, targets, "n", new[] { Request(targets[0], schema, Value(9)) });
        Assert.False(plan.Proposed.HasChanges); Assert.Contains(plan.Changes, change => change.After.Contains("ambiguous casing"));
    }
}
