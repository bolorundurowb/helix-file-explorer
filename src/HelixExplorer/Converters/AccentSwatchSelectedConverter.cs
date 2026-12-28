using System.Globalization;
using Avalonia.Data.Converters;
using HelixExplorer.Views;

namespace HelixExplorer.Converters;

/// <summary>
/// Null accent is the default/OS swatch. A stored colour selects only the matching swatch.
/// </summary>
public sealed class AccentSwatchSelectedConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => AccentSwatchSelection.Matches(value, parameter as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
