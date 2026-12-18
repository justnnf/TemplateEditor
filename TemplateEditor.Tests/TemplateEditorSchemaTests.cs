using System.Text;
using System.Text.Json;
using TemplateEditor;
using TemplateEditor.Administration;
using Xunit;

namespace TemplateEditor.Tests;

public sealed class TemplateEditorSchemaTests
{
    [Theory]
    [InlineData("owner.L0ElectricDevice", "ElectricDevice")]
    [InlineData("L12_ElectricJunctionObject", "ElectricJunctionObject")]
    [InlineData("L7StructureBoundary", "StructureBoundary")]
    [InlineData("L0MaintenanceAssets", "L0MaintenanceAssets")]
    public void CaptureCanonicalizesOnlyRecognizedNumberedDatasets(string source, string expected)
    {
        Assert.Equal(expected, UtilityNetworkLayerNames.Canonical(UtilityNetworkLayerNames.Unqualified(source)));
    }

    [Theory]
    [InlineData("\"Half Pour\"", "\"Full Pour\"")]
    [InlineData("2", "1")]
    [InlineData("2.00", "1")]
    [InlineData("\"2\"", "\"1\"")]
    public void DomainDropdownUsesAliasesAndPreservesDescriptionOrCodeStorage(string original, string expected)
    {
        var schema = Domain("foundationtype", "Foundation type", (1, "Full Pour"), (2, "Half Pour"));
        var row = new TemplateAttributeRow("foundationtype", Json(original), schema);
        Assert.Equal("Foundation type", row.Alias);
        Assert.Equal("foundationtype", row.Field);
        Assert.Equal("Half Pour [2]", row.SelectedChoice.Label);
        Assert.False(row.HasChanges);
        row.SelectedChoice = row.Choices.Single(choice => choice.Description == "Full Pour");
        Assert.Equal(expected, row.ReadValue().GetRawText());
    }

    [Fact]
    public void CapturePreferencesPersistThroughSettingsCloneWithoutRestrictingTheSchema()
    {
        var settings = new TemplateEditorSettings { TemplateCaptureFieldNames = new() { " height ", "HEIGHT", "OBJECTID" } };
        var copy = settings.Clone();
        Assert.Equal(new[] { "height" }, copy.TemplateCaptureFieldNames);
        var part = new CapturedTemplatePart { DefaultsJson = "{}" };
        part.ApplyFieldSchemas(Schemas(new TemplateFieldSchema { Name = "other", DataType = "String" }));
        Assert.Equal("other", Assert.Single(part.AvailableFields).Name);
    }

    [Fact]
    public void LoadBreakAmpacityUpgradesBuiltInCaptureDefaultsAndCanStillBeRemoved()
    {
        const string ampacity = "LOAD_BREAK_AMPACITY";
        Assert.Contains(ampacity, new TemplateEditorSettings().TemplateCaptureFieldNames);

        var previousDefaults = TemplateDefaultFields.Initial().Where(field => field != ampacity).ToList();
        var settings = new TemplateEditorSettings { TemplateCaptureFieldNames = previousDefaults };
        var upgraded = settings.Clone();
        Assert.Contains(ampacity, upgraded.TemplateCaptureFieldNames);
        Assert.True(upgraded.TemplateCaptureFieldNames.Remove(ampacity));
        Assert.Equal(previousDefaults, upgraded.Clone().TemplateCaptureFieldNames);

        var preferences = new TemplateEditorSettings { TemplateCaptureFieldNames = new() { "manufacturer" } };
        Assert.Equal(new[] { "manufacturer" }, preferences.Clone().TemplateCaptureFieldNames);
    }

