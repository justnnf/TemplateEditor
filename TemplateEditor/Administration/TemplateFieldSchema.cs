using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace TemplateEditor.Administration;

internal sealed record TemplateDomainChoice(JsonElement Code, string Description, bool IsLegacy = false)
{
	public string Label => Code.ValueKind == JsonValueKind.Null || string.Equals(Description, Code.ToString(), StringComparison.Ordinal) ? Description : Description + " [" + Code.ToString() + "]";
	public bool Matches(JsonElement value)
	{
		if (Code.ValueKind == JsonValueKind.Null) return value.ValueKind == JsonValueKind.Null;
		if (value.ValueKind == JsonValueKind.Null) return false;
		if (Code.ValueKind == JsonValueKind.Number && decimal.TryParse(Code.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal code) &&
			decimal.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal candidate) && code == candidate) return true;
		return string.Equals(value.ToString(), Code.ToString(), StringComparison.OrdinalIgnoreCase) ||
			value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), Description, StringComparison.OrdinalIgnoreCase);
	}
}

internal sealed class TemplateFieldSchema
{
	public string Name { get; init; }
	public string DisplayName => (string.IsNullOrWhiteSpace(Alias) ? Name : Alias) + " (" + Name + " · " + DataType + ")";
	public bool CanUseAsDefault => IsEditable && DataType is not ("OID" or "GlobalID" or "Geometry" or "Blob" or "Raster" or "XML") && !TemplateDefaultFields.IsExcluded(Name);
	public string Alias { get; init; }
	public string DataType { get; init; }
	public bool IsEditable { get; init; } = true;
	public bool IsNullable { get; init; } = true;
	public bool IsSubtype { get; init; }
	public bool IsCodedDomain { get; init; }
	public int Length { get; init; }
	public double? Minimum { get; init; }
	public double? Maximum { get; init; }
	public List<TemplateDomainChoice> Choices { get; init; } = new();
	public string Validate(JsonElement value)
	{
		if (value.ValueKind == JsonValueKind.Null) return IsNullable ? "" : "A value is required.";
		if (IsCodedDomain || Choices.Count > 0) return Choices.Any(choice => choice.Matches(value)) ? "" : "Choose a value from the domain.";
		string text = value.ToString();
		if (DataType == "String") return value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ? "Enter text." : Length > 0 && text.Length > Length ? $"Maximum length is {Length}." : "";
		if (DataType is "SmallInteger" or "Integer" or "BigInteger" or "Single" or "Double")
		{
			if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number)) return "Enter a finite number.";
			if (DataType == "Single" && (number < -float.MaxValue || number > float.MaxValue)) return "The number exceeds the field's range.";
			if (DataType is "SmallInteger" or "Integer" or "BigInteger")
			{
				if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer)) return "Enter a whole number.";
				if (DataType == "SmallInteger" && (integer < short.MinValue || integer > short.MaxValue) || DataType == "Integer" && (integer < int.MinValue || integer > int.MaxValue)) return "The number exceeds the field's range.";
			}
			if (Minimum.HasValue && number < Minimum || Maximum.HasValue && number > Maximum) return $"Enter a value between {Minimum} and {Maximum}.";
		}
		if (DataType is "Date" or "TimestampOffset" && !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Enter a valid date/time.";
		if (DataType == "DateOnly" && !DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Enter a valid date.";
		if (DataType == "TimeOnly" && !TimeOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "Enter a valid time.";
		if (DataType is "GUID" or "GlobalID" && !Guid.TryParse(text, out _)) return "Enter a valid GUID.";
		return "";
	}
}
