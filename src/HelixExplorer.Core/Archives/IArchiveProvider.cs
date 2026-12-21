using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Archives;

public interface IArchiveProvider
{
    bool IsArchiveFile(string path);

    ArchivePreviewListing InspectPreview(byte[] data, string path, CancellationToken token = default)
        => new([], 0, 0, "Archive preview is unavailable.");

    ArchiveMemberPreview ReadPreviewMember(byte[] data, string path, int entryIndex, int maximumBytes, CancellationToken token = default)
        => new(null, "Member preview is unavailable.");

    ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default);

    ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default);

    ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default);

    ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default);

    ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default);

    /// <summary>
    /// Temp extracts may still be locked (e.g. preview); best-effort so shutdown never throws.
    /// </summary>
    void CleanupExtractedFiles();
}
