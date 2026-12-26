using System.Security.Cryptography;
using System.Text;
using HelixExplorer.Core.Collections;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Core.Archives;

public sealed class SharpCompressArchiveProvider(ILogger<SharpCompressArchiveProvider> logger) : IArchiveProvider
{
    public ArchivePreviewListing InspectPreview(byte[] data, string path, CancellationToken token = default)
    {
        try
        {
            return ArchivePreview.Inspect(data, path, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            logger.LogDebug(ex, "Archive preview failed");
            return new([], 0, 0, "This archive is invalid, protected or unreadable. Open the archive to inspect its contents.");
        }
    }

    public ArchiveMemberPreview ReadPreviewMember(byte[] data, string path, int entryIndex, int maximumBytes, CancellationToken token = default)
    {
        try
        {
            return ArchivePreview.ReadMember(data, path, entryIndex, maximumBytes, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            logger.LogDebug(ex, "Archive member preview failed");
            return new(null, "This member is protected or unreadable. Open the archive to inspect it.");
        }
    }

    private static string ExtractionRoot => AppPaths.TempRoot;

    public bool IsArchiveFile(string path) => ArchivePath.IsArchiveFile(path);

    /// <summary>
    /// Derives a per-archive temp directory keyed on the FULL archive path (not just its file name)
    /// so that two archives sharing a name in different folders do not extract over each other.
    /// </summary>
    private static string GetArchiveTempDir(string archivePath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(archivePath)));
        var archiveId = Convert.ToHexString(hash)[..12];
        return Path.Combine(ExtractionRoot, archiveId);
    }

