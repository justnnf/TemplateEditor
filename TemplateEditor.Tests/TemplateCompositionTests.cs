using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateCompositionTests
{
    [Fact]
    public void CaptureReviewDistinguishesSelectedContainedAndExcludedItems()
    {
        var capture = new TemplateCapture();
        capture.Parts.Add(new CapturedTemplatePart { Key = "cubicle", TemplatePartName = "Cubicle" });
        capture.Parts.Add(new CapturedTemplatePart { Key = "switch", TemplatePartName = "Switch" });
        capture.SelectedPartKeys.Add("cubicle");
        capture.Associations.Add(new CapturedTemplateAssociation("Containment", "cubicle", "switch", 0, 0));
        capture.ExcludedAssociations.Add("Connectivity: Switch to existing connector");

        string report = capture.ReviewText();
        Assert.Contains("1 selected, 1 added through containment, 1 internal association", report);
        Assert.Contains("Selected: Cubicle", report);
        Assert.Contains("Contained: Switch", report);
        Assert.Contains("Containment: Cubicle to Switch", report);
        Assert.Contains("Excluded (endpoint outside capture): Connectivity: Switch to existing connector", report);
    }

    [Theory]
    [InlineData("{\"COMPATIBLE_UNIT\":\"H5850620\"}", "H5850620")]
    [InlineData("{\"FRAMING_NUMBER\":13703}", "SS13703")]
    [InlineData("{\"FRAMING_NUMBER\":\"SS13703\"}", "SS13703")]
    [InlineData("{\"ITEM_NUMBER\":\"005850620\"}", "005850620")]
    [InlineData("{\"COMPATIBLE_UNIT\":\"Not Applicable\",\"ITEM_NUMBER\":5850620}", "5850620")]
    [InlineData("{\"ASSETGROUP\":\"Box\",\"ASSETTYPE\":\"Junction Box\"}", "Box | Junction Box")]
    public void NewNamesFollowLibraryIdentifiers(string json, string expected)
    {
        var capture = Capture(); capture.Parts[0].DefaultsJson = json;
        var model = new TemplateCompositionViewModel(capture);
        Assert.Equal(expected, model.Name); Assert.True(model.UseSuggestedName);
    }

    [Fact]
    public void LiveNamingDoesNotCommitOrResetTheAttributeEditorAndManualNamesAreProtected()
    {
        var capture = Capture(); var part = capture.Parts[0];
        part.DefaultsJson = "{\"COMPATIBLE_UNIT\":\"SS123\"}";
        var model = new TemplateCompositionViewModel(capture);
        var rows = part.AttributeRows; var row = Assert.Single(rows);
        row.Value = "SS456";
        Assert.Equal("SS456", model.Name); Assert.Same(rows, part.AttributeRows);
        Assert.Contains("SS123", part.DefaultsJson);
        model.Name = "My chosen name"; Assert.False(model.UseSuggestedName);
        row.Value = "SS789"; Assert.Equal("My chosen name", model.Name);
        model.UseSuggestedName = true; Assert.Equal("SS789", model.Name);
        part.DefaultsJson = "{"; Assert.Equal("SS789", model.Name);
        part.DefaultsJson = "{\"COMPATIBLE_UNIT\":\"SS999\"}"; Assert.Equal("SS999", model.Name);
    }

    [Fact]
    public void SuggestionsUseDomainDescriptionsAndUpdatedSubtypeLabelsInGeneratedParts()
    {
        var capture = Capture("Line"); var part = capture.Parts[0];
        part.Coordinates.Add(new[] {104d,200d});
        part.DefaultsJson = "{\"COMPATIBLE_UNIT\":\"C5320120\",\"ASSETGROUP\":2,\"ASSETTYPE\":3}";
        part.AllowedFields.UnionWith(new[] { "COMPATIBLE_UNIT", "ASSETGROUP" });
        part.ApplyFieldSchemas(new[] {
            new TemplateFieldSchema { Name="COMPATIBLE_UNIT", DataType="String" },
            new TemplateFieldSchema { Name="ASSETGROUP", DataType="Integer", IsSubtype=true, Choices=new() {new(JsonSerializer.SerializeToElement(2),"Overhead Secondary"),new(JsonSerializer.SerializeToElement(1),"Overhead Primary")} },
            new TemplateFieldSchema { Name="ASSETTYPE", DataType="Integer", Choices=new() {new(JsonSerializer.SerializeToElement(3),"Three Phase"),new(JsonSerializer.SerializeToElement(1),"Single Phase")} }
        }.ToDictionary(field=>field.Name, StringComparer.OrdinalIgnoreCase));
        var model = new TemplateCompositionViewModel(capture) { Category="Lines" };
        Assert.Equal("C5320120-3S", model.Name);
        var group = part.AttributeRows.Single(row=>row.Field=="ASSETGROUP"); group.SelectedChoice=group.Choices.Single(choice=>choice.Description=="Overhead Primary");
        var type = part.AttributeRows.Single(row=>row.Field=="ASSETTYPE"); type.SelectedChoice=type.Choices.Single(choice=>choice.Description=="Single Phase");
        Assert.Equal("C5320120-1P", model.Name);
        var result=model.Build(); Assert.StartsWith("C5320120-1P |",result.Definitions[0].Name);
        Assert.Contains("OH Primary | 1 PH", result.Definitions[0].Name);
        Assert.Equal(result.Definitions[0].Name,result.Group.SimpleTemplates[0].Name);
        Assert.Single(result.Group.Associations);
    }

    [Fact]
    public void NamesFollowTheOriginAndRecaptureWhileExistingEditsStayManual()
    {
        var capture=Capture();capture.Parts[0].DefaultsJson="{\"COMPATIBLE_UNIT\":\"First\"}";capture.Parts[1].DefaultsJson="{\"COMPATIBLE_UNIT\":\"Second\"}";
        var model=new TemplateCompositionViewModel(capture);Assert.Equal("First",model.Name);
        model.SetOrigin(capture.Parts[1]);Assert.Equal("Second",model.Name);
        capture.Parts[0].AttributeRows[0].Value="Other";Assert.Equal("Second",model.Name);
        model.ReplaceCapture(capture);Assert.Equal("Other",model.Name);
        model.Name="Custom";model.ReplaceCapture(capture);Assert.Equal("Custom",model.Name);
        var editing=new TemplateCompositionViewModel(capture,true){Name="Existing"};
        capture.Parts[0].AttributeRows[0].Value="Changed";editing.UseSuggestedName=true;
        Assert.False(editing.UseSuggestedName);Assert.Equal("Existing",editing.Name);
    }

    [Fact]
    public void UncapturedIdentifiersAreAvailableButExplicitDefaultsTakePrecedenceAndNamesAvoidCollisions()
    {
        var capture=Capture();var part=capture.Parts[0];part.SourceFieldValues["COMPATIBLE_UNIT"]=JsonSerializer.SerializeToElement("Original");
        var model=new TemplateCompositionViewModel(capture);Assert.Equal("Original",model.Name);
        model.SetExistingTemplateNames(new[]{"ORIGINAL","Original (2)"});Assert.Equal("Original (3)",model.Name);
        part.DefaultsJson="{\"COMPATIBLE_UNIT\":null,\"ITEM_NUMBER\":123}";Assert.Equal("123",model.Name);
    }

    [Fact]
    public void IncompleteNumericAttributesRetainTheLastValidSuggestion()
    {
        var capture=Capture();var part=capture.Parts[0];part.DefaultsJson="{\"ITEM_NUMBER\":42}";
        var model=new TemplateCompositionViewModel(capture);var row=Assert.Single(part.AttributeRows);
        row.Value="-";Assert.Equal("42",model.Name);Assert.True(row.HasError);
        row.Value="99";Assert.Equal("99",model.Name);Assert.False(row.HasError);
    }

    [Theory]
    [InlineData("ABC","C1-3P")]
    [InlineData("XY","C1-2P")]
    [InlineData("A","C1-1P")]
    [InlineData("Unknown","C1")]
    public void LinePhaseFallbackUsesPhaseAttributes(string phase,string expected)
    {
        var capture=Capture("Line");var part=capture.Parts[0];
        part.DefaultsJson=JsonSerializer.Serialize(new{COMPATIBLE_UNIT="C1",ASSETGROUP="Overhead Primary",ASSETTYPE="Conductor",phasesnormal=phase});
        Assert.Equal(expected,new TemplateCompositionViewModel(capture).Name);
    }

    [Fact]
    public void CapturedSimpleNamesCanOverrideGenerationAndMustBeUnique()
    {
        var capture = Capture();
        var model = Model(capture);
        capture.Parts[0].TemplatePartName = "My custom part";
        var built = model.Build();
        Assert.Equal("My custom part", built.Definitions[0].Name);
        Assert.Equal("My custom part", built.Group.SimpleTemplates[0].Name);
        capture.Parts[1].TemplatePartName = "My custom part";
        Assert.Throws<ArgumentException>(() => model.Build());
        capture.Parts[1].TemplatePartName = "";
        Assert.NotEqual("", model.Build().Definitions[1].Name);
    }

    [Fact]
    public void OriginOrderRoundingAndTerminalReferencesStayInSync()
    {
        var capture = Capture();
        var model = Model(capture);
        model.SetOrigin(capture.Parts[1]);
        var result = model.Build();
        Assert.Equal(new[] { 0d, 0d }, result.Group.SimpleTemplates[0].Location);
        Assert.Equal(new[] { -2d, -1d }, result.Group.SimpleTemplates[1].Location);
        Assert.Equal(2, result.Group.Associations[0].FromFeatureId);
        Assert.Equal(1, result.Group.Associations[0].ToFeatureId);
        Assert.Equal(7, result.Group.Associations[0].FromTerminal);
        Assert.Equal(6, result.Group.Associations[0].ToTerminal);

        model.SelectedPart = capture.Parts[0];
        model.MoveDownCommand.Execute(null);
        result = model.Build();
        Assert.Equal(3, result.Group.Associations[0].FromFeatureId);
        Assert.Equal(new[] { 1, 2, 3 }, model.Parts.Select(part => part.Order));
        Assert.Same(capture.Parts[1], model.Parts[0]);
    }

    [Fact]
    public void RemovingAPartAlsoRemovesItsAssociationsWithoutChangingTheOrigin()
    {
        var capture = Capture();
        var model = Model(capture);
        model.SelectedPart = capture.Parts[0];
        model.RemoveCommand.Execute(null);
        Assert.Equal(3, model.Parts.Count); // Origin cannot be removed.
        model.SelectedPart = capture.Parts[1];
        model.RemoveCommand.Execute(null);
        var result = model.Build();
        Assert.Equal(2, result.Definitions.Count);
        Assert.Empty(result.Group.Associations);
        Assert.Same(capture.Parts[0], model.Origin);
    }

    [Fact]
    public void LineStartOriginAndTableRecordsProduceCompatibleGeometry()
    {
        var capture = new TemplateCapture { Units = "metres" };
        capture.Parts.Add(Part("line", "Line", new[] { 10d, 20d }, new[] { 14d, 20d }));
        capture.Parts.Add(Part("table", "Table"));
        var model = Model(capture);
        model.UseLineStart = true;
        var result = model.Build();
        Assert.Equal(new[] { 0d, 0d }, result.Group.SimpleTemplates[0].Line[0]);
        Assert.Equal(new[] { 4d, 0d }, result.Group.SimpleTemplates[0].Line[1]);
        Assert.Null(result.Group.SimpleTemplates[1].Location);
        Assert.Null(result.Group.SimpleTemplates[1].Line);
        Assert.Null(result.Group.SimpleTemplates[1].Polygon);
        Assert.Null(result.Group.SimpleTemplates[0].SketchType); // Fixed layout uses the existing point-placement workflow.
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("bad")]
    public void InvalidRoundingIsRejected(string increment)
    {
        var model = Model(Capture());
        model.RoundIncrement = increment;
        Assert.Throws<ArgumentException>(() => model.Build());
    }

    [Fact]
    public void RoundingCannotSilentlyCollapseALineOrPolygon()
    {
        var capture = new TemplateCapture { Units = "metres" };
        capture.Parts.Add(Part("line", "Line", new[] { 0d, 0d }, new[] { 0.01, 0d }));
        Assert.Throws<ArgumentException>(() => Model(capture).Build());
        capture.Parts.Clear();
        capture.Parts.Add(Part("polygon", "Polygon", new[] { 0d, 0d }, new[] { 0.01, 0d }, new[] { 0.01, 0.01 }));
        Assert.Throws<ArgumentException>(() => Model(capture).Build());
    }

    [Fact]
    public void CapturedAttributesRemainTypedAndSystemFieldsAreRejected()
    {
        var capture = Capture();
        capture.Parts[0].DefaultsJson = "{\"ASSETTYPE\":\"Single Phase\",\"depth\":1.5,\"optional\":null,\"active\":false}";
        capture.Parts[0].AllowedFields.UnionWith(new[] { "depth", "optional", "active" });
        var model = Model(capture);
        var values = model.Build().Definitions[0].DefaultFieldValues;
        Assert.Equal(JsonValueKind.Number, ((JsonElement)values["depth"]).ValueKind);
        Assert.Equal(JsonValueKind.False, ((JsonElement)values["active"]).ValueKind);
        Assert.Equal(JsonValueKind.Null, ((JsonElement)values["optional"]).ValueKind);
        capture.Parts[0].DefaultsJson = "{\"GLOBALID\":\"a source identifier\"}";
        Assert.Throws<ArgumentException>(() => model.Build());
        capture.Parts[0].DefaultsJson = "{\"ASSETTYPE\":1,\"assettype\":2}";
        Assert.Throws<ArgumentException>(() => model.Build());
    }

    [Fact]
    public void RepeatedAssetTypesGetDistinctNamesAndFmeAbbreviations()
    {
        var result = Model(Capture()).Build();
        Assert.Contains("UG Transformer | 1 PH", result.Definitions[0].Name);
        Assert.Equal(3, result.Definitions.Select(part => part.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.EndsWith(" | Part 2", result.Definitions[1].Name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AppendPreservesEveryExistingEntryAndTheEncoding(bool compact, bool bom)
    {
        string text = compact ? "{\"SimpleTemplates\":[{\"Name\":\"existing\",\"Mystery\":1.00e+0}],\"GroupTemplates\":[]}" :
            "{\r\n   \"SimpleTemplates\" : [\r\n      { \"Name\" : \"existing\", \"Mystery\" : 1.00e+0 }\r\n   ],\r\n   \"GroupTemplates\" : []\r\n}\r\n";
        byte[] original = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var document = TemplateConfigDocument.FromUtf8(original);
        var result = Model(Capture()).Build();
        document.AppendGroup(result.Definitions, result.Group);
        byte[] bytes = document.GetUtf8();
        Assert.Equal(bom, bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        using var parsed = JsonDocument.Parse(bytes.AsMemory(bom ? 3 : 0));
        var simple = parsed.RootElement.GetProperty("SimpleTemplates");
        Assert.Equal(4, simple.GetArrayLength());
        Assert.Equal(compact ? "{\"Name\":\"existing\",\"Mystery\":1.00e+0}" : "{ \"Name\" : \"existing\", \"Mystery\" : 1.00e+0 }", simple[0].GetRawText());
        Assert.Equal(1, parsed.RootElement.GetProperty("GroupTemplates").GetArrayLength());
        Assert.Equal(1, document.ReadConfig().GroupTemplates[0].SimpleTemplates[0].FeatureId);
        if (!compact) Assert.DoesNotContain("\n", Encoding.UTF8.GetString(bytes).Replace("\r\n", ""));
    }

    [Fact]
    public void DuplicateGroupOrPartNamesRejectTheWholeAppend()
    {
        var document = TemplateConfigDocument.CreateEmpty();
        var result = Model(Capture()).Build();
        document.AppendGroup(result.Definitions, result.Group);
        byte[] before = document.GetUtf8();
        Assert.Throws<ArgumentException>(() => document.AppendGroup(result.Definitions, result.Group));
        result.Group.Name = "Different group";
        Assert.Throws<ArgumentException>(() => document.AppendGroup(result.Definitions, result.Group));
        Assert.Equal(before, document.GetUtf8());
    }

    [Fact]
    public void AppendRejectsBrokenReferencesBeforeChangingTheDocument()
    {
        var document = TemplateConfigDocument.CreateEmpty();
        var result = Model(Capture()).Build();
        result.Group.Associations[0].ToFeatureId = 999;
        byte[] before = document.GetUtf8();
        Assert.Throws<ArgumentException>(() => document.AppendGroup(result.Definitions, result.Group));
        Assert.Equal(before, document.GetUtf8());
    }


    [Theory]
    [InlineData("Line")]
    [InlineData("Polygon")]
    [InlineData("Point")]
    public void FreeDrawUsesNewSketchAndRetainsDefaultsRecordsAssociationsAndTerminals(string kind)
    {
        var capture=FreeCapture(kind);var model=Model(capture);model.GeometryMode="Free draw";model.RoundIncrement="not used";
        var result=model.Build();Assert.Equal(2,result.Definitions.Count);Assert.Equal(42,((JsonElement)result.Definitions[0].DefaultFieldValues["n"]).GetInt32());
        Assert.Null(result.Definitions[0].Geometry);var spatial=result.Group.SimpleTemplates[0];
        if(kind=="Point"){Assert.Null(spatial.SketchType);Assert.Equal(new[]{0d,0d},spatial.Location);}else{Assert.Equal(kind,spatial.SketchType);Assert.Null(spatial.Location);}
        Assert.Null(spatial.Line);Assert.Null(spatial.Polygon);var record=result.Group.SimpleTemplates[1];Assert.Null(record.Location);Assert.Null(record.Line);Assert.Null(record.Polygon);Assert.Null(record.SketchType);
        var association=Assert.Single(result.Group.Associations);Assert.Equal(1,association.FromFeatureId);Assert.Equal(2,association.ToFeatureId);Assert.Equal(7,association.FromTerminal);Assert.Equal(8,association.ToTerminal);
        var document=TemplateConfigDocument.CreateEmpty();document.AppendGroup(result.Definitions,result.Group);var exported=document.ReadConfig();Assert.Equal(kind=="Point"?null:kind,exported.GroupTemplates[0].SimpleTemplates[0].SketchType);Assert.Equal(2,TemplateCache.ResolveGroupParts(exported.SimpleTemplates,exported.GroupTemplates).Count);
        Assert.False(model.CanUseLineStart);Assert.Contains("not stored",model.CaptureNotes);
    }
    [Fact]
    public void FixedRemainsDefaultAndModeSwitchingDoesNotAlterTheCapture()
    {
        var capture=FreeCapture("Line");var model=Model(capture);Assert.Equal("Fixed geometry",model.GeometryMode);
        var original=JsonSerializer.Serialize(capture.Parts.Select(part=>part.Coordinates));Func<string> snapshot=()=>{var built=model.Build();return JsonSerializer.Serialize(new{built.Definitions,built.Group});};var fixedJson=snapshot();
        Assert.NotNull(model.Build().Group.SimpleTemplates[0].Line);model.GeometryMode="Free draw";Assert.Null(model.Build().Group.SimpleTemplates[0].Line);
        model.GeometryMode="Fixed geometry";Assert.Equal(fixedJson,snapshot());Assert.Equal(original,JsonSerializer.Serialize(capture.Parts.Select(part=>part.Coordinates)));
    }
    [Fact]
    public void MixedSpatialTypesCannotSilentlyReuseAnIncompatibleSketch()
    {
        var capture=FreeCapture("Line");capture.Parts.Add(Part("other","Point",new[]{100d,200d}));var model=Model(capture);model.GeometryMode="Free draw";
        Assert.Contains("one spatial geometry type",Assert.Throws<ArgumentException>(()=>model.Build()).Message);
        model.SelectedPart=model.Parts.Single(part=>part.Key=="other");model.RemoveCommand.Execute(null);Assert.Equal(2,model.Build().Group.SimpleTemplates.Count);
    }
    [Fact]
    public void FreeCaptureOfUnsupportedFixedGeometryCannotBeConvertedWithoutRecapture()
    {
        var model=Model(FreeCapture("Line","Source has curves. Recapture before saving fixed geometry."));model.GeometryMode="Free draw";Assert.Equal("Line",model.Build().Group.SimpleTemplates[0].SketchType);
        model.GeometryMode="Fixed geometry";Assert.Contains("Recapture",Assert.Throws<ArgumentException>(()=>model.Build()).Message);
    }
    [Fact]
    public void RecaptureRetainsTheSelectedDrawingModeAndMultipleLinesShareTheNewSketch()
    {
        var model=Model(FreeCapture("Line"));model.GeometryMode="Free draw";var replacement=FreeCapture("Line");replacement.Parts.Add(new CapturedTemplatePart{Key="another",TemplatePartName="Second line",Dataset="ElectricLine",GeometryKind="Line",Coordinates=new(){new[]{5d,5d},new[]{9d,5d}},Anchor=new[]{7d,5d},DefaultsJson="{}"});model.ReplaceCapture(replacement);
        Assert.True(model.IsFreeDraw);var result=model.Build();Assert.Equal("Line",result.Group.SimpleTemplates[0].SketchType);Assert.Equal("Line",result.Group.SimpleTemplates[2].SketchType);Assert.Single(result.Group.Associations);
    }
    private static TemplateCapture FreeCapture(string kind,string? fixedIssue=null)
    {
        var coordinates=kind=="Point"?new List<double[]>{new[]{100d,200d}}:kind=="Line"?new List<double[]>{new[]{100d,200d},new[]{104d,200d}}:new List<double[]>{new[]{100d,200d},new[]{104d,200d},new[]{104d,203d},new[]{100d,200d}};
        var capture=new TemplateCapture{Units="metres"};capture.Parts.Add(new CapturedTemplatePart{Key="spatial",Dataset=kind=="Line"?"ElectricLine":kind=="Polygon"?"StructureBoundary":"ElectricDevice",GeometryKind=kind,Coordinates=coordinates,Anchor=new[]{coordinates.Average(point=>point[0]),coordinates.Average(point=>point[1])},FixedGeometryIssue=fixedIssue,AllowedFields=new(StringComparer.OrdinalIgnoreCase){"n"},DefaultsJson="{\"n\":42}"});
        capture.Parts.Add(new CapturedTemplatePart{Key="record",Dataset="ElectricEdgeObject",GeometryKind="Table",AllowedFields=new(StringComparer.OrdinalIgnoreCase){"n"},DefaultsJson="{\"n\":7}"});capture.Associations.Add(new CapturedTemplateAssociation("Containment","spatial","record",7,8));return capture;
    }
    private static TemplateCompositionViewModel Model(TemplateCapture capture) => new(capture) { Name = "New unit", Category = "Underground Transformer", Description = "Captured unit" };
    private static TemplateCapture Capture(string firstKind = "Point")
    {
        var capture = new TemplateCapture { Units = "metres" };
        capture.Parts.Add(Part("one", firstKind, new[] { 100d, 200d }));
        capture.Parts.Add(Part("two", "Point", new[] { 102.12, 201.12 }));
        capture.Parts.Add(Part("three", "Point", new[] { 104d, 200d }));
        capture.Associations.Add(new CapturedTemplateAssociation("JunctionJunctionConnectivity", "one", "two", 7, 6));
        return capture;
    }
    private static CapturedTemplatePart Part(string key, string kind, params double[][] points) => new()
    {
        Key = key, Dataset = "ElectricDevice", SubtypeLayer = "Underground Transformer", AssetType = "Single Phase", GeometryKind = kind,
        Coordinates = points.ToList(), Anchor = points.Length == 0 ? null : new[] { points.Average(point => point[0]), points.Average(point => point[1]) },
        AllowedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ASSETTYPE" }, DefaultsJson = "{\"ASSETTYPE\":\"Single Phase\"}"
    };
}
