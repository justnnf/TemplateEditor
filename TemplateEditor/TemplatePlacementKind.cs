using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

public enum TemplatePlacementKind { Unknown, Point, Line, Polygon, Table, Mixed }

[Flags]
public enum TemplatePlacementContents { None = 0, Points = 1, Lines = 2, Polygons = 4, Records = 8, Unknown = 16 }

internal static class TemplatePlacementKinds
{
    public static TemplatePlacementContents Contents(TemplatePlacementKind kind) => kind switch
    {
        TemplatePlacementKind.Point => TemplatePlacementContents.Points,
        TemplatePlacementKind.Line => TemplatePlacementContents.Lines,
        TemplatePlacementKind.Polygon => TemplatePlacementContents.Polygons,
        TemplatePlacementKind.Table => TemplatePlacementContents.Records,
        _ => TemplatePlacementContents.Unknown
    };
    public static TemplatePlacementContents CombineContents(IEnumerable<TemplatePlacementKind> kinds) => kinds.Aggregate(TemplatePlacementContents.None, (mask, kind) => mask | Contents(kind));
    public static string ContentsCaption(TemplatePlacementContents mask)
    {
        var names = new List<string>();
        if (mask.HasFlag(TemplatePlacementContents.Points)) names.Add("Points");
        if (mask.HasFlag(TemplatePlacementContents.Lines)) names.Add("lines");
        if (mask.HasFlag(TemplatePlacementContents.Polygons)) names.Add("polygons");
        if (mask.HasFlag(TemplatePlacementContents.Records)) names.Add("table records");
        if (mask.HasFlag(TemplatePlacementContents.Unknown)) names.Add("unavailable type");
        return names.Count == 0 ? "Placement type unavailable" : string.Join(" + ", names);
    }
    public static TemplatePlacementKind ForDefinition(SimpleTemplate definition)
    {
        if (definition == null) return TemplatePlacementKind.Unknown;
        // These are the configured utility-network datasets used by placement.
        // Custom datasets are resolved from the active map before choosing an icon.
        string dataset = definition.GroupLayer?.Trim().ToUpperInvariant();
        if (dataset is "ELECTRICJUNCTIONOBJECT" or "ELECTRICEDGEOBJECT" or "STRUCTUREJUNCTIONOBJECT" or "STRUCTUREEDGEOBJECT") return TemplatePlacementKind.Table;
        if (definition.Geometry?.Count > 0) return TemplatePlacementKind.Polygon;
        return dataset switch
        {
            "ELECTRICDEVICE" or "ELECTRICJUNCTION" or "STRUCTUREJUNCTION" => TemplatePlacementKind.Point,
            "ELECTRICLINE" or "STRUCTURELINE" => TemplatePlacementKind.Line,
            "STRUCTUREBOUNDARY" => TemplatePlacementKind.Polygon,
            _ => TemplatePlacementKind.Unknown
        };
    }
    public static TemplatePlacementKind ForReference(SimpleTemplateReference reference, SimpleTemplate definition, Func<SimpleTemplate, TemplatePlacementKind> classify = null)
    {
        if (reference == null) return TemplatePlacementKind.Unknown;
        var kind = (classify ?? ForDefinition)(definition);
        if (kind == TemplatePlacementKind.Table) return kind;
        if (reference.SketchType != null) return reference.SketchType.Trim().ToUpperInvariant() switch
        {
            "LINE" => TemplatePlacementKind.Line,
            "POLYGON" => TemplatePlacementKind.Polygon,
            _ => TemplatePlacementKind.Point
        };
        if (reference.Polygon != null) return TemplatePlacementKind.Polygon;
        if (reference.Line != null) return TemplatePlacementKind.Line;
        if (reference.Location != null) return TemplatePlacementKind.Point;
        return kind;
    }
    public static TemplatePlacementKind Combine(IEnumerable<TemplatePlacementKind> kinds)
    {
        var distinct = kinds.Distinct().ToArray();
        if (distinct.Length == 0 || distinct.Contains(TemplatePlacementKind.Unknown)) return TemplatePlacementKind.Unknown;
        return distinct.Length == 1 ? distinct[0] : TemplatePlacementKind.Mixed;
    }
    public static string Caption(TemplatePlacementKind kind) => kind switch
    {
        TemplatePlacementKind.Point => "Point placement",
        TemplatePlacementKind.Line => "Line placement",
        TemplatePlacementKind.Polygon => "Polygon placement",
        TemplatePlacementKind.Table => "Table record",
        TemplatePlacementKind.Mixed => "Complex group (multiple geometry or record types)",
        _ => "Placement type unavailable"
    };
    public static string IconKey(TemplatePlacementKind kind, bool group) => kind switch
    {
        TemplatePlacementKind.Point => "GeodatabaseFeatureClassPoint16",
        TemplatePlacementKind.Line => "GeodatabaseFeatureClassLine16",
        TemplatePlacementKind.Polygon => "GeodatabaseFeatureClassPolygon16",
        TemplatePlacementKind.Table => "GeodatabaseTable16",
        TemplatePlacementKind.Mixed => "EditingTemplateNewGroup16",
        _ => group ? "EditingTemplateNewGroup16" : "EditingOrganizeTemplates16"
    };
}
