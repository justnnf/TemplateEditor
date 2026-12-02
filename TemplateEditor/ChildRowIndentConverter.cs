using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TemplateEditor;

internal sealed class ChildRowIndentConverter : IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		return new Thickness(value is int level ? 18 * Math.Max(0, level) : 0, 0, 12, 0);
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
	{
		return Binding.DoNothing;
	}
}