    [Fact]
    public void NumericJsonDefaultsInTextFieldsRemainValidAndCanBecomeTextWithoutLosingLeadingZeroes()
    {
        var field = new TemplateFieldSchema { Name = "ITEM_NUMBER", DataType = "String", Length = 20 };
        var row = new TemplateAttributeRow(field.Name, Json("5850620"), field);
        Assert.False(row.HasError);
        Assert.Equal("Text", row.ValueType);
        Assert.Equal(JsonValueKind.Number, row.ReadValue().ValueKind);
        row.Value = "05850620";
        Assert.False(row.HasError);
        Assert.Equal("05850620", row.ReadValue().GetString());
        Assert.NotEmpty(new TemplateFieldSchema { Name = "short", DataType = "String", Length = 2 }.Validate(Json("123")));
    }

    [Fact]
    public void AttributePickerUsesAllEligibleSchemaFieldsAndRetainsCapturedSourceValues()
    {
        var part = new CapturedTemplatePart { DefaultsJson = "{}", SourceFieldValues = new(StringComparer.OrdinalIgnoreCase) { ["newfield"] = Json("\"captured value\"") } };
        var field = new TemplateFieldSchema { Name = "newfield", Alias = "Additional field", DataType = "String" };
        part.ApplyFieldSchemas(Schemas(field, new TemplateFieldSchema { Name = "OBJECTID", DataType = "OID" }, new TemplateFieldSchema { Name = "locked", IsEditable = false }));
        Assert.Equal(field, Assert.Single(part.AvailableFields));
        part.AddAttribute(field);
        Assert.Empty(part.AvailableFields);
        Assert.Equal("captured value", Assert.Single(part.AttributeRows).Value);
        part.CommitAttributeEdits();
        part.RemoveAttribute(Assert.Single(part.AttributeRows));
        Assert.Empty(part.AttributeRows);
        Assert.Single(part.AvailableFields);
    }

    [Fact]
    public void AttributeSearchFindsAliasesAndFieldNamesAmongEligibleDefaults()
    {
        var part = new CapturedTemplatePart { DefaultsJson = "{\"LIMIT_A\":200}" };
        var ampacity = new TemplateFieldSchema { Name = "LOAD_BREAK_AMPACITY", Alias = "Switch rating" };
        var location = new TemplateFieldSchema { Name = "SITE", Alias = "Location" };
        part.ApplyFieldSchemas(Schemas(ampacity, location, new TemplateFieldSchema { Name = "INSTALL_DATE", Alias = "Installed" },
            new TemplateFieldSchema { Name = "LIMIT_A" }, new TemplateFieldSchema { Name = "LOCKED", IsEditable = false }));

        part.AttributeSearchText = "l";
        Assert.Equal(new[] { location, ampacity }, part.AvailableFields);
        part.AttributeSearchText = " ampacity ";
        Assert.Same(ampacity, Assert.Single(part.AvailableFields));
        part.AttributeSearchText = "rating";
        Assert.Same(ampacity, Assert.Single(part.AvailableFields));
        part.AttributeSearchText = "unknown";
        Assert.Empty(part.AvailableFields);
        part.AttributeSearchText = "";
        Assert.Equal(3, part.AvailableFields.Count());
    }

    [Fact]
    public void ExistingEscapedValuesOpenAsReadableTextAndPreserveAnUneditedDocument()
    {
        const string source = """{"SimpleTemplates":[{"Name":"Switch","DefaultFieldValues":{"MANUFACTURER":"G\u0026W ELECTRIC"}}],"GroupTemplates":[]}""";
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        var document = TemplateConfigDocument.FromUtf8(bytes);
        var session = new TemplateEditSession(document, new DisplayTemplate { Name = "Switch" });

        Assert.Contains("G&W ELECTRIC", Assert.Single(session.Draft.Parts).DefaultsJson);
        Assert.Equal(bytes, session.Apply().GetUtf8());
    }

    [Fact]
    public void AddingACodedFieldInEditTemplateSavesTheDomainDescription()
    {
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(
            "{\"SimpleTemplates\":[{\"Name\":\"Switch\",\"DefaultFieldValues\":{\"existing\":600}}],\"GroupTemplates\":[]}"));
        var session = new TemplateEditSession(document, new DisplayTemplate { Name = "Switch" });
        var part = session.Draft.Parts[0];
        var ampacity = Domain("LOAD_BREAK_AMPACITY", "Load Break Ampacity", (200, "200 A"), (600, "600 A"));
        part.ApplyFieldSchemas(Schemas(ampacity, Domain("existing", "Existing", (600, "600 A"))));

