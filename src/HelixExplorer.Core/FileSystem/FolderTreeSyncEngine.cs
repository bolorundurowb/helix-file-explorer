using HelixExplorer.Core.Localization;
using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Security.Cryptography;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.FileSystem;

public enum FolderTreeEntryStatus
{
    EqualMetadata,
    VerifiedEqual,
    LeftOnly,
    RightOnly,
    LeftNewer,
    RightNewer,
    SizeMismatch,
    ContentMismatch,
    Conflict,
    Inaccessible,
    CycleSkipped,
}

public enum SyncDirection
{
    LeftToRight,
    RightToLeft,
    NewerWins,
}

public enum SyncAction
{
    Skip,
    CopyLeftToRight,
    CopyRightToLeft,
}

public enum SyncExecutionItemStatus
{
    Copied,
    SkippedSourceChanged,
    Failed,
}

public sealed record FolderTreeCompareOptions(
    bool Recursive = true,
    bool VerifyContent = false,
    string? NameFilter = null,
    bool IncludeHidden = false,
    int MaxConcurrency = 4,
    bool CompareTimestamps = true);

public sealed record FolderTreeCompareProgress(
    string Phase,
    int ScannedItems,
    int HashedFiles,
    string CurrentRelativePath);

public sealed record FolderTreeEntrySide(
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    DateTime ModifiedUtc);

public sealed record FolderTreeEntryComparison(
    string RelativePath,
    bool IsDirectory,
    FolderTreeEntryStatus Status,
    FolderTreeEntrySide? Left,
    FolderTreeEntrySide? Right,
    string? Detail = null);

public sealed record FolderTreeCompareResult(
    string LeftRoot,
    string RightRoot,
    FolderTreeCompareOptions Options,
    IReadOnlyList<FolderTreeEntryComparison> Entries)
{
    public int VerifiedEqualCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.VerifiedEqual);
    public int MetadataEqualCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.EqualMetadata);
    public int LeftOnlyCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.LeftOnly);
    public int RightOnlyCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.RightOnly);
    public int LeftNewerCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.LeftNewer);
    public int RightNewerCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.RightNewer);
    public int SizeMismatchCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.SizeMismatch);
    public int ContentMismatchCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.ContentMismatch);
    public int ConflictCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.Conflict);
    public int InaccessibleCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.Inaccessible);
    public int CycleSkippedCount => Entries.Count(e => e.Status == FolderTreeEntryStatus.CycleSkipped);

    public string SummaryText
    {
        get
        {
            var parts = new List<string>(8);
            var diffs = LeftOnlyCount + RightOnlyCount + LeftNewerCount + RightNewerCount + SizeMismatchCount + ContentMismatchCount;
            if (diffs > 0)
                parts.Add(DomainStrings.Format(diffs == 1 ? "DifferencesOne" : "DifferencesOther", diffs));
            if (ConflictCount > 0)
                parts.Add(DomainStrings.Format(ConflictCount == 1 ? "ConflictsOne" : "ConflictsOther", ConflictCount));
            if (VerifiedEqualCount > 0)
                parts.Add(DomainStrings.Format(VerifiedEqualCount == 1 ? "VerifiedMatchesOne" : "VerifiedMatchesOther", VerifiedEqualCount));
            if (MetadataEqualCount > 0)
                parts.Add(DomainStrings.Format(MetadataEqualCount == 1 ? "MetadataMatchesNotByteVerifiedOne" : "MetadataMatchesNotByteVerifiedOther", MetadataEqualCount));
            if (InaccessibleCount > 0)
                parts.Add(DomainStrings.Format("Inaccessible", InaccessibleCount));
            if (CycleSkippedCount > 0)
                parts.Add(DomainStrings.Format("CycleSkipped", CycleSkippedCount));

            return parts.Count == 0
                ? DomainStrings.Get("NoMatchingEntriesFound")
                : string.Join(" · ", parts);
        }
    }
}

public sealed record FolderSyncPlanItem(
    string RelativePath,
    FolderTreeEntryStatus Status,
    SyncAction Action,
    bool IsConflict,
    bool DefaultIncluded,
    string Reason,
    string? SourcePath,
    string? DestinationPath,
    long SourceSizeBytes,
    DateTime CapturedSourceModifiedUtc);

