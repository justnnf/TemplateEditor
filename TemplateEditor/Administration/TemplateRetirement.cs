using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

internal sealed class TemplateRetirementRecord
{
	public int FormatVersion { get; set; } = 1;
	public string Id { get; set; } = Guid.NewGuid().ToString("N");
	public string LibraryFileName { get; set; }
	public string Name { get; set; }
	public string Kind { get; set; }
	public DateTimeOffset RetiredAt { get; set; } = DateTimeOffset.Now;
	public DateTimeOffset? RestoredAt { get; set; }
	public string State { get; set; } = "Prepared";
	public byte[] Before { get; set; }
	public byte[] After { get; set; }
	public int[] RemovedDefinitions { get; set; } = Array.Empty<int>();
	public int[] RemovedGroups { get; set; } = Array.Empty<int>();
	[System.Text.Json.Serialization.JsonIgnore] public string WorkingBeforeSnapshotId { get; set; }
	[System.Text.Json.Serialization.JsonIgnore] public string WorkingAfterSnapshotId { get; set; }
}

internal sealed record TemplateRetirementPlan(TemplateConfigDocument Proposed, TemplateRetirementRecord Record, string Explanation);

internal static class TemplateRetirement
{
	private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
	private static JsonElement[] Entries(TemplateConfigDocument document, string name)
	{
		byte[] bytes = document.GetUtf8();
		using var parsed = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
		return parsed.RootElement.GetProperty(name).EnumerateArray().Select(item => item.Clone()).ToArray();
	}
	private static bool Equal(JsonElement a, JsonElement b) => TemplateJsonValues.Equal(JsonNode.Parse(a.GetRawText()), JsonNode.Parse(b.GetRawText()));
	private static string Name(JsonElement item) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;

	public static IReadOnlyList<TemplateValueChange> ReviewChanges(TemplateRetirementRecord record, bool restoring)
	{
		var original = TemplateConfigDocument.FromUtf8(record.Before);
		var changes = new List<TemplateValueChange>();
		foreach (var set in new[] { (Array: "SimpleTemplates", Kind: "Simple template", Indices: record.RemovedDefinitions), (Array: "GroupTemplates", Kind: "Group template", Indices: record.RemovedGroups) })
		{
			var items = Entries(original, set.Array);
			foreach (int index in set.Indices)
			{
				string value = items[index].GetRawText();
				changes.Add(new(restoring ? "Restore" : "Retire", set.Kind + " / " + Name(items[index]), restoring ? "(absent)" : value, restoring ? value : "(absent)"));
			}
		}
		return changes;
	}

