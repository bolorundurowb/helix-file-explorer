using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Archives;

public interface IArchiveProvider
{
    bool IsArchiveFile(string path);

    ArchivePreviewListing InspectPreview(byte[] data, string path, CancellationToken token = default)
        => new([], 0, 0, DomainStrings.Get("ArchivePreviewIsUnavailable"));

    ArchiveMemberPreview ReadPreviewMember(byte[] data, string path, int entryIndex, int maximumBytes, CancellationToken token = default)
        => new(null, DomainStrings.Get("MemberPreviewIsUnavailable"));

    ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default);

    ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(
        string virtualPath,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
        => EnumerateAsync(virtualPath, token);

    ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default);

    ValueTask<string?> ExtractEntryAsync(
        string virtualPath,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
        => ExtractEntryAsync(virtualPath, token);

    ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default);

    /// <summary>
    /// Every known format, including those that can be opened but not created, so the interface can explain
    /// what is unavailable instead of leaving it out.
    /// </summary>
    IReadOnlyList<ArchiveFormatInfo> Formats => [];

    /// <summary>
    /// Creates an archive without touching an existing file at the destination until the new archive is
    /// complete and, when requested, verified.
    /// </summary>
    /// <exception cref="ArchiveVerificationException">The new archive failed its integrity check and was discarded.</exception>
    Task<ArchiveCreationResult> CreateArchiveAsync(
        ArchiveCreationRequest request,
        IProgress<ArchiveOperationProgress>? progress = null,
        IFileOperationControl? control = null,
        CancellationToken token = default)
        => throw new NotSupportedException();

    ArchiveInspectionSupport GetInspectionSupport(string archivePath)
        => new(DomainStrings.Get("ArchiveIntegrityUnavailable"), DomainStrings.Get("FolderComparisonUnavailable"));

    /// <summary>
    /// Reads every member and checks it against the stored checksums. Damage and unreadable files are
    /// described by the report; only cancellation is thrown.
    /// </summary>
    Task<ArchiveIntegrityReport> TestIntegrityAsync(
        string archivePath,
        IProgress<ArchiveOperationProgress>? progress = null,
        IFileOperationControl? control = null,
        CancellationToken token = default)
        => throw new NotSupportedException();

    /// <summary>
    /// Lists every member. Unlike <see cref="EnumerateAsync"/>, this throws when the archive cannot be read
    /// in full, so a partial listing is never mistaken for a complete one.
    /// </summary>
    Task<IReadOnlyList<ArchiveMember>> ListMembersAsync(string archivePath, CancellationToken token = default)
        => throw new NotSupportedException();

    ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default);

    ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default);

    async ValueTask<ArchiveExtractionResult> ExtractVirtualEntriesAsync(
        IReadOnlyList<string> virtualPaths,
        string destinationDirectory,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
    {
        await ExtractVirtualEntriesAsync(virtualPaths, destinationDirectory, token).ConfigureAwait(false);
        return ArchiveExtractionResult.Empty;
    }

    ValueTask<ArchiveSearchResult> SearchAsync(
        string virtualRootPath,
        string query,
        ArchiveSearchOptions? options = null,
        CancellationToken token = default)
        => ValueTask.FromResult(ArchiveSearchResult.Empty);

    /// <summary>
    /// Temp extracts may still be locked (e.g. preview); best-effort so shutdown never throws.
    /// </summary>
    void CleanupExtractedFiles();
}
