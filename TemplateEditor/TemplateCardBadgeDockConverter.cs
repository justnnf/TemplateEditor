using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TemplateEditor;

internal sealed class TemplateCardBadgeDockConverter : IValueConverter
{
	// Leave room for a readable text column after the badge stack and its margin.
	private const double SideBadgeMinimumWidth = 210;

	public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
		value is double width && width >= SideBadgeMinimumWidth ? Dock.Right : Dock.Bottom;

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
