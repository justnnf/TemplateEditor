using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace TemplateEditor;

internal static class UtilityNetworkLayerNames
{
	private static readonly string[] DatasetNames =
	{
		"ElectricAssembly", "ElectricDevice", "ElectricJunction", "ElectricLine",
		"ElectricJunctionObject", "ElectricEdgeObject", "StructureBoundary",
		"StructureJunction", "StructureLine", "StructureJunctionObject", "StructureEdgeObject"
	};
	private static readonly Regex ServiceLayerPrefix = new(@"^L[0-9]+[ _-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	internal static string Unqualified(string name) => name?.Split('.', '\\', '/').Last();

	internal static string Canonical(string layerName)
	{
		if (string.IsNullOrWhiteSpace(layerName)) return layerName;
		string withoutPrefix = ServiceLayerPrefix.Replace(layerName, "");
		return DatasetNames.FirstOrDefault(name => string.Equals(name, withoutPrefix, StringComparison.OrdinalIgnoreCase)) ?? layerName;
	}

	internal static bool HasServicePrefix(string name) => name != null && ServiceLayerPrefix.IsMatch(name) &&
		!string.Equals(name, Canonical(name), StringComparison.OrdinalIgnoreCase);
}
