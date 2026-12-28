using System.Globalization;
using Avalonia.Data.Converters;
using HelixExplorer.Views;

namespace HelixExplorer.Converters;

public sealed class TerminalGestureConflictConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var message = BuiltInGestureConflict.Describe(value as string);
        if (parameter is "visible")
            return message is not null;

        return message ?? string.Empty;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
