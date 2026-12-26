using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Immutable, credential-free snapshot of a network location's last successful directory listing.
/// </summary>
public sealed class NetworkListingSnapshot
{
    public NetworkListingSnapshot(
        string locationPath,
        IReadOnlyList<FileSystemEntry> entries,
        DateTimeOffset capturedAtUtc,
        bool isTruncated = false)
    {
        LocationPath = locationPath;
        Entries = entries;
        CapturedAtUtc = capturedAtUtc;
        IsTruncated = isTruncated;
    }

    public string LocationPath { get; }

    public IReadOnlyList<FileSystemEntry> Entries { get; }

    public DateTimeOffset CapturedAtUtc { get; }

    public bool IsTruncated { get; }

    public bool IsEmpty => Entries.Count == 0;
}

/// <summary>
/// Bounded per-location cache of last-known network directory listings used during outages.
/// Implementations must never store credentials and must be safe for concurrent pane access.
/// </summary>
public interface INetworkListingCache
{
    bool TryGet(string path, out NetworkListingSnapshot snapshot);

    void Save(string path, IReadOnlyList<FileSystemEntry> entries, DateTimeOffset capturedAtUtc);

    void Remove(string path);

    void Clear();
}
