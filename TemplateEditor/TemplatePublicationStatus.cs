using System;

namespace TemplateEditor;

/// <summary>Published availability flag, independent of SQLite lifecycle state.</summary>
internal static class TemplatePublicationStatus
{
    public static string Normalize(string value) => string.IsNullOrWhiteSpace(value) ? "Active" : value.Trim().Equals("Active", StringComparison.OrdinalIgnoreCase) ? "Active" : value.Trim().Equals("Obsolete", StringComparison.OrdinalIgnoreCase) ? "Obsolete" : value.Trim();
    public static string RequireKnown(string value) => Normalize(value) is "Active" or "Obsolete" ? Normalize(value) : throw new ArgumentException("Choose Active or Obsolete for the template status.");
    public static string[] Choices(string value) => Normalize(value) is "Active" or "Obsolete" ? new[] { "Active", "Obsolete" } : new[] { "Active", "Obsolete", Normalize(value) };
    public static string Caption(string value) => Normalize(value) is "Active" or "Obsolete" ? Normalize(value) : "Unknown";
    public static string Detail(string value) => Normalize(value) switch
    {
        "Active" => "Active template. Available for placement.",
        "Obsolete" => "Obsolete template. Retained for reference and available for placement.",
        var other => "Unrecognized template Status: " + other + ". The original value is retained."
    };
}
