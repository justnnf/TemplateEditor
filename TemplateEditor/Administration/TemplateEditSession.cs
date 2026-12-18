using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TemplateEditor.Administration;

/// <summary>Edits the exact definitions resolved by the placement cache, including repeated names.</summary>
internal sealed class TemplateEditSession
{
	internal const string PartRemovalRevisionPrefix = "Remove group parts: ";
	private readonly TemplateConfigDocument _document;
	private readonly TemplateConfig _config;
	private readonly JsonElement _json;
	private readonly Dictionary<SimpleTemplateReference, SimpleTemplate> _resolved;
	private readonly int _groupIndex;
	private readonly string _pointer;
	private readonly JsonElement _item;
	public TemplateCompositionViewModel Draft { get; }
	internal string RevisionNote => Draft.MembershipChanged ? PartRemovalRevisionPrefix + Draft.Name
		: Draft.Name.Trim() != Text(_item, "Name") ? $"Rename template: {Text(_item, "Name")} to {Draft.Name.Trim()}"
		: "Edit template: " + Draft.Name;

	public TemplateEditSession(TemplateConfigDocument document, DisplayTemplate target)
	{
		_document = document;
		_config = document.ReadConfig();
		byte[] bytes = document.GetUtf8();
		using var parsed = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
		_json = parsed.RootElement.Clone();
		_resolved = TemplateCache.ResolveGroupParts(_config.SimpleTemplates, _config.GroupTemplates);
		string groupName = target.IsGroupChild ? target.ParentTemplateName : target.Name;
		_groupIndex = target.IsGroupChild || target.HasChildTemplates || !_config.SimpleTemplates.Any(item => Same(item?.Name, target.Name))
			? _config.GroupTemplates.FindIndex(item => Same(item?.Name, groupName)) : -1;
		var capture = new TemplateCapture { Units = "configured offsets (original precision retained)" };
		if (_groupIndex >= 0)
		{
			_pointer = $"/GroupTemplates/{_groupIndex}";
			_item = _json.GetProperty("GroupTemplates")[_groupIndex];
			var group = _config.GroupTemplates[_groupIndex];
			var references = group.SimpleTemplates ?? new List<SimpleTemplateReference>();
			if (references.Any(part => part == null) || references.Select(part => part.FeatureId).Distinct().Count() != references.Count)
				throw new ArgumentException("This group has invalid or repeated part IDs. Validate the configuration before editing it.");
			for (int index = 0; index < references.Count; index++)
			{
				var reference = references[index];
				if (!_resolved.TryGetValue(reference, out var definition)) throw new ArgumentException($"Part '{reference.Name}' cannot be resolved. Validate the configuration first.");
				capture.Parts.Add(CreatePart(_config.SimpleTemplates.IndexOf(definition), index, reference));
			}
			foreach (var association in group.Associations ?? new List<AssociationObject>())
			{
				if (association == null || !references.Any(part => part.FeatureId == association.FromFeatureId) || !references.Any(part => part.FeatureId == association.ToFeatureId))
					throw new ArgumentException("This group contains an unresolved association. Validate the configuration first.");
				capture.Associations.Add(new CapturedTemplateAssociation(association.Type, "part:" + association.FromFeatureId, "part:" + association.ToFeatureId, association.FromTerminal, association.ToTerminal));
			}
		}
		else
		{
			int index = _config.SimpleTemplates.FindIndex(item => Same(item?.Name, target.Name));
			if (index < 0) throw new ArgumentException("The template no longer exists in the configured library. Reload Templates and try again.");
			_pointer = $"/SimpleTemplates/{index}";
			_item = _json.GetProperty("SimpleTemplates")[index];
			capture.Parts.Add(CreatePart(index, -1, null));
		}
		capture.Notes.Add("Removing a part also removes its internal associations and any definition no longer used by a group. Shared changes are identified before saving.");
		Draft = new TemplateCompositionViewModel(capture, isEditing: true, initialStatus: Text(_item, "Status"))
		{
			IsEditingSimple = _groupIndex < 0, Name = Text(_item, "Name"), Description = Text(_item, "Description"), Category = Text(_item, "TemplateType"), SourceLabel = document.SourcePath,
			IsLayoutEditable = _groupIndex >= 0 && capture.Parts.FirstOrDefault()?.OriginalFeatureId == 1 && capture.Parts[0].IsSpatial &&
				capture.Parts.All(part => part.IsSpatial || part.GeometryKind == "Table") && _config.GroupTemplates[_groupIndex].SimpleTemplates.All(part => part.SketchType == null)
		};
		if (target.IsGroupChild) Draft.SelectedPart = Draft.Parts.FirstOrDefault(part => part.OriginalFeatureId == target.FeatureId) ?? Draft.SelectedPart;
		Draft.MarkClean();
	}

