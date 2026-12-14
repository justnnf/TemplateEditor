using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor;

internal sealed record ConfigurationHealthFinding(string Severity, string Check, string Message, string Kind = "Library", int Index = -1);

internal static class TemplateStructureHealth
{
    public static IReadOnlyList<ConfigurationHealthFinding> Check(TemplateConfig config)
    {
        var findings = new List<ConfigurationHealthFinding>();
        var simple = config.SimpleTemplates ?? new(); var groups = config.GroupTemplates ?? new();
        void Add(string kind, int index, string check, string message) => findings.Add(new("Error", check, message, kind, index));
        for (int i = 0; i < simple.Count; i++)
        {
            var item = simple[i];
            if (item == null) { Add("Simple", i, "Empty definition", "The simple template is null."); continue; }
            if (string.IsNullOrWhiteSpace(item.Name)) Add("Simple", i, "Missing name", "Enter a simple template name.");
            if (string.IsNullOrWhiteSpace(item.GroupLayer)) Add("Simple", i, "Missing target", "The dataset or group layer is missing.");
        }
        var resolved = TemplateCache.ResolveGroupParts(simple, groups);
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group == null) { Add("Group", i, "Empty definition", "The group template is null."); continue; }
            if (string.IsNullOrWhiteSpace(group.Name)) Add("Group", i, "Missing name", "Enter a group template name.");
            if (groups.Count(item => item != null && string.Equals(item.Name, group.Name, StringComparison.OrdinalIgnoreCase)) > 1)
                Add("Group", i, "Duplicate name", "More than one group uses this name.");
            var parts = group.SimpleTemplates ?? new();
            if (parts.Count == 0) Add("Group", i, "Empty group", "The group contains no parts.");
            if (!parts.Any(part => part?.FeatureId == 1)) Add("Group", i, "Missing origin", "Part ID 1 is required for the placement sketch.");
            foreach (var duplicate in parts.Where(part => part != null).GroupBy(part => part.FeatureId).Where(set => set.Count() > 1))
                Add("Group", i, "Duplicate part ID", "Part ID " + duplicate.Key + " occurs more than once.");
            foreach (var part in parts)
            {
                if (part == null) { Add("Group", i, "Empty part", "The group contains an empty part reference."); continue; }
                if (string.IsNullOrWhiteSpace(part.Name) || !resolved.ContainsKey(part))
                    Add("Group", i, "Unresolved part", "Part " + part.FeatureId + " cannot resolve its simple definition: " + part.Name);
                bool Valid(IEnumerable<IEnumerable<double>> points, int minimum) => points != null && points.Count() >= minimum && points.All(point => point != null && point.Count() == 2 && point.All(double.IsFinite));
                if (part.Location != null && !Valid(new[] { part.Location }, 1) || part.Line != null && !Valid(part.Line, 2) || part.Polygon != null && !Valid(part.Polygon, 3))
                    Add("Group", i, "Invalid coordinates", "Part " + part.FeatureId + " has incomplete or invalid coordinates.");
            }
            foreach (var association in group.Associations ?? new())
            {
                if (association == null || !parts.Any(part => part?.FeatureId == association.FromFeatureId) || !parts.Any(part => part?.FeatureId == association.ToFeatureId))
                    Add("Group", i, "Broken association", "An association references a missing part or is empty.");
                else if (association.Type?.ToUpperInvariant() is not ("CONTAINMENT" or "ATTACHMENT" or "JUNCTIONJUNCTIONCONNECTIVITY" or "JUNCTIONEDGEOBJECTCONNECTIVITYFROMSIDE" or "JUNCTIONEDGEOBJECTCONNECTIVITYTOSIDE" or "JUNCTIONEDGEOBJECTCONNECTIVITYMIDSPAN"))
                    Add("Group", i, "Association type", "Unsupported association type: " + association.Type);
            }
        }
        // Repeated simple names can be legitimate legacy occurrences. The shared resolver
        // determines which references are broken; names alone do not establish ambiguity.
        return findings;
    }
}