    public void CleanupExtractedFiles()
    {
        try
        {
            if (Directory.Exists(ExtractionRoot))
                Directory.Delete(ExtractionRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: files may still be open (e.g. a preview handler). Leave them for next run.
            logger.LogWarning(ex, "Failed to clean up archive extraction directory '{Root}'", ExtractionRoot);
        }
    }

    public async ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(
        string virtualPath,
        CancellationToken token = default)
    {
        if (!ArchivePath.TryParse(virtualPath, out var archivePath, out var innerPath))
            return Array.Empty<FileSystemEntry>();

        token.ThrowIfCancellationRequested();
        return await Task.Run(() => Enumerate(archivePath, innerPath, token), token).ConfigureAwait(false);
    }

    public async ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
    {
        if (!ArchivePath.TryParse(virtualPath, out var archivePath, out var innerPath)
            || string.IsNullOrEmpty(innerPath))
        {
            return null;
        }

        var wanted = innerPath.Replace('\\', '/').Trim('/');
        if (wanted.EndsWith('/'))
            return null;

        return await Task.Run(async () =>
        {
            try
            {
                if (!File.Exists(archivePath))
                    return null;

                foreach (var entry in ArchiveReader.Read(archivePath))
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.IsDirectory)
                        continue;

                    var key = entry.Key;
                    if (!key.Equals(wanted, ArchivePath.GetEntryComparison(archivePath)))
                        continue;

                    var tempDir = GetArchiveTempDir(archivePath);
                    Directory.CreateDirectory(tempDir);
                    // Key the temp file on the full inner path so equal basenames in different
                    // folders (e.g. one/readme.txt vs two/readme.txt) do not clobber each other.
                    var dest = Path.Combine(tempDir, MakeUniqueTempFileName(wanted));

                    // Defense in depth: MakeUniqueTempFileName uses Path.GetFileName, so the
                    // basename is always safe, but mirror the ExtractEntryToDestination bound
                    // check so any future refactor that changes that pattern still rejects
                    // entries that escape the per-archive temp directory.
                    var fullDest = Path.GetFullPath(dest);
                    var fullBase = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!fullDest.StartsWith(fullBase, PathUtilities.GetComparison(fullBase)))
                        return null;

                    await using var src = entry.Open();
                    await using var fs = File.Create(dest);
                    await src.CopyToAsync(fs, token).ConfigureAwait(false);
                    return dest;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Archive extract failed for '{VirtualPath}'", virtualPath);
            }

            return null;
        }, token).ConfigureAwait(false);
    }

    public async ValueTask CreateZipAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationZipPath,
        CancellationToken token = default)
    {
        if (sourcePaths.Count == 0)
            return;

        await CreateArchiveAsync(new ArchiveCreationRequest(sourcePaths, destinationZipPath, ReplaceExisting: true), token: token)
            .ConfigureAwait(false);
    }

    public IReadOnlyList<ArchiveFormatInfo> Formats => ArchiveFormats.All;

    public Task<ArchiveCreationResult> CreateArchiveAsync(
        ArchiveCreationRequest request,
        IProgress<ArchiveOperationProgress>? progress = null,
        IFileOperationControl? control = null,
        CancellationToken token = default)
        => Task.Run(() => ArchiveWriter.Create(request, progress, control, logger, token), token);

    public ArchiveInspectionSupport GetInspectionSupport(string archivePath) => ArchiveFormats.GetInspectionSupport(archivePath);

    public Task<ArchiveIntegrityReport> TestIntegrityAsync(
        string archivePath,
        IProgress<ArchiveOperationProgress>? progress = null,
        IFileOperationControl? control = null,
        CancellationToken token = default)
        => Task.Run(() => ArchiveIntegrityTester.Test(archivePath, ArchiveFormats.GetKind(archivePath), progress, control, token), token);

    public Task<IReadOnlyList<ArchiveMember>> ListMembersAsync(string archivePath, CancellationToken token = default)
        => Task.Run<IReadOnlyList<ArchiveMember>>(() =>
        {
            var members = new List<ArchiveMember>();
            foreach (var item in ArchiveReader.Read(archivePath))
            {
                token.ThrowIfCancellationRequested();
                if (item.Key.Length > 0)
                    members.Add(new ArchiveMember(item.Key, item.IsDirectory, item.Size, item.LastModified?.ToUniversalTime() ?? default));
            }

            return members;
        }, token);

    public async ValueTask ExtractArchiveToDirectoryAsync(
        string archivePath,
        string destinationDirectory,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (var entry in ArchiveReader.Read(archivePath))
            {
                token.ThrowIfCancellationRequested();
                var key = entry.Key;
                if (string.IsNullOrEmpty(key))
                    continue;

                ExtractEntryToDestination(entry, key, destinationDirectory);
            }
        }, token).ConfigureAwait(false);
    }

    public async ValueTask ExtractVirtualEntriesAsync(
        IReadOnlyList<string> virtualPaths,
        string destinationDirectory,
        CancellationToken token = default)
    {
        if (virtualPaths.Count == 0)
            return;

        token.ThrowIfCancellationRequested();
        await Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDirectory);

            var grouped = new Dictionary<string, List<string>>(PathUtilities.PathComparer);
            foreach (var virtualPath in virtualPaths)
            {
                if (!ArchivePath.TryParse(virtualPath, out var archiveFile, out var inner))
                    continue;

                if (!grouped.TryGetValue(archiveFile, out var prefixes))
                {
                    prefixes = new List<string>();
                    grouped[archiveFile] = prefixes;
                }

                prefixes.Add(inner.Replace('\\', '/').Trim('/'));
            }

            foreach (var (archiveFile, prefixes) in grouped)
            {
                token.ThrowIfCancellationRequested();
                if (!File.Exists(archiveFile))
                    continue;

                var comparison = ArchivePath.GetEntryComparison(archiveFile);
                foreach (var entry in ArchiveReader.Read(archiveFile))
                {
                    token.ThrowIfCancellationRequested();
                    var key = entry.Key;
                    if (string.IsNullOrEmpty(key))
                        continue;

                    if (!prefixes.Any(prefix => EntryMatches(key, prefix, comparison)))
                        continue;

                    ExtractEntryToDestination(entry, key, destinationDirectory);
                }
            }
        }, token).ConfigureAwait(false);
    }

    private static void ExtractEntryToDestination(ArchiveItem entry, string key, string destinationDirectory)
    {
        var destPath = Path.Combine(
            destinationDirectory,
            key.Replace('/', Path.DirectorySeparatorChar));

        var fullDest = Path.GetFullPath(destPath);
        var fullBase = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullDest.StartsWith(fullBase, PathUtilities.GetComparison(fullBase)))
            return;

        // Empty folders only exist as entries of their own.
        if (entry.IsDirectory)
        {
            Directory.CreateDirectory(destPath);
            return;
        }

        if (File.Exists(destPath))
            destPath = FileOperationPathHelper.EnsureUniqueFilePath(destPath);

        var destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        entry.ExtractTo(destPath);
    }

    private static string MakeUniqueTempFileName(string innerKey)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(innerKey)))[..16];
        var fileName = Path.GetFileName(innerKey);
        if (string.IsNullOrEmpty(fileName))
            fileName = "entry";
        return $"{hash}_{fileName}";
    }

    private static bool EntryMatches(string entryKey, string wantedPrefix, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(wantedPrefix))
            return true;

        return entryKey.Equals(wantedPrefix, comparison)
               || entryKey.StartsWith(wantedPrefix + "/", comparison);
    }

    private IReadOnlyList<FileSystemEntry> Enumerate(
        string archivePath,
        string innerFilter,
        CancellationToken token)
    {
        if (!File.Exists(archivePath))
            return Array.Empty<FileSystemEntry>();

        using var poolList = new ArrayPoolList<FileSystemEntry>(128);
        var normalizedFilter = innerFilter.Replace('\\', '/').Trim('/');
        var filterPrefix = string.IsNullOrEmpty(normalizedFilter) ? string.Empty : normalizedFilter + "/";
        var comparison = ArchivePath.GetEntryComparison(archivePath);
        var seenChildren = new HashSet<string>(ArchivePath.GetEntryComparer(archivePath));

        try
        {
            foreach (var entry in ArchiveReader.Read(archivePath))
            {
                token.ThrowIfCancellationRequested();
                var key = entry.Key;
                if (string.IsNullOrEmpty(key))
                    continue;

                if (!key.StartsWith(filterPrefix, comparison))
                    continue;

                var tail = key[filterPrefix.Length..];
                if (string.IsNullOrEmpty(tail))
                    continue;

                var slash = tail.IndexOf('/');
                if (slash < 0)
                {
                    if (entry.IsDirectory)
                    {
                        if (seenChildren.Add(tail))
                        {
                            poolList.Add(new FileSystemEntry(
                                ArchivePath.Combine(archivePath, filterPrefix + tail + "/"),
                                tail,
                                true,
                                0L,
                                entry.LastModified ?? DateTime.MinValue,
                                string.Empty));
                        }
                    }
                    else if (seenChildren.Add(tail))
                    {
                        poolList.Add(new FileSystemEntry(
                            ArchivePath.Combine(archivePath, filterPrefix + tail),
                            tail,
                            false,
                            entry.Size,
                            entry.LastModified ?? DateTime.MinValue,
                            Path.GetExtension(tail)));
                    }
                }
                else
                {
                    var child = tail[..slash];
                    if (seenChildren.Add(child))
                    {
                        poolList.Add(new FileSystemEntry(
                            ArchivePath.Combine(archivePath, filterPrefix + child + "/"),
                            child,
                            true,
                            0L,
                            DateTime.MinValue,
                            string.Empty));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or InvalidOperationException)
        {
            logger.LogError(ex, "Archive enumerate failed for '{ArchivePath}'", archivePath);
        }

        return poolList.ToArray();
    }
}
