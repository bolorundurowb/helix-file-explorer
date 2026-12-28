using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// Host path percent-encodes <c>!</c>/<c>%</c> so the <c>!</c> delimiter is unambiguous;
/// inner paths use forward slashes and may contain literal <c>!</c>.
/// Nested archive layers are separated by <c>::</c>.
/// </summary>
public static class ArchivePath
{
    public const string Scheme = "archive://";
    public const string NestedSeparator = "::";

    private static readonly HashSet<string> s_extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "rar", "tar", "gz", "bz2", "tgz", "txz", "xz"
    };

    // Windows has historically treated archive member paths as case-insensitive. Keep that
    // behaviour for Windows archives while allowing case-distinct members on macOS.
    internal static StringComparison GetEntryComparison(string archiveFilePath)
        => OperatingSystem.IsWindows() || PathUtilities.IsLegacyWindowsDrivePath(archiveFilePath)
            || NetworkPath.IsUnc(archiveFilePath)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    internal static StringComparer GetEntryComparer(string archiveFilePath)
        => GetEntryComparison(archiveFilePath) == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool IsVirtual(string path)
        => !string.IsNullOrEmpty(path)
           && path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    public static bool IsArchiveFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return false;

        return HasArchiveExtension(path);
    }

    public static bool HasArchiveExtension(string path)
        => s_extensions.Contains(Path.GetExtension(path).TrimStart('.'));

    public static string Mount(string archiveFilePath)
    {
        if (IsVirtual(archiveFilePath))
        {
            var trimmed = archiveFilePath.TrimEnd('/', '\\');
            return trimmed.EndsWith(NestedSeparator, StringComparison.Ordinal) || trimmed.EndsWith('!')
                ? trimmed
                : trimmed + NestedSeparator;
        }

        var normalized = Path.TrimEndingDirectorySeparator(archiveFilePath);
        return Scheme + EscapeHost(normalized) + "!";
    }

    public static string Combine(string archiveFilePath, string innerPath)
    {
        var mounted = Mount(archiveFilePath);
        if (string.IsNullOrEmpty(innerPath))
            return mounted;

        return mounted + innerPath.Replace('\\', '/');
    }

    public static bool TryParse(string virtualPath, out string archiveFile, out string innerPath)
    {
        if (!IsVirtual(virtualPath))
        {
            archiveFile = string.Empty;
            innerPath = string.Empty;
            return false;
        }

        var body = virtualPath[Scheme.Length..];
        var bang = body.IndexOf('!');
        if (bang < 0)
        {
            archiveFile = UnescapeHost(body);
            innerPath = string.Empty;
            return true;
        }

        archiveFile = UnescapeHost(body[..bang]);
        innerPath = body[(bang + 1)..];
        return true;
    }

    public static bool TryParseLayers(
        string virtualPath,
        out string hostArchiveFile,
        out IReadOnlyList<string> nestedArchives,
        out string innerPath)
    {
        if (!TryParse(virtualPath, out hostArchiveFile, out var rawInner))
        {
            nestedArchives = [];
            innerPath = string.Empty;
            return false;
        }

        if (!rawInner.Contains(NestedSeparator, StringComparison.Ordinal))
        {
            nestedArchives = [];
            innerPath = rawInner;
            return true;
        }

        var parts = rawInner.Split(NestedSeparator, StringSplitOptions.None);
        var layers = new List<string>(parts.Length - 1);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var layer = parts[i].Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(layer))
            {
                nestedArchives = [];
                innerPath = string.Empty;
                return false;
            }

            layers.Add(layer);
        }

        nestedArchives = layers;
        innerPath = parts[^1];
        return true;
    }

    public static int GetNestingDepth(string virtualPath)
        => TryParseLayers(virtualPath, out _, out var nestedArchives, out _)
            ? nestedArchives.Count
            : 0;

    public static bool IsNested(string virtualPath) => GetNestingDepth(virtualPath) > 0;

    public static bool IsSafeInnerPath(string? rawKey, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey))
            return false;

        foreach (var ch in rawKey)
        {
            if (ch == '\0' || char.IsControl(ch))
                return false;
        }

        if (rawKey.StartsWith('/') || rawKey.StartsWith('\\'))
            return false;

        var normalized = rawKey.Replace('\\', '/');
        if (normalized.StartsWith("//", StringComparison.Ordinal))
            return false;

        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
            return false;

        var trimmed = normalized.TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed))
            return false;

        var segments = trimmed.Split('/');
        var cleanSegments = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == "..")
                return false;
            if (segment.Contains(':'))
                return false;

            cleanSegments.Add(segment);
        }

        if (cleanSegments.Count == 0)
            return false;

        normalizedPath = string.Join('/', cleanSegments);
        return true;
    }

    public static string NormalizeDirectory(string virtualPath)
    {
        if (!IsVirtual(virtualPath))
            return virtualPath;

        if (virtualPath.EndsWith('/') || virtualPath.EndsWith('\\')
            || virtualPath.EndsWith('!') || virtualPath.EndsWith(NestedSeparator, StringComparison.Ordinal))
            return virtualPath;

        return virtualPath + "/";
    }

    public static string GetParent(string virtualPath)
    {
        if (!TryParseLayers(virtualPath, out var archiveFile, out var nestedArchives, out var inner))
            return virtualPath;

        var trimmedInner = inner.Replace('\\', '/').Trim('/');
        if (nestedArchives.Count == 0)
        {
            if (string.IsNullOrEmpty(trimmedInner))
                return EnsureTrailingSeparator(archiveFile);

            var lastSlash = trimmedInner.LastIndexOf('/');
            if (lastSlash < 0)
                return Mount(archiveFile);

            return Combine(archiveFile, trimmedInner[..lastSlash] + "/");
        }

        var currentMount = BuildMountPrefix(archiveFile, nestedArchives);
        if (!string.IsNullOrEmpty(trimmedInner))
        {
            var lastSlash = trimmedInner.LastIndexOf('/');
            return lastSlash < 0
                ? currentMount
                : currentMount + trimmedInner[..lastSlash] + "/";
        }

        var parentMount = BuildMountPrefix(archiveFile, nestedArchives.Take(nestedArchives.Count - 1));
        var leafArchive = nestedArchives[^1];
        var leafSlash = leafArchive.LastIndexOf('/');
        return leafSlash < 0
            ? parentMount
            : parentMount + leafArchive[..leafSlash] + "/";
    }

    public static IReadOnlyList<ArchiveBreadcrumb> GetBreadcrumbs(string virtualPath)
    {
        if (!TryParseLayers(virtualPath, out var archiveFile, out var nestedArchives, out var inner))
            return Array.Empty<ArchiveBreadcrumb>();

        var crumbs = new List<ArchiveBreadcrumb>
        {
            new(GetArchiveDisplayName(archiveFile), Mount(archiveFile), false)
        };

        var currentMount = Mount(archiveFile);
        foreach (var layer in nestedArchives)
        {
            var layerSegments = layer.Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var layerAccumulator = currentMount;
            for (var i = 0; i < layerSegments.Length; i++)
            {
                layerAccumulator += layerSegments[i];
                var isLayerLeaf = i == layerSegments.Length - 1;
                if (isLayerLeaf)
                {
                    var mountedLayer = layerAccumulator + NestedSeparator;
                    crumbs.Add(new ArchiveBreadcrumb(layerSegments[i], mountedLayer, false));
                    currentMount = mountedLayer;
                }
                else
                {
                    layerAccumulator += "/";
                    crumbs.Add(new ArchiveBreadcrumb(layerSegments[i], layerAccumulator, false));
                }
            }
        }

        var trimmedInner = inner.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(trimmedInner))
        {
            crumbs[^1] = crumbs[^1] with { IsLast = true };
            return crumbs;
        }

        var segments = trimmedInner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var accumulator = currentMount;
        for (var i = 0; i < segments.Length; i++)
        {
            accumulator += segments[i];
            var isLast = i == segments.Length - 1 && !virtualPath.EndsWith('/');
            if (!isLast)
                accumulator += "/";

            crumbs.Add(new ArchiveBreadcrumb(segments[i], accumulator, isLast));
        }

        if (virtualPath.EndsWith('/') || virtualPath.EndsWith('\\'))
            crumbs[^1] = crumbs[^1] with { IsLast = true };

        return crumbs;
    }

    private static string BuildMountPrefix(string hostArchiveFile, IEnumerable<string> nestedArchives)
    {
        var prefix = Mount(hostArchiveFile);
        foreach (var layer in nestedArchives)
            prefix += layer.Replace('\\', '/').Trim('/') + NestedSeparator;

        return prefix;
    }

    public static string EscapeHost(string archiveFilePath)
        => archiveFilePath.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("!", "%21", StringComparison.Ordinal);

    public static string UnescapeHost(string encodedHost)
        => encodedHost.Replace("%21", "!", StringComparison.Ordinal)
            .Replace("%25", "%", StringComparison.Ordinal);

    private static string GetArchiveDisplayName(string archiveFile)
    {
        if (PathUtilities.IsLegacyWindowsDrivePath(archiveFile) || NetworkPath.IsUnc(archiveFile))
        {
            var trimmed = archiveFile.TrimEnd('\\', '/');
            var lastSeparator = trimmed.LastIndexOfAny(['\\', '/']);
            return lastSeparator >= 0 ? trimmed[(lastSeparator + 1)..] : trimmed;
        }

        return Path.GetFileName(Path.TrimEndingDirectorySeparator(archiveFile));
    }

    private static string EnsureTrailingSeparator(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;
        if (path.Length == 2 && path[1] == ':')
            return path + Path.DirectorySeparatorChar;
        if (!path.EndsWith(Path.DirectorySeparatorChar) && !path.EndsWith(Path.AltDirectorySeparatorChar))
            return path + Path.DirectorySeparatorChar;
        return path;
    }
}

public readonly record struct ArchiveBreadcrumb(string DisplayName, string Path, bool IsLast);
