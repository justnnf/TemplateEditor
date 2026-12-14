using System;
using System.Collections.Generic;
using System.Linq;

namespace TemplateEditor.Administration;

internal sealed record LibraryHealthItem(string Severity, string State, string Kind, string Name, string Check, string Message, DisplayTemplate Target);
internal sealed record LibraryHealthReport(IReadOnlyList<LibraryHealthItem> Items, string Coverage)
{
    public string Caption
    {
        get
        {
            int errors = Items.Count(item => item.State != "Resolved" && item.Severity == "Error");
            int warnings = Items.Count(item => item.State != "Resolved" && item.Severity == "Warning");
            return errors + (errors == 1 ? " error | " : " errors | ") + warnings + (warnings == 1 ? " warning | " : " warnings | ")
                + Items.Count(item => item.State == "New") + " new | " + Items.Count(item => item.State == "Resolved") + " resolved";
        }
    }
}

internal static class LibraryHealthReports
{
    private static string Array(string kind) => kind == "Group" ? "GroupTemplates" : "SimpleTemplates";
    private static string Identity(TemplateConfigDocument document, ConfigurationHealthFinding finding)
    {
        if (finding.Index < 0) return "Library";
        string array = Array(finding.Kind);
        return document.WorkingState?.EntryIds.TryGetValue(array, out var ids) == true && finding.Index < ids.Count ? ids[finding.Index] : array + ":" + finding.Index;
    }
    private static string Key(TemplateConfigDocument document, ConfigurationHealthFinding finding) => Identity(document, finding) + "|" + finding.Severity + "|" + finding.Check + "|" + finding.Message;
    private static string Name(TemplateConfig config, ConfigurationHealthFinding finding) => finding.Kind == "Simple" ? config.SimpleTemplates.ElementAtOrDefault(finding.Index)?.Name ?? "(Unnamed definition)" : finding.Kind == "Group" ? config.GroupTemplates.ElementAtOrDefault(finding.Index)?.Name ?? "(Unnamed group)" : "Library";
    public static DisplayTemplate Target(TemplateConfig config, ConfigurationHealthFinding finding)
    {
        if (finding.Index < 0) return null;
        string name = Name(config, finding);
        if (finding.Kind == "Group")
            return config.GroupTemplates.Count(item => string.Equals(item?.Name, name, StringComparison.OrdinalIgnoreCase)) == 1 && !config.SimpleTemplates.Any(item => string.Equals(item?.Name, name, StringComparison.OrdinalIgnoreCase))
                ? new DisplayTemplate { Name = name, ChildTemplates = new() { new() } } : null;
        var definition = config.SimpleTemplates.ElementAtOrDefault(finding.Index);
        if (definition == null || string.IsNullOrWhiteSpace(definition.Name)) return null;
        var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
        foreach (var group in config.GroupTemplates.Where(group => group?.SimpleTemplates != null && config.GroupTemplates.Count(item => string.Equals(item?.Name, group.Name, StringComparison.OrdinalIgnoreCase)) == 1))
            foreach (var part in group.SimpleTemplates)
                if (part != null && resolved.TryGetValue(part, out var candidate) && ReferenceEquals(candidate, definition))
                    return new DisplayTemplate { Name = name, IsGroupChild = true, ParentTemplateName = group.Name, FeatureId = part.FeatureId };
        return config.SimpleTemplates.Count(item => string.Equals(item?.Name, name, StringComparison.OrdinalIgnoreCase)) == 1 && !config.GroupTemplates.Any(item => string.Equals(item?.Name, name, StringComparison.OrdinalIgnoreCase))
            ? new DisplayTemplate { Name = name } : null;
    }
    public static LibraryHealthReport Compare(TemplateConfigDocument current, IReadOnlyList<ConfigurationHealthFinding> findings, TemplateConfigDocument baseline, IReadOnlyList<ConfigurationHealthFinding> previous, string coverage)
    {
        var config = current.ReadConfig(); var oldConfig = baseline?.ReadConfig();
        var before = baseline == null || previous == null ? null : previous.Select(item => Key(baseline, item)).ToHashSet();
        var now = findings.Select(item => Key(current, item)).ToHashSet();
        bool Covered(IReadOnlyList<ConfigurationHealthFinding> results, ConfigurationHealthFinding finding) => !results.Any(item => item.Severity == "Not checked" &&
            (item.Message.StartsWith("Map ", StringComparison.OrdinalIgnoreCase) || item.Message.StartsWith("Could not inspect", StringComparison.OrdinalIgnoreCase) ||
             finding.Check is "Default value / field" or "Geometry compatibility" && item.Message.Contains("Field and geometry checks", StringComparison.OrdinalIgnoreCase) ||
             finding.Check == "Association rule" && item.Message.Contains("association rule", StringComparison.OrdinalIgnoreCase)));
        bool Comparable(ConfigurationHealthFinding item) => before != null && item.Severity != "Not checked" &&
            (item.Severity == "Error" || Covered(findings, item) && Covered(previous, item));
        var rows = findings.Distinct().Select(item => new LibraryHealthItem(item.Severity, !Comparable(item) ? "Not compared" : before.Contains(Key(current, item)) ? "Existing" : "New", item.Kind, Name(config, item), item.Check, item.Message, Target(config, item))).ToList();
        if (before != null)
            rows.AddRange(previous.Distinct().Where(item => Comparable(item) && !now.Contains(Key(baseline, item))).Select(item => new LibraryHealthItem(item.Severity, "Resolved", item.Kind, Name(oldConfig, item), item.Check, item.Message, null)));
        return new(rows.OrderBy(item => item.State == "Resolved").ThenBy(item => item.Severity == "Error" ? 0 : item.Severity == "Warning" ? 1 : 2).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(), coverage);
    }
}