	public static TemplateRetirementPlan Prepare(TemplateConfigDocument original, DisplayTemplate target, string action = "retire")
	{
		if (target == null || target.IsTypeHeader || target.IsGroupChild) throw new ArgumentException($"Choose a top-level simple or group template to {action}.");
		var config = original.ReadConfig();
		var resolved = TemplateCache.ResolveGroupParts(config.SimpleTemplates, config.GroupTemplates);
		var groups = config.GroupTemplates.Select((item, index) => (item, index)).Where(pair => Same(pair.item?.Name, target.Name)).ToArray();
		var definitions = config.SimpleTemplates.Select((item, index) => (item, index)).Where(pair => Same(pair.item?.Name, target.Name)).ToArray();
		if (groups.Length + definitions.Length == 0) throw new ArgumentException("This template no longer exists. Reload the library.");
		if (groups.Length > 1 || groups.Length > 0 && definitions.Length > 0 || definitions.Length > 1) throw new ArgumentException($"This name identifies multiple definitions. Give the intended definition a unique name before choosing to {action} it.");
		int[] removedGroups = groups.Select(pair => pair.index).ToArray();
		var removed = new HashSet<int>();
		if (groups.Length > 0)
		{
			var group = groups[0].item;
			if (group.SimpleTemplates == null || group.SimpleTemplates.Any(part => part == null || !resolved.ContainsKey(part))) throw new ArgumentException($"Resolve this group's missing parts before choosing to {action} it.");
			foreach (var definition in group.SimpleTemplates.Select(part => resolved[part]).Distinct())
				if (!config.GroupTemplates.Where((_, index) => index != groups[0].index).Any(other => other?.SimpleTemplates?.Any(part => part != null && resolved.TryGetValue(part, out var assigned) && ReferenceEquals(assigned, definition)) == true)) removed.Add(config.SimpleTemplates.IndexOf(definition));
		}
		else
		{
			var definition = definitions[0].item;
			var dependants = config.GroupTemplates.Where(group => group?.SimpleTemplates?.Any(part => part != null && resolved.TryGetValue(part, out var assigned) && ReferenceEquals(assigned, definition)) == true).Select(group => group.Name).ToArray();
			if (dependants.Length > 0) throw new ArgumentException("This simple template is still used by these active groups:\n\n" + string.Join("\n", dependants) + "\n\nRemove the references from those groups first, or keep the shared simple template active.");
			removed.Add(definitions[0].index);
		}
		var proposed = original.Fork();
		var simple = Entries(original, "SimpleTemplates"); var groupEntries = Entries(original, "GroupTemplates");
		int[] retainedDefinitions = Enumerable.Range(0, simple.Length).Where(index => !removed.Contains(index)).ToArray();
		int[] retainedGroups = Enumerable.Range(0, groupEntries.Length).Where(index => !removedGroups.Contains(index)).ToArray();
		proposed.ReplaceLibraryEntries("SimpleTemplates", retainedDefinitions.Select(index => simple[index]).ToArray());
		proposed.ReplaceLibraryEntries("GroupTemplates", retainedGroups.Select(index => groupEntries[index]).ToArray());
		proposed.CopyWorkingIds(original, retainedDefinitions, retainedGroups);
		VerifyAssignments(config, proposed.ReadConfig(), retainedGroups, retainedDefinitions);
		var record = new TemplateRetirementRecord { Name = target.Name, Kind = groups.Length > 0 ? "Group" : "Simple", Before = original.GetUtf8(), After = proposed.GetUtf8(), RemovedDefinitions = removed.OrderBy(index => index).ToArray(), RemovedGroups = removedGroups };
		record.WorkingBeforeSnapshotId = original.WorkingState?.SnapshotId;
		string explanation = groups.Length > 0 ? $"Retire group '{target.Name}' and {removed.Count} exclusively used simple definitions. Shared definitions remain active. The review lists every removed entry." : $"Retire simple template '{target.Name}'. No active group depends on it.";
		return new(proposed, record, explanation + (original.IsWorkingLibrary ? "\nRetirement is recorded in SQLite. Production JSON is unchanged." : "\nThe active config keeps its legacy format. An external retirement archive enables restore; the full config is also backed up before saving."));
	}

