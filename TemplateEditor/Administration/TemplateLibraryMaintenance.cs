using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record TemplateLibraryEntry(string Kind, int Index, string Name, string Category, string Usage)
{
	public string Status { get; init; } = "Active";
	public string ArrayName => Kind == "Group" ? "GroupTemplates" : "SimpleTemplates";
	public string Pointer => $"/{ArrayName}/{Index}";
}

internal sealed record TemplateMaintenancePlan(TemplateConfigDocument Proposed, IReadOnlyList<TemplateValueChange> Changes, string Explanation);

internal static class TemplateLibraryMaintenance
{
	private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
	private static JsonElement[] Entries(TemplateConfigDocument document, string name)
	{
		byte[] bytes = document.GetUtf8();
		using var parsed = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
		return parsed.RootElement.GetProperty(name).EnumerateArray().Select(item => item.Clone()).ToArray();
	}
	public static IReadOnlyList<TemplateLibraryEntry> Catalog(TemplateConfigDocument document)
	{
		var config = document.ReadConfig();
		var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		var owners = new Dictionary<SimpleTemplate, SortedSet<string>>();
		foreach (var group in config.GroupTemplates.Where(group => group?.SimpleTemplates != null))
			foreach (var part in group.SimpleTemplates)
				if (part != null && resolved.TryGetValue(part, out var definition))
				{
					if (!owners.TryGetValue(definition, out var names)) owners[definition] = names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
					names.Add((group.Name ?? "(Unnamed group)") + " (part " + part.FeatureId + ")");
				}
		var result = new List<TemplateLibraryEntry>();
		for (int index = 0; index < config.SimpleTemplates.Count; index++)
		{
			var definition = config.SimpleTemplates[index]; if (definition == null || string.IsNullOrWhiteSpace(definition.Name)) continue;
			result.Add(new("Simple", index, definition.Name, definition.TemplateType ?? "", owners.TryGetValue(definition, out var groups) ? string.Join(", ", groups) : "Standalone") { Status = TemplatePublicationStatus.Normalize(definition.Status) });
		}
		for (int index = 0; index < config.GroupTemplates.Count; index++)
		{
			var group = config.GroupTemplates[index]; if (group == null || string.IsNullOrWhiteSpace(group.Name)) continue;
			result.Add(new("Group", index, group.Name, group.TemplateType ?? "", $"{group.SimpleTemplates?.Count ?? 0} parts") { Status = TemplatePublicationStatus.Normalize(group.Status) });
		}
		return result;
	}
	public static string[] Categories(TemplateConfigDocument document) => Catalog(document).Select(entry => entry.Category.Trim()).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();

	public static TemplateMaintenancePlan Delete(TemplateConfigDocument document, DisplayTemplate target)
	{
		RequireCurrentWorkingTarget(document, target);
		var removal = TemplateRetirement.Prepare(document, target, "delete");
		var changes = SqliteWorkingLibrary.CompareWorkingCopies(document, removal.Proposed);
		string explanation = $"Delete '{target.Name}' from the working library. The review includes any simple definitions used only by this group. Shared definitions and earlier library revisions are retained.";
		return new(removal.Proposed, changes, explanation);
	}

