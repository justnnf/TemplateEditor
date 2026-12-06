using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ArcGIS.Core.Data;

namespace TemplateEditor;

internal sealed class PlacementAttributeEditorFieldState
{
	public string FieldName { get; set; }

	public string Label { get; set; }

	public string TemplateDefault { get; set; }

	public string SchemaDefault { get; set; }

	public string InheritedValue { get; set; }

	public bool HasOverride { get; set; }

	public bool HasConfiguredOrSessionValue { get; set; }

	public FieldType FieldType { get; set; }

	public int Precision { get; set; }

	public int Length { get; set; }

	public bool IsNullable { get; set; }

	public string CurrentValue { get; set; }

	public bool HasDomainValues { get; set; }

	public bool IsEditable { get; set; } = true;

	public List<string> AvailableValues { get; set; } = new List<string>();

	public object GetOverrideValue()
	{
		string value = CurrentValue?.Trim();
		if (string.IsNullOrEmpty(value))
		{
			if (!IsNullable)
				throw new FormatException("A value is required.");
			return null;
		}

		if (HasDomainValues)
		{
			return AvailableValues.FirstOrDefault(option => string.Equals(option, value, StringComparison.OrdinalIgnoreCase))
				?? throw new FormatException("Choose a value from the list.");
		}

		var culture = CultureInfo.CurrentCulture;
		const NumberStyles decimalStyle = NumberStyles.Float;
		return FieldType switch
		{
			FieldType.SmallInteger => short.Parse(value, NumberStyles.Integer, culture),
			FieldType.Integer => int.Parse(value, NumberStyles.Integer, culture),
			FieldType.BigInteger => ParseBigInteger(value, culture),
			FieldType.Single when float.TryParse(value, decimalStyle, culture, out float number) && float.IsFinite(number) => number,
			FieldType.Double when double.TryParse(value, decimalStyle, culture, out double number) && double.IsFinite(number) => number,
			FieldType.Single or FieldType.Double => throw new FormatException("Enter a finite number."),
			FieldType.Date => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
			FieldType.DateOnly => DateOnly.Parse(value, CultureInfo.InvariantCulture),
			FieldType.TimeOnly => TimeOnly.Parse(value, CultureInfo.InvariantCulture),
			FieldType.TimestampOffset => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture),
			FieldType.GUID => Guid.Parse(value),
			FieldType.String when Length > 0 && value.Length > Length =>
				throw new FormatException($"Enter at most {Length} characters."),
			_ => value
		};
	}

	private static long ParseBigInteger(string value, CultureInfo culture)
	{
		long number = long.Parse(value, NumberStyles.Integer, culture);
		const long limit = 9007199254740991;
		if (number < -limit || number > limit)
			throw new OverflowException($"Enter a whole number between {-limit} and {limit}.");
		return number;
	}
}
