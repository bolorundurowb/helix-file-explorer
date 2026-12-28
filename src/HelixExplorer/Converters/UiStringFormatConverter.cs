using System.Globalization;
using Avalonia.Data.Converters;
using HelixExplorer.Localization;

namespace HelixExplorer.Converters;

public sealed class UiStringFormatConverter : IValueConverter
{
    public static UiStringFormatConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        parameter is string key ? UiStrings.Format(key, value) : value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