	public static TemplateMaintenancePlan ReplaceGroup(TemplateConfigDocument document, DisplayTemplate target,
		IReadOnlyList<SimpleTemplate> definitions, GroupTemplate group)
	{
		RequireCurrentWorkingTarget(document, target);
		var removal = TemplateRetirement.Prepare(document, target, "replace");
		if (removal.Record.RemovedGroups.Length != 1 || !string.Equals(group.Name, target.Name, StringComparison.Ordinal))
			throw new ArgumentException("Choose an existing group and retain its name when replacing it.");
		int groupIndex = removal.Record.RemovedGroups[0];
		var originalGroup = Entries(document, "GroupTemplates")[groupIndex];
		var originalDefinitions = document.ReadConfig().SimpleTemplates;
		var reusableIds = removal.Record.RemovedDefinitions.GroupBy(index => originalDefinitions[index].Name, StringComparer.OrdinalIgnoreCase)
			.Where(matches => matches.Count() == 1)
			.ToDictionary(matches => matches.Key, matches => document.WorkingState.EntryIds["SimpleTemplates"][matches.Single()], StringComparer.OrdinalIgnoreCase);
		var proposed = removal.Proposed;
		var survivor = proposed.ReadConfig();
		var reservedNames = new HashSet<string>(survivor.SimpleTemplates.Select(item => item?.Name)
			.Concat(survivor.GroupTemplates.Select(item => item?.Name))
			.Concat(survivor.GroupTemplates.SelectMany(item => item?.SimpleTemplates ?? Enumerable.Empty<SimpleTemplateReference>()).Select(part => part?.Name)),
			StringComparer.OrdinalIgnoreCase) { group.Name };
		var renamedParts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var definition in definitions)
		{
			string name = definition.Name;
			for (int suffix = 2; !reservedNames.Add(name); suffix++) name = definition.Name + " (" + suffix + ")";
			renamedParts.Add(definition.Name, name);
			definition.Name = name;
		}
		foreach (var part in group.SimpleTemplates) part.Name = renamedParts[part.Name];
		proposed.AppendGroup(definitions, group);
		for (int index = 0; index < definitions.Count; index++)
		{
			string name = definitions[index].Name;
			if (renamedParts.TryGetValue(name, out string assigned) && Same(name, assigned) && reusableIds.TryGetValue(name, out string id))
				proposed.WorkingState.EntryIds["SimpleTemplates"][survivor.SimpleTemplates.Count + index] = id;
		}