	private CapturedTemplatePart CreatePart(int definitionIndex, int referenceIndex, SimpleTemplateReference reference)
	{
		SimpleTemplate definition = _config.SimpleTemplates[definitionIndex];
		string kind = "Sketch";
		List<double[]> coordinates = new();
		if (reference?.Location != null) { kind = "Point"; coordinates.Add(reference.Location.ToArray()); }
		else if (reference?.Line != null) { kind = "Line"; coordinates.AddRange(reference.Line.Select(point => point.ToArray())); }
		else if (reference?.Polygon != null) { kind = "Polygon"; coordinates.AddRange(reference.Polygon.Select(point => point.ToArray())); }
		else if (reference == null && definition.Geometry != null) { kind = "Polygon"; coordinates.AddRange(definition.Geometry.Select(point => point.ToArray())); }
		else if (definition.GroupLayer?.EndsWith("Object", StringComparison.OrdinalIgnoreCase) == true) kind = "Table";
		if (coordinates.Any(point => point.Length != 2 || point.Any(value => !double.IsFinite(value))) || coordinates.Count > 0 && coordinates.Count < (kind == "Polygon" ? 3 : kind == "Line" ? 2 : 1))
			throw new ArgumentException("The template contains invalid geometry. Validate the configuration before editing it.");
		JsonElement raw = _json.GetProperty("SimpleTemplates")[definitionIndex];
		string defaults = raw.TryGetProperty("DefaultFieldValues", out var values) && values.ValueKind == JsonValueKind.Object ? JsonSerializer.Serialize(values, TemplateJsonValues.Indented) : "{}";
		return new CapturedTemplatePart
		{
			Key = "part:" + (reference?.FeatureId ?? 1), TemplatePartName = definition.Name, Dataset = definition.GroupLayer, SubtypeLayer = definition.SubtypeLayer,
			AssetType = definition.DefaultFieldValues?.TryGetValue("ASSETTYPE", out var assetType) == true ? Convert.ToString(assetType) : "",
			GeometryKind = kind, Coordinates = coordinates, Anchor = coordinates.Count == 0 ? new[] { 0d, 0d } : new[] { coordinates.Average(point => point[0]), coordinates.Average(point => point[1]) },
			Status = definition.Status, OriginalDefinitionIndex = definitionIndex, OriginalReferenceIndex = referenceIndex, OriginalFeatureId = reference?.FeatureId ?? 1, DefaultsJson = defaults
		};
	}

	public TemplateConfigDocument Apply() => Apply(null);

	public (TemplateConfigDocument Document, IReadOnlyList<TemplateValueChange> Changes) ApplyForReview()
	{
		var originalArrayIndices = new Dictionary<string, int[]>();
		var proposed = Apply(originalArrayIndices);
		return (proposed, proposed.HasChanges
			? TemplateChangeReview.Compare(_document, proposed, originalArrayIndices)
			: Array.Empty<TemplateValueChange>());
	}

