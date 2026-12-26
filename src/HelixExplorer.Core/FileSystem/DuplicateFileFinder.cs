using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Finds files with identical contents. Files are grouped by size first, so only possible matches are
/// read. The finder never modifies or removes anything.
/// </summary>
public sealed class DuplicateFileFinder(ITreeSyncFileAccessor files, IFileStorageInfoProvider storage)
{
    private const int ProgressIntervalMilliseconds = 100;

    // Recycled files are already on their way out, so matching them would only mislead.
    private static readonly string[] AlwaysExcludedNames = ["$RECYCLE.BIN", ".Trash", ".Trashes"];

    private readonly record struct ScannedFile(string Path, long Size);

    private sealed record Candidate(string Path, long Size, DateTime ModifiedUtc, FileStorageInfo Storage);

    /// <summary>One stored file and every scanned path that leads to it.</summary>
    private sealed record StoredCopy(IReadOnlyList<Candidate> Paths)
    {
        public Candidate Primary => Paths[0];
    }

    public async Task<DuplicateScanResult> FindAsync(
        DuplicateScanOptions options,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var issues = new ConcurrentBag<DuplicateScanIssue>();
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(options.MaxConcurrency, 1, 16),
            CancellationToken = cancellationToken,
        };

        var (sameSize, scanned) = Scan(options, issues, progress, cancellationToken);
        var copies = await InspectAsync(sameSize, issues, parallel).ConfigureAwait(false);
        var hashes = await HashAsync(copies, scanned, issues, progress, parallel).ConfigureAwait(false);

        var groups = new List<DuplicateGroup>();
        foreach (var match in hashes.GroupBy(item => (item.Copy.Primary.Size, item.Hash)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BuildGroup(match.Key.Size, match.Key.Hash, match.Select(item => item.Copy), issues) is { } group)
                groups.Add(group);
        }

