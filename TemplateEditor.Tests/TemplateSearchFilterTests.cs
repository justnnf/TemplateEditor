using TemplateEditor;
using Xunit;

namespace TemplateEditor.Tests;

public class TemplateSearchFilterTests
{
    [Fact]
    public void CategoryMatchesExactPathsAndDescendantsWithoutMatchingSimilarNames()
    {
        var primary = new DisplayTemplate { TemplateType = " framing | Primary " };
        var secondary = new DisplayTemplate { TemplateType = "Framing | Secondary" };
        var unrelated = new DisplayTemplate { TemplateType = "Framing Equipment" };
        var uncategorized = new DisplayTemplate { TemplateType = " " };
        var parent = new TemplateSearchFilters(Category: "Framing");
        Assert.True(parent.Matches(primary, "All statuses"));
        Assert.True(parent.Matches(secondary, "All statuses"));
        Assert.False(parent.Matches(unrelated, "All statuses"));
        Assert.False((parent with { Category = "Framing|Primary" }).Matches(secondary, "All statuses"));
        Assert.True((parent with { Category = "Other" }).Matches(uncategorized, "All statuses"));
        Assert.Equal(1, parent.ActiveCount("All statuses"));
        Assert.Equal(new[] { "framing", "Framing Equipment", "framing|Primary", "Framing|Secondary", "Other" },
            TemplateSearchFilters.CategoryOptions(new[] { primary, secondary, unrelated, uncategorized }));
    }

    [Fact]
    public void SessionStatusCanOverrideTheSavedDefaultAndCombineWithLibraryState()
    {
        var draft = new DisplayTemplate { Status = "Obsolete", LibraryStatus = "Working" };
        Assert.False(TemplateSearchFilters.Default.Matches(draft, "Active"));
        Assert.True(new TemplateSearchFilters(Status: "All statuses").Matches(draft, "Active"));
        Assert.True(new TemplateSearchFilters(Status: "Obsolete", LibraryState: "Working").Matches(draft, "Active"));
        Assert.False(new TemplateSearchFilters(Status: "Obsolete", LibraryState: "Published").Matches(draft, "Active"));
    }

    [Fact]
    public void GeometryFilterMatchesGroupContentsAndDistinguishesMixedSpatialGeometryFromRecords()
    {
        var group = new DisplayTemplate
        {
            ChildTemplates = new() { new() { PlacementKind = TemplatePlacementKind.Line }, new() { PlacementKind = TemplatePlacementKind.Table } }
        };
        Assert.True(new TemplateSearchFilters(Kind: "Groups", Placement: "Lines").Matches(group, "All statuses"));
        Assert.True(new TemplateSearchFilters(Placement: "Table records").Matches(group, "All statuses"));
        Assert.False(new TemplateSearchFilters(Placement: "Mixed geometry").Matches(group, "All statuses"));
        Assert.False(new TemplateSearchFilters(Kind: "Standalone").Matches(group, "All statuses"));
        group.ChildTemplates.Add(new() { PlacementKind = TemplatePlacementKind.Point });
        Assert.True(new TemplateSearchFilters(Placement: "Mixed geometry").Matches(group, "All statuses"));
    }
}