        part.AddAttribute(ampacity);
        var row = part.AttributeRows.Single(item => item.Field == ampacity.Name);
        Assert.Equal(JsonValueKind.Null, row.ReadValue().ValueKind);
        row.SelectedChoice = row.Choices.Single(choice => choice.Description == "600 A");

        var saved = session.Apply().ReadConfig().SimpleTemplates[0].DefaultFieldValues;
        Assert.Equal("600 A", ((JsonElement)saved[ampacity.Name]).GetString());
        Assert.Equal(600, ((JsonElement)saved["existing"]).GetInt32());
    }

    [Fact]
    public void NewExistingTemplateFieldsUseSchemaValidationAndAssetIdentityCannotBeRemoved()
    {
        var part = new CapturedTemplatePart { DefaultsJson = "{\"ASSETGROUP\":1}" };
        var field = new TemplateFieldSchema { Name = "height", DataType = "Double", IsNullable = false, Minimum = 1, Maximum = 5 };
        part.ApplyFieldSchemas(Schemas(field));
        part.AddAttribute(field);
        var row = part.AttributeRows.Single(row => row.Field == "height");
        Assert.True(row.HasError);
        row.Value = "3";
        part.CommitAttributeEdits();
        Assert.Equal(3, Json(part.DefaultsJson).GetProperty("height").GetInt32());
        Assert.Throws<ArgumentException>(() => part.RemoveAttribute(part.AttributeRows.Single(row => row.Field == "ASSETGROUP")));
    }

    [Fact]
    public void ChangeReviewDistinguishesAddingAndRemovingDefaultsFromSettingNull()
    {
        var original = TemplateConfigDocument.FromUtf8(System.Text.Encoding.UTF8.GetBytes("{\"SimpleTemplates\":[{\"Name\":\"S\",\"DefaultFieldValues\":{\"old\":null}}],\"GroupTemplates\":[]}"));
        var proposed = original.Fork();
        proposed.SetJsonValue("/SimpleTemplates/0/DefaultFieldValues", Json("{\"new\":null}"));
        var changes = TemplateChangeReview.Compare(original, proposed);
        Assert.Contains(changes, change => change.Action == "Added" && change.After == "null" && change.Before == "(absent)");
        Assert.Contains(changes, change => change.Action == "Removed" && change.Before == "null" && change.After == "(absent)");
        Assert.Empty(TemplateChangeReview.Compare(original, original.Fork()));
    }

    [Fact]
    public void NotApplicableUsesDomainDescriptionsRatherThanAssumingZeroMeansNotApplicable()
    {
        var schema = Domain("connection", "Connection", (0, "Not Applicable"), (1, "Active"));
        var row = new TemplateAttributeRow("connection", Json("0"), schema);
        Assert.True(row.IsNotApplicable);
        Assert.False(row.HasChanges);
        row.SelectedChoice = row.Choices.Single(choice => choice.Description == "Active");
        Assert.False(row.IsNotApplicable);
        Assert.True(new TemplateAttributeRow("text", Json("\" Not Applicable \"")).IsNotApplicable);
        Assert.False(new TemplateAttributeRow("number", Json("0")).IsNotApplicable);
        Assert.False(new TemplateAttributeRow("number", Json("0"), Domain("number", "Number", (0, "Unknown"))).IsNotApplicable);
        Assert.False(new TemplateAttributeRow("text", Json("\"Not Applicable\""), Domain("text", "Text", (1, "Active")), strictDomain: true).IsNotApplicable);
    }

    [Fact]
    public void LegacyDomainValuesAreRetainedUntilEditedAndFlaggedAfterASubtypeChange()
    {
        var schema = Domain("ASSETTYPE", "Asset type", (1, "Current type"));
        var existing = new TemplateAttributeRow("ASSETTYPE", Json("\"Retired type\""), schema);
        Assert.True(existing.SelectedChoice.IsLegacy);
        Assert.False(existing.HasError);
        Assert.Equal("Retired type", existing.ReadValue().GetString());
        var changedSubtype = new TemplateAttributeRow("ASSETTYPE", Json("\"Retired type\""), schema, strictDomain: true);
        Assert.True(changedSubtype.HasError);
        Assert.Throws<FormatException>(() => changedSubtype.ReadValue());
    }

    [Fact]
    public void NullAndEmptyDomainCodesAreDistinct()
    {
        var schema = new TemplateFieldSchema { Name = "code", IsNullable = true, Choices = new() { new(Json("\"\""), "Empty code") } };
        var row = new TemplateAttributeRow("code", Json("\"\""), schema);
        Assert.Equal("Empty code", row.SelectedChoice.Description);
        row.SelectedChoice = row.Choices.Single(choice => choice.Code.ValueKind == JsonValueKind.Null);
        Assert.Equal(JsonValueKind.Null, row.ReadValue().ValueKind);
    }

    [Theory]
    [InlineData("SmallInteger", "40000")]
    [InlineData("Integer", "1.25")]
    [InlineData("Double", "NaN")]
    public void SchemaValidationRejectsInvalidNumericValues(string type, string input)
    {
        var row = new TemplateAttributeRow("number", Json("1"), new TemplateFieldSchema { Name = "number", Alias = "Numeric field", DataType = type });
        row.Value = input;
        Assert.True(row.HasError);
        Assert.Throws<FormatException>(() => row.ReadValue());
    }

    [Fact]
    public void RangeLengthAndReadOnlyRulesAreRespected()
    {
        var range = new TemplateAttributeRow("height", Json("2"), new TemplateFieldSchema { Name = "height", DataType = "Double", Minimum = 1, Maximum = 5 });
        range.Value = "6";
        Assert.True(range.HasError);
        var text = new TemplateAttributeRow("name", Json("\"ok\""), new TemplateFieldSchema { Name = "name", DataType = "String", Length = 4 });
        text.Value = "too long";
        Assert.True(text.HasError);
        var readOnly = new TemplateAttributeRow("id", Json("1"), new TemplateFieldSchema { Name = "id", IsEditable = false });
        Assert.False(readOnly.CanEdit);
        readOnly.Value = "2";
        Assert.Throws<FormatException>(() => readOnly.ReadValue());
    }

    [Fact]
    public void NullableNumericDefaultsCanBeEditedWithoutChangingUntouchedNulls()
    {
        var row = new TemplateAttributeRow("depth", Json("null"), new TemplateFieldSchema { Name = "depth", DataType = "Double", IsNullable = true });
        Assert.False(row.HasChanges);
        Assert.Equal(JsonValueKind.Null, row.ReadValue().ValueKind);
        row.Value = "1.5";
        Assert.Equal(1.5, row.ReadValue().GetDouble());
    }

    [Fact]
    public void NullDefaultsRemainEditableWithoutAMapSchema()
    {
        var row = new TemplateAttributeRow("optional", Json("null"));
        row.Value = "new default";
        Assert.Equal("new default", row.ReadValue().GetString());
    }

    [Fact]
    public void EmptyCodedDomainsDoNotBecomeUnrestrictedTextFields()
    {
        var schema = new TemplateFieldSchema { Name = "code", IsCodedDomain = true };
        var row = new TemplateAttributeRow("code", Json("\"legacy\""), schema);
        Assert.True(row.HasDomain);
        Assert.True(row.SelectedChoice.IsLegacy);
        Assert.NotEmpty(schema.Validate(Json("\"invented\"")));
    }

    [Fact]
    public void ChangingAssetGroupReloadsDomainsAndUpdatesTheTargetSubtypeLayer()
    {
        var document = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes("{\"SimpleTemplates\":[{\"Name\":\"Device\",\"GroupLayer\":\"ElectricDevice\",\"SubtypeLayer\":\"Old group\",\"DefaultFieldValues\":{\"ASSETGROUP\":\"Old group\",\"ASSETTYPE\":\"Old type\"}}],\"GroupTemplates\":[]}"));
        var session = new TemplateEditSession(document, new DisplayTemplate { Name = "Device" });
        var part = session.Draft.Parts[0];
        var groups = new TemplateFieldSchema { Name = "ASSETGROUP", Alias = "Asset group", IsSubtype = true, Choices = new() { new(Json("1"), "Old group"), new(Json("2"), "New group") } };
        part.ApplyFieldSchemas(Schemas(groups, Domain("ASSETTYPE", "Asset type", (10, "Old type"))));
        var groupRow = part.AttributeRows.Single(row => row.Field == "ASSETGROUP");
        groupRow.SelectedChoice = groupRow.Choices.Single(choice => choice.Description == "New group");
        part.CommitAttributeEdits(validateSchema: false);
        Assert.True(part.RequiresSubtypeRefresh);
        part.ApplyFieldSchemas(Schemas(groups, Domain("ASSETTYPE", "Asset type", (20, "New type"))));
        Assert.False(part.RequiresSubtypeRefresh);
        Assert.Throws<FormatException>(() => session.Apply());
        var typeRow = part.AttributeRows.Single(row => row.Field == "ASSETTYPE");
        typeRow.SelectedChoice = typeRow.Choices.Single(choice => choice.Description == "New type");
        var edited = session.Apply().ReadConfig().SimpleTemplates[0];
        Assert.Equal("New group", edited.SubtypeLayer);
        Assert.Equal("New type", ((JsonElement)edited.DefaultFieldValues["ASSETTYPE"]).GetString());
        Assert.False(document.HasChanges);
    }

    [Fact]
    public void TemplateTypeChoicesAreDistinctAndAllowANewType()
    {
        var model = new TemplateCompositionViewModel(new TemplateCapture()) { Category = "Custom" };
        model.SetTemplateTypes(new[] { "Pole", "Switch", "pole", "", " Transformer " });
        Assert.Equal(new[] { "Custom", "Pole", "Switch", "Transformer" }, model.TemplateTypes);
        model.Category = "New template type";
        Assert.Equal("New template type", model.Category);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.25)]
    public void WindowFitsTheMonitorAtDifferentDisplayScales(double scale)
    {
        double width = 1920 / scale, height = 1040 / scale;
        var bounds = TemplateEditorLayout.Fit(0, 0, width, height, 1060, 760);
        Assert.True(bounds.Left >= 0 && bounds.Top >= 0);
        Assert.True(bounds.Left + bounds.Width <= width);
        Assert.True(bounds.Top + bounds.Height <= height);
        Assert.True(bounds.Height <= bounds.MaxHeight);
    }

    [Fact]
    public void WindowRecoversOffscreenPositionsOnANegativeCoordinateMonitor()
    {
        var bounds = TemplateEditorLayout.Fit(-1280, -300, 1280, 720, 1060, 880, 9000, -9000);
        Assert.InRange(bounds.Left, -1280, -bounds.Width);
        Assert.True(bounds.Top >= -300);
        Assert.True(bounds.Top + bounds.Height <= 420);
    }

    private static JsonElement Json(string value) { using var parsed = JsonDocument.Parse(value); return parsed.RootElement.Clone(); }
    private static TemplateFieldSchema Domain(string name, string alias, params (int Code, string Description)[] values) => new()
    {
        Name = name, Alias = alias, DataType = "Integer", Choices = values.Select(value => new TemplateDomainChoice(JsonSerializer.SerializeToElement(value.Code), value.Description)).ToList()
    };
    private static IReadOnlyDictionary<string, TemplateFieldSchema> Schemas(params TemplateFieldSchema[] values) => values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
}
