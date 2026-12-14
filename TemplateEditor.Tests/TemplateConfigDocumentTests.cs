using System.Text;
using System.Text.Json;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateConfigDocumentTests
{
    private const string Config = """
        {
           "SimpleTemplates" : [
              { "Name" : "Café", "Description" : "old", "DefaultFieldValues" : { "depth" : 1.00e+0, "a/b~c" : true, "optional" : null } },
              { "Name" : "Café", "Description" : "second", "Unknown" : { "keep" : [1, 2] } }
           ],
           "GroupTemplates" : [
              { "Name" : "Group", "SimpleTemplates" : [ { "Name" : "Café", "FeatureId" : 1 }, { "Name" : "Café", "FeatureId" : 2 } ],
                "Associations" : [ { "Type" : "Containment", "FromFeatureId" : 1, "ToFeatureId" : 2 } ] }
           ],
           "UnknownRoot" : "preserve"
        }
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UnchangedSavePreservesEveryByte(bool bom, bool crlf)
    {
        using var directory = new TestDirectory();
        string text = Config.ReplaceLineEndings(crlf ? "\r\n" : "\n") + "\n \t";
        byte[] bytes = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        string source = directory.PathFor("source.json");
        string copy = directory.PathFor("copy.json");
        File.WriteAllBytes(source, bytes);

        var document = TemplateConfigDocument.Load(source);
        document.Save();
        document.SaveAs(copy);

        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(bytes, File.ReadAllBytes(copy));
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void TargetedEditsPreserveRepeatedNamesUnknownPropertiesAndOmissions()
    {
        var document = FromText(Config);
        document.SetValue("/SimpleTemplates/1/Description", "a longer description");
        document.SetValue("/SimpleTemplates/0/DefaultFieldValues/a~1b~0c", false);

        string expected = Config.Replace("\"second\"", "\"a longer description\"").Replace(": true", ": false");
        Assert.Equal(expected, Encoding.UTF8.GetString(document.GetUtf8()));
        Assert.True(document.HasChanges);
        TemplateConfig snapshot = document.ReadConfig();
        Assert.Equal(new[] { "Café", "Café" }, snapshot.SimpleTemplates.Select(template => template.Name));
        Assert.Equal(new[] { 1, 2 }, snapshot.GroupTemplates[0].SimpleTemplates.Select(part => part.FeatureId));
        snapshot.SimpleTemplates.Clear();
        Assert.Equal(2, document.ReadConfig().SimpleTemplates.Count);
    }

    [Fact]
    public void SettingTheSameDecodedStringRetainsItsEscaping()
    {
        string text = Config.Replace("\"old\"", "\"\\u006fld\"");
        var document = FromText(text);
        document.SetValue("/SimpleTemplates/0/Description", "old");
        Assert.Equal(Encoding.UTF8.GetBytes(text), document.GetUtf8());
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void EditedStringIsEscapedAndRemainsReadableByThePlacementModels()
    {
        var document = FromText(Config);
        string value = "New \"description\"\nwith \\ and 雪";
        document.SetValue("/SimpleTemplates/0/Description", value);
        Assert.Equal(value, document.ReadConfig().SimpleTemplates[0].Description);
        Assert.Contains("1.00e+0", Encoding.UTF8.GetString(document.GetUtf8()));
    }

    [Fact]
    public void EditingWithABomUsesTheCorrectByteOffsets()
    {
        byte[] bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config)).ToArray();
        var document = TemplateConfigDocument.FromUtf8(bytes);
        document.SetValue("/SimpleTemplates/0/Description", "new");
        Assert.Equal(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Config.Replace("\"old\"", "\"new\""))), document.GetUtf8());
    }

    [Fact]
    public void InvalidTypedEditLeavesTheDocumentUnchanged()
    {
        var document = FromText(Config);
        Assert.Throws<JsonException>(() => document.SetValue("/GroupTemplates/0/SimpleTemplates/0/FeatureId", "invalid"));
        Assert.Equal(Encoding.UTF8.GetBytes(Config), document.GetUtf8());
        Assert.False(document.HasChanges);
    }

    [Theory]
    [InlineData("SimpleTemplates/0/Name")]
    [InlineData("/SimpleTemplates/00/Name")]
    [InlineData("/SimpleTemplates/-1/Name")]
    [InlineData("/SimpleTemplates/99/Name")]
    [InlineData("/SimpleTemplates/0/Missing")]
    [InlineData("/SimpleTemplates/0/DefaultFieldValues/a~2b")]
    [InlineData("/SimpleTemplates/0/DefaultFieldValues/a~")]
    [InlineData("/SimpleTemplates/0/Name/child")]
    [InlineData("/SimpleTemplates")]
    public void InvalidOrStructuralPathsCannotChangeTheDocument(string pointer)
    {
        var document = FromText(Config);
        Assert.Throws<ArgumentException>(() => document.SetValue(pointer, "replacement"));
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void ContainersAndAmbiguousPropertiesCannotBeReplaced()
    {
        var document = FromText(Config.Replace("\"old\"", "\"old\", \"Description\" : \"duplicate\""));
        Assert.Throws<ArgumentException>(() => document.SetValue("/SimpleTemplates/0/Description", "new"));
        Assert.Throws<ArgumentException>(() => document.SetValue("/SimpleTemplates/1/Description", new[] { "new" }));
        Assert.False(document.HasChanges);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"SimpleTemplates\":null,\"GroupTemplates\":[]}")]
    [InlineData("{\"SimpleTemplates\":[],\"SimpleTemplates\":[],\"GroupTemplates\":[]}")]
    [InlineData("{\"SimpleTemplates\":[],\"GroupTemplates\":[],}")]
    public void MalformedConfigurationsAreRejected(string text)
    {
        Assert.ThrowsAny<JsonException>(() => FromText(text));
    }

    [Fact]
    public void SaveProtectsExternalChangesAndSaveAsRequiresExplicitOverwrite()
    {
        using var directory = new TestDirectory();
        string source = directory.PathFor("source.json");
        string destination = directory.PathFor("existing.json");
        File.WriteAllText(source, Config);
        File.WriteAllText(destination, "existing destination");
        var document = TemplateConfigDocument.Load(source);
        document.SetValue("/SimpleTemplates/0/Description", "new");
        File.WriteAllText(source, "externally changed");

        Assert.Throws<IOException>(() => document.Save());
        Assert.Throws<IOException>(() => document.SaveAs(source, overwrite: true));
        Assert.Throws<IOException>(() => document.SaveAs(destination));
        Assert.Equal("externally changed", File.ReadAllText(source));
        Assert.Equal("existing destination", File.ReadAllText(destination));
        Assert.True(document.HasChanges);
        Assert.Equal(2, Directory.GetFiles(directory.Path).Length);

        document.SaveAs(destination, overwrite: true);
        Assert.Equal("new", TemplateConfigDocument.Load(destination).ReadConfig().SimpleTemplates[0].Description);
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void SuccessfulSaveResetsChangesAndUsesTheNewBaseline()
    {
        using var directory = new TestDirectory();
        var document = FromText(Config);
        Assert.Throws<InvalidOperationException>(() => document.Save());
        Assert.Throws<ArgumentException>(() => document.SaveAs(directory.PathFor("bad.txt")));
        document.SaveAs(directory.PathFor("config.json"));
        document.SetValue("/SimpleTemplates/0/Description", "first edit");
        document.Save();
        document.SetValue("/SimpleTemplates/1/Description", "second edit");
        document.Save();
        Assert.False(document.HasChanges);
        Assert.Equal(document.GetUtf8(), File.ReadAllBytes(document.SourcePath));
    }

    [SupportingConfigFact]
    public void SuppliedFramingConfigRoundTripsAndAllowsATargetedEdit()
    {
        using var directory = new TestDirectory();
        string source = System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json");
        byte[] original = File.ReadAllBytes(source);
        var document = TemplateConfigDocument.Load(source);
        var before = document.ReadConfig();
        document.SaveAs(directory.PathFor("copy.json"));
        Assert.Equal(original, File.ReadAllBytes(document.SourcePath));
        document.SetValue("/SimpleTemplates/0/Description", "Compatibility check");
        document.Save();
        var after = TemplateConfigDocument.Load(document.SourcePath).ReadConfig();
        Assert.Equal(before.SimpleTemplates.Count, after.SimpleTemplates.Count);
        Assert.Equal(before.GroupTemplates.Count, after.GroupTemplates.Count);
        Assert.Equal("Compatibility check", after.SimpleTemplates[0].Description);

        // Restoring the original value proves the rest of this real document
        // (including duplicate definitions and numeric representations) survived.
        document.SetValue("/SimpleTemplates/0/Description", before.SimpleTemplates[0].Description);
        Assert.Equal(original, document.GetUtf8());

        foreach (var group in before.GroupTemplates.Where(group => group.Name == "SS25486" || group.SimpleTemplates?.Any(part => part.SketchType != null) == true).Take(3))
        {
            var session = new TemplateEditSession(document, new DisplayTemplate { Name = group.Name, ChildTemplates = new() { new() } });
            Assert.Equal(original, session.Apply().GetUtf8());
        }

        using var beforeJson = JsonDocument.Parse(original.AsMemory(original.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
        document.AppendGroup(new[] { new SimpleTemplate { Name = "Compatibility check part", GroupLayer = "ElectricDevice" } },
            new GroupTemplate { Name = "Compatibility check group", SimpleTemplates = new() { new() { Name = "Compatibility check part", FeatureId = 1, Location = new() { 0, 0 } } }, Associations = new() });
        byte[] appended = document.GetUtf8();
        using var afterJson = JsonDocument.Parse(appended.AsMemory(appended.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
        foreach (string collection in new[] { "SimpleTemplates", "GroupTemplates" })
        {
            var oldItems = beforeJson.RootElement.GetProperty(collection).EnumerateArray().Select(item => item.GetRawText()).ToArray();
            var newItems = afterJson.RootElement.GetProperty(collection).EnumerateArray().Select(item => item.GetRawText()).ToArray();
            Assert.Equal(oldItems.Length + 1, newItems.Length);
            Assert.Equal(oldItems, newItems.Take(oldItems.Length));
        }
    }

    private static TemplateConfigDocument FromText(string text) => TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(text));

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TemplateEditorTests", Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(Path);
        public string PathFor(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class SupportingConfigFactAttribute : FactAttribute
    {
        public SupportingConfigFactAttribute()
        {
            if (!File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", "FramingConfig.json")))
                Skip = "The optional TemplateCreationSupportingFiles/FramingConfig.json was not supplied.";
        }
    }
}
