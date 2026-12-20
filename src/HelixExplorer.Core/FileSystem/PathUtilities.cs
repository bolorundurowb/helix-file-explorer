using System.Text;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

public static class PathUtilities
{
    public static IPathIdentity Identity { get; set; } = new DefaultPathIdentity();
    public static StringComparer PathComparer { get; } = new IdentityComparer();

    public static string GetPathKey(string path)
    {
        var normalized = NormalizePath(path);
        var kind = Classify(path);
        if (kind == PathKind.Archive &&
            ArchivePath.TryParse(normalized, out var host, out var inner))
        {
            if (ArchivePath.GetEntryComparison(host) == StringComparison.OrdinalIgnoreCase)
                inner = inner.ToUpperInvariant();
            return ArchivePath.Combine(GetPathKey(host), inner);
        }

        return kind switch
        {
            PathKind.Physical => !OperatingSystem.IsWindows() && IsLegacyWindowsDrivePath(normalized)
                ? normalized.ToUpperInvariant()
                : Identity.GetKey(normalized),
            PathKind.Unc => normalized.ToUpperInvariant(),
            PathKind.Shell or PathKind.RecycleBin => normalized.TrimEnd('\\', '/').ToUpperInvariant(),
            _ => normalized
        };
    }

    public static StringComparison GetComparison(string path)
    {
        if (ArchivePath.TryParse(path, out var host, out _))
            return ArchivePath.GetEntryComparison(host);
        return (!OperatingSystem.IsWindows() && IsLegacyWindowsDrivePath(path)) || IsUncPath(path)
            ? StringComparison.OrdinalIgnoreCase
            : Identity.GetComparison(path);
    }

    internal static bool IsLegacyWindowsDrivePath(string path) =>
        path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        (path.Length == 2 || path[2] is '\\' or '/');

    private sealed class IdentityComparer : StringComparer
    {
        public override int Compare(string? x, string? y) =>
            string.CompareOrdinal(x is null ? null : GetPathKey(x), y is null ? null : GetPathKey(y));
        public override bool Equals(string? x, string? y) => PathsEqual(x, y);
        // The mounted filesystem's identity rules can change while a cache is still alive.
        // A case-folded, Unicode-normalised hash remains valid under either policy.
        public override int GetHashCode(string obj)
        {
            var normalized = NormalizePath(obj);
            if (Classify(obj) is PathKind.Shell or PathKind.RecycleBin)
                normalized = normalized.TrimEnd('\\', '/');
            if (OperatingSystem.IsWindows() && Identity is DefaultPathIdentity)
                return StringComparer.OrdinalIgnoreCase.GetHashCode(normalized);
            try
            {
                normalized = normalized.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                // An invalid path can still be a key while reporting an operation failure.
            }

            return StringComparer.OrdinalIgnoreCase.GetHashCode(normalized);
        }
    }

    private sealed class DefaultPathIdentity : IPathIdentity
    {
        public string GetKey(string normalizedPath) => OperatingSystem.IsWindows()
            ? normalizedPath.ToUpperInvariant()
            : normalizedPath;