		var groups = Entries(proposed, "GroupTemplates");
		int last = groups.Length - 1;
		string pointer = "/GroupTemplates/" + last;
		proposed.SetJsonValue(pointer, originalGroup);
		foreach (string property in new[] { "Description", "TemplateType", "Status", "SimpleTemplates", "Associations" })
			if (groups[last].TryGetProperty(property, out var value))
				proposed.SetJsonProperty(pointer, property, value);
		proposed.WorkingState.EntryIds["GroupTemplates"][last] = document.WorkingState.EntryIds["GroupTemplates"][groupIndex];
		var order = Enumerable.Range(0, last).ToList();
		order.Insert(groupIndex, last);
		proposed.ReorderArray("/GroupTemplates", order);
		return new(proposed, SqliteWorkingLibrary.CompareWorkingCopies(document, proposed),
			$"Replace the geometry, defaults, parts and internal associations of '{target.Name}' with this capture. The group retains its history and shared definitions remain available to other groups.");
	}

	internal static void RequireCurrentWorkingTarget(TemplateConfigDocument document, DisplayTemplate target)
	{
		if (!document.IsWorkingLibrary) throw new InvalidOperationException("This action requires a SQLite working library.");
		if (target is not { CanPlace: true, IsGroupChild: false }) throw new ArgumentException("Choose a current top-level template.");
		var entry = ResolveTarget(document, target);
		if (!string.IsNullOrEmpty(target.LibraryTemplateId) && document.WorkingState.EntryIds[entry.ArrayName][entry.Index] != target.LibraryTemplateId)
			throw new InvalidOperationException("The template has changed. Reload Templates and try again.");
	}

	public static TemplateMaintenancePlan AssignCategory(TemplateConfigDocument document, IEnumerable<TemplateLibraryEntry> selected, string category)
	{
		category = category?.Trim(); if (string.IsNullOrEmpty(category)) throw new ArgumentException("Choose an existing category or enter a new one.");
		var entries = selected?.DistinctBy(entry => entry.Pointer).ToArray() ?? Array.Empty<TemplateLibraryEntry>();
		if (entries.Length == 0) throw new ArgumentException("Check at least one library entry.");
		var catalog = Catalog(document).ToDictionary(entry => entry.Pointer);
		var proposed = document.Fork(); var changes = new List<TemplateValueChange>();
		var originals = new Dictionary<string, JsonElement[]> { ["SimpleTemplates"] = Entries(document, "SimpleTemplates"), ["GroupTemplates"] = Entries(document, "GroupTemplates") };
		var replacements = new Dictionary<string, Dictionary<int, JsonElement>> { ["SimpleTemplates"] = new(), ["GroupTemplates"] = new() };
		foreach (var entry in entries)
		{
			if (!catalog.TryGetValue(entry.Pointer, out var actual) || actual != entry) throw new ArgumentException("The selected library entries changed. Reopen category management.");
			if (entry.Category == category) continue;
			// Patch a small detached entry, then splice all selected entries in one pass.
			// This retains every original separator and avoids rebuilding a large file per row.
			string raw = originals[entry.ArrayName][entry.Index].GetRawText();
			var isolated = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes("{\"SimpleTemplates\":[" + (entry.Kind == "Simple" ? raw : "") + "],\"GroupTemplates\":[" + (entry.Kind == "Group" ? raw : "") + "]}"));
			isolated.SetStringProperty("/" + entry.ArrayName + "/0", "TemplateType", category);
			replacements[entry.ArrayName].Add(entry.Index, Entries(isolated, entry.ArrayName)[0]);
			changes.Add(new("Category", $"{entry.Kind} / {entry.Name} [entry {entry.Index + 1}]", entry.Category.Length == 0 ? "(Uncategorized)" : entry.Category, category));
		}
		foreach (var array in replacements) proposed.ReplaceLibraryEntriesAt(array.Key, array.Value);
		return new(proposed, changes, $"Assign category '{category}' to {changes.Count} entries. Only checked definitions/groups change; a group's parts are changed only if they are also checked. Names, defaults, geometry, and associations are retained.");
	}

	public static TemplateMaintenancePlan AssignStatus(TemplateConfigDocument document, IEnumerable<TemplateLibraryEntry> selected, string status)
	{
		if (string.IsNullOrWhiteSpace(status)) throw new ArgumentException("Choose Active or Obsolete.");
		status = TemplatePublicationStatus.RequireKnown(status);
		var entries = selected?.DistinctBy(entry => entry.Pointer).ToArray() ?? Array.Empty<TemplateLibraryEntry>();
		if (entries.Length == 0) throw new ArgumentException("Check at least one library entry.");
		var catalog = Catalog(document).ToDictionary(entry => entry.Pointer);
		foreach (var entry in entries)
			if (!catalog.TryGetValue(entry.Pointer, out var actual) || actual != entry) throw new ArgumentException("The selected library entries changed. Reopen template management.");
		var config = document.ReadConfig(); var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		var selectedGroups = entries.Where(entry => entry.Kind == "Group").Select(entry => config.GroupTemplates[entry.Index]).ToHashSet();
		var definitionIndices = config.SimpleTemplates.Select((definition, index) => (definition, index))
			.Where(item => item.definition != null).ToDictionary(item => item.definition, item => item.index);
		var selectedDefinitions = selectedGroups.SelectMany(group => group.SimpleTemplates ?? new()).Select(reference =>
		{
			if (reference == null || !resolved.TryGetValue(reference, out var definition))
				throw new ArgumentException("A selected group contains an unresolved part. Repair the group before changing its status.");
			return catalog["/SimpleTemplates/" + definitionIndices[definition]];
		});
		var proposed = document.Fork(); var changes = new List<TemplateValueChange>();
		var originals = new Dictionary<string, JsonElement[]> { ["SimpleTemplates"] = Entries(document, "SimpleTemplates"), ["GroupTemplates"] = Entries(document, "GroupTemplates") };
		var replacements = new Dictionary<string, Dictionary<int, JsonElement>> { ["SimpleTemplates"] = new(), ["GroupTemplates"] = new() };
		var changedDefinitions = new HashSet<int>();
		foreach (var entry in entries.Concat(selectedDefinitions).DistinctBy(entry => entry.Pointer))
		{
			if (entry.Status == status) continue;
			string raw = originals[entry.ArrayName][entry.Index].GetRawText();
			var isolated = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes("{\"SimpleTemplates\":[" + (entry.Kind == "Simple" ? raw : "") + "],\"GroupTemplates\":[" + (entry.Kind == "Group" ? raw : "") + "]}"));
			isolated.SetStringProperty("/" + entry.ArrayName + "/0", "Status", status);
			replacements[entry.ArrayName].Add(entry.Index, Entries(isolated, entry.ArrayName)[0]);
			changes.Add(new("Status", $"{entry.Kind} / {entry.Name} [entry {entry.Index + 1}]", entry.Status, status));
			if (entry.Kind == "Simple") changedDefinitions.Add(entry.Index);
		}
		foreach (var array in replacements) proposed.ReplaceLibraryEntriesAt(array.Key, array.Value);
		var definitions = changedDefinitions.Select(index => config.SimpleTemplates[index]).ToHashSet();
		var owners = config.GroupTemplates.Where(group => !selectedGroups.Contains(group) && group?.SimpleTemplates?.Any(reference => reference != null && resolved.TryGetValue(reference, out var definition) && definitions.Contains(definition)) == true).Select(group => group.Name).Distinct().OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
		string impact = owners.Length == 0 ? "" : "\n\nChanged simple definitions are used by these groups (their own Status flags are retained):\n" + string.Join("\n", owners.Take(20)) + (owners.Length > 20 ? $"\nPlus {owners.Length - 20} other groups." : "");
		return new(proposed, changes, $"Set {changes.Count} entries to {status}, including the parts of checked groups. Obsolete templates remain placeable. These changes stay in the working library until explicit publication." + impact);
	}

	public static TemplateLibraryEntry ResolveTarget(TemplateConfigDocument document, DisplayTemplate target)
	{
		if (target == null || target.IsTypeHeader) throw new ArgumentException("Choose a template to duplicate.");
		var catalog = Catalog(document);
		if (target.IsGroupChild)
		{
			var config = document.ReadConfig();
			var groups = config.GroupTemplates.Where(group => Same(group?.Name, target.ParentTemplateName)).ToArray();
			if (groups.Length != 1) throw new ArgumentException("The parent group is missing or ambiguous. Reload the library.");
			var parts = groups[0].SimpleTemplates?.Where(part => part?.FeatureId == target.FeatureId).ToArray();
			var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
			if (parts?.Length != 1 || !resolved.TryGetValue(parts[0], out var definition)) throw new ArgumentException("This group part cannot be resolved uniquely.");
			return catalog.Single(entry => entry.Kind == "Simple" && entry.Index == config.SimpleTemplates.IndexOf(definition));
		}
		var candidates = catalog.Where(entry => Same(entry.Name, target.Name)).ToArray();
		if (candidates.Length != 1) throw new ArgumentException("This name is missing or identifies multiple definitions. Select the exact part through its group, or give the intended definition a unique name.");
		return candidates[0];
	}

	public static TemplateMaintenancePlan Duplicate(TemplateConfigDocument document, TemplateLibraryEntry source, string name, string category)
	{
		if (!Catalog(document).Contains(source)) throw new ArgumentException("The source entry changed. Reopen duplication.");
		name = name?.Trim(); category = category?.Trim();
		if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(category)) throw new ArgumentException("Enter a name and category for the duplicate.");
		var config = document.ReadConfig();
		var reserved = new HashSet<string>(config.SimpleTemplates.Select(item => item?.Name).Concat(config.GroupTemplates.Select(item => item?.Name)).Concat(config.GroupTemplates.SelectMany(group => group?.SimpleTemplates ?? Enumerable.Empty<SimpleTemplateReference>()).Select(part => part?.Name)).Where(value => value != null), StringComparer.OrdinalIgnoreCase);
		if (!reserved.Add(name)) throw new ArgumentException("That name is already used by a template or part reference. Enter a unique name.");
		var simple = Entries(document, "SimpleTemplates"); var groups = Entries(document, "GroupTemplates");
		var selected = new List<int>();
		GroupTemplate group = null; Dictionary<SimpleTemplateReference, SimpleTemplate> resolved = null;
		if (source.Kind == "Group")
		{
			group = config.GroupTemplates[source.Index]; resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
			if (group.SimpleTemplates == null || group.SimpleTemplates.Count == 0 || group.SimpleTemplates.Any(part => part == null || !resolved.ContainsKey(part)) || group.SimpleTemplates.Any(part => part.FeatureId < 1) || group.SimpleTemplates.Select(part => part.FeatureId).Distinct().Count() != group.SimpleTemplates.Count || !group.SimpleTemplates.Any(part => part.FeatureId == 1)) throw new ArgumentException("Resolve the group's missing definitions or invalid part IDs before duplicating it.");
			var ids = group.SimpleTemplates.Select(part => part.FeatureId).ToHashSet();
			if (group.Associations?.Any(association => association == null || !ids.Contains(association.FromFeatureId) || !ids.Contains(association.ToFeatureId)) == true) throw new ArgumentException("The group contains an association with missing parts.");
			selected.AddRange(group.SimpleTemplates.Select(part => config.SimpleTemplates.IndexOf(resolved[part])).Distinct());
		}
		else selected.Add(source.Index);
		string wrapper = "{\"SimpleTemplates\":[" + string.Join(",", selected.Select(index => simple[index].GetRawText())) + "],\"GroupTemplates\":[" + (group == null ? "" : groups[source.Index].GetRawText()) + "]}";
		var copy = TemplateConfigDocument.FromUtf8(Encoding.UTF8.GetBytes(wrapper));
		var names = new Dictionary<int, string>();
		for (int index = 0; index < selected.Count; index++)
		{
			string partName = group == null ? name : name + " | Part " + (index + 1) + " | " + config.SimpleTemplates[selected[index]].Name;
			if (group != null)
			{
				string seed = partName; int suffix = 2;
				while (!reserved.Add(partName)) partName = seed + " (" + suffix++ + ")";
			}
			names.Add(selected[index], partName); copy.SetValue($"/SimpleTemplates/{index}/Name", partName);
			if (group == null) copy.SetStringProperty($"/SimpleTemplates/{index}", "TemplateType", category);
		}
		if (group != null)
		{
			copy.SetValue("/GroupTemplates/0/Name", name); copy.SetStringProperty("/GroupTemplates/0", "TemplateType", category);
			for (int index = 0; index < group.SimpleTemplates.Count; index++) copy.SetValue($"/GroupTemplates/0/SimpleTemplates/{index}/Name", names[config.SimpleTemplates.IndexOf(resolved[group.SimpleTemplates[index]])]);
		}
		var proposed = document.Fork(); var addedSimple = Entries(copy, "SimpleTemplates"); var addedGroups = Entries(copy, "GroupTemplates");
		proposed.AppendLibraryEntries("SimpleTemplates", addedSimple); proposed.AppendLibraryEntries("GroupTemplates", addedGroups);
		var changes = addedSimple.Select(item => new TemplateValueChange("Duplicate", "Simple / " + item.GetProperty("Name").GetString(), "(absent)", item.GetRawText())).Concat(addedGroups.Select(item => new TemplateValueChange("Duplicate", "Group / " + name, "(absent)", item.GetRawText()))).ToArray();
		return new(proposed, changes, group == null ? $"Create independent simple template '{name}' from '{source.Name}'. The source is unchanged." : $"Create group '{name}' with {selected.Count} independent simple definitions. Shared definitions in the source are copied; edits to the duplicate's defaults will not affect the source. Part IDs, sketch behavior, geometry, associations, and unknown metadata are retained. Copied parts keep their source categories; the group uses '{category}'.");
	}
}
