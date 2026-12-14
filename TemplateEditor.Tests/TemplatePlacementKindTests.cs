using TemplateEditor;
using Xunit;

namespace TemplateEditor.Tests;

public class TemplatePlacementKindTests
{
    [Theory]
    [InlineData("ElectricDevice", TemplatePlacementKind.Point)]
    [InlineData("ElectricJunction", TemplatePlacementKind.Point)]
    [InlineData("StructureJunction", TemplatePlacementKind.Point)]
    [InlineData("ElectricLine", TemplatePlacementKind.Line)]
    [InlineData("StructureLine", TemplatePlacementKind.Line)]
    [InlineData("StructureBoundary", TemplatePlacementKind.Polygon)]
    [InlineData("ElectricJunctionObject", TemplatePlacementKind.Table)]
    [InlineData("ElectricEdgeObject", TemplatePlacementKind.Table)]
    [InlineData("Custom", TemplatePlacementKind.Unknown)]
    public void DatasetClassificationAndIconsAreDeterministic(string dataset, TemplatePlacementKind expected)
    {
        var kind = TemplatePlacementKinds.ForDefinition(new SimpleTemplate { GroupLayer=dataset });
        Assert.Equal(expected, kind); Assert.NotEmpty(TemplatePlacementKinds.IconKey(kind, false));
    }
    [Fact]
    public void GroupClassificationUsesEveryPartAndDoesNotAssumeUnknownGeometry()
    {
        var point = new SimpleTemplate { GroupLayer="ElectricDevice" };
        Assert.Equal(TemplatePlacementKind.Line, TemplatePlacementKinds.ForReference(new() { SketchType="LINE" }, point));
        Assert.Equal(TemplatePlacementKind.Polygon, TemplatePlacementKinds.ForReference(new() { Polygon=new() }, point));
        Assert.Equal(TemplatePlacementKind.Point, TemplatePlacementKinds.Combine(new[] { TemplatePlacementKind.Point, TemplatePlacementKind.Point }));
        Assert.Equal(TemplatePlacementKind.Mixed, TemplatePlacementKinds.Combine(new[] { TemplatePlacementKind.Line, TemplatePlacementKind.Polygon, TemplatePlacementKind.Point }));
        Assert.Equal(TemplatePlacementKind.Mixed, TemplatePlacementKinds.Combine(new[] { TemplatePlacementKind.Table, TemplatePlacementKind.Point }));
        Assert.Equal(TemplatePlacementKind.Unknown, TemplatePlacementKinds.Combine(new[] { TemplatePlacementKind.Unknown, TemplatePlacementKind.Point }));
        Assert.Equal(TemplatePlacementKind.Table, TemplatePlacementKinds.ForReference(new() { Location=new() { 1, 2 } }, new() { GroupLayer="ElectricEdgeObject" }));
    }
    [Theory]
    [InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)][InlineData(5)][InlineData(6)][InlineData(7)]
    [InlineData(8)][InlineData(9)][InlineData(10)][InlineData(11)][InlineData(12)][InlineData(13)][InlineData(14)][InlineData(15)]
    public void EverySpatialAndRecordCombinationHasDistinctContentsAndCaption(int mask)
    {
        var kinds = new List<TemplatePlacementKind>();
        if ((mask & 1) != 0) kinds.Add(TemplatePlacementKind.Point);
        if ((mask & 2) != 0) kinds.Add(TemplatePlacementKind.Line);
        if ((mask & 4) != 0) kinds.Add(TemplatePlacementKind.Polygon);
        if ((mask & 8) != 0) kinds.Add(TemplatePlacementKind.Table);
        var display = new DisplayTemplate { ChildTemplates = kinds.Select(kind => new DisplayTemplateChild { PlacementKind=kind }).ToList() };
        Assert.Equal((TemplatePlacementContents)mask,display.PlacementContents);
        Assert.Equal((mask & 8) != 0,display.PlacementCaption.Contains("table records"));
        Assert.Equal((mask & 1) != 0,display.PlacementCaption.Contains("Points"));
    }
    [Fact]
    public void UnavailableTypesDoNotEraseKnownGeometryOrRecordMembership()
    {
        var contents = TemplatePlacementKinds.CombineContents(new[]{TemplatePlacementKind.Point,TemplatePlacementKind.Table,TemplatePlacementKind.Unknown});
        Assert.Equal(TemplatePlacementContents.Points|TemplatePlacementContents.Records|TemplatePlacementContents.Unknown,contents);
        Assert.Contains("unavailable type",TemplatePlacementKinds.ContentsCaption(contents));
    }

    [Fact]
    public void ArchivedAndActiveParentsWithTheSameNameRemainIndependent()
    {
        var current = new DisplayTemplate { Name="G", LibraryTemplateId="current" };
        var retired = new DisplayTemplate { Name="G", LibraryTemplateId="retired", LibraryStatus="Retired" };
        var child = new DisplayTemplate { Name="part", IsGroupChild=true, ParentTemplateName="G", ParentLibraryTemplateId="retired", LibraryStatus="Retired" };
        Assert.True(child.IsChildOf(retired)); Assert.False(child.IsChildOf(current)); Assert.False(child.CanPlace);
        child.LibraryStatus="Active"; Assert.False(child.IsChildOf(current));
        child.ParentLibraryTemplateId="current"; Assert.True(child.IsChildOf(current));
        child.ParentLibraryTemplateId=null; Assert.True(child.IsChildOf(current));
    }

}
