using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Converters;

public sealed class LocationIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var icon = value switch
        {
            SidebarItemViewModel { VolumeType: DriveType.Removable } => "Removable",
            SidebarItemViewModel { VolumeType: DriveType.Network } => "GlobeDesktop",
            SidebarItemViewModel { VolumeType: not null } => "HardDrive",
            SidebarItemViewModel { KnownFolder: KnownFolderKind.Desktop } => "Desktop",
            SidebarItemViewModel { KnownFolder: KnownFolderKind.Downloads } => "Download",
            SidebarItemViewModel { KnownFolder: KnownFolderKind.Music } => "Music",
            SidebarItemViewModel { KnownFolder: KnownFolderKind.Pictures } => "Image",
            SidebarItemViewModel { KnownFolder: KnownFolderKind.Videos } => "Play",
            string path => Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg" => "Image",
                ".mp4" or ".mkv" or ".mov" or ".avi" => "Play",
                ".wav" or ".mp3" or ".ogg" or ".flac" => "Music",
                ".csv" or ".xlsx" or ".xls" or ".ods" => "Table",
                ".zip" or ".rar" or ".7z" or ".gz" => "FolderZip",
                ".txt" or ".md" or ".rtf" => "TextBulletList",
                _ => "Document"
            },
            _ => "Document"
        };
        return Application.Current is { } app &&
               app.TryGetResource($"HelixIcon{icon}Geometry", app.ActualThemeVariant, out var resource)
            ? resource : null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