	private TemplateConfigDocument Apply(Dictionary<string, int[]> originalArrayIndices)
	{
		string originalName = Text(_item, "Name");
		string groupName = Draft.Name?.Trim();
		if (_groupIndex >= 0 && Draft.Name != originalName)
		{
			if (string.IsNullOrWhiteSpace(groupName)) throw new ArgumentException("Enter a group template name.");
			if (_config.SimpleTemplates.Any(item => Same(item?.Name, groupName)) ||
				_config.GroupTemplates.Where((_, index) => index != _groupIndex).Any(item => Same(item?.Name, groupName)) ||
				Draft.Parts.Any(part => Same(part.TemplatePartName?.Trim(), groupName)))
				throw new ArgumentException($"The template name '{groupName}' is already used in this library.");
		}
		var renames = DefinitionRenames();
		var result = _document.Fork();
		if (_groupIndex >= 0 && Draft.Name != originalName) SetText(result, _pointer, _item, "Name", groupName);
		foreach (var rename in renames) result.SetValue($"/SimpleTemplates/{rename.Key}/Name", rename.Value);
		foreach (var change in GroupLayerChanges())
			result.SetValue($"/SimpleTemplates/{change.Key}/GroupLayer", change.Value);
		for (int groupIndex = 0; groupIndex < _config.GroupTemplates.Count; groupIndex++)
		{
			var references = _config.GroupTemplates[groupIndex]?.SimpleTemplates;
			for (int index = 0; index < (references?.Count ?? 0); index++)
				if (references[index] != null && _resolved.TryGetValue(references[index], out var definition) && renames.TryGetValue(_config.SimpleTemplates.IndexOf(definition), out string name))
					result.SetValue($"/GroupTemplates/{groupIndex}/SimpleTemplates/{index}/Name", name);
		}
		SetText(result, _pointer, _item, "Description", Draft.Description ?? "");
		SetText(result, _pointer, _item, "TemplateType", Draft.Category ?? "");
		if (TemplatePublicationStatus.Normalize(Text(_item, "Status")) != Draft.TemplateStatus)
			result.SetStringProperty(_pointer, "Status", TemplatePublicationStatus.RequireKnown(Draft.TemplateStatus));
		foreach (var change in StatusChanges())
			result.SetStringProperty($"/SimpleTemplates/{change.Key}", "Status", change.Value);
		foreach (var change in AttributeChanges())
		{
			var item = _json.GetProperty("SimpleTemplates")[change.Key];
			SetProperty(result, $"/SimpleTemplates/{change.Key}", item, "DefaultFieldValues", change.Value);
			string subtypeName = Draft.Parts.First(part => part.OriginalDefinitionIndex == change.Key).ResolveSubtypeName(change.Value);
			if (!string.IsNullOrWhiteSpace(subtypeName)) SetText(result, $"/SimpleTemplates/{change.Key}", item, "SubtypeLayer", subtypeName);
		}
		if (_groupIndex >= 0 && Draft.LayoutChanged)
		{
			if (!Draft.IsLayoutEditable) throw new ArgumentException("Sketch-driven geometry cannot be reordered or rebased in this editor.");
			var idMap = Draft.Parts.Select((part, index) => (part.OriginalFeatureId, NewId: index + 1)).ToDictionary(pair => pair.OriginalFeatureId, pair => pair.NewId);
			foreach (var part in Draft.Parts)
			{
				string pointer = _pointer + "/SimpleTemplates/" + part.OriginalReferenceIndex;
				if (idMap[part.OriginalFeatureId] != part.OriginalFeatureId) result.SetValue(pointer + "/FeatureId", idMap[part.OriginalFeatureId]);
				if (Draft.OriginChanged && part.IsSpatial)
				{
					double[] origin = Draft.OriginCoordinates;
					string property = part.GeometryKind == "Point" ? "Location" : part.GeometryKind == "Line" ? "Line" : "Polygon";
					for (int index = 0; index < part.Coordinates.Count; index++)
						for (int axis = 0; axis < 2; axis++)
							if (origin[axis] != 0) result.SetValue(pointer + "/" + property + (property == "Location" ? "" : "/" + index) + "/" + axis, part.Coordinates[index][axis] - origin[axis]);
				}
			}
			var associations = _config.GroupTemplates[_groupIndex].Associations ?? new List<AssociationObject>();
			for (int index = 0; index < associations.Count; index++)
			{
				var association = associations[index];
				if (!idMap.ContainsKey(association.FromFeatureId) || !idMap.ContainsKey(association.ToFeatureId)) continue;
				if (idMap[association.FromFeatureId] != association.FromFeatureId) result.SetValue(_pointer + $"/Associations/{index}/FromFeatureId", idMap[association.FromFeatureId]);
				if (idMap[association.ToFeatureId] != association.ToFeatureId) result.SetValue(_pointer + $"/Associations/{index}/ToFeatureId", idMap[association.ToFeatureId]);
			}
		}
		if (_groupIndex >= 0 && Draft.MembershipChanged)
		{
			var retained = Draft.Parts.Select(part => part.OriginalFeatureId).ToHashSet();
			var associations = _config.GroupTemplates[_groupIndex].Associations;
			if (associations != null)
			{
				string path = _pointer + "/Associations";
				var order = Enumerable.Range(0, associations.Count)
					.Where(index => retained.Contains(associations[index].FromFeatureId) && retained.Contains(associations[index].ToFeatureId)).ToArray();
				result.RetainArrayEntries(path, order);
				originalArrayIndices?.Add(path, order);
			}
		}
		if (_groupIndex >= 0 && (Draft.LayoutChanged || Draft.MembershipChanged))
		{
			string path = _pointer + "/SimpleTemplates";
			var order = Draft.Parts.Select(part => part.OriginalReferenceIndex).ToArray();
			if (Draft.MembershipChanged) result.RetainArrayEntries(path, order);
			else result.ReorderArray(path, order);
			originalArrayIndices?.Add(path, order);
		}
		if (renames.Count > 0 || Draft.LayoutChanged || Draft.MembershipChanged)
		{
			var order = PreserveRepeatedDefinitionAssignments(result, renames, UnusedRemovedDefinitions());
			originalArrayIndices?.Add("/SimpleTemplates", order);
		}
		return result;
	}

