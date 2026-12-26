namespace HelixExplorer.Core.FileSystem;

/// <param name="Exclusions">Names, wildcard patterns, paths relative to a root, or full paths.</param>
public sealed record DuplicateScanOptions(
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> Exclusions,
    bool IncludeHidden = false,
    int MaxConcurrency = 4);

/// <param name="FilesToVerify">Zero until the folder scan has finished.</param>
/// <param name="VerifiedFraction">Share of the bytes to verify that has been read, from 0 to 1.</param>
public readonly record struct DuplicateScanProgress(
    int FilesScanned,
    int FilesVerified,
    int FilesToVerify,
    double VerifiedFraction);

public enum DuplicateScanIssueKind
{
    Unreadable,
    Changed,
    OnlineOnly,
    UnknownStorage,
}

public sealed record DuplicateScanIssue(string Path, DuplicateScanIssueKind Kind);

/// <param name="CopyIndex">Locations that share an index are hard links to one stored copy.</param>
/// <param name="LinkCount">All hard links to the stored copy, including any outside the scanned folders.</param>
public sealed record DuplicateLocation(string FullPath, DateTime ModifiedUtc, int CopyIndex, uint LinkCount);

/// <summary>Files whose contents were read and found to be identical.</summary>
public sealed record DuplicateGroup(long SizeBytes, string ContentHash, IReadOnlyList<DuplicateLocation> Locations)
{
    public int CopyCount => Locations.Select(location => location.CopyIndex).Distinct().Count();

    /// <summary>The most space that can be freed while one stored copy remains.</summary>
    public long ReclaimableBytes
        => SizeBytes * Math.Min(CopyCount - 1, Locations.GroupBy(location => location.CopyIndex).Count(CanFree));

    /// <summary>Space freed by removing the given locations. A stored copy is freed only with its last hard link.</summary>
    public long GetFreedBytes(IReadOnlySet<string> removedPaths)
        => SizeBytes * Locations
            .Where(location => removedPaths.Contains(location.FullPath))
            .GroupBy(location => location.CopyIndex)
            .Count(CanFree);

    /// <summary>
    /// Every location except the oldest stored copy. Copies with a hard link outside the scanned
    /// folders are left out because removing them frees nothing.
    /// </summary>
    public IReadOnlyList<DuplicateLocation> GetExtraLocations()
        => [.. Locations
            .GroupBy(location => location.CopyIndex)
            .OrderBy(CanFree)
            .ThenBy(copy => copy.Min(location => location.ModifiedUtc))
            .ThenBy(copy => copy.Key)
            .Skip(1)
            .Where(CanFree)
            .SelectMany(copy => copy)];

    /// <summary>
    /// Drops deleted and no longer confirmed locations, or returns null when no duplicate remains.
    /// </summary>
    public DuplicateGroup? Without(IReadOnlySet<string> deletedPaths, IReadOnlySet<string> unconfirmedPaths)
    {
        var deletedLinks = Locations
            .Where(location => deletedPaths.Contains(location.FullPath))
            .CountBy(location => location.CopyIndex)
            .ToDictionary();
        var remaining = this with
        {
            Locations = [.. Locations
                .Where(location => !deletedPaths.Contains(location.FullPath)
                    && !unconfirmedPaths.Contains(location.FullPath))
                .Select(location => location with
                {
                    LinkCount = location.LinkCount - (uint)deletedLinks.GetValueOrDefault(location.CopyIndex),
                })],
        };
        return remaining.CopyCount > 1 ? remaining : null;
    }

    private static bool CanFree(IGrouping<int, DuplicateLocation> copy) => copy.Count() >= copy.First().LinkCount;
}

public sealed record DuplicateScanResult(
    IReadOnlyList<DuplicateGroup> Groups,
    IReadOnlyList<DuplicateScanIssue> Issues,
    int FilesScanned);

public sealed record DuplicateRemovalRequest(DuplicateGroup Group, IReadOnlySet<string> Paths);

/// <param name="Approved">Paths that still match a copy which will remain.</param>
/// <param name="Rejected">
/// Paths that changed, vanished, or have no confirmed copy left behind. Includes unselected paths that
/// were read as a possible remaining copy and no longer match.
/// </param>
public sealed record DuplicateRemovalCheck(IReadOnlyList<string> Approved, IReadOnlyList<string> Rejected);
