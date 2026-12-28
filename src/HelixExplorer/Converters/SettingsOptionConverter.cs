using System.Globalization;
using Avalonia.Data.Converters;
using HelixExplorer.Localization;

namespace HelixExplorer.Converters;

public sealed class SettingsOptionConverter : IValueConverter
{
    public static SettingsOptionConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Enum option ? UiStrings.Get($"Option{option}") : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