	public static TemplateRetirementPlan PrepareRestore(TemplateConfigDocument current, TemplateRetirementRecord record)
	{
		if (record?.FormatVersion != 1 || record.Before == null || record.After == null || record.RemovedDefinitions == null || record.RemovedGroups == null || record.RemovedDefinitions.Length + record.RemovedGroups.Length == 0) throw new ArgumentException("The retirement archive is incomplete or unsupported.");
		var before = TemplateConfigDocument.FromUtf8(record.Before); var after = TemplateConfigDocument.FromUtf8(record.After);
		var beforeSimple = Entries(before, "SimpleTemplates"); var beforeGroups = Entries(before, "GroupTemplates");
		int[] remainingSimple = Enumerable.Range(0, beforeSimple.Length).Except(record.RemovedDefinitions).ToArray();
		int[] remainingGroups = Enumerable.Range(0, beforeGroups.Length).Except(record.RemovedGroups).ToArray();
		if (record.RemovedDefinitions.Any(index => index < 0 || index >= beforeSimple.Length) || record.RemovedGroups.Any(index => index < 0 || index >= beforeGroups.Length) || record.RemovedDefinitions.Distinct().Count() != record.RemovedDefinitions.Length || record.RemovedGroups.Distinct().Count() != record.RemovedGroups.Length) throw new ArgumentException("The retirement archive contains invalid entry indices.");
		var proof = Prepare(before, new DisplayTemplate { Name = record.Name });
		if (proof.Record.Kind != record.Kind || !proof.Record.RemovedDefinitions.SequenceEqual(record.RemovedDefinitions) || !proof.Record.RemovedGroups.SequenceEqual(record.RemovedGroups) || !proof.Proposed.GetUtf8().AsSpan().SequenceEqual(record.After)) throw new ArgumentException("The retirement archive's snapshots do not match its removed entries.");
		if (current.GetUtf8().AsSpan().SequenceEqual(record.After)) return new(current.WithContents(record.Before, record.WorkingBeforeSnapshotId), record, $"Restore '{record.Name}'. The library has not changed since retirement; its exact pre-retirement bytes will be recovered.");
		var currentSimple = Entries(current, "SimpleTemplates"); var currentGroups = Entries(current, "GroupTemplates");
		var mapSimple = Match(Entries(after, "SimpleTemplates"), currentSimple);
		var mapGroups = Match(Entries(after, "GroupTemplates"), currentGroups);
		// Match only dependencies needed by the restore. Unrelated changes need not match.
		var originalConfig = before.ReadConfig();
		var originalResolved = TemplateCache.ResolveGroupParts(originalConfig.SimpleTemplates, originalConfig.GroupTemplates);
		var required = new HashSet<int>(record.RemovedDefinitions);
		foreach (int group in record.RemovedGroups)
			foreach (var part in originalConfig.GroupTemplates[group].SimpleTemplates)
				if (part == null || !originalResolved.TryGetValue(part, out var definition)) throw new ArgumentException("A retired group has an unresolved archived dependency.");
				else required.Add(originalConfig.SimpleTemplates.IndexOf(definition));
		foreach (int index in required.Where(index => !record.RemovedDefinitions.Contains(index)))
			if (!mapSimple.ContainsKey(Array.IndexOf(remainingSimple, index))) throw new ArgumentException($"Shared dependency '{originalConfig.SimpleTemplates[index].Name}' was removed, renamed, or changed ambiguously. Restore that dependency first.");
		foreach (int index in record.RemovedGroups)
			if (currentGroups.Concat(currentSimple).Any(item => Same(Name(item), Name(beforeGroups[index])))) throw new ArgumentException($"'{Name(beforeGroups[index])}' is already active or its name has been reused. Restore never overwrites active entries.");
		foreach (int index in record.RemovedDefinitions)
		{
			string name = Name(beforeSimple[index]);
			if (currentGroups.Any(item => Same(Name(item), name))) throw new ArgumentException($"The name '{name}' is now used by an active group.");
			var expected = remainingSimple.Select((originalIndex, afterIndex) => (originalIndex, afterIndex)).Where(pair => Same(Name(beforeSimple[pair.originalIndex]), name)).ToArray();
			if (currentSimple.Count(item => Same(Name(item), name)) != expected.Length || expected.Any(pair => !mapSimple.ContainsKey(pair.afterIndex))) throw new ArgumentException($"Simple template name '{name}' is already active or has an ambiguous conflict. Restore never overwrites active definitions.");
		}
		var simpleItems = currentSimple.Select((item, index) => (Item: item, Origin: index, Restored: -1)).ToList();
		var groupItems = currentGroups.Select((item, index) => (Item: item, Origin: index, Restored: -1)).ToList();
		void Insert(List<(JsonElement Item, int Origin, int Restored)> items, JsonElement[] source, int[] removed, int[] retained, Dictionary<int, int> map)
		{
			foreach (int index in removed.OrderBy(index => index))
			{
				int next = retained.Where(original => original > index && map.ContainsKey(Array.IndexOf(retained, original))).Select(original => map[Array.IndexOf(retained, original)]).DefaultIfEmpty(-1).First();
				int position = next < 0 ? items.Count : items.FindIndex(item => item.Origin == next);
				items.Insert(position, (source[index], -1, index));
			}
		}
		Insert(simpleItems, beforeSimple, record.RemovedDefinitions, remainingSimple, mapSimple);
		Insert(groupItems, beforeGroups, record.RemovedGroups, remainingGroups, mapGroups);
		var proposed = current.Fork();
		proposed.ReplaceLibraryEntries("SimpleTemplates", simpleItems.Select(item => item.Item).ToArray());
		proposed.ReplaceLibraryEntries("GroupTemplates", groupItems.Select(item => item.Item).ToArray());
		if (proposed.IsWorkingLibrary)
		{
			var archived = new SqliteWorkingLibrary(proposed.WorkingDatabasePath).SnapshotIds(record.WorkingBeforeSnapshotId);
			proposed.WorkingState.EntryIds["SimpleTemplates"] = simpleItems.Select(item => item.Origin >= 0 ? current.WorkingState.EntryIds["SimpleTemplates"][item.Origin] : archived["SimpleTemplates"][item.Restored]).ToList();
			proposed.WorkingState.EntryIds["GroupTemplates"] = groupItems.Select(item => item.Origin >= 0 ? current.WorkingState.EntryIds["GroupTemplates"][item.Origin] : archived["GroupTemplates"][item.Restored]).ToList();
		}
		var proposedConfig = proposed.ReadConfig();
		var proposedResolved = TemplateCache.ResolveGroupParts(proposedConfig.SimpleTemplates, proposedConfig.GroupTemplates);
		var currentConfig = current.ReadConfig();
		VerifyAssignments(currentConfig, proposedConfig, groupItems.Select(item => item.Origin).ToArray(), simpleItems.Select(item => item.Origin < 0 ? -2 : item.Origin).ToArray());
		foreach (var item in groupItems.Select((entry, index) => (entry, index)).Where(item => item.entry.Restored >= 0))
			for (int partIndex = 0; partIndex < proposedConfig.GroupTemplates[item.index].SimpleTemplates.Count; partIndex++)
			{
				var originalPart = originalConfig.GroupTemplates[item.entry.Restored].SimpleTemplates[partIndex];
				int definition = originalConfig.SimpleTemplates.IndexOf(originalResolved[originalPart]);
				int expected = record.RemovedDefinitions.Contains(definition) ? simpleItems.FindIndex(entry => entry.Restored == definition) : simpleItems.FindIndex(entry => entry.Origin == mapSimple[Array.IndexOf(remainingSimple, definition)]);
				var reference = proposedConfig.GroupTemplates[item.index].SimpleTemplates[partIndex];
				if (!proposedResolved.TryGetValue(reference, out var assigned) || proposedConfig.SimpleTemplates.IndexOf(assigned) != expected) throw new ArgumentException("Restore would assign a repeated-name part to the wrong definition. Resolve the conflicting active definitions first.");
			}
		return new(proposed, record, $"Restore '{record.Name}' with {record.RemovedDefinitions.Length} archived simple definitions. Current shared definitions and unrelated library edits are retained. No active entries are overwritten.");
	}

