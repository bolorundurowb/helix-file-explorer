namespace HelixExplorer.Core.Storage;

public enum StorageSkipReason
{
    Unreadable,
    Link,
    AlreadyCounted,
}

public readonly record struct StorageScanProgress(long TotalBytes, int FileCount, int FolderCount);

public readonly record struct StorageFile(StorageFolder Folder, string Name, long SizeBytes)
{
    public string FullPath => Path.Combine(Folder.FullPath, Name);
}

/// <param name="Extension">Includes the leading dot. Empty for files without an extension.</param>
public readonly record struct StorageTypeTotal(string Extension, long TotalBytes, int FileCount);

public readonly record struct StorageSkippedItem(string Path, StorageSkipReason Reason);

/// <summary>
/// One storage scan of a folder tree. The walk runs on the calling thread and keeps its position when it is
/// cancelled, so calling <see cref="Run"/> again carries on without reading finished folders twice.
/// Read the results only while <see cref="Run"/> is not executing.
/// </summary>
public sealed class StorageScan
{
    public const int MaxLargestFiles = 200;

    /// <summary>Paths kept for each reason. Counts stay exact beyond this limit.</summary>
    public const int MaxSkippedPathsPerReason = 200;

    private const int ProgressIntervalMs = 100;

    private readonly IStorageEntrySource _source;
    private readonly Stack<StorageFolder> _pending = new();
    private readonly HashSet<StorageItemIdentity> _seen = [];
    private readonly List<StorageEntry> _entries = [];
    private readonly PriorityQueue<StorageFile, long> _largest = new();
    private readonly Dictionary<string, TypeTally> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly SkipTally[] _skipped = [new(), new(), new()];
    private int _running;

    public StorageScan(IStorageEntrySource source, string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _source = source;
        Root = new StorageFolder(rootPath, parent: null);
        _pending.Push(Root);
    }

    public StorageFolder Root { get; }

    /// <summary>True once every reachable folder has been visited, even if some could not be read.</summary>
    public bool IsFinished => _pending.Count == 0;

    public StorageScanProgress Progress => new(Root.TotalBytes, Root.FileCount, Root.FolderCount);

    /// <summary>Walks until the tree is finished or <paramref name="cancellationToken"/> is cancelled.</summary>
    /// <returns><see cref="IsFinished"/>. Cancellation is a normal outcome and does not throw.</returns>
    public bool Run(IProgress<StorageScanProgress>? progress, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("The storage scan is already running.");

        try
        {
            var lastReport = Environment.TickCount64;
            while (!cancellationToken.IsCancellationRequested && _pending.TryPeek(out var folder))
            {
                _entries.Clear();
                var readable = true;
                try
                {
                    _source.ReadDirectory(folder.FullPath, _entries, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Nothing from this folder has been counted yet, so a resumed walk can read it again.
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    readable = false;
                }

                _pending.Pop();
                Commit(folder, readable);

                if (progress is not null && Environment.TickCount64 - lastReport >= ProgressIntervalMs)
                {
                    progress.Report(Progress);
                    lastReport = Environment.TickCount64;
                }
            }

            return IsFinished;
        }
        finally
        {
            _entries.Clear();
            Volatile.Write(ref _running, 0);
        }
    }

    public int GetSkippedCount(StorageSkipReason reason) => _skipped[(int)reason].Count;

    /// <summary>Skipped paths with unreadable folders first, because only those make the total incomplete.</summary>
    public IReadOnlyList<StorageSkippedItem> GetSkippedItems()
    {
        var items = new List<StorageSkippedItem>();
        for (var reason = 0; reason < _skipped.Length; reason++)
        {
            foreach (var path in _skipped[reason].Paths)
                items.Add(new StorageSkippedItem(path, (StorageSkipReason)reason));
        }

        return items;
    }

    public IReadOnlyList<StorageFile> GetLargestFiles()
        => [.. _largest.UnorderedItems.Select(item => item.Element).OrderByDescending(file => file.SizeBytes)];

    public IReadOnlyList<StorageTypeTotal> GetTypeTotals()
        => [.. _types
            .Select(pair => new StorageTypeTotal(pair.Key, pair.Value.Bytes, pair.Value.Count))
            .OrderByDescending(type => type.TotalBytes)
            .ThenBy(type => type.Extension, StringComparer.OrdinalIgnoreCase)];

    private void Commit(StorageFolder folder, bool readable)
    {
        long bytes = 0;
        var files = 0;
        var folders = 0;
        var excluded = 0;
        var typeLookup = _types.GetAlternateLookup<ReadOnlySpan<char>>();

        if (!readable)
            _skipped[(int)StorageSkipReason.Unreadable].Add(folder, name: null);

        foreach (var entry in _entries)
        {
            // Links are never followed, so a link that points back up the tree cannot start a cycle.
            if (entry.IsLink)
            {
                _skipped[(int)StorageSkipReason.Link].Add(folder, entry.Name);
                excluded++;
                continue;
            }

            if (entry.Identity is { } identity && !_seen.Add(identity))
            {
                _skipped[(int)StorageSkipReason.AlreadyCounted].Add(folder, entry.Name);
                excluded++;
                continue;
            }

            if (entry.IsDirectory)
            {
                _pending.Push(folder.AddChild(entry.Name));
                folders++;
                continue;
            }

            var size = Math.Max(0, entry.SizeBytes);
            bytes += size;
            files++;

            var extension = Path.GetExtension(entry.Name.AsSpan());
            if (!typeLookup.TryGetValue(extension, out var tally))
                typeLookup[extension] = tally = new TypeTally();
            tally.Bytes += size;
            tally.Count++;

            OfferLargest(folder, entry.Name, size);
        }

        folder.Commit(bytes, files, folders, excluded, readable);
    }

    private void OfferLargest(StorageFolder folder, string name, long size)
    {
        if (size == 0)
            return;

        if (_largest.Count < MaxLargestFiles)
            _largest.Enqueue(new StorageFile(folder, name, size), size);
        else if (_largest.TryPeek(out _, out var smallest) && size > smallest)
            _largest.EnqueueDequeue(new StorageFile(folder, name, size), size);
    }

    private sealed class TypeTally
    {
        public long Bytes;
        public int Count;
    }

    private sealed class SkipTally
    {
        public int Count { get; private set; }

        public List<string> Paths { get; } = [];

        public void Add(StorageFolder folder, string? name)
        {
            Count++;
            if (Paths.Count < MaxSkippedPathsPerReason)
                Paths.Add(name is null ? folder.FullPath : Path.Combine(folder.FullPath, name));
        }
    }
}
