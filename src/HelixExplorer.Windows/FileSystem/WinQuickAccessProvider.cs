using HelixExplorer.Core.Localization;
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
        Add(result, KnownFolderKind.Desktop, DomainStrings.Get("Desktop"));
        Add(result, KnownFolderKind.Downloads, DomainStrings.Get("Downloads"));
        Add(result, KnownFolderKind.Documents, DomainStrings.Get("Documents"));
        Add(result, KnownFolderKind.Music, DomainStrings.Get("Music"));
        Add(result, KnownFolderKind.Pictures, DomainStrings.Get("Pictures"));
        Add(result, KnownFolderKind.Videos, DomainStrings.Get("Videos"));
        Add(result, KnownFolderKind.RecycleBin, DomainStrings.Get("RecycleBin"), isDirectory: false);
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