	private static Dictionary<int, int> Match(JsonElement[] baseline, JsonElement[] current)
	{
		var result = new Dictionary<int, int>(); var used = new HashSet<int>();
		for (int index = 0; index < baseline.Length; index++)
		{
			string name = Name(baseline[index]);
			var candidates = Enumerable.Range(0, current.Length).Where(candidate => !used.Contains(candidate) && Same(Name(current[candidate]), name)).ToArray();
			int match = candidates.Length == 1 && baseline.Count(item => Same(Name(item), name)) == 1 ? candidates[0] : candidates.FirstOrDefault(candidate => Equal(baseline[index], current[candidate]), -1);
			if (match >= 0) { result.Add(index, match); used.Add(match); }
		}
		return result;
	}

	private static void VerifyAssignments(TemplateConfig before, TemplateConfig after, int[] groupOrigins, int[] definitionOrigins)
	{
		var oldResolved = TemplateCache.ResolveGroupParts(before.SimpleTemplates, before.GroupTemplates); var newResolved = TemplateCache.ResolveGroupParts(after.SimpleTemplates, after.GroupTemplates);
		for (int group = 0; group < groupOrigins.Length; group++)
		{
			if (groupOrigins[group] < 0) continue;
			var oldParts = before.GroupTemplates[groupOrigins[group]]?.SimpleTemplates; var newParts = after.GroupTemplates[group]?.SimpleTemplates;
			for (int part = 0; part < (oldParts?.Count ?? 0); part++)
			{
				int expected = oldParts[part] != null && oldResolved.TryGetValue(oldParts[part], out var oldDefinition) ? before.SimpleTemplates.IndexOf(oldDefinition) : -1;
				int actual = newParts[part] != null && newResolved.TryGetValue(newParts[part], out var newDefinition) ? definitionOrigins[after.SimpleTemplates.IndexOf(newDefinition)] : -1;
				if (actual != expected) throw new ArgumentException("This operation would change an active group's repeated-name or unresolved part assignment. Repair the ambiguous references first.");
			}
		}
	}
}
