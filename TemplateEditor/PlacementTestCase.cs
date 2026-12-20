using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TemplateEditor;

internal sealed record PlacementTestCase(string Name, SimpleTemplate Simple, GroupTemplate Group,
	IReadOnlyDictionary<SimpleTemplateReference, SimpleTemplate> Definitions)
{
	internal IEnumerable<SimpleTemplate> Targets => Group == null ? new[] { Simple }
		: (Group.SimpleTemplates ?? new()).Select(part => part == null ? null : Definitions.GetValueOrDefault(part));

	internal static bool IsInWorkspace(string target, string workspace)
	{
		string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
		string actual = Path.GetFullPath(target);
		return string.Equals(actual, root, StringComparison.OrdinalIgnoreCase) ||
			actual.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}

	internal static IReadOnlyList<PlacementTestCase> FromConfig(TemplateConfig config)
	{
		var definitions = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		var used = definitions.Values.ToHashSet();
		return config.GroupTemplates.Where(group => !string.IsNullOrWhiteSpace(group?.Name))
			.Select(group => new PlacementTestCase(group.Name, null, group, definitions))
			.Concat(config.SimpleTemplates.Where(simple => !string.IsNullOrWhiteSpace(simple?.Name) && !used.Contains(simple))
				.Select(simple => new PlacementTestCase(simple.Name, simple, null, definitions)))
			.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
	}
}