        public StringComparison GetComparison(string path) => OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        public bool IsSameVolume(string source, string destination)
        {
            if (!OperatingSystem.IsWindows())
                return false;

            return string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    public static PathKind Classify(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return PathKind.Empty;

        if (string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal))
            return PathKind.Home;

        if (ArchivePath.IsVirtual(path))
            return PathKind.Archive;

        if (ShellPath.IsRecycleBin(path))
            return PathKind.RecycleBin;

        if (ShellPath.IsShellPath(path))
            return PathKind.Shell;

        if (path.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("afp://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("nfs://", StringComparison.OrdinalIgnoreCase))
            return PathKind.Remote;

        if (IsUncPath(path))
            return PathKind.Unc;

        return PathKind.Physical;
    }

    /// <remarks>
    /// Only paths of the same <see cref="PathKind"/> can be related; a physical folder and an
    /// archive virtual folder are never considered related.
    /// </remarks>
    public static bool IsSameOrChildPath(string directory, string path)
    {
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(path))
            return false;

        var kind = Classify(directory);
        if (kind != Classify(path))
            return false;

        return kind switch
        {
            PathKind.Archive => IsSameOrChildArchivePath(directory, path),
            PathKind.Shell or PathKind.RecycleBin =>
                string.Equals(directory.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase),
            PathKind.Unc or PathKind.Physical => IsSameOrChildFileSystemPath(directory, path, kind),
            _ => false
        };
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (ReferenceEquals(a, b))
            return true;

        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b);

        var kindA = Classify(a);
        var kindB = Classify(b);
        if (kindA != kindB)
            return false;

        if (OperatingSystem.IsWindows() && Identity is DefaultPathIdentity
            && kindA is PathKind.Physical or PathKind.Unc)
            return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

        return string.Equals(GetPathKey(a), GetPathKey(b), StringComparison.Ordinal);
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;

        var kind = Classify(path);
        return kind switch
        {
            PathKind.Archive => NormalizeArchivePath(path),
            PathKind.Shell or PathKind.RecycleBin => path,
            PathKind.Unc => NetworkPath.Normalize(path),
            PathKind.Physical => NormalizePhysicalPath(path),
            _ => path
        };
    }

    public static bool IsDriveRoot(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var normalized = path.TrimEnd('\\', '/');
        return normalized.Length == 2
               && char.IsLetter(normalized[0])
               && normalized[1] == ':';
    }

    public static bool IsUncPath(string? path)
        => NetworkPath.IsUnc(path);

