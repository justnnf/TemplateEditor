using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed class TemplateAttributeRow : INotifyPropertyChanged, IDataErrorInfo
{
	public static string[] Types { get; } = new[] { "Text", "Number", "Boolean", "Null" };
	private string _value;
	private string _type;
	private readonly string _originalValue;
	private readonly string _originalType;
	private readonly JsonElement _original;
	private readonly TemplateFieldSchema _schema;
	private readonly bool _strictDomain;
	private readonly bool _storeDescription;
	private readonly bool _storeStringCode;
	private TemplateDomainChoice _selectedChoice;
	private bool _mixedValueEdited;
	public event PropertyChangedEventHandler PropertyChanged;
	public string Field { get; }
	public string Alias => string.IsNullOrWhiteSpace(_schema?.Alias) ? Field : _schema.Alias;
	public string FieldDetails => Field + (string.IsNullOrWhiteSpace(_schema?.DataType) ? "" : " · " + _schema.DataType) + (CanEdit ? "" : " · Read-only");
	public bool HasDomain => _schema?.IsCodedDomain == true || _schema?.Choices.Count > 0;
	public bool CanEdit => _schema?.IsEditable != false;
	public bool IsSubtype => _schema?.IsSubtype == true;
	public bool HasMixedValues { get; }
	public bool ShowMixedValue => HasMixedValues && !_mixedValueEdited;
	public List<TemplateDomainChoice> Choices { get; } = new();
	public TemplateDomainChoice SelectedChoice
	{
		get => _selectedChoice;
		set
		{
			if (value == null || ReferenceEquals(value, _selectedChoice)) return;
			_selectedChoice = value;
			_mixedValueEdited = true;
			JsonElement stored = DomainValue(value);
			_value = stored.ValueKind == JsonValueKind.String ? stored.GetString() : stored.GetRawText();
			_type = stored.ValueKind switch { JsonValueKind.String => "Text", JsonValueKind.Null => "Null", JsonValueKind.True or JsonValueKind.False => "Boolean", _ => "Number" };
			Changed(); Changed(nameof(Value));
		}
	}
	public string Value { get => _value; set { if (_value == value) return; _value = value; _mixedValueEdited = true; if (_type == "Null" && !string.IsNullOrEmpty(value) && value != "null") _type = "Text"; Changed(); } }
	public string ValueType { get => _type; set { _type = value; if (value == "Null") { _value = "null"; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); } Changed(); } }
	public bool HasChanges => (HasMixedValues && _mixedValueEdited) || _value != _originalValue || _type != _originalType;
	public bool HasError => !string.IsNullOrEmpty(Error);
	public bool IsNotApplicable => !HasError && string.Equals((HasDomain && SelectedChoice?.IsLegacy == false ? SelectedChoice.Description : Value)?.Trim(), "Not Applicable", StringComparison.OrdinalIgnoreCase);
	public string Error { get { if (ShowMixedValue) return ""; try { ReadValue(); return ""; } catch (Exception exception) { return exception.Message; } } }
	public string this[string property] => Error;

	public TemplateAttributeRow(string field, JsonElement value, TemplateFieldSchema schema = null, bool strictDomain = false, bool mixedValues = false)
	{
		Field = field;
		HasMixedValues = mixedValues;
		_original = value.Clone(); _schema = schema; _strictDomain = strictDomain;
		_type = value.ValueKind switch { JsonValueKind.String => "Text", JsonValueKind.Number => "Number", JsonValueKind.True or JsonValueKind.False => "Boolean", JsonValueKind.Null => "Null", _ => "Unsupported" };
		_value = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
		if (schema?.DataType == "String" && !HasDomain && value.ValueKind == JsonValueKind.Number) _type = "Text";
		if (value.ValueKind == JsonValueKind.Null && schema != null && !HasDomain)
		{
			_type = schema.DataType is "SmallInteger" or "Integer" or "BigInteger" or "Single" or "Double" ? "Number" : "Text";
			_value = "";
		}
		_originalValue = _value;
		_originalType = _type;
		if (HasDomain)
		{
			Choices.AddRange(schema.Choices);
			if (schema.IsNullable) Choices.Insert(0, new TemplateDomainChoice(JsonSerializer.SerializeToElement<object>(null), "(Null)"));
			_selectedChoice = Choices.FirstOrDefault(choice => choice.Matches(value));
			// An unset default has no existing representation to preserve.
			_storeDescription = value.ValueKind == JsonValueKind.Null ||
				(value.ValueKind != JsonValueKind.Number && (_selectedChoice == null ||
					string.Equals(value.ToString(), _selectedChoice.Description, StringComparison.OrdinalIgnoreCase)));
			_storeStringCode = value.ValueKind == JsonValueKind.String && !_storeDescription;
			if (mixedValues) { _selectedChoice = null; return; }
			if (_selectedChoice == null)
			{
				_selectedChoice = new TemplateDomainChoice(value.Clone(), value.ToString() + " (not in current domain)", true);
				Choices.Insert(0, _selectedChoice);
			}
		}
	}
	public JsonElement ReadValue()
	{
		if (!HasChanges && _schema?.DataType == "String" && _original.ValueKind == JsonValueKind.Number) return Validate(_original.Clone());
		if (!CanEdit && HasChanges) throw new FormatException($"{Alias} is read-only in the source schema.");
		if (HasDomain)
		{
			if (_selectedChoice?.IsLegacy == true)
			{
				if (_strictDomain || HasChanges) throw new FormatException($"{Alias}: choose a value from the current subtype domain.");
				return _original.Clone();
			}
			return Validate(DomainValue(_selectedChoice));
		}
		if (_original.ValueKind == JsonValueKind.Null && !HasChanges) return Validate(_original.Clone());
		if (string.IsNullOrWhiteSpace(Value) && ValueType == "Number" && _schema?.IsNullable == true) return Validate(JsonSerializer.SerializeToElement<object>(null));
		if (ValueType == "Text") return Validate(JsonSerializer.SerializeToElement(Value ?? ""));
		if (ValueType == "Null") return Validate(JsonSerializer.SerializeToElement<object>(null));
		if (ValueType == "Boolean" && bool.TryParse(Value, out bool boolean)) return Validate(JsonSerializer.SerializeToElement(boolean));
		if (ValueType == "Number")
		{
			try
			{
				using var value = JsonDocument.Parse(Value ?? "");
				if (value.RootElement.ValueKind == JsonValueKind.Number && value.RootElement.TryGetDouble(out double number) && double.IsFinite(number)) return Validate(value.RootElement.Clone());
			}
			catch (JsonException) { }
		}
		throw new FormatException($"{Field}: enter a valid {ValueType.ToLowerInvariant()} value.");
	}
	private JsonElement DomainValue(TemplateDomainChoice choice)
	{
		if (choice == null) throw new FormatException($"{Alias}: choose a domain value.");
		if (choice.Code.ValueKind == JsonValueKind.Null) return choice.Code.Clone();
		if (_storeDescription) return JsonSerializer.SerializeToElement(choice.Description, TemplateJsonValues.Compact);
		if (_storeStringCode) return JsonSerializer.SerializeToElement(choice.Code.ToString(), TemplateJsonValues.Compact);
		return choice.Code.Clone();
	}
	private JsonElement Validate(JsonElement value)
	{
		string error = _schema?.Validate(value);
		if (!string.IsNullOrEmpty(error)) throw new FormatException(Alias + ": " + error);
		return value;
	}
	private void Changed([CallerMemberName] string name = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Error)));
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasError)));
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNotApplicable)));
		if (HasMixedValues) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowMixedValue)));
	}
}
