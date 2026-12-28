using System.Globalization;
using Avalonia.Data.Converters;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Converters;

public sealed class UpdatePackageConverter : IValueConverter
{
    public static UpdatePackageConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is ReleaseDownload download ? SettingsPageViewModel.FormatPackageDetails(download) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