	private Dictionary<int, string> DefinitionRenames()
	{
		var renames = new Dictionary<int, string>();
		foreach (var part in Draft.Parts)
		{
			string original = _config.SimpleTemplates[part.OriginalDefinitionIndex].Name;
			if (part.TemplatePartName == original) continue;
			string name = part.TemplatePartName?.Trim();
			if (string.IsNullOrEmpty(name)) throw new ArgumentException("Enter a non-empty simple template name.");
			if (_config.SimpleTemplates.Where((_, index) => index != part.OriginalDefinitionIndex).Any(item => Same(item?.Name, name)) || _config.GroupTemplates.Any(item => Same(item?.Name, name)))
				throw new ArgumentException($"The template name '{name}' is already used in this library. Enter a unique name.");
			if (renames.TryGetValue(part.OriginalDefinitionIndex, out string previous) && previous != name)
				throw new ArgumentException("Two parts share the same simple definition but have conflicting names. Enter the same name for both.");
			renames[part.OriginalDefinitionIndex] = name;
		}
		if (renames.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != renames.Count) throw new ArgumentException("Enter a unique name for each simple template definition.");
		return renames;
	}

	public string SharedChangesMessage()
	{
		var changed = AttributeChanges().Keys.Concat(DefinitionRenames().Keys).Concat(StatusChanges().Keys).Concat(GroupLayerChanges().Keys).ToHashSet();
		var affected = _config.GroupTemplates.Where((group, index) => index != _groupIndex && group?.SimpleTemplates?.Any(reference => reference != null && _resolved.TryGetValue(reference, out var definition) && changed.Contains(_config.SimpleTemplates.IndexOf(definition))) == true).Select(group => group.Name).Distinct().ToArray();
		var removal = "";
		if (_groupIndex >= 0 && Draft.MembershipChanged)
		{
			var retained = Draft.Parts.Select(part => part.OriginalFeatureId).ToHashSet();
			var removed = _config.GroupTemplates[_groupIndex].SimpleTemplates.Where(part => !retained.Contains(part.FeatureId)).ToArray();
			int associations = (_config.GroupTemplates[_groupIndex].Associations ?? new()).Count(item => !retained.Contains(item.FromFeatureId) || !retained.Contains(item.ToFeatureId));
			var unused = UnusedRemovedDefinitions();
			removal = $"Group parts removed: {removed.Length}. Related associations removed: {associations}.\n" + string.Join("\n", removed.Select(part => part.Name));
			if (unused.Count > 0)
				removal += "\n\nSimple definitions no longer used by any group will be removed from the working templates:\n" + string.Join("\n", unused.OrderBy(index => index).Select(index => _config.SimpleTemplates[index].Name));
			removal += "\n\nDefinitions still used by a group are retained." + (Draft.OriginChanged ? " Remaining parts are rebased to the new origin and association IDs are updated." : " Remaining geometry and part IDs are retained.");
		}
		return affected.Length == 0 ? (removal.Length == 0 ? null : removal) : removal + "\n\nThe edited simple definitions are shared with these other templates:\n\n" + string.Join("\n", affected.Take(12)) + (affected.Length > 12 ? $"\n…and {affected.Length - 12} more" : "") + "\n\nSave these shared changes?";
	}

