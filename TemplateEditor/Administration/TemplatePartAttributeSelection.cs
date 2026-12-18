using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed class TemplatePartAttributeSelection : INotifyPropertyChanged
{
	private readonly IReadOnlyList<CapturedTemplatePart> _allParts;
	private readonly IReadOnlyList<TemplateFieldSchema> _availableFields = Array.Empty<TemplateFieldSchema>();
	private string _attributeSearchText = "";

	public event PropertyChangedEventHandler PropertyChanged;
	internal IReadOnlyList<CapturedTemplatePart> Parts { get; }
	public IReadOnlyList<TemplateAttributeRow> AttributeRows { get; } = Array.Empty<TemplateAttributeRow>();
	public string Status { get; }
	internal bool HasChanges => AttributeRows.Any(row => row.HasChanges);
	public string AttributeSearchText
	{
		get => _attributeSearchText;
		set
		{
			if (_attributeSearchText == value) return;
			_attributeSearchText = value;
			PropertyChanged?.Invoke(this, new(nameof(AvailableFields)));
		}
	}
	public IEnumerable<TemplateFieldSchema> AvailableFields =>
		_availableFields.Where(field => CapturedTemplatePart.MatchesFieldSearch(field, AttributeSearchText));

	internal TemplatePartAttributeSelection(IReadOnlyList<CapturedTemplatePart> allParts, IReadOnlyList<CapturedTemplatePart> selected)
	{
		_allParts = allParts;
		Parts = selected;
		var targets = TemplatePartAttributes.Targets(allParts, selected);
		if (!TemplatePartAttributes.SameDatasetAndSubtype(targets))
		{
			Status = "Select parts from the same dataset and subtype to edit defaults together.";
			return;
		}

		foreach (var part in targets) part.CommitAttributeEdits(validateSchema: false);
		var fields = TemplatePartAttributes.WritableFields(targets);
		var storedRows = targets.Select(part =>
		{
			using var parsed = JsonDocument.Parse(part.DefaultsJson ?? "{}");
			if (parsed.RootElement.ValueKind != JsonValueKind.Object)
				throw new ArgumentException($"Correct the default attributes for '{part.Label}' before editing it with other parts.");
			return parsed.RootElement.EnumerateObject().ToDictionary(property => property.Name,
				property => property.Value.Clone(), StringComparer.OrdinalIgnoreCase);
		}).ToArray();
		var rows = new List<TemplateAttributeRow>();
		var available = new List<TemplateFieldSchema>();
		bool validateDomain = targets.Any(part => part.SubtypeChanged);
		foreach (var field in fields)
		{
			var values = storedRows.Select(attributes =>
				attributes.TryGetValue(field.Name, out var value) ? (JsonElement?)value : null).ToArray();
			if (values.Any(value => value == null)) available.Add(field);
			if (values.All(value => value == null)) continue;
			bool mixed = values.Any(value => value == null || value.Value.GetRawText() != values[0]?.GetRawText());
			var seed = mixed ? JsonSerializer.SerializeToElement<object>(null) : values[0].Value;
			rows.Add(new TemplateAttributeRow(field.Name, seed, field, strictDomain: validateDomain, mixedValues: mixed));
		}
		_availableFields = available;
		AttributeRows = rows;
		Status = fields.Count == 0
			? "No compatible fields are available. Open the matching map to load the field schemas."
			: $"{Parts.Count} parts selected. Edits apply to the selection and any shared copies of those definitions.";
	}

	internal void Commit(TemplatePartDefaultEdit extra = null)
	{
		var edits = AttributeRows.Where(row => row.HasChanges &&
			(extra?.AddOnly == true || !string.Equals(row.Field, extra?.Field, StringComparison.OrdinalIgnoreCase))).Select(row =>
		{
			var value = row.ReadValue();
			return new TemplatePartDefaultEdit(row.Field,
				row.HasDomain && row.SelectedChoice?.IsLegacy == false ? row.SelectedChoice.Code : value);
		}).ToList();
		if (extra != null) edits.Add(extra);
		if (edits.Count > 0) TemplatePartAttributes.Apply(_allParts, Parts, edits);
	}
}