public sealed record FolderSyncPlan(
    string LeftRoot,
    string RightRoot,
    SyncDirection Direction,
    FolderTreeCompareResult Comparison,
    IReadOnlyList<FolderSyncPlanItem> Items)
{
    public int CopyLeftToRightCount => Items.Count(i => i.Action == SyncAction.CopyLeftToRight);
    public int CopyRightToLeftCount => Items.Count(i => i.Action == SyncAction.CopyRightToLeft);
    public int ConflictCount => Items.Count(i => i.IsConflict);
    public int SkippedCount => Items.Count(i => i.Action == SyncAction.Skip);
}

public sealed record SyncExecutionItemOutcome(
    string RelativePath,
    SyncExecutionItemStatus Status,
    string? Detail = null);

public sealed record SyncExecutionResult(
    int CopiedCount,
    int SourceChangedCount,
    int FailedCount,
    IReadOnlyList<SyncExecutionItemOutcome> Outcomes)
{
    public static SyncExecutionResult Empty { get; } = new(0, 0, 0, []);
}

/// <summary>
/// Abstraction over directory scanning and file streaming so tree comparison and sync revalidation
/// remain portable across desktop OSes and deterministic under unit tests.
/// </summary>
public interface ITreeSyncFileAccessor
{
    IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden);

    string? ResolveCanonicalDirectoryPath(string directoryPath);

    Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken);

    FolderTreeEntrySide? TryStatFile(string filePath);

    Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken);
}

public readonly record struct TreeScannedEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    DateTime ModifiedUtc,
    bool IsReparsePoint);

public sealed class LocalTreeSyncFileAccessor : ITreeSyncFileAccessor
{
    public static LocalTreeSyncFileAccessor Instance { get; } = new();

    public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        foreach (var info in dirInfo.EnumerateFileSystemInfos())
        {
            var attrs = info.Attributes;
            if (!includeHidden && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                continue;

            var isDir = (attrs & FileAttributes.Directory) != 0;
            var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
            long size = 0;
            if (!isDir && info is FileInfo fileInfo)
                size = fileInfo.Length;

            yield return new TreeScannedEntry(
                info.Name,
                info.FullName,
                isDir,
                size,
                info.LastWriteTimeUtc,
                isReparse);
        }
    }