    /// <summary>
    /// True when both paths resolve to the same drive root (or the same UNC share root).
    /// <see cref="Directory.Move"/> requires this; otherwise the caller should copy then delete.
    /// </summary>
    public static bool IsSameVolume(string source, string destination)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destination))
            return false;

        try
        {
            var normalizedSource = NormalizePath(source);
            var normalizedDestination = NormalizePath(destination);
            if (IsLegacyWindowsDrivePath(normalizedSource) || IsLegacyWindowsDrivePath(normalizedDestination))
                return IsLegacyWindowsDrivePath(normalizedSource) && IsLegacyWindowsDrivePath(normalizedDestination)
                    && string.Equals(normalizedSource[..2], normalizedDestination[..2], StringComparison.OrdinalIgnoreCase);
            if (IsUncPath(normalizedSource) || IsUncPath(normalizedDestination))
                return NetworkPath.HasShare(normalizedSource) && NetworkPath.HasShare(normalizedDestination)
                    && string.Equals(NetworkPath.GetServer(normalizedSource), NetworkPath.GetServer(normalizedDestination), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(NetworkPath.GetShare(normalizedSource), NetworkPath.GetShare(normalizedDestination), StringComparison.OrdinalIgnoreCase);
            return Identity.IsSameVolume(normalizedSource, normalizedDestination);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Orders paths so that a nested path always precedes the path that contains it, leaving unrelated
    /// paths in their original relative order.
    /// </summary>
    /// <remarks>
    /// Undo deletes children before parents: recycling a parent first would take its children with it,
    /// and the child's own recycle would then fail on a path that no longer exists. Sorting by segment
    /// depth achieves this without an O(n²) containment check, because a contained path always has more
    /// segments than its container. The sort is stable, so siblings keep the caller's order.
    /// </remarks>
    public static IReadOnlyList<string> OrderDeepestFirst(IReadOnlyList<string> paths)
    {
        if (paths.Count < 2)
            return paths;

        return [.. paths.OrderByDescending(SegmentDepth)];
    }

    /// <summary>
    /// Inverse of <see cref="OrderDeepestFirst"/>: containers before the paths nested inside them.
    /// </summary>
    /// <remarks>
    /// Restoring from the recycle bin needs the opposite order to deleting — a child cannot be restored
    /// into a parent directory that has not been recreated yet.
    /// </remarks>
    public static IReadOnlyList<string> OrderShallowestFirst(IReadOnlyList<string> paths)
    {
        if (paths.Count < 2)
            return paths;

        return [.. paths.OrderBy(SegmentDepth)];
    }

    private static int SegmentDepth(string path)
    {
        var normalized = NormalizePath(path);
        if (string.IsNullOrEmpty(normalized))
            return 0;

        var depth = 0;
        foreach (var c in normalized)
        {
            if (c == '/' || (c == '\\' && (IsLegacyWindowsDrivePath(normalized) || IsUncPath(normalized) || OperatingSystem.IsWindows())))
                depth++;
        }

        return depth;
    }

    private static bool IsSameOrChildFileSystemPath(string directory, string path, PathKind kind)
    {
        // GetFullPath rejects bare "\\" and "\\server", and the fallback trim collapses "\\" to "".
        var dir = kind == PathKind.Unc ? NetworkPath.Normalize(directory) : NormalizePhysicalPath(directory);
        var candidate = kind == PathKind.Unc ? NetworkPath.Normalize(path) : NormalizePhysicalPath(path);

        if (PathsEqual(dir, candidate))
            return true;

        var separator = kind == PathKind.Unc || IsLegacyWindowsDrivePath(dir) ? '\\' : Path.DirectorySeparatorChar;
        var directoryKey = GetPathKey(dir);
        var candidateKey = GetPathKey(candidate);
        if (!directoryKey.EndsWith(separator))
            directoryKey += separator;

        return candidateKey.StartsWith(directoryKey, StringComparison.Ordinal)
               && candidateKey.Length > directoryKey.Length;
    }

    private static bool IsSameOrChildArchivePath(string directory, string path)
    {
        if (!ArchivePath.TryParse(directory, out var dirArchive, out var dirInner) ||
            !ArchivePath.TryParse(path, out var pathArchive, out var pathInner))
        {
            return false;
        }

        if (!PathsEqual(dirArchive, pathArchive))
            return false;

        var dirInnerNorm = dirInner.Replace('\\', '/').Trim('/');
        var pathInnerNorm = pathInner.Replace('\\', '/').Trim('/');

        if (string.IsNullOrEmpty(dirInnerNorm))
            return true;

        if (string.IsNullOrEmpty(pathInnerNorm))
            return false;

        var comparison = ArchivePath.GetEntryComparison(dirArchive);
        if (string.Equals(dirInnerNorm, pathInnerNorm, comparison))
            return true;

        return pathInnerNorm.StartsWith(dirInnerNorm + "/", comparison);
    }

    private static string NormalizePhysicalPath(string path)
    {
        if (!OperatingSystem.IsWindows() && IsLegacyWindowsDrivePath(path))
        {
            var parts = new List<string>();
            foreach (var part in path[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "..")
                {
                    if (parts.Count > 0)
                        parts.RemoveAt(parts.Count - 1);
                }
                else if (part != ".")
                    parts.Add(part);
            }
            return path[..2] + "\\" + string.Join('\\', parts);
        }
        try
        {
            var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

            // Path.GetFullPath interprets a lone "C:" as the current directory on that drive.
            // Treat it as the drive root instead.
            if (OperatingSystem.IsWindows() && normalized.Length == 2 && normalized[1] == ':')
                normalized += Path.DirectorySeparatorChar;

            var full = Path.GetFullPath(normalized);
            return Path.TrimEndingDirectorySeparator(full);
        }
        catch
        {
            // Path.GetFullPath can throw for paths containing invalid characters. Fall back to a
            // lightweight normalization that at least makes separators consistent.
            var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                                 .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (OperatingSystem.IsWindows() && normalized.Length == 2 && normalized[1] == ':')
                normalized += Path.DirectorySeparatorChar;

            return normalized;
        }
    }

    private static string NormalizeArchivePath(string path)
    {
        if (!ArchivePath.TryParse(path, out var archiveFile, out var inner))
            return path;

        var normalizedArchive = NetworkPath.IsUnc(archiveFile)
            ? NetworkPath.Normalize(archiveFile) : NormalizePhysicalPath(archiveFile);
        var normalizedInner = inner.Replace('\\', '/').Trim('/');

        return string.IsNullOrEmpty(normalizedInner)
            ? ArchivePath.Mount(normalizedArchive)
            : ArchivePath.Combine(normalizedArchive, normalizedInner + "/");
    }
}

public enum PathKind
{
    Empty,
    Home,
    Physical,
    Shell,
    RecycleBin,
    Archive,
    Unc,
    Remote
}
