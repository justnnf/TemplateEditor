using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace TemplateEditor.Administration;

internal sealed class CapturedTemplatePart : INotifyPropertyChanged
{
	private int _order;
	public event PropertyChangedEventHandler PropertyChanged;
	public int Order { get => _order; set { _order = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Order))); } }
	public string Key { get; init; }
	private string _templatePartName;
	public string TemplatePartName { get => _templatePartName; set { if (_templatePartName == value) return; _templatePartName = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TemplatePartName))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label))); } }
	private string _status = "Active";
	public string Status { get => _status; set { value = TemplatePublicationStatus.Normalize(value); if (_status == value) return; _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); PropertyChanged?.Invoke(this, new(nameof(StatusChoices))); } }
	public string[] StatusChoices => TemplatePublicationStatus.Choices(Status);
	public int OriginalDefinitionIndex { get; init; } = -1;
	public int OriginalReferenceIndex { get; init; } = -1;
	public int OriginalFeatureId { get; init; }
	private string _dataset;
	public string Dataset
	{
		get => _dataset;
		set
		{
			if (_dataset == value) return;
			_dataset = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Dataset)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
		}
	}
	public string SubtypeLayer { get; init; }
	public string AssetType { get; init; }
	public long ObjectId { get; init; }
	public string GeometryKind { get; init; }
	public string FixedGeometryIssue { get; init; }
	public List<double[]> Coordinates { get; init; } = new();
	public double[] Anchor { get; init; }
	public Dictionary<string, JsonElement> SourceFieldValues { get; init; } = new(StringComparer.OrdinalIgnoreCase);
	public HashSet<string> AllowedFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
	private string _defaultsJson;
	private string _baselineDefaults;
	internal bool SubtypeChanged => ReadField(_defaultsJson, _subtypeFieldName) != ReadField(_baselineDefaults, _subtypeFieldName);
	private string _resolvedSubtypeValue;
	private string _subtypeFieldName = "ASSETGROUP";
	public bool RequiresSubtypeRefresh => ReadField(_defaultsJson, _subtypeFieldName) != (_resolvedSubtypeValue ?? ReadField(_baselineDefaults, _subtypeFieldName));
	internal bool HasPendingSubtypeEdit => RequiresSubtypeRefresh || AttributeRows.Any(row => row.IsSubtype && row.HasChanges);
	internal string AttributeSubtype
	{
		get
		{
			string stored = ReadField(DefaultsJson, _subtypeFieldName);
			if (string.IsNullOrWhiteSpace(stored)) return SubtypeLayer ?? "";
			if (!FieldSchemas.TryGetValue(_subtypeFieldName, out var schema)) return stored;
			var value = JsonSerializer.SerializeToElement(stored);
			var choice = schema.Choices.FirstOrDefault(item => item.Matches(value));
			return choice?.Description ?? stored;
		}
	}
	public IReadOnlyDictionary<string, TemplateFieldSchema> FieldSchemas { get; private set; } = new Dictionary<string, TemplateFieldSchema>(StringComparer.OrdinalIgnoreCase);
	private List<TemplateAttributeRow> _attributeRows;
	public string DefaultsJson
	{
		get => _defaultsJson;
		set
		{
			if (_defaultsJson == value) return;
			_baselineDefaults ??= value;
			_defaultsJson = value; _attributeRows = null;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DefaultsJson))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AttributeRows))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableFields)));
		}
	}
	private static string ReadField(string json, string name)
	{
		try
		{
			using var parsed = JsonDocument.Parse(json ?? "{}");
			if (parsed.RootElement.ValueKind != JsonValueKind.Object) return "";
			foreach (var property in parsed.RootElement.EnumerateObject()) if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value.ToString();
			return "";
		}
		catch (JsonException) { return ""; }
	}
	public void ApplyFieldSchemas(IReadOnlyDictionary<string, TemplateFieldSchema> schemas)
	{
		FieldSchemas = schemas;
		_subtypeFieldName = schemas.Values.FirstOrDefault(field => field.IsSubtype)?.Name ?? "ASSETGROUP";
		_resolvedSubtypeValue = ReadField(_defaultsJson, _subtypeFieldName);
		_attributeRows = null;
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AttributeRows))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableFields)));
	}
	public List<TemplateAttributeRow> AttributeRows
	{
		get
		{
			if (_attributeRows != null) return _attributeRows;
			_attributeRows = new();
			try
			{
				using var document = JsonDocument.Parse(DefaultsJson ?? "{}");
				bool validateDomain = SubtypeChanged;
				if (document.RootElement.ValueKind == JsonValueKind.Object)
					foreach (var property in document.RootElement.EnumerateObject())
					{
						FieldSchemas.TryGetValue(property.Name, out var schema);
						var row = new TemplateAttributeRow(property.Name, property.Value, schema, validateDomain);
						row.PropertyChanged += (_, args) => { if (args.PropertyName != nameof(TemplateAttributeRow.Error)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("AttributeEdited")); };
						_attributeRows.Add(row);
					}
			}
			catch (JsonException) { } // Advanced JSON remains available for correcting invalid text.
			return _attributeRows;
		}
	}
	private string _attributeSearchText = "";
	public string AttributeSearchText
	{
		get => _attributeSearchText;
		set
		{
			if (_attributeSearchText == value) return;
			_attributeSearchText = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AttributeSearchText)));
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableFields)));
		}
	}
	public IEnumerable<TemplateFieldSchema> AvailableFields
	{
		get
		{
			return FieldSchemas.Values
				.Where(field => MatchesFieldSearch(field, AttributeSearchText) && field.CanUseAsDefault &&
					!AttributeRows.Any(row => string.Equals(row.Field, field.Name, StringComparison.OrdinalIgnoreCase)))
				.OrderBy(field => field.Alias ?? field.Name, StringComparer.OrdinalIgnoreCase);
		}
	}
	internal static bool MatchesFieldSearch(TemplateFieldSchema field, string searchText)
	{
		string search = searchText?.Trim() ?? "";
		bool Matches(string text) => search.Length == 1
			? text?.StartsWith(search, StringComparison.OrdinalIgnoreCase) == true
			: text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
		return search.Length == 0 || Matches(field.Alias) || Matches(field.Name);
	}
	public void AddAttribute(TemplateFieldSchema field)
	{
		if (field == null || !FieldSchemas.TryGetValue(field.Name, out var actual) || !actual.CanUseAsDefault) throw new ArgumentException("Choose an editable field from the matching map dataset.");
		CommitAttributeEdits(validateSchema: false);
		var node = JsonNode.Parse(DefaultsJson ?? "{}").AsObject();
		if (node.Any(item => string.Equals(item.Key, field.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("This field is already included.");
		JsonElement value = SourceFieldValues.TryGetValue(field.Name, out var source) ? source : JsonSerializer.SerializeToElement<object>(field.DataType == "String" && !field.IsCodedDomain && field.Choices.Count == 0 ? "" : null);
		node[field.Name] = JsonNode.Parse(value.GetRawText());
		AllowedFields.Add(field.Name);
		DefaultsJson = node.ToJsonString(TemplateJsonValues.Indented);
	}
	public void RemoveAttribute(TemplateAttributeRow row)
	{
		if (row == null) return;
		if (row.IsSubtype || row.Field.Equals("ASSETGROUP", StringComparison.OrdinalIgnoreCase) || row.Field.Equals("ASSETTYPE", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Asset group and asset type are retained for placement.");
		var changes = AttributeRows.Where(item => !ReferenceEquals(item, row) && item.HasChanges).Select(item => (item.Field, Value: item.ReadValue())).ToArray();
		var node = JsonNode.Parse(DefaultsJson ?? "{}").AsObject();
		node.Remove(row.Field);
		foreach (var change in changes) node[change.Field] = JsonNode.Parse(change.Value.GetRawText());
		DefaultsJson = node.ToJsonString(TemplateJsonValues.Indented);
	}

	public void CommitAttributeEdits(bool validateSchema = true)
	{
		if (validateSchema && SubtypeChanged) foreach (var row in AttributeRows.Where(row => row.HasDomain)) row.ReadValue();
		if (_attributeRows?.Any(row => row.HasChanges) == true)
		{
			var changes = _attributeRows.Where(row => row.HasChanges).Select(row => (row.Field, Value: row.ReadValue())).ToArray();
			var node = JsonNode.Parse(DefaultsJson).AsObject();
			foreach (var change in changes) node[change.Field] = JsonNode.Parse(change.Value.GetRawText());
			DefaultsJson = node.ToJsonString(TemplateJsonValues.Indented);
		}
		if (!validateSchema || FieldSchemas.Count == 0) return;
		using var current = JsonDocument.Parse(DefaultsJson ?? "{}");
		using var original = JsonDocument.Parse(_baselineDefaults ?? "{}");
		foreach (var property in current.RootElement.EnumerateObject())
		{
			if (original.RootElement.TryGetProperty(property.Name, out var old) && TemplateJsonValues.Equal(JsonNode.Parse(old.GetRawText()), JsonNode.Parse(property.Value.GetRawText()))) continue;
			if (!FieldSchemas.TryGetValue(property.Name, out var schema)) throw new FormatException($"{property.Name} is not a field in the map dataset.");
			if (!schema.IsEditable) throw new FormatException($"{schema.Alias ?? property.Name} is read-only.");
			string error = schema.Validate(property.Value);
			if (!string.IsNullOrEmpty(error)) throw new FormatException((schema.Alias ?? property.Name) + ": " + error);
		}
	}
	public string ResolveSubtypeName(JsonElement defaults)
	{
		var field = FieldSchemas.Values.FirstOrDefault(field => field.IsSubtype);
		if (field == null) return SubtypeLayer;
		foreach (var property in defaults.EnumerateObject())
		{
			if (!string.Equals(property.Name, field.Name, StringComparison.OrdinalIgnoreCase)) continue;
			var choice = field.Choices.FirstOrDefault(choice => choice.Matches(property.Value));
			if (choice == null || choice.Matches(JsonSerializer.SerializeToElement(ReadField(_baselineDefaults, field.Name)))) return SubtypeLayer;
			return choice.Description;
		}
		return SubtypeLayer;
	}
	public string Label => TemplatePartName ?? $"{Dataset} / {SubtypeLayer} / {AssetType} (OID {ObjectId})";
	public bool IsSpatial => GeometryKind is "Point" or "Line" or "Polygon";
}

internal sealed record CapturedTemplateAssociation(string Type, string FromKey, string ToKey, int FromTerminal, int ToTerminal);

internal sealed class TemplateCapture
{
	public List<CapturedTemplatePart> Parts { get; } = new();
	public List<CapturedTemplateAssociation> Associations { get; } = new();
	public List<string> Notes { get; } = new();
	public HashSet<string> SelectedPartKeys { get; } = new(StringComparer.Ordinal);
	public List<string> ExcludedAssociations { get; } = new();
	public string Units { get; set; }

	public string ReviewText()
	{
		if (Parts.Count == 0) return "";
		var labels = Parts.ToDictionary(part => part.Key, part => part.Label);
		var lines = new List<string> { $"{SelectedPartKeys.Count} selected, {Parts.Count - SelectedPartKeys.Count} added through containment, {Associations.Count} internal {(Associations.Count == 1 ? "association" : "associations")}." };
		lines.AddRange(Parts.Select(part => (SelectedPartKeys.Contains(part.Key) ? "Selected: " : "Contained: ") + part.Label));
		lines.AddRange(Associations.Select(link => $"{link.Type}: {labels[link.FromKey]} to {labels[link.ToKey]}"));
		lines.AddRange(ExcludedAssociations.Select(link => "Excluded (endpoint outside capture): " + link));
		return string.Join(Environment.NewLine, lines.Concat(Notes));
	}
}

internal sealed class TemplateCompositionViewModel : INotifyPropertyChanged
{
	private string _name = "";
	private string _description = "";
	private string _category = "";
	private string _roundIncrement = "0.25";
	private bool _useLineStart;
	private CapturedTemplatePart _selectedPart;
	private CapturedTemplatePart _origin;
	private TemplateCapture _capture;
	public bool IsEditing { get; set; }
	public bool IsEditingSimple { get; set; }
	public bool HasLayoutTab => !IsEditingSimple;
	public bool IsReplacingGroup { get; init; }
	public bool IsNameReadOnly => IsReplacingGroup;
	public bool CanSuggestName => !IsEditing && !IsReplacingGroup;
	public bool CanRepairLayerNames => IsEditing && Parts.Any(part => UtilityNetworkLayerNames.HasServicePrefix(part.Dataset));
	private bool _showNotApplicableFields;
	public bool ShowNotApplicableFields { get => _showNotApplicableFields; set { _showNotApplicableFields = value; Changed(); } }
	public bool IsLayoutEditable { get; set; } = true;
	public bool LayoutChanged { get; private set; }
	public bool MembershipChanged { get; private set; }
	public bool OriginChanged { get; private set; }
	public bool HasEdits { get; private set; }
	public string SourceLabel { get; set; }
	public bool IsWorkingLibrary { get; set; }
	private string _schemaStatus = "Map schema is not loaded. Field names and stored value types are shown.";
	public string SchemaStatus { get => _schemaStatus; set { _schemaStatus = value; Changed(); } }
	public ObservableCollection<string> TemplateTypes { get; } = new();
	public void SetTemplateTypes(IEnumerable<string> values)
	{
		TemplateTypes.Clear();
		foreach (string value in values.Append(Category).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase)) TemplateTypes.Add(value);
	}
	public string Heading => IsReplacingGroup ? "Replace group from map selection" : IsEditing ? "Edit template" : "Create template from selection";
	public string CommitLabel => IsEditing || IsReplacingGroup ? "_Save Changes" : "_Save Template";
	public string CaptureInstructions => IsReplacingGroup
		? "Select the full replacement group in the active map, including the parts you want to keep. Capture their features and associations here."
		: "Select source features in the active map, then capture them here.";
	public string SaveHint => IsWorkingLibrary ? "Saved as a SQLite working revision. Production JSON is unchanged." : "Dated backup created before saving changes.";
	public bool IsCreating => !IsEditing;
	private string _geometryMode = "Fixed geometry";
	public string[] GeometryModes { get; } = new[] { "Fixed geometry", "Free draw" };
	public string GeometryMode
	{
		get => _geometryMode;
		set { if (_geometryMode == value) return; _geometryMode = value; Changed(); Changed(nameof(IsFreeDraw)); Changed(nameof(UsesFixedGeometry)); Changed(nameof(CanUseLineStart)); Changed(nameof(OriginLabel)); Changed(nameof(GeometryModeHint)); Changed(nameof(CaptureNotes)); }
	}
	public bool IsFreeDraw => GeometryMode == "Free draw";
	public bool UsesFixedGeometry => !IsFreeDraw;
	public string GeometryModeHint => IsFreeDraw
		? "Every spatial part uses the same new sketch at placement. Captured coordinates are not saved. Attributes, parts and internal associations are retained. All spatial parts must use the same geometry type; table records are supported."
		: Parts.FirstOrDefault(part => !string.IsNullOrEmpty(part.FixedGeometryIssue))?.FixedGeometryIssue ?? "Save the captured shapes and relative positions. Place the finished layout with an insertion point.";
	public string CaptureFieldNames { get; set; } = "";
	private bool _includeAssociations = true;
	public bool IncludeAssociations { get => _includeAssociations; set { _includeAssociations = value; Changed(); } }
	public bool IncludeContained { get; set; } = true;
	public event PropertyChangedEventHandler PropertyChanged;
	public ObservableCollection<CapturedTemplatePart> Parts { get; }
	public ICommand MoveUpCommand { get; }
	public ICommand MoveDownCommand { get; }
	public ICommand SetOriginCommand { get; }
	public ICommand RemoveCommand { get; }
	private bool _useSuggestedName = true, _applyingSuggestedName;
	private HashSet<string> _existingTemplateNames = new(StringComparer.OrdinalIgnoreCase);
	public bool UseSuggestedName { get => CanSuggestName && _useSuggestedName; set { if (!CanSuggestName || _useSuggestedName == value) return; _useSuggestedName = value; Changed(); if (value) UpdateSuggestedName(); } }
	public string NamingHelp => "Auto uses the primary part (part 1): Compatible Unit, then Framing Number or Item Number. Line names add phase and Primary/Secondary. Without an identifier, asset group/type are used. Typing a name switches Auto off.";
	public void SetExistingTemplateNames(IEnumerable<string> names) { _existingTemplateNames = new(names.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()), StringComparer.OrdinalIgnoreCase); UpdateSuggestedName(); }
	private void UpdateSuggestedName()
	{
		if (!UseSuggestedName) return;
		string seed = TemplateNameSuggestions.Suggest(_origin ?? Parts.FirstOrDefault());
		if (seed == null) return; // Keep the last valid suggestion during an incomplete edit.
		string suggestion = seed; int suffix = 2;
		while (seed.Length > 0 && _existingTemplateNames.Contains(suggestion)) suggestion = seed + " (" + suffix++ + ")";
		_applyingSuggestedName = true;
		try { Name = suggestion; } finally { _applyingSuggestedName = false; }
	}
	public string Name { get => _name; set { if (_name == value) return; if (!IsEditing && !_applyingSuggestedName) UseSuggestedName = false; _name = value; if (IsEditingSimple && Parts.Count == 1) Parts[0].TemplatePartName = value; Changed(); } }
	public string Description { get => _description; set { if (_description == value) return; _description = value; Changed(); } }
	private string _templateStatus = "Active";
	public string TemplateStatus
	{
		get => _templateStatus;
		set
		{
			value = TemplatePublicationStatus.Normalize(value);
			if (_templateStatus == value) return;
			_templateStatus = value;
			HasEdits = true;
			MatchPartStatus();
			Changed();
			Changed(nameof(StatusChoices));
			Changed(nameof(CanMatchPartStatus));
		}
	}
	public string[] StatusChoices => TemplatePublicationStatus.Choices(TemplateStatus);
	public bool CanMatchPartStatus => !IsEditingSimple && (TemplateStatus is "Active" or "Obsolete") && Parts.Any(part => part.Status != TemplateStatus);
	public void MatchPartStatus()
	{
		if (TemplateStatus is not ("Active" or "Obsolete")) return;
		foreach (var part in Parts) part.Status = TemplateStatus;
	}
	public string Category { get => _category; set { if (_category == value) return; _category = value; Changed(); } }
	public string RoundIncrement { get => _roundIncrement; set { if (_roundIncrement == value) return; _roundIncrement = value; Changed(); } }
	public bool UseLineStart { get => _useLineStart; set { if (_useLineStart == value) return; _useLineStart = value; LayoutChanged = true; OriginChanged = true; Changed(); Changed(nameof(OriginCoordinates)); } }
	public CapturedTemplatePart SelectedPart { get => _selectedPart; set { _selectedPart = value; Changed(); RefreshActions(); } }
	public bool CanSetOrigin => IsLayoutEditable && SelectedPart?.IsSpatial == true && (SelectedPart != _origin || IsEditing && !OriginChanged && SelectedPart.Anchor.Any(value => value != 0));
	public bool CanRemove
	{
		get
		{
			if (SelectedPart == null || Parts.Count <= 1 || IsEditingSimple) return false;
			if (!IsEditing) return SelectedPart != _origin;
			if (SelectedPart != _origin && SelectedPart.OriginalFeatureId != 1) return true;
			return IsLayoutEditable && Parts.Any(part => part != SelectedPart && part.IsSpatial);
		}
	}
	public bool CanMoveUp => IsLayoutEditable && Parts.IndexOf(SelectedPart) > 1;
	public bool CanMoveDown => IsLayoutEditable && Parts.IndexOf(SelectedPart) > 0 && Parts.IndexOf(SelectedPart) < Parts.Count - 1;
	public bool CanUseLineStart => !IsFreeDraw && IsLayoutEditable && _origin?.GeometryKind == "Line";
	public CapturedTemplatePart Origin => _origin;
	public double[] OriginCoordinates => IsEditing && !OriginChanged || _origin == null ? new[] { 0d, 0d } :
		UseLineStart && _origin.GeometryKind == "Line" ? _origin.Coordinates[0] : _origin.Anchor;
	public string OriginLabel => IsFreeDraw ? "Part 1 drives the placement sketch" : !IsLayoutEditable ? "Sketch-driven geometry is preserved" : _origin == null ? "Capture features to choose an origin" : "Part 1 · " + _origin.Label;
	public string CaptureNotes => (IsFreeDraw ? "Free draw: the preview shows source examples only. Captured coordinates are not stored. " : IsEditing ? "Original geometry precision is retained. " : $"Offsets use {_capture.Units}. X/Y only; Z and M are excluded. ") + string.Join(" ", _capture.Notes);
	public string CaptureReview { get; private set; }
	public bool HasCaptureReview => !string.IsNullOrEmpty(CaptureReview);
	public string AssociationSummary => $"{Parts.Count} parts · {_capture.Associations.Count(item => Parts.Any(part => part.Key == item.FromKey) && Parts.Any(part => part.Key == item.ToKey))} internal associations";
	public string AssociationDetails => string.Join(Environment.NewLine, _capture.Associations
		.Where(item => Parts.Any(part => part.Key == item.FromKey) && Parts.Any(part => part.Key == item.ToKey))
		.Select(item => $"{item.Type}: part {Parts.ToList().FindIndex(part => part.Key == item.FromKey) + 1} to part {Parts.ToList().FindIndex(part => part.Key == item.ToKey) + 1} · terminals {item.FromTerminal} / {item.ToTerminal}"));

	public TemplateCompositionViewModel(TemplateCapture capture, bool isEditing = false, string initialStatus = null)
	{
		IsEditing = isEditing; _useSuggestedName = !isEditing;
		_templateStatus = TemplatePublicationStatus.Normalize(initialStatus);
		_capture = capture ?? throw new ArgumentNullException(nameof(capture));
		Parts = new ObservableCollection<CapturedTemplatePart>(capture.Parts);
		_origin = isEditing ? Parts.FirstOrDefault(part => part.OriginalFeatureId == 1 && part.IsSpatial) : Parts.FirstOrDefault(part => part.IsSpatial);
		if (_origin != null && !isEditing) Parts.Move(Parts.IndexOf(_origin), 0);
		_selectedPart = _origin ?? Parts.FirstOrDefault();
		_category = _origin?.SubtypeLayer ?? "";
		MoveUpCommand = new RelayCommand(_ => Move(-1));
		MoveDownCommand = new RelayCommand(_ => Move(1));
		SetOriginCommand = new RelayCommand(_ => SetOrigin(SelectedPart));
		RemoveCommand = new RelayCommand(_ => RemoveSelected());
		RefreshComposition();
		foreach (var part in Parts) ObservePart(part);
	}

	public void ReplaceCapture(TemplateCapture capture)
	{
		_capture = capture;
		CaptureReview = capture.ReviewText();
		Changed(nameof(CaptureReview));
		Changed(nameof(HasCaptureReview));
		Parts.Clear();
		foreach (var part in capture.Parts) { Parts.Add(part); ObservePart(part); }
		MatchPartStatus();
		_origin = Parts.FirstOrDefault(part => part.IsSpatial);
		if (_origin != null) Parts.Move(Parts.IndexOf(_origin), 0);
		SelectedPart = _origin ?? Parts.FirstOrDefault();
		if (string.IsNullOrWhiteSpace(Category)) Category = _origin?.SubtypeLayer ?? "";
		RefreshComposition();
		Changed(nameof(CaptureNotes)); HasEdits = true;
	}
	private void ObservePart(CapturedTemplatePart part) => part.PropertyChanged += (_, args) =>
	{
		if (!Parts.Contains(part)) return;
		if (args.PropertyName is nameof(CapturedTemplatePart.DefaultsJson) or nameof(CapturedTemplatePart.TemplatePartName) or nameof(CapturedTemplatePart.Dataset) or nameof(CapturedTemplatePart.Status) or "AttributeEdited") HasEdits = true;
		if (args.PropertyName == nameof(CapturedTemplatePart.Dataset)) Changed(nameof(CanRepairLayerNames));
		if (args.PropertyName == nameof(CapturedTemplatePart.TemplatePartName) && IsEditingSimple) Name = part.TemplatePartName;
		if (args.PropertyName == nameof(CapturedTemplatePart.Status) && IsEditingSimple) TemplateStatus = part.Status;
		if (args.PropertyName == nameof(CapturedTemplatePart.Status)) Changed(nameof(CanMatchPartStatus));
		if (args.PropertyName is nameof(CapturedTemplatePart.DefaultsJson) or nameof(CapturedTemplatePart.AttributeRows) or "AttributeEdited") UpdateSuggestedName();
	};

	public void RepairLayerNames()
	{
		if (!CanRepairLayerNames) return;
		string originalName = Name;
		string correctedName = Parts.Any(part => string.Equals(part.Dataset, originalName, StringComparison.OrdinalIgnoreCase))
			? UtilityNetworkLayerNames.Canonical(originalName) : originalName;
		var takenNames = new HashSet<string>(_existingTemplateNames, StringComparer.OrdinalIgnoreCase);
		if (correctedName != originalName && !takenNames.Add(correctedName)) correctedName = originalName;
		var repairedNames = new Dictionary<int, string>();
		foreach (var part in Parts)
		{
			string originalLayer = part.Dataset;
			bool repairLayer = UtilityNetworkLayerNames.HasServicePrefix(originalLayer);
			if (repairLayer) part.Dataset = UtilityNetworkLayerNames.Canonical(originalLayer);

			var segments = (part.TemplatePartName ?? "").Split('|', StringSplitOptions.TrimEntries);
			bool repairFirst = correctedName != originalName &&
				string.Equals(segments[0], originalName, StringComparison.OrdinalIgnoreCase);
			bool repairClass = repairLayer && segments.Length > 1 &&
				string.Equals(segments[1], originalLayer, StringComparison.OrdinalIgnoreCase);
			if (repairFirst) segments[0] = correctedName;
			if (repairClass) segments[1] = PartClassLabel(part.Dataset);
			if (repairedNames.TryGetValue(part.OriginalDefinitionIndex, out var previous))
				part.TemplatePartName = previous;
			else if (repairFirst || repairClass)
			{
				string proposed = string.Join(" | ", segments);
				if ((IsEditingSimple && proposed == correctedName) || takenNames.Add(proposed))
				{
					repairedNames.Add(part.OriginalDefinitionIndex, proposed);
					part.TemplatePartName = proposed;
				}
			}
		}
		if (!IsEditingSimple) Name = correctedName;
	}
	public void MarkClean() { HasEdits = false; LayoutChanged = false; OriginChanged = false; MembershipChanged = false; }

	public void SetOrigin(CapturedTemplatePart part)
	{
		if (!IsLayoutEditable || part == null || !part.IsSpatial || !Parts.Contains(part) || part == _origin && (!IsEditing || OriginChanged || part.Anchor.All(value => value == 0))) return;
		_origin = part;
		Parts.Move(Parts.IndexOf(part), 0);
		SelectedPart = part;
		LayoutChanged = true; OriginChanged = true; HasEdits = true;
		RefreshComposition();
	}

	private void Move(int offset)
	{
		int index = Parts.IndexOf(SelectedPart);
		int target = index + offset;
		// Part 1 is always the explicit origin. Other parts retain the user's order.
		if (!IsLayoutEditable || index <= 0 || target <= 0 || target >= Parts.Count) return;
		var selected = SelectedPart;
		Parts.Move(index, target);
		SelectedPart = selected;
		LayoutChanged = true; HasEdits = true;
		RefreshComposition();
	}

	private void RemoveSelected()
	{
		if (!CanRemove) return;
		int index = Parts.IndexOf(SelectedPart);
		bool removingOrigin = SelectedPart == _origin;
		Parts.Remove(SelectedPart);
		MembershipChanged = true;
		if (removingOrigin) SetOrigin(Parts.First(part => part.IsSpatial));
		SelectedPart = Parts.ElementAtOrDefault(Math.Min(index, Parts.Count - 1));
		RefreshComposition();
		HasEdits = true;
	}

	private void RefreshComposition()
	{
		Changed(nameof(CanRepairLayerNames));
		Changed(nameof(CanMatchPartStatus));
		for (int index = 0; index < Parts.Count; index++) Parts[index].Order = index + 1;
		Changed(nameof(Parts));
		Changed(nameof(Origin));
		Changed(nameof(OriginCoordinates));
		Changed(nameof(OriginLabel));
		Changed(nameof(AssociationSummary));
		Changed(nameof(AssociationDetails));
		Changed(nameof(GeometryModeHint));
		Changed(nameof(CanUseLineStart));
		RefreshActions();
		UpdateSuggestedName();
	}
	private void RefreshActions()
	{
		Changed(nameof(CanSetOrigin)); Changed(nameof(CanRemove)); Changed(nameof(CanMoveUp)); Changed(nameof(CanMoveDown));
	}

	public (List<SimpleTemplate> Definitions, GroupTemplate Group) Build()
	{
		if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Category))
			throw new ArgumentException("Enter a template name and category.");
		if (_origin == null || Parts.Count == 0 || Parts[0] != _origin)
			throw new ArgumentException("Choose a spatial feature as the origin (part 1).");
		if (GeometryMode is not ("Fixed geometry" or "Free draw")) throw new ArgumentException("Choose Fixed geometry or Free draw.");
		if (IsFreeDraw && Parts.Where(part => part.IsSpatial).Select(part => part.GeometryKind).Distinct().Count() != 1)
			throw new ArgumentException("Free draw requires one spatial geometry type. Use fixed geometry for mixed points, lines and polygons, or remove the other spatial parts. Table records can remain.");
		double increment = 0;
		if (!IsFreeDraw && (!double.TryParse(RoundIncrement, NumberStyles.Float, CultureInfo.InvariantCulture, out increment) || !double.IsFinite(increment) || increment <= 0))
			throw new ArgumentException("Enter a positive rounding increment, for example 0.25.");
		double[] anchor = OriginCoordinates;
		var definitions = new List<SimpleTemplate>();
		var group = new GroupTemplate { Name = Name.Trim(), Description = Description?.Trim() ?? "", TemplateType = Category.Trim(), Status = TemplatePublicationStatus.RequireKnown(TemplateStatus), SimpleTemplates = new(), Associations = new() };
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var ids = new Dictionary<string, int>();
		for (int index = 0; index < Parts.Count; index++)
		{
			CapturedTemplatePart part = Parts[index];
			bool customName = !string.IsNullOrWhiteSpace(part.TemplatePartName);
			string name = customName ? part.TemplatePartName.Trim() : CreatePartName(group.Name, part);
			if (!names.Add(name))
			{
				if (customName) throw new ArgumentException($"The simple template name '{name}' is used by more than one captured part. Enter unique names.");
				name += " | Part " + (index + 1).ToString(CultureInfo.InvariantCulture);
				if (!names.Add(name)) throw new ArgumentException("Two captured parts have conflicting generated names.");
			}
			var defaults = ReadDefaults(part);
			definitions.Add(new SimpleTemplate { Name = name, Description = group.Description, TemplateType = group.TemplateType, Status = TemplatePublicationStatus.RequireKnown(part.Status), GroupLayer = part.Dataset, SubtypeLayer = part.ResolveSubtypeName(JsonSerializer.SerializeToElement(defaults)), DefaultFieldValues = defaults });
			var reference = new SimpleTemplateReference { Name = name, FeatureId = index + 1 };
			if (IsFreeDraw)
			{
				if (part.GeometryKind is not ("Point" or "Line" or "Polygon" or "Table")) throw new ArgumentException("Unsupported free-draw geometry type.");
				if (part.GeometryKind == "Point") reference.Location = new() { 0d, 0d };
				else if (part.IsSpatial) reference.SketchType = part.GeometryKind;
				group.SimpleTemplates.Add(reference); ids.Add(part.Key, index + 1); continue;
			}
			if (!string.IsNullOrEmpty(part.FixedGeometryIssue)) throw new ArgumentException(part.FixedGeometryIssue);
			var points = part.Coordinates.Select(point => new List<double>
			{
				Math.Round((point[0] - anchor[0]) / increment, MidpointRounding.ToEven) * increment,
				Math.Round((point[1] - anchor[1]) / increment, MidpointRounding.ToEven) * increment
			}).ToList();
			for (int i = points.Count - 1; i > 0; i--)
				if (points[i].SequenceEqual(points[i - 1])) points.RemoveAt(i);
			if (part.GeometryKind == "Polygon" && points.Count > 1 && points[0].SequenceEqual(points[^1])) points.RemoveAt(points.Count - 1);
			int minimum = part.GeometryKind switch { "Point" => 1, "Line" => 2, "Polygon" => 3, "Table" => 0, _ => throw new ArgumentException("Unsupported geometry type.") };
			if (points.Count < minimum || points.Any(point => point.Any(value => !double.IsFinite(value))))
				throw new ArgumentException($"Rounding collapses or invalidates geometry for {part.Label}. Use a smaller increment.");
			if (part.GeometryKind == "Point") reference.Location = points[0];
			if (part.GeometryKind == "Line") reference.Line = points;
			if (part.GeometryKind == "Polygon")
			{
				double area = points.Select((point, i) => point[0] * points[(i + 1) % points.Count][1] - points[(i + 1) % points.Count][0] * point[1]).Sum();
				if (Math.Abs(area) < 1e-12) throw new ArgumentException($"Rounding collapses the polygon for {part.Label}.");
				reference.Polygon = points;
			}
			group.SimpleTemplates.Add(reference);
			ids.Add(part.Key, index + 1);
		}
		foreach (CapturedTemplateAssociation association in _capture.Associations)
			if (ids.TryGetValue(association.FromKey, out int from) && ids.TryGetValue(association.ToKey, out int to))
				group.Associations.Add(new AssociationObject { Type = association.Type, FromFeatureId = from, ToFeatureId = to, FromTerminal = association.FromTerminal, ToTerminal = association.ToTerminal });
		return (definitions, group);
	}

	private static Dictionary<string, object> ReadDefaults(CapturedTemplatePart part)
	{
		part.CommitAttributeEdits();
		using var document = JsonDocument.Parse(part.DefaultsJson ?? "{}");
		if (document.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Part attributes must be a JSON object.");
		var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
		foreach (JsonProperty property in document.RootElement.EnumerateObject())
		{
			if (!part.AllowedFields.Contains(property.Name) || property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object || !result.TryAdd(property.Name, property.Value.Clone()))
				throw new ArgumentException($"'{property.Name}' is repeated, not an editable source field, or contains a non-scalar value ({part.Label}).");
		}
		return result;
	}

	private static string PartClassLabel(string dataset) => dataset switch
	{
		"ElectricDevice" => "ED", "ElectricLine" => "EL", "ElectricJunction" => "EJ",
		"ElectricJunctionObject" => "EJO", "ElectricEdgeObject" => "EEO",
		"StructureJunction" => "SJ", "StructureBoundary" => "SB", "StructureLine" => "SL", _ => dataset
	};

	private static string CreatePartName(string name, CapturedTemplatePart part)
	{
		string shortName = PartClassLabel(part.Dataset);
		var labels = TemplateNameSuggestions.PartLabels(part);
		string text = string.Join(" | ", new[] { Regex.Replace(name, @"\s+", ""), shortName, labels.Group, labels.Type }.Where(value => !string.IsNullOrWhiteSpace(value)));
		foreach (var replacement in new[] { ("First Phase", "1st PH"), ("Second Phase", "2nd PH"), ("Third Phase", "3rd PH"), ("Conductor Info", "Cond. Info"), ("Three Phase", "3 PH"), ("Two Phase", "2 PH"), ("Single Phase", "1 PH"), ("Overhead", "OH"), ("Underground", "UG") })
			text = Regex.Replace(text, @"\b" + Regex.Escape(replacement.Item1) + @"\b", replacement.Item2, RegexOptions.IgnoreCase);
		return text;
	}

	private void Changed([CallerMemberName] string name = null)
	{
		if (name is nameof(Name) or nameof(Description) or nameof(Category) or nameof(GeometryMode) or nameof(TemplateStatus) or nameof(RoundIncrement) or nameof(UseLineStart)) HasEdits = true;
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}
}