	private Dictionary<int, string> GroupLayerChanges() => Draft.Parts
		.Where(part => part.Dataset != _config.SimpleTemplates[part.OriginalDefinitionIndex].GroupLayer)
		.GroupBy(part => part.OriginalDefinitionIndex).ToDictionary(group => group.Key, group => group.First().Dataset);

	private Dictionary<int, string> StatusChanges()
	{
		var changes = new Dictionary<int, string>();
		foreach (var part in Draft.Parts)
		{
			if (TemplatePublicationStatus.Normalize(_config.SimpleTemplates[part.OriginalDefinitionIndex].Status) == part.Status) continue;
			string status = TemplatePublicationStatus.RequireKnown(part.Status);
			if (changes.TryGetValue(part.OriginalDefinitionIndex, out string other) && other != status) throw new ArgumentException("Parts sharing a definition need the same status.");
			changes[part.OriginalDefinitionIndex] = status;
		}
		return changes;
	}

	private Dictionary<int, JsonElement> AttributeChanges()
	{
		var changes = new Dictionary<int, JsonElement>();
		foreach (var part in Draft.Parts)
		{
			part.CommitAttributeEdits();
			using var parsed = JsonDocument.Parse(part.DefaultsJson ?? "{}");
			JsonElement edited = parsed.RootElement;
			if (edited.ValueKind != JsonValueKind.Object) throw new ArgumentException("Default attributes must be a JSON object.");
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (edited.EnumerateObject().Any(property => !names.Add(property.Name) || property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object))
				throw new ArgumentException("Use unique attribute names and scalar values only.");
			var original = _json.GetProperty("SimpleTemplates")[part.OriginalDefinitionIndex];
			string originalText = original.TryGetProperty("DefaultFieldValues", out var values) && values.ValueKind == JsonValueKind.Object ? values.GetRawText() : "{}";
			if (TemplateJsonValues.Equal(JsonNode.Parse(originalText), JsonNode.Parse(edited.GetRawText()))) continue;
			if (changes.TryGetValue(part.OriginalDefinitionIndex, out var previous) && !TemplateJsonValues.Equal(JsonNode.Parse(previous.GetRawText()), JsonNode.Parse(edited.GetRawText())))
				throw new ArgumentException("Two parts share the same attribute definition but have conflicting edits. Apply the same attributes to both parts.");
			changes[part.OriginalDefinitionIndex] = edited.Clone();
		}
		return changes;
	}

	private HashSet<int> UnusedRemovedDefinitions()
	{
		if (_groupIndex < 0 || !Draft.MembershipChanged) return new HashSet<int>();
		var retainedIndices = Draft.Parts.Select(part => part.OriginalReferenceIndex).ToHashSet();
		var removedReferences = _config.GroupTemplates[_groupIndex].SimpleTemplates
			.Where((_, index) => !retainedIndices.Contains(index)).ToHashSet();
		// Compare exact resolved definitions, since repeated names can refer to different entries.
		var stillUsed = _resolved.Where(pair => !removedReferences.Contains(pair.Key)).Select(pair => pair.Value).ToHashSet();
		return removedReferences.Select(reference => _resolved[reference]).Distinct()
			.Where(definition => !stillUsed.Contains(definition)).Select(definition => _config.SimpleTemplates.IndexOf(definition)).ToHashSet();
	}

