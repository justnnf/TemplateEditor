using System.Text.Json;
using TemplateEditor;
using Xunit;

namespace TemplateEditor.Tests;
public class TemplatePublicationStatusTests
{
    [Theory]
    [InlineData(null,"Active")][InlineData("","Active")][InlineData(" active ","Active")][InlineData("OBSOLETE","Obsolete")]
    public void OlderConfigsAndCaseVariationsHavePredictableFlags(string? raw,string expected)
    {
        var simple=JsonSerializer.Deserialize<SimpleTemplate>("{\"Name\":\"Legacy\",\"TemplateType\":\"Point\"}")!;
        Assert.Equal("Active",simple.Status);Assert.Equal(expected,new DisplayTemplate{Status=raw}.PublicationStatus);
        Assert.Equal(expected,new DisplayTemplateChild{Status=raw}.PublicationStatus);
    }
    [Fact]
    public void AvailabilityIsIndependentFromWorkingStateAndObsoleteRemainsPlaceable()
    {
        var display=new DisplayTemplate{Status="Obsolete",LibraryStatus="Active"};
        Assert.Equal("Obsolete",display.PublicationStatus);Assert.Equal("Published",display.LibraryStateCaption);Assert.True(display.CanPlace);
        display.LibraryStatus="Working";Assert.Equal("Obsolete",display.PublicationStatus);Assert.True(display.CanPlace);
        display.LibraryStatus="Retired";Assert.False(display.CanPlace);
        display.Status="custom";Assert.Equal("Unknown",display.PublicationStatus);Assert.Contains("custom",display.PublicationStatusDetail);
    }
    [Fact]
    public void FlagsAreSiblingsOfTemplateTypeAndAreNotDefaultAttributes()
    {
        var json=JsonSerializer.SerializeToElement(new SimpleTemplate{Name="A",TemplateType="Point",Status="Obsolete",DefaultFieldValues=new(){["n"]=1}});
        Assert.Equal("Obsolete",json.GetProperty("Status").GetString());Assert.Equal("Point",json.GetProperty("TemplateType").GetString());Assert.False(json.GetProperty("DefaultFieldValues").TryGetProperty("Status",out _));
        Assert.Equal("Obsolete",JsonSerializer.SerializeToElement(new GroupTemplate{Status="Obsolete"}).GetProperty("Status").GetString());
    }
    [Fact]
    public void VisibilityPreferencePersistsAndSettingsEditsStayDetachedUntilApplied()
    {
        var original=JsonSerializer.Deserialize<TemplateEditorSettings>("{}")!;Assert.Equal("All statuses",original.TemplateStatusFilter);
        var edited=original.Clone();edited.TemplateStatusFilter="Obsolete";Assert.Equal("All statuses",original.TemplateStatusFilter);
        var saved=JsonSerializer.Deserialize<TemplateEditorSettings>(JsonSerializer.Serialize(edited))!;saved.Normalize();Assert.Equal("Obsolete",saved.TemplateStatusFilter);
        saved.TemplateStatusFilter=" active ";saved.Normalize();Assert.Equal("Active",saved.TemplateStatusFilter);
        saved.TemplateStatusFilter="invalid";saved.Normalize();Assert.Equal("All statuses",saved.TemplateStatusFilter);
    }

}
