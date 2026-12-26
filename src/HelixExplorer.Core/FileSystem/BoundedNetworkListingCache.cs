using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Thread-safe, bounded LRU cache of per-location network directory snapshots.
/// </summary>
public sealed class BoundedNetworkListingCache : INetworkListingCache
{
    public const int DefaultMaxLocations = 64;
    public const int DefaultMaxEntriesPerLocation = 5_000;

    private readonly int _maxLocations;
    private readonly int _maxEntriesPerLocation;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _entries = new(PathUtilities.PathComparer);
    private readonly LinkedList<CacheEntry> _lru = new();

    public BoundedNetworkListingCache(
        int maxLocations = DefaultMaxLocations,
        int maxEntriesPerLocation = DefaultMaxEntriesPerLocation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLocations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntriesPerLocation, 1);

        _maxLocations = maxLocations;
        _maxEntriesPerLocation = maxEntriesPerLocation;
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public bool TryGet(string path, out NetworkListingSnapshot snapshot)
    {
        var key = NormalizeKey(path);
        if (key is null)
        {
            snapshot = null!;
            return false;
        }

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                snapshot = null!;
                return false;
            }

            _lru.Remove(node);
            _lru.AddFirst(node);
            snapshot = node.Value.Snapshot;
            return true;
        }
    }

    public void Save(string path, IReadOnlyList<FileSystemEntry> entries, DateTimeOffset capturedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var key = NormalizeKey(path);
        if (key is null)
            return;

        var isTruncated = entries.Count > _maxEntriesPerLocation;
        var count = isTruncated ? _maxEntriesPerLocation : entries.Count;
        var copy = count == 0 ? Array.Empty<FileSystemEntry>() : new FileSystemEntry[count];
        for (var i = 0; i < count; i++)
            copy[i] = entries[i];

        var snapshot = new NetworkListingSnapshot(key, copy, capturedAtUtc.ToUniversalTime(), isTruncated);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                existing.Value = new CacheEntry(key, snapshot);
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            while (_entries.Count >= _maxLocations && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _entries.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, snapshot));
            _lru.AddFirst(node);
            _entries[key] = node;
        }
    }

    public void Remove(string path)
    {
        var key = NormalizeKey(path);
        if (key is null)
            return;

        lock (_gate)
        {
            if (_entries.Remove(key, out var node))
                _lru.Remove(node);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lru.Clear();
        }
    }

    private static string? NormalizeKey(string? path)
    {
        if (!NetworkPath.IsNetworkLocation(path))
            return null;

        var normalized = NetworkPath.IsUnc(path)
            ? NetworkPath.Normalize(path)
            : StripRemoteCredentials(path!);

        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    /// <summary>
    /// Ensures remote URI keys (such as <c>smb://user:pass@host/share</c>) never retain credentials
    /// in the cache key.
    /// </summary>
    private static string StripRemoteCredentials(string path)
    {
        var trimmed = path.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo))
        {
            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };
            return builder.Uri.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.UserInfo, UriFormat.Unescaped)
                .TrimEnd('/');
        }

        return trimmed.TrimEnd('/');
    }

    private readonly record struct CacheEntry(string Key, NetworkListingSnapshot Snapshot);
}