    public string? ResolveCanonicalDirectoryPath(string directoryPath)
    {
        try
        {
            var info = new DirectoryInfo(directoryPath);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return Path.GetFullPath(target?.FullName ?? info.FullName)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Path.GetFullPath(directoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    public async Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65536,
            useAsync: true);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public FolderTreeEntrySide? TryStatFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return null;

            return new FolderTreeEntrySide(info.FullName, IsDirectory: false, info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var sourceInfo = new FileInfo(sourcePath);
        await using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        await using (var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            await src.CopyToAsync(dst, 65536, cancellationToken).ConfigureAwait(false);
        }

        File.SetLastWriteTimeUtc(destinationPath, sourceInfo.LastWriteTimeUtc);
    }
}

/// <summary>
/// Compares two folder trees recursively with optional filtering and bounded-concurrency SHA-256
/// verification, plans copy-only selective synchronisation (never deleting implicitly), and
/// revalidates every source file before writing.
/// </summary>
public sealed class FolderTreeSyncEngine(ITreeSyncFileAccessor? accessor = null)
{
    private readonly ITreeSyncFileAccessor _accessor = accessor ?? LocalTreeSyncFileAccessor.Instance;

    public async Task<FolderTreeCompareResult> CompareAsync(
        string leftRoot,
        string rightRoot,
        FolderTreeCompareOptions? options = null,
        IProgress<FolderTreeCompareProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new FolderTreeCompareOptions();
        var comparer = PathUtilities.GetComparison(leftRoot) == StringComparison.OrdinalIgnoreCase
            && PathUtilities.GetComparison(rightRoot) == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var leftEntries = new Dictionary<string, FolderTreeEntrySide>(comparer);
        var rightEntries = new Dictionary<string, FolderTreeEntrySide>(comparer);
        var issues = new Dictionary<string, (FolderTreeEntryStatus Status, string Detail)>(comparer);
        var scannedCount = 0;

        ScanTree(leftRoot, leftEntries, issues, options, progress, ref scannedCount, cancellationToken);
        ScanTree(rightRoot, rightEntries, issues, options, progress, ref scannedCount, cancellationToken);

        var allRelativePaths = new SortedSet<string>(comparer);
        foreach (var key in leftEntries.Keys)
            allRelativePaths.Add(key);
        foreach (var key in rightEntries.Keys)
            allRelativePaths.Add(key);
        foreach (var key in issues.Keys)
            allRelativePaths.Add(key);

        var comparisons = new List<FolderTreeEntryComparison>(allRelativePaths.Count);
        var hashQueue = new List<(int Index, FolderTreeEntrySide Left, FolderTreeEntrySide Right, string RelativePath)>();

        foreach (var relPath in allRelativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (issues.TryGetValue(relPath, out var issue))
            {
                leftEntries.TryGetValue(relPath, out var leftSide);
                rightEntries.TryGetValue(relPath, out var rightSide);
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    leftSide?.IsDirectory ?? rightSide?.IsDirectory ?? true,
                    issue.Status,
                    leftSide,
                    rightSide,
                    issue.Detail));
                continue;
            }

            if (!MatchesFilter(relPath, options.NameFilter))
                continue;

            var hasLeft = leftEntries.TryGetValue(relPath, out var left);
            var hasRight = rightEntries.TryGetValue(relPath, out var right);

            if (hasLeft && !hasRight)
            {
                if (left!.IsDirectory)
                    continue;
                comparisons.Add(new FolderTreeEntryComparison(relPath, false, FolderTreeEntryStatus.LeftOnly, left, null));
                continue;
            }

            if (!hasLeft && hasRight)
            {
                if (right!.IsDirectory)
                    continue;
                comparisons.Add(new FolderTreeEntryComparison(relPath, false, FolderTreeEntryStatus.RightOnly, null, right));
                continue;
            }

            if (left!.IsDirectory != right!.IsDirectory)
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    IsDirectory: false,
                    FolderTreeEntryStatus.Conflict,
                    left,
                    right,
                    DomainStrings.Get("FileOnOneSideAndFolderOnThe")));
                continue;
            }

            if (left.IsDirectory)
                continue;

            var sameSize = left.SizeBytes == right.SizeBytes;
            var sameTime = left.ModifiedUtc == right.ModifiedUtc;

            if (options.VerifyContent && sameSize)
            {
                var idx = comparisons.Count;
                comparisons.Add(new FolderTreeEntryComparison(relPath, false, FolderTreeEntryStatus.EqualMetadata, left, right));
                hashQueue.Add((idx, left, right, relPath));
                continue;
            }

            if (!options.CompareTimestamps)
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    false,
                    sameSize ? FolderTreeEntryStatus.EqualMetadata : FolderTreeEntryStatus.SizeMismatch,
                    left,
                    right,
                    sameSize ? "Size matches (not byte-verified)" : "Different size"));
                continue;
            }

            if (sameSize && sameTime)
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    false,
                    FolderTreeEntryStatus.EqualMetadata,
                    left,
                    right,
                    DomainStrings.Get("SizeAndTimestampMatchNotByteVerified")));
            }
            else if (!sameSize && sameTime)
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    false,
                    FolderTreeEntryStatus.SizeMismatch,
                    left,
                    right,
                    DomainStrings.Get("SameTimestampDifferentSize")));
            }
            else if (left.ModifiedUtc > right.ModifiedUtc)
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    false,
                    FolderTreeEntryStatus.LeftNewer,
                    left,
                    right,
                    sameSize ? DomainStrings.Get("LeftTimestampIsNewer") : DomainStrings.Get("LeftIsNewerWithDifferentSize")));
            }
            else
            {
                comparisons.Add(new FolderTreeEntryComparison(
                    relPath,
                    false,
                    FolderTreeEntryStatus.RightNewer,
                    left,
                    right,
                    sameSize ? DomainStrings.Get("RightTimestampIsNewer") : DomainStrings.Get("RightIsNewerWithDifferentSize")));
            }
        }

        if (hashQueue.Count > 0)
        {
            var concurrency = Math.Clamp(options.MaxConcurrency, 1, 16);
            using var gate = new SemaphoreSlim(concurrency, concurrency);
            var hashedCount = 0;
            var updates = new ConcurrentDictionary<int, FolderTreeEntryComparison>();

            var tasks = hashQueue.Select(async item =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] leftHash;
                    byte[] rightHash;
                    try
                    {
                        leftHash = await _accessor.ComputeSha256Async(item.Left.FullPath, cancellationToken).ConfigureAwait(false);
                        rightHash = await _accessor.ComputeSha256Async(item.Right.FullPath, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        updates[item.Index] = new FolderTreeEntryComparison(
                            item.RelativePath,
                            false,
                            FolderTreeEntryStatus.Inaccessible,
                            item.Left,
                            item.Right,
                            ex.Message);
                        return;
                    }

                    var identical = leftHash.AsSpan().SequenceEqual(rightHash);
                    var status = identical
                        ? FolderTreeEntryStatus.VerifiedEqual
                        : item.Left.ModifiedUtc == item.Right.ModifiedUtc
                            ? FolderTreeEntryStatus.ContentMismatch
                            : item.Left.ModifiedUtc > item.Right.ModifiedUtc
                                ? FolderTreeEntryStatus.LeftNewer
                                : FolderTreeEntryStatus.RightNewer;

                    var detail = identical
                        ? DomainStrings.Get("VerifiedByteForByteMatchSHA256")
                        : status == FolderTreeEntryStatus.ContentMismatch
                            ? DomainStrings.Get("EqualSizeAndTimestampDifferentSHA256Content")
                            : status == FolderTreeEntryStatus.LeftNewer
                                ? DomainStrings.Get("ContentDiffersLeftIsNewer")
                                : DomainStrings.Get("ContentDiffersRightIsNewer");

                    updates[item.Index] = new FolderTreeEntryComparison(
                        item.RelativePath,
                        false,
                        status,
                        item.Left,
                        item.Right,
                        detail);

                    var done = Interlocked.Increment(ref hashedCount);
                    progress?.Report(new FolderTreeCompareProgress("Verifying content", scannedCount, done, item.RelativePath));
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks).ConfigureAwait(false);

            foreach (var (index, updated) in updates)
                comparisons[index] = updated;
        }

        progress?.Report(new FolderTreeCompareProgress("Complete", scannedCount, hashQueue.Count, string.Empty));
        return new FolderTreeCompareResult(leftRoot, rightRoot, options, comparisons);
    }

    public static FolderSyncPlan BuildPlan(FolderTreeCompareResult comparison, SyncDirection direction)
    {
        ArgumentNullException.ThrowIfNull(comparison);

        var items = new List<FolderSyncPlanItem>(comparison.Entries.Count);
        var needsCollisionCheck = !OperatingSystem.IsWindows()
            || PathUtilities.GetComparison(comparison.LeftRoot) != PathUtilities.GetComparison(comparison.RightRoot);
        var leftCollisions = needsCollisionCheck && direction != SyncDirection.LeftToRight
            ? FindDestinationCollisions(comparison.LeftRoot, comparison.Entries) : null;
        var rightCollisions = needsCollisionCheck && direction != SyncDirection.RightToLeft
            ? FindDestinationCollisions(comparison.RightRoot, comparison.Entries) : null;
        foreach (var entry in comparison.Entries)
        {
            var leftDest = Path.Combine(comparison.LeftRoot, entry.RelativePath);
            var rightDest = Path.Combine(comparison.RightRoot, entry.RelativePath);

            var planItem = entry.Status switch
            {
                FolderTreeEntryStatus.VerifiedEqual => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: false,
                    DefaultIncluded: false,
                    DomainStrings.Get("VerifiedMatchIdenticalContent"),
                    null,
                    null,
                    0,
                    default),

                FolderTreeEntryStatus.EqualMetadata => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: false,
                    DefaultIncluded: false,
                    DomainStrings.Get("MetadataMatchNotByteVerified"),
                    null,
                    null,
                    0,
                    default),

                FolderTreeEntryStatus.Inaccessible => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: true,
                    DefaultIncluded: false,
                    string.IsNullOrWhiteSpace(entry.Detail) ? DomainStrings.Get("InaccessiblePath") : entry.Detail!,
                    null,
                    null,
                    0,
                    default),

                FolderTreeEntryStatus.CycleSkipped => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: false,
                    DefaultIncluded: false,
                    entry.Detail ?? DomainStrings.Get("SkippedTraversalCycle"),
                    null,
                    null,
                    0,
                    default),

                FolderTreeEntryStatus.Conflict => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: true,
                    DefaultIncluded: false,
                    entry.Detail ?? DomainStrings.Get("TypeConflictBetweenLeftAndRight"),
                    null,
                    null,
                    0,
                    default),

                FolderTreeEntryStatus.LeftOnly => direction is SyncDirection.LeftToRight or SyncDirection.NewerWins
                    ? new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyLeftToRight,
                        IsConflict: false,
                        DefaultIncluded: true,
                        DomainStrings.Get("ExistsOnlyOnLeft"),
                        entry.Left!.FullPath,
                        rightDest,
                        entry.Left.SizeBytes,
                        entry.Left.ModifiedUtc)
                    : new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.Skip,
                        IsConflict: false,
                        DefaultIncluded: false,
                        DomainStrings.Get("LeftOnlyKeptUntouchedNeverDeletesImplicitly"),
                        null,
                        null,
                        0,
                        default),

                FolderTreeEntryStatus.RightOnly => direction is SyncDirection.RightToLeft or SyncDirection.NewerWins
                    ? new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyRightToLeft,
                        IsConflict: false,
                        DefaultIncluded: true,
                        DomainStrings.Get("ExistsOnlyOnRight"),
                        entry.Right!.FullPath,
                        leftDest,
                        entry.Right.SizeBytes,
                        entry.Right.ModifiedUtc)
                    : new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.Skip,
                        IsConflict: false,
                        DefaultIncluded: false,
                        DomainStrings.Get("RightOnlyKeptUntouchedNeverDeletesImplicitly"),
                        null,
                        null,
                        0,
                        default),

                FolderTreeEntryStatus.LeftNewer => direction is SyncDirection.LeftToRight or SyncDirection.NewerWins
                    ? new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyLeftToRight,
                        IsConflict: false,
                        DefaultIncluded: true,
                        entry.Detail ?? DomainStrings.Get("LeftFileIsNewer"),
                        entry.Left!.FullPath,
                        rightDest,
                        entry.Left.SizeBytes,
                        entry.Left.ModifiedUtc)
                    : new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyRightToLeft,
                        IsConflict: true,
                        DefaultIncluded: false,
                        DomainStrings.Get("ConflictLeftIsNewerThanRightSource"),
                        entry.Right!.FullPath,
                        leftDest,
                        entry.Right.SizeBytes,
                        entry.Right.ModifiedUtc),

                FolderTreeEntryStatus.RightNewer => direction is SyncDirection.RightToLeft or SyncDirection.NewerWins
                    ? new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyRightToLeft,
                        IsConflict: false,
                        DefaultIncluded: true,
                        entry.Detail ?? DomainStrings.Get("RightFileIsNewer"),
                        entry.Right!.FullPath,
                        leftDest,
                        entry.Right.SizeBytes,
                        entry.Right.ModifiedUtc)
                    : new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyLeftToRight,
                        IsConflict: true,
                        DefaultIncluded: false,
                        DomainStrings.Get("ConflictRightIsNewerThanLeftSource"),
                        entry.Left!.FullPath,
                        rightDest,
                        entry.Left.SizeBytes,
                        entry.Left.ModifiedUtc),

                FolderTreeEntryStatus.SizeMismatch or FolderTreeEntryStatus.ContentMismatch => direction switch
                {
                    SyncDirection.LeftToRight => new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyLeftToRight,
                        IsConflict: true,
                        DefaultIncluded: false,
                        entry.Detail ?? DomainStrings.Get("ContentDiffersWithEqualTimestampConfirmOverwrite"),
                        entry.Left!.FullPath,
                        rightDest,
                        entry.Left.SizeBytes,
                        entry.Left.ModifiedUtc),
                    SyncDirection.RightToLeft => new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.CopyRightToLeft,
                        IsConflict: true,
                        DefaultIncluded: false,
                        entry.Detail ?? DomainStrings.Get("ContentDiffersWithEqualTimestampConfirmOverwrite"),
                        entry.Right!.FullPath,
                        leftDest,
                        entry.Right.SizeBytes,
                        entry.Right.ModifiedUtc),
                    _ => new FolderSyncPlanItem(
                        entry.RelativePath,
                        entry.Status,
                        SyncAction.Skip,
                        IsConflict: true,
                        DefaultIncluded: false,
                        DomainStrings.Get("ConflictBothSidesDifferWithSameTimestampChoose"),
                        null,
                        null,
                        0,
                        default),
                },

                _ => new FolderSyncPlanItem(
                    entry.RelativePath,
                    entry.Status,
                    SyncAction.Skip,
                    IsConflict: false,
                    DefaultIncluded: false,
                    string.Empty,
                    null,
                    null,
                    0,
                    default),
            };

            var collision = planItem.Action switch
            {
                SyncAction.CopyLeftToRight => HasDestinationCollision(comparison.RightRoot, entry.RelativePath, rightCollisions),
                SyncAction.CopyRightToLeft => HasDestinationCollision(comparison.LeftRoot, entry.RelativePath, leftCollisions),
                _ => false
            };
            if (collision)
            {
                planItem = planItem with
                {
                    Status = FolderTreeEntryStatus.Conflict,
                    Action = SyncAction.Skip,
                    IsConflict = true,
                    DefaultIncluded = false,
                    Reason = DomainStrings.Get("DistinctNamesReferToTheSameDestinationOn")
                };
            }
            items.Add(planItem);
        }

        return new FolderSyncPlan(comparison.LeftRoot, comparison.RightRoot, direction, comparison, items);
    }

    private static HashSet<string>? FindDestinationCollisions(string root, IReadOnlyList<FolderTreeEntryComparison> entries)
    {
        // Distinct files or parent folders can alias on the target volume. Walking relative
        // ancestors also catches folder names that were omitted from the comparison results.
        var seen = new Dictionary<string, string>(PathUtilities.PathComparer);
        HashSet<string>? collisions = null;
        foreach (var entry in entries)
        {
            for (string? relative = entry.RelativePath; !string.IsNullOrEmpty(relative); relative = Path.GetDirectoryName(relative))
            {
                var destination = Path.Combine(root, relative);
                if (seen.TryGetValue(destination, out var existing))
                {
                    if (string.Equals(existing, destination, StringComparison.Ordinal))
                        break;
                    collisions ??= new HashSet<string>(PathUtilities.PathComparer);
                    collisions.Add(destination);
                }
                else
                    seen.Add(destination, destination);
            }
        }
        return collisions;
    }

    private static bool HasDestinationCollision(string root, string relativePath, HashSet<string>? collisions)
    {
        if (collisions is null)
            return false;
        for (string? relative = relativePath; !string.IsNullOrEmpty(relative); relative = Path.GetDirectoryName(relative))
        {
            if (collisions.Contains(Path.Combine(root, relative)))
                return true;
        }
        return false;
    }

    public async Task<SyncExecutionResult> ExecutePlanAsync(
        FolderSyncPlan plan,
        IReadOnlySet<string> approvedRelativePaths,
        IFileOperationHistory? history = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(approvedRelativePaths);

        if (approvedRelativePaths.Count == 0)
            return SyncExecutionResult.Empty;

        var outcomes = new List<SyncExecutionItemOutcome>();
        var changes = new List<FileOperationChange>();
        var copied = 0;
        var stale = 0;
        var failed = 0;

        foreach (var item in plan.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (item.Action == SyncAction.Skip
                || string.IsNullOrEmpty(item.SourcePath)
                || string.IsNullOrEmpty(item.DestinationPath)
                || !approvedRelativePaths.Contains(item.RelativePath))
            {
                continue;
            }

            // Revalidate the source file before copying so a file edited after comparison is never overwritten silently.
            var current = _accessor.TryStatFile(item.SourcePath);
            if (current is null
                || current.SizeBytes != item.SourceSizeBytes
                || current.ModifiedUtc != item.CapturedSourceModifiedUtc)
            {
                stale++;
                outcomes.Add(new SyncExecutionItemOutcome(
                    item.RelativePath,
                    SyncExecutionItemStatus.SkippedSourceChanged,
                    DomainStrings.Get("SourceFileChangedOrDisappearedSinceComparisonRe")));
                continue;
            }

            try
            {
                await _accessor.CopyFileAsync(item.SourcePath, item.DestinationPath, cancellationToken).ConfigureAwait(false);
                copied++;
                changes.Add(new FileOperationChange(item.SourcePath, item.DestinationPath));
                outcomes.Add(new SyncExecutionItemOutcome(item.RelativePath, SyncExecutionItemStatus.Copied));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                outcomes.Add(new SyncExecutionItemOutcome(item.RelativePath, SyncExecutionItemStatus.Failed, ex.Message));
            }
        }

        if (changes.Count > 0 && history is not null)
        {
            var label = changes.Count == 1
                ? DomainStrings.Get("SyncOf1Item")
                : DomainStrings.Format("SyncOfItems", changes.Count);
            history.Push(new FileOperationBatch(UndoableOperationKind.Copy, label, changes));
        }

        return new SyncExecutionResult(copied, stale, failed, outcomes);
    }

    private void ScanTree(
        string rootPath,
        Dictionary<string, FolderTreeEntrySide> destination,
        Dictionary<string, (FolderTreeEntryStatus Status, string Detail)> issues,
        FolderTreeCompareOptions options,
        IProgress<FolderTreeCompareProgress>? progress,
        ref int scannedCount,
        CancellationToken cancellationToken)
    {
        var canonicalRoot = _accessor.ResolveCanonicalDirectoryPath(rootPath) ?? rootPath;
        var activeAncestors = new HashSet<string>(PathUtilities.PathComparer) { canonicalRoot };
        ScanDirectory(rootPath, string.Empty, destination, issues, activeAncestors, options, progress, ref scannedCount, cancellationToken);
    }

    private void ScanDirectory(
        string currentDir,
        string relativePrefix,
        Dictionary<string, FolderTreeEntrySide> destination,
        Dictionary<string, (FolderTreeEntryStatus Status, string Detail)> issues,
        HashSet<string> activeAncestors,
        FolderTreeCompareOptions options,
        IProgress<FolderTreeCompareProgress>? progress,
        ref int scannedCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<TreeScannedEntry> children;
        try
        {
            children = _accessor.EnumerateChildren(currentDir, options.IncludeHidden).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var key = string.IsNullOrEmpty(relativePrefix) ? currentDir : relativePrefix;
            issues[key] = (FolderTreeEntryStatus.Inaccessible, ex.Message);
            return;
        }

        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relPath = string.IsNullOrEmpty(relativePrefix)
                ? child.Name
                : Path.Combine(relativePrefix, child.Name);

            scannedCount++;
            if (scannedCount % 25 == 0)
                progress?.Report(new FolderTreeCompareProgress("Scanning", scannedCount, 0, relPath));

            if (child.IsDirectory)
            {
                destination[relPath] = new FolderTreeEntrySide(child.FullPath, IsDirectory: true, 0, child.ModifiedUtc);
                if (!options.Recursive)
                    continue;

                var canonical = _accessor.ResolveCanonicalDirectoryPath(child.FullPath) ?? child.FullPath;
                if (!activeAncestors.Add(canonical))
                {
                    issues[relPath] = (FolderTreeEntryStatus.CycleSkipped, DomainStrings.Get("DirectoryCycleDetectedSkipped"));
                    continue;
                }

                try
                {
                    ScanDirectory(child.FullPath, relPath, destination, issues, activeAncestors, options, progress, ref scannedCount, cancellationToken);
                }
                finally
                {
                    activeAncestors.Remove(canonical);
                }
            }
            else
            {
                destination[relPath] = new FolderTreeEntrySide(child.FullPath, IsDirectory: false, child.SizeBytes, child.ModifiedUtc);
            }
        }
    }

    private static bool MatchesFilter(string relativePath, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        var trimmed = filter.Trim();
        var normalized = relativePath.Replace(Path.DirectorySeparatorChar, '/');
        var fileName = Path.GetFileName(relativePath);
        var normalizedFilter = trimmed.Replace('\\', '/');

        if (normalizedFilter.Contains('*') || normalizedFilter.Contains('?'))
        {
            return FileSystemName.MatchesSimpleExpression(normalizedFilter, fileName, ignoreCase: true)
                || FileSystemName.MatchesSimpleExpression(normalizedFilter, normalized, ignoreCase: true);
        }

        return normalized.Contains(normalizedFilter, StringComparison.OrdinalIgnoreCase);
    }
}
