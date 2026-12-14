using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinQuickAccessProvider(ILogger<WinQuickAccessProvider> logger) : IQuickAccessProvider
{
    public string? GetPath(KnownFolderKind folder)
    {
        try
        {
            return folder switch
            {
                KnownFolderKind.Home => GetKnownPath(Environment.SpecialFolder.UserProfile),
                KnownFolderKind.Desktop => GetKnownPath(Environment.SpecialFolder.DesktopDirectory),
                KnownFolderKind.Documents => GetKnownPath(Environment.SpecialFolder.MyDocuments),
                KnownFolderKind.Downloads => GetDownloadsFolder(),
                KnownFolderKind.Music => GetKnownPath(Environment.SpecialFolder.MyMusic),
                KnownFolderKind.Pictures => GetKnownPath(Environment.SpecialFolder.MyPictures),
                KnownFolderKind.Videos => GetKnownPath(Environment.SpecialFolder.MyVideos),
                KnownFolderKind.RecycleBin => "shell:RecycleBinFolder",
                _ => null
            };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to resolve known folder {Folder}", folder);
            return null;
        }
    }

    // Known folders can be redirected to offline shares. Availability is checked after rendering.
    private static string GetKnownPath(Environment.SpecialFolder folder)
        => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
    {
        var result = new List<(KnownFolderKind, string, string)>(7);
        Add(result, KnownFolderKind.Desktop, "Desktop");
        Add(result, KnownFolderKind.Downloads, "Downloads");
        Add(result, KnownFolderKind.Documents, "Documents");
        Add(result, KnownFolderKind.Music, "Music");
        Add(result, KnownFolderKind.Pictures, "Pictures");
        Add(result, KnownFolderKind.Videos, "Videos");
        Add(result, KnownFolderKind.RecycleBin, "Recycle Bin", isDirectory: false);
        return result;
    }

    private void Add(
        List<(KnownFolderKind, string, string)> list,
        KnownFolderKind kind,
        string displayName,
        bool isDirectory = true)
    {
        var path = GetPath(kind);
        if (string.IsNullOrEmpty(path))
            return;

        list.Add((kind, isDirectory ? EnsureTrailingSeparator(path) : path, displayName));
    }

    private static string GetDownloadsFolder()
    {
        var profile = GetKnownPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(profile) ? string.Empty : Path.Combine(profile, "Downloads");
    }

    private static string EnsureTrailingSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
}
