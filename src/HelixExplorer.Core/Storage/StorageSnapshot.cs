using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Storage;

/// <summary>Sizes recorded at the end of a finished scan, used to show growth later.</summary>
/// <param name="IsPartial">True when some folders could not be read.</param>
/// <param name="IsTruncated">True when only the largest folders were recorded.</param>
/// <param name="FolderBytes">
/// Totals for the folders directly inside the root. Files held directly by the root use <see cref="LooseFilesKey"/>.
/// </param>
public sealed record StorageSnapshot(
    string RootPath,
    DateTimeOffset TakenUtc,
    long TotalBytes,
    bool IsPartial,
    bool IsTruncated,
    IReadOnlyDictionary<string, long> FolderBytes)
{
    public const string LooseFilesKey = "";

    public const int MaxFolders = 1000;

    public static StorageSnapshot FromScan(StorageScan scan, DateTimeOffset takenUtc)
    {
        if (!scan.IsFinished)
            throw new InvalidOperationException("Only a finished scan can be recorded.");

        var root = scan.Root;
        var folders = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [LooseFilesKey] = root.DirectBytes,
        };
        foreach (var child in root.Children.OrderByDescending(child => child.TotalBytes).Take(MaxFolders))
            folders[child.Name] = child.TotalBytes;

        return new StorageSnapshot(
            root.FullPath,
            takenUtc,
            root.TotalBytes,
            root.IsIncomplete,
            root.Children.Count > MaxFolders,
            folders);
    }

    /// <summary>
    /// Lists what changed since <paramref name="earlier"/>, largest growth first. A folder missing from a
    /// truncated snapshot is left out because its earlier or later size is unknown.
    /// </summary>
    public IReadOnlyList<StorageChange> GetChangesSince(StorageSnapshot earlier)
    {
        var comparer = PathUtilities.GetComparison(RootPath) == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var before = new Dictionary<string, long>(comparer);
        foreach (var (name, bytes) in earlier.FolderBytes)
            before[name] = bytes;

        var changes = new List<StorageChange>();
        foreach (var (name, bytes) in FolderBytes)
        {
            var existed = before.Remove(name, out var previous);
            if (!existed && earlier.IsTruncated)
                continue;

            if (bytes != previous)
                changes.Add(new StorageChange(name, previous, bytes));
        }

        if (!IsTruncated)
        {
            foreach (var (name, previous) in before)
            {
                if (previous != 0)
                    changes.Add(new StorageChange(name, previous, 0));
            }
        }

        changes.Sort((left, right) => right.DeltaBytes.CompareTo(left.DeltaBytes));
        return changes;
    }
}

public readonly record struct StorageChange(string Name, long BeforeBytes, long AfterBytes)
{
    public long DeltaBytes => AfterBytes - BeforeBytes;
}