	private int[] PreserveRepeatedDefinitionAssignments(TemplateConfigDocument result, IReadOnlyDictionary<int, string> renames, HashSet<int> removedDefinitions)
	{
		var referencesByGroup = _config.GroupTemplates.Select((group, index) => index == _groupIndex && (Draft.LayoutChanged || Draft.MembershipChanged)
			? Draft.Parts.Select(part => group.SimpleTemplates[part.OriginalReferenceIndex])
			: group?.SimpleTemplates ?? Enumerable.Empty<SimpleTemplateReference>()).Select(items => items.ToArray()).ToArray();
		var desired = referencesByGroup.SelectMany(items => items).Where(reference => reference != null && _resolved.ContainsKey(reference)).Select(reference => _config.SimpleTemplates.IndexOf(_resolved[reference])).ToArray();
		int[] order = Enumerable.Range(0, _config.SimpleTemplates.Count).ToArray();
		foreach (var group in order.Where(index => _config.SimpleTemplates[index] != null).GroupBy(index => renames.TryGetValue(index, out string name) ? name : _config.SimpleTemplates[index].Name ?? "", StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
		{
			int[] slots = group.ToArray();
			int[] assignments = desired.Where(slots.Contains).Distinct().Concat(slots.Where(index => !desired.Contains(index))).ToArray();
			for (int index = 0; index < slots.Length; index++) order[slots[index]] = assignments[index];
		}
		order = order.Where(index => !removedDefinitions.Contains(index)).ToArray();
		result.RetainArrayEntries("/SimpleTemplates", order);
		// Verify the placement resolver still assigns every reference to the same definition.
		// A rename must never silently make an unresolved legacy reference resolve elsewhere.
		var edited = result.ReadConfig();
		var resolved = TemplateCache.ResolveGroupParts(edited.SimpleTemplates, edited.GroupTemplates);
		for (int group = 0; group < referencesByGroup.Length; group++)
			for (int index = 0; index < referencesByGroup[group].Length; index++)
			{
				var original = referencesByGroup[group][index];
				var current = edited.GroupTemplates[group].SimpleTemplates[index];
				int expected = original != null && _resolved.TryGetValue(original, out var definition) ? _config.SimpleTemplates.IndexOf(definition) : -1;
				int actual = current != null && resolved.TryGetValue(current, out var assigned) ? order[edited.SimpleTemplates.IndexOf(assigned)] : -1;
				if (actual != expected) throw new ArgumentException("This change would reassign a repeated or unresolved simple-template reference. Repair the ambiguous library references before editing this group.");
			}
		return order;
	}

	private static void SetText(TemplateConfigDocument result, string pointer, JsonElement item, string name, string value)
	{
		if (Text(item, name) != value) SetProperty(result, pointer, item, name, JsonSerializer.SerializeToElement(value));
	}
	private static void SetProperty(TemplateConfigDocument result, string pointer, JsonElement original, string name, JsonElement value)
	{
		if (original.TryGetProperty(name, out _)) result.SetJsonValue(pointer + "/" + name, value);
		else
		{
			// Read the current entry so adding missing metadata retains earlier edits.
			byte[] bytes = result.GetUtf8();
			using var parsed = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0));
			string[] parts = pointer.Split('/');
			var node = JsonNode.Parse(parsed.RootElement.GetProperty(parts[1])[int.Parse(parts[2])].GetRawText()).AsObject();
			node[name] = JsonNode.Parse(value.GetRawText());
			result.SetJsonValue(pointer, JsonSerializer.SerializeToElement(node, TemplateJsonValues.Compact));
		}
	}
	private static string Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";
	private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
