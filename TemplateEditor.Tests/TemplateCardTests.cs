using TemplateEditor;
using Xunit;

namespace TemplateEditor.Tests;

public class TemplateCardTests
{
    private static TemplateBrowseNode Card(DisplayTemplate template, DisplayTemplate? parent = null) =>
        new(template.DisplayName, template.UniqueKey, template, false, false, null, parent);

    [Theory]
    [InlineData("SS23725 | SJO | Framing | Framing", "SS23725", "Framing · SJO")]
    [InlineData("C6751050 | FO | Fiber Optic", "C6751050", "Fiber Optic · FO")]
    [InlineData("UG Size Change | EJ", "UG Size Change", "EJ")]
    [InlineData("Custom template", "Custom template", "")]
    public void StandaloneCardsKeepTheIdAndShowDistinctLabels(string name, string title, string metadata)
    {
        var template = new DisplayTemplate { Name = name };
        var node = Card(template);
        Assert.Equal(title, node.Title);
        Assert.Equal(metadata, node.MetadataText);
        Assert.Equal(name, template.UniqueKey);
        Assert.DoesNotContain("|", node.Details);
    }

    [Fact]
    public void ChildShowsEquipmentAndOnlyDifferencesFromItsParent()
    {
        var parent = new DisplayTemplate { Name = "SS13152", Description = "Three phase transformer", LibraryStatus = "Working" };
        var part = new DisplayTemplate { Name = "SS13152 | ED | UG Elbow | Non-Load Break Elbow BAY 2", FeatureId = 4,
            Description = parent.Description, ParentTemplateName = parent.Name, IsGroupChild = true, LibraryStatus = "Active" };
        var node = Card(part, parent);
        Assert.Equal("4. Non-Load Break Elbow BAY 2", node.Title);
        Assert.Equal("UG Elbow · ED", node.MetadataText);
        Assert.False(node.HasDescription);
        Assert.Null(node.PublicationBadge);
        Assert.Equal("Published", node.LibraryBadge);
        Assert.Contains(parent.Description, node.Details);

        part.IsFlatListItem = true;
        var recent = Card(part);
        Assert.Equal("SS13152 · UG Elbow · ED", recent.MetadataText);
        Assert.Equal("Active", recent.PublicationBadge);
        Assert.True(recent.HasDescription);
    }

    [Fact]
    public void ContainmentNestsRepeatedNamesAndKeepsConnectivityAtTheGroupLevel()
    {
        var group = new DisplayTemplate { Name = "SS25551", ChildTemplates = new()
        {
            new() { FeatureId = 1, Name = "SS25551 | ED | Switch" },
            new() { FeatureId = 2, Name = "Switch Unit" },
            new() { FeatureId = 3, Name = "Switch Unit" },
            new() { FeatureId = 4, Name = "Switch Unit" },
            new() { FeatureId = 5, Name = "Connector" }
        }};
        DisplayTemplateChild.SetContainment(group.ChildTemplates, new[]
        {
            Link(1, 4), Link(1, 2), Link(1, 3), Link(1, 2), Link(1, 5, "JunctionJunctionConnectivity")
        });
        var roots = TemplateBrowseNode.BuildParts(group, null, (_, auto) => auto, "SS25551|3|Switch Unit", null);
        Assert.Equal(new[] { "1. Switch", "5. Connector" }, roots.Select(node => node.Title));
        Assert.Equal("ED · Contains 3", roots[0].MetadataText);
        Assert.False(roots[1].HasMetadata);
        Assert.False(roots[0].IsExpanded);
        Assert.False(roots[0].Template.HasChildTemplates);
        Assert.Equal(new[] { "2. Switch Unit", "3. Switch Unit", "4. Switch Unit" }, roots[0].Children.Select(node => node.Title));
        Assert.True(roots[0].Children[1].IsSelected);
    }

    [Fact]
    public void SearchKeepsAndExpandsTheAncestorsOfAContainedMatch()
    {
        var group = new DisplayTemplate { Name = "Cubicle", ChildTemplates = new()
        {
            new() { FeatureId = 8, Name = "Container" },
            new() { FeatureId = 1, Name = "Switch", Status = "Obsolete" },
            new() { FeatureId = 2, Name = "Switch Unit" },
            new() { FeatureId = 3, Name = "Control Unit" },
            new() { FeatureId = 5, Name = "Connector" }
        }};
        DisplayTemplateChild.SetContainment(group.ChildTemplates, new[] { Link(8, 1), Link(8, 5), Link(1, 2), Link(1, 3) });
        var roots = TemplateBrowseNode.BuildParts(group, part => part.Name == "Switch Unit", (_, auto) => auto, null, null);
        var container = Assert.Single(roots);
        Assert.Equal("8. Container", container.Title);
        Assert.True(container.IsExpanded);
        var device = Assert.Single(container.Children);
        Assert.Equal("1. Switch", device.Title);
        Assert.Equal("Contains 2", device.MetadataText);
        Assert.True(device.IsExpanded);
        var unit = Assert.Single(device.Children);
        Assert.Equal("2. Switch Unit", unit.Title);
        Assert.Equal("Active", unit.PublicationBadge);
        Assert.False(unit.IsExpanded);
    }

    [Fact]
    public void AmbiguousAndCyclicContainmentStillShowsEveryPartOnce()
    {
        var group = new DisplayTemplate { Name = "Example", ChildTemplates = Enumerable.Range(1, 6)
            .Select(id => new DisplayTemplateChild { FeatureId = id, Name = "Part" }).ToList() };
        DisplayTemplateChild.SetContainment(group.ChildTemplates, new[]
        {
            Link(1, 2), Link(2, 1), Link(1, 3), Link(4, 3), Link(5, 5), Link(99, 6), Link(4, 6)
        });
        var roots = TemplateBrowseNode.BuildParts(group, null, (_, auto) => auto, null, null);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, roots.Select(node => node.Template.FeatureId));
        Assert.Equal(6, Assert.Single(roots[3].Children).Template.FeatureId);
    }

    private static AssociationObject Link(int from, int to, string type = "Containment") =>
        new() { Type = type, FromFeatureId = from, ToFeatureId = to };
}
