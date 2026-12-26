namespace HelixExplorer.Core.FileSystem;

/// <summary>Identifies the stored file behind a path, so several paths to one file can be recognised.</summary>
/// <param name="LinkCount">How many directory entries on the volume refer to the stored file.</param>
/// <param name="IsOnlineOnly">True when reading the contents would download them.</param>
public readonly record struct FileStorageInfo(ulong VolumeId, UInt128 FileId, uint LinkCount, bool IsOnlineOnly);

public interface IFileStorageInfoProvider
{
    /// <summary>
    /// Reads the storage identity without downloading online-only contents. Returns null when the
    /// file system cannot identify the file reliably.
    /// </summary>
    /// <exception cref="IOException">The file could not be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the file was denied.</exception>
    FileStorageInfo? GetStorageInfo(string filePath);
}
