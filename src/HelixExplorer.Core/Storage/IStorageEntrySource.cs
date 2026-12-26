namespace HelixExplorer.Core.Storage;

/// <summary>Identifies one physical item on a volume, however many names point to it.</summary>
public readonly record struct StorageItemIdentity(ulong Volume, ulong FileId);

/// <param name="IsLink">
/// True for symbolic links and junctions, whose target is stored elsewhere. Placeholder and compressed
/// files that merely carry a reparse point are not links.
/// </param>
/// <param name="Identity">Null when the volume cannot supply an identity that is safe to compare.</param>
public readonly record struct StorageEntry(
    string Name,
    bool IsDirectory,
    long SizeBytes,
    bool IsLink = false,
    StorageItemIdentity? Identity = null);

/// <summary>Reads the metadata a storage scan needs without opening file content.</summary>
public interface IStorageEntrySource
{
    /// <summary>
    /// Appends the direct children of <paramref name="path"/> to <paramref name="entries"/>, including hidden
    /// and system items. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the
    /// folder cannot be read to the end; children found before the failure stay in the list.
    /// </summary>
    void ReadDirectory(string path, List<StorageEntry> entries, CancellationToken cancellationToken);
}