        return new DuplicateScanResult(
            [.. groups.OrderByDescending(group => group.ReclaimableBytes)
                .ThenBy(group => group.Locations[0].FullPath, StringComparer.Ordinal)],
            [.. issues.OrderBy(issue => issue.Path, StringComparer.Ordinal)],
            scanned);
    }

    /// <summary>
    /// Reads the files again immediately before removal. A path is approved only when it and at least
    /// one location that will remain still hold the contents that were matched.
    /// </summary>
    public async Task<DuplicateRemovalCheck> CheckRemovalAsync(
        IReadOnlyList<DuplicateRemovalRequest> requests,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var approved = new List<string>();
        var rejected = new List<string>();
        foreach (var (group, paths) in requests)
        {
            var survivor = await FindSurvivorAsync(group, paths, rejected, cancellationToken).ConfigureAwait(false);
            foreach (var location in group.Locations.Where(location => paths.Contains(location.FullPath)))
            {
                var current = survivor is null
                    ? null
                    : await ReadMatchingAsync(group, location, cancellationToken).ConfigureAwait(false);

                // The same stored file with a single link is the survivor seen through another path.
                var isSafe = current is { } file
                    && (!IsSameStorage(file, survivor!.Value) || file.LinkCount > 1);
                (isSafe ? approved : rejected).Add(location.FullPath);
            }
        }

        return new DuplicateRemovalCheck(approved, rejected);
    }

    private async Task<FileStorageInfo?> FindSurvivorAsync(
        DuplicateGroup group,
        IReadOnlySet<string> removedPaths,
        List<string> rejected,
        CancellationToken cancellationToken)
    {
        foreach (var location in group.Locations.Where(location => !removedPaths.Contains(location.FullPath)))
        {
            if (await ReadMatchingAsync(group, location, cancellationToken).ConfigureAwait(false) is { } survivor)
                return survivor;

            rejected.Add(location.FullPath);
        }

        return null;
    }

    private async Task<FileStorageInfo?> ReadMatchingAsync(
        DuplicateGroup group, DuplicateLocation location, CancellationToken cancellationToken)
    {
        try
        {
            if (IsLink(location.FullPath, isDirectory: false)
                || files.TryStatFile(location.FullPath) is not { } current
                || current.SizeBytes != group.SizeBytes
                || storage.GetStorageInfo(location.FullPath) is not { IsOnlineOnly: false } info)
            {
                return null;
            }

            var hash = await files.ComputeSha256Async(location.FullPath, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(hash) == group.ContentHash ? info : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private (List<ScannedFile> SameSize, int Scanned) Scan(
        DuplicateScanOptions options,
        ConcurrentBag<DuplicateScanIssue> issues,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var roots = NormalizeRoots(options.Roots);
        var exclusions = new ExclusionMatcher(options.Exclusions, roots);
        var bySize = new Dictionary<long, List<string>>();
        var pending = new Stack<string>(roots);
        var scanned = 0;
        var lastReport = Environment.TickCount64;

        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in files.EnumerateChildren(directory, options.IncludeHidden))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (ShouldSkip(entry, exclusions))
                        continue;

                    if (entry.IsDirectory)
                    {
                        pending.Push(entry.FullPath);
                        continue;
                    }

                    scanned++;
                    AddBySize(bySize, entry);
                    if (progress is not null && Environment.TickCount64 - lastReport >= ProgressIntervalMilliseconds)
                    {
                        lastReport = Environment.TickCount64;
                        progress.Report(new DuplicateScanProgress(scanned, 0, 0, 0));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new DuplicateScanIssue(directory, DuplicateScanIssueKind.Unreadable));
            }
        }

        var sameSize = bySize
            .Where(group => group.Value.Count > 1)
            .SelectMany(group => group.Value.Select(path => new ScannedFile(path, group.Key)))
            .ToList();
        return (sameSize, scanned);
    }

    // A link repeats contents stored elsewhere. Following one could also loop forever or offer the only
    // real copy for removal.
    private static bool ShouldSkip(in TreeScannedEntry entry, ExclusionMatcher exclusions)
        => exclusions.IsExcluded(entry) || (entry.IsReparsePoint && IsLink(entry.FullPath, entry.IsDirectory));

    private static void AddBySize(Dictionary<long, List<string>> bySize, in TreeScannedEntry file)
    {
        if (file.SizeBytes <= 0)
            return;

        if (!bySize.TryGetValue(file.SizeBytes, out var paths))
            bySize[file.SizeBytes] = paths = new List<string>(1);
        paths.Add(file.FullPath);
    }

    private async Task<List<StoredCopy>> InspectAsync(
        List<ScannedFile> scannedFiles, ConcurrentBag<DuplicateScanIssue> issues, ParallelOptions parallel)
    {
        var candidates = new ConcurrentBag<Candidate>();
        await Parallel.ForEachAsync(scannedFiles, parallel, (file, _) =>
        {
            if (Inspect(file, issues) is { } candidate)
                candidates.Add(candidate);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return [.. candidates
            .GroupBy(candidate => candidate.Size)
            .Select(sameSize => sameSize
                .GroupBy(candidate => (candidate.Storage.VolumeId, candidate.Storage.FileId))
                .Select(CreateCopy)
                .ToList())
            .Where(copies => copies.Count > 1)
            .SelectMany(copies => copies)];
    }

    private Candidate? Inspect(ScannedFile file, ConcurrentBag<DuplicateScanIssue> issues)
    {
        try
        {
            var info = storage.GetStorageInfo(file.Path);
            if (info is not { } known)
            {
                issues.Add(new DuplicateScanIssue(file.Path, DuplicateScanIssueKind.UnknownStorage));
                return null;
            }

            if (known.IsOnlineOnly)
            {
                issues.Add(new DuplicateScanIssue(file.Path, DuplicateScanIssueKind.OnlineOnly));
                return null;
            }

            if (files.TryStatFile(file.Path) is { } current && current.SizeBytes == file.Size)
                return new Candidate(file.Path, file.Size, current.ModifiedUtc, known);

            issues.Add(new DuplicateScanIssue(file.Path, DuplicateScanIssueKind.Changed));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new DuplicateScanIssue(file.Path, DescribeReadFailure(ex)));
        }

        return null;
    }

    private static StoredCopy CreateCopy(IEnumerable<Candidate> samePhysicalFile)
    {
        var paths = samePhysicalFile.OrderBy(candidate => candidate.Path, StringComparer.Ordinal).ToList();

        // More paths than hard links means one file was reached twice, for example through a mapped
        // drive and its network path. Listing both would let the only copy be removed.
        return new StoredCopy(paths.Count > paths[0].Storage.LinkCount ? [paths[0]] : paths);
    }

    private async Task<List<(StoredCopy Copy, string Hash)>> HashAsync(
        List<StoredCopy> copies,
        int scanned,
        ConcurrentBag<DuplicateScanIssue> issues,
        IProgress<DuplicateScanProgress>? progress,
        ParallelOptions parallel)
    {
        var hashes = new ConcurrentBag<(StoredCopy, string)>();
        var totalBytes = copies.Sum(copy => (double)copy.Primary.Size);
        var progressGate = new Lock();
        var verifiedFiles = 0;
        var verifiedBytes = 0d;
        var lastReport = 0L;
        if (copies.Count > 0)
            progress?.Report(new DuplicateScanProgress(scanned, 0, copies.Count, 0));

        await Parallel.ForEachAsync(copies, parallel, async (copy, token) =>
        {
            try
            {
                var hash = await files.ComputeSha256Async(copy.Primary.Path, token).ConfigureAwait(false);
                hashes.Add((copy, Convert.ToHexString(hash)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var kind = DescribeReadFailure(ex);
                foreach (var path in copy.Paths)
                    issues.Add(new DuplicateScanIssue(path.Path, kind));
            }

            if (progress is null)
                return;

            lock (progressGate)
            {
                verifiedFiles++;
                verifiedBytes += copy.Primary.Size;
                if (Environment.TickCount64 - lastReport < ProgressIntervalMilliseconds)
                    return;

                lastReport = Environment.TickCount64;
                progress.Report(new DuplicateScanProgress(
                    scanned, verifiedFiles, copies.Count, verifiedBytes / totalBytes));
            }
        }).ConfigureAwait(false);

        return [.. hashes];
    }

    /// <summary>Checks every match once more after all reading has finished, then builds the group.</summary>
    private DuplicateGroup? BuildGroup(
        long size, string hash, IEnumerable<StoredCopy> matches, ConcurrentBag<DuplicateScanIssue> issues)
    {
        var copies = matches.ToList();
        if (copies.Count < 2)
            return null;

        var locations = new List<DuplicateLocation>();
        var copyIndex = 0;
        foreach (var copy in copies.OrderBy(copy => copy.Primary.Path, StringComparer.Ordinal))
        {
            foreach (var path in copy.Paths)
            {
                if (files.TryStatFile(path.Path) is { } current
                    && current.SizeBytes == size
                    && current.ModifiedUtc == path.ModifiedUtc)
                {
                    locations.Add(new DuplicateLocation(
                        path.Path, path.ModifiedUtc, copyIndex, path.Storage.LinkCount));
                }
                else
                {
                    issues.Add(new DuplicateScanIssue(path.Path, DuplicateScanIssueKind.Changed));
                }
            }

            copyIndex++;
        }

        var group = new DuplicateGroup(size, hash, locations);
        return group.CopyCount > 1 ? group : null;
    }

    private List<string> NormalizeRoots(IReadOnlyList<string> roots)
    {
        var normalized = roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(ResolveRoot)
            .Distinct(PathUtilities.PathComparer)
            .ToList();
        return [.. normalized.Where(root => !normalized.Any(other =>
            !PathUtilities.PathsEqual(root, other) && PathUtilities.IsSameOrChildPath(other, root)))];
    }

    private string ResolveRoot(string root)
    {
        var resolved = files.ResolveCanonicalDirectoryPath(root) ?? Path.GetFullPath(root);

        // The resolver trims separators, and "C:" means the current folder on that drive, not its root.
        var volumeRoot = Path.GetPathRoot(Path.GetFullPath(root))!;
        if (resolved.Length < volumeRoot.Length)
            return volumeRoot;
        return Path.GetPathRoot(resolved) == resolved && !Path.EndsInDirectorySeparator(resolved)
            ? resolved + Path.DirectorySeparatorChar
            : resolved;
    }

    private static bool IsLink(string path, bool isDirectory)
    {
        try
        {
            // Cloud folders and deduplicated files are also reparse points, so the attribute is not enough.
            FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsSameStorage(FileStorageInfo left, FileStorageInfo right)
        => left.VolumeId == right.VolumeId && left.FileId == right.FileId;

    private static DuplicateScanIssueKind DescribeReadFailure(Exception exception)
        => exception is FileNotFoundException or DirectoryNotFoundException
            ? DuplicateScanIssueKind.Changed
            : DuplicateScanIssueKind.Unreadable;

    private sealed class ExclusionMatcher
    {
        private readonly List<string> _namePatterns = [.. AlwaysExcludedNames];
        private readonly List<string> _paths = [];

        public ExclusionMatcher(IReadOnlyList<string> exclusions, IReadOnlyList<string> roots)
        {
            foreach (var exclusion in exclusions.Select(value => value.Trim()).Where(value => value.Length > 0))
            {
                var trimmed = Path.TrimEndingDirectorySeparator(exclusion);
                if (Path.IsPathFullyQualified(exclusion))
                    _paths.Add(Path.GetFullPath(trimmed));
                else if (trimmed.AsSpan().ContainsAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    _paths.AddRange(roots.Select(root => Path.GetFullPath(Path.Join(root, trimmed))));
                else
                    _namePatterns.Add(trimmed);
            }
        }

        public bool IsExcluded(in TreeScannedEntry entry)
        {
            foreach (var pattern in _namePatterns)
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, entry.Name, ignoreCase: true))
                    return true;
            }

            foreach (var path in _paths)
            {
                if (PathUtilities.IsSameOrChildPath(path, entry.FullPath))
                    return true;
            }

            return false;
        }
    }
}
