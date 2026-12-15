using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

internal sealed record TemplateSearchFilters(string Status = "Use settings", string Kind = "Any kind",
    string Placement = "Any placement", string LibraryState = "All states", string Category = null)
{
    public static TemplateSearchFilters Default { get; } = new();
    public string EffectiveStatus(string defaultStatus) => Status == Default.Status ? defaultStatus : Status;

    public int ActiveCount(string defaultStatus) => (EffectiveStatus(defaultStatus) != "All statuses" ? 1 : 0) +
        (Kind != Default.Kind ? 1 : 0) + (Placement != Default.Placement ? 1 : 0) + (LibraryState != Default.LibraryState ? 1 : 0) + (Category != null ? 1 : 0);

    public bool Matches(DisplayTemplate template, string defaultStatus)
    {
        string status = EffectiveStatus(defaultStatus);
        if (status != "All statuses" && template.PublicationStatus != status) return false;
        if (LibraryState != Default.LibraryState && template.LibraryStateCaption != LibraryState) return false;
        if (Category != null)
        {
            string path = string.Join("|", CategorySegments(template.TemplateType));
            if (!string.Equals(path, Category, StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith(Category + "|", StringComparison.OrdinalIgnoreCase)) return false;
        }

        if (Kind == "Groups" && !template.HasChildTemplates) return false;
        if (Kind == "Standalone" && (template.IsGroupChild || template.HasChildTemplates)) return false;

        if (Placement == "Mixed geometry")
        {
            const TemplatePlacementContents spatial = TemplatePlacementContents.Points | TemplatePlacementContents.Lines | TemplatePlacementContents.Polygons;
            var contents = (int)(template.PlacementContents & spatial);
            return (contents & (contents - 1)) != 0;
        }

        var requested = Placement switch
        {
            "Points" => TemplatePlacementContents.Points,
            "Lines" => TemplatePlacementContents.Lines,
            "Polygons" => TemplatePlacementContents.Polygons,
            "Table records" => TemplatePlacementContents.Records,
            _ => TemplatePlacementContents.None
        };
        return requested == TemplatePlacementContents.None || (template.PlacementContents & requested) != 0;
    }

    internal static IEnumerable<string> CategoryOptions(IEnumerable<DisplayTemplate> templates) => templates
        .SelectMany(template =>
        {
            string[] segments = CategorySegments(template.TemplateType);
            return Enumerable.Range(1, segments.Length).Select(length => string.Join("|", segments.Take(length)));
        })
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

    internal static string CategoryLabel(string path) => path == null ? "All categories" : string.Join(" · ", CategorySegments(path));

    internal static string[] CategorySegments(string category)
    {
        var segments = category?.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return segments?.Length > 0 ? segments : new[] { "Other" };
    }
}
