using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using HelixExplorer.Core.Collections;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using Microsoft.Extensions.Logging;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace HelixExplorer.Core.Archives;

public sealed class SharpCompressArchiveProvider(ILogger<SharpCompressArchiveProvider> logger) : IArchiveProvider
{
    private const int MaxPasswordAttempts = 3;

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
    /// Derives a per-archive temp directory from the full archive path (not just its file name)
    /// so that two archives sharing a name in different folders do not extract over each other.
    /// </summary>
    private static string GetArchiveTempDir(string archiveKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(archiveKey));
        var archiveId = Convert.ToHexString(hash)[..12];
        return Path.Combine(ExtractionRoot, archiveId);
    }

    private static string CreateOperationScratchDir()
    {
        var dir = Path.Combine(ExtractionRoot, "ops", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private void TryDeleteDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
            return;

        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Failed to delete temporary archive directory '{Directory}'", directory);
        }
    }

    private void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Failed to delete temporary archive file '{Path}'", path);
        }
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

    public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(
        string virtualPath,
        CancellationToken token = default)
        => EnumerateAsync(virtualPath, options: null, token);

    public async ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(
        string virtualPath,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
    {
        if (!ArchivePath.TryParseLayers(virtualPath, out var hostArchive, out var nestedArchives, out var innerPath))
            return Array.Empty<FileSystemEntry>();

        var budgets = (options ?? new ArchiveOperationOptions()).EffectiveBudgets;
        if (nestedArchives.Count > budgets.MaxNestingDepth)
            throw new ArchiveBudgetExceededException(
                $"Archive nesting depth ({nestedArchives.Count}) exceeds the maximum allowed depth of {budgets.MaxNestingDepth}.");

        token.ThrowIfCancellationRequested();
        return await Task.Run(async () =>
        {
            var budget = new DecompressionBudget(budgets);
            await using var opened = await OpenNestedChainAsync(
                hostArchive,
                nestedArchives,
                options,
                budget,
                token).ConfigureAwait(false);
            if (opened is null)
                return Array.Empty<FileSystemEntry>();

            var mountPrefix = BuildMountPrefix(hostArchive, nestedArchives);
            return EnumerateOpenedArchive(opened.Archive, hostArchive, mountPrefix, innerPath, budget, token);
        }, token).ConfigureAwait(false);
    }

    public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
        => ExtractEntryAsync(virtualPath, options: null, token);

    public async ValueTask<string?> ExtractEntryAsync(
        string virtualPath,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
    {
        if (!ArchivePath.TryParseLayers(virtualPath, out var hostArchive, out var nestedArchives, out var innerPath)
            || string.IsNullOrEmpty(innerPath))
        {
            return null;
        }

        if (!ArchivePath.IsSafeInnerPath(innerPath, out var wanted))
            return null;

        var budgets = (options ?? new ArchiveOperationOptions()).EffectiveBudgets;
        if (nestedArchives.Count > budgets.MaxNestingDepth)
            throw new ArchiveBudgetExceededException(
                $"Archive nesting depth ({nestedArchives.Count}) exceeds the maximum allowed depth of {budgets.MaxNestingDepth}.");

        return await Task.Run(async () =>
        {
            string? partFile = null;
            try
            {
                if (!File.Exists(hostArchive))
                    return null;

                var budget = new DecompressionBudget(budgets);
                await using var opened = await OpenNestedChainAsync(
                    hostArchive,
                    nestedArchives,
                    options,
                    budget,
                    token).ConfigureAwait(false);
                if (opened is null)
                    return null;

                return await ExtractMatchingOpenedEntryAsync(
                    opened,
                    hostArchive,
                    nestedArchives,
                    wanted,
                    virtualPath,
                    options,
                    budget,
                    path => partFile = path,
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryDeleteFile(partFile);
                throw;
            }
            catch (ArchiveBudgetExceededException)
            {
                TryDeleteFile(partFile);
                throw;
            }
            catch (ArchivePasswordRequiredException)
            {
                TryDeleteFile(partFile);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFile(partFile);
                logger.LogError(ex, "Archive extract failed for '{VirtualPath}'", virtualPath);
            }

            return null;
        }, token).ConfigureAwait(false);
    }

    private async Task<string?> ExtractMatchingOpenedEntryAsync(
        OpenedArchiveScope opened,
        string hostArchive,
        IReadOnlyList<string> nestedArchives,
        string wanted,
        string virtualPath,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        Action<string?> setPartFile,
        CancellationToken token)
    {
        var comparison = ArchivePath.GetEntryComparison(hostArchive);
        foreach (var entry in opened.Archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDirectory || entry.LinkTarget is not null)
                continue;

            if (!ArchivePath.IsSafeInnerPath(entry.Key, out var safeKey))
                continue;

            if (!safeKey.Equals(wanted, comparison))
                continue;

            return await ExtractOpenedEntryToTempAsync(
                opened,
                hostArchive,
                nestedArchives,
                wanted,
                safeKey,
                virtualPath,
                comparison,
                options,
                budget,
                setPartFile,
                token).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<string?> ExtractOpenedEntryToTempAsync(
        OpenedArchiveScope opened,
        string hostArchive,
        IReadOnlyList<string> nestedArchives,
        string wanted,
        string safeKey,
        string virtualPath,
        StringComparison comparison,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        Action<string?> setPartFile,
        CancellationToken token)
    {
        var archiveKey = BuildMountPrefix(Path.GetFullPath(hostArchive), nestedArchives);
        var tempDir = GetArchiveTempDir(archiveKey);
        Directory.CreateDirectory(tempDir);
        var dest = Path.Combine(tempDir, MakeUniqueTempFileName(wanted));

        var fullDest = Path.GetFullPath(dest);
        var fullBase = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullDest.StartsWith(fullBase, PathUtilities.GetComparison(fullBase)))
            return null;

        var partFile = dest + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        setPartFile(partFile);
        await CopyEntryToFileWithPasswordAsync(
            opened.ArchivePath,
            safeKey,
            opened.ArchiveName,
            virtualPath,
            partFile,
            comparison,
            options,
            budget,
            token).ConfigureAwait(false);

        File.Move(partFile, dest, overwrite: true);
        setPartFile(null);
        return dest;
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
        await Task.Run(async () =>
        {
            Directory.CreateDirectory(destinationDirectory);
            var createdFiles = new List<string>();
            var budget = new DecompressionBudget(ArchiveBudgets.Default);
            string? scratchDir = null;
            try
            {
                var (openPath, materializedScratch) = await MaterializeReadableArchiveAsync(
                    archivePath,
                    budget,
                    token).ConfigureAwait(false);
                scratchDir = materializedScratch;
                using var archive = ArchiveFactory.OpenArchive(new FileInfo(openPath));
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.LinkTarget is not null)
                        continue;

                    if (!ArchivePath.IsSafeInnerPath(entry.Key, out var safeKey))
                        continue;

                    if (entry.IsDirectory)
                    {
                        TryCreateSafeDirectory(safeKey, destinationDirectory);
                        continue;
                    }

                    var extracted = await ExtractEntryToDestinationAsync(
                        entry,
                        safeKey,
                        destinationDirectory,
                        budget,
                        token).ConfigureAwait(false);
                    if (extracted is not null)
                        createdFiles.Add(extracted);
                }
            }
            catch
            {
                foreach (var file in createdFiles)
                    TryDeleteFile(file);
                throw;
            }
            finally
            {
                TryDeleteDirectory(scratchDir);
            }
        }, token).ConfigureAwait(false);
    }

    public async ValueTask ExtractVirtualEntriesAsync(
        IReadOnlyList<string> virtualPaths,
        string destinationDirectory,
        CancellationToken token = default)
        => _ = await ExtractVirtualEntriesAsync(virtualPaths, destinationDirectory, options: null, token).ConfigureAwait(false);

    public async ValueTask<ArchiveExtractionResult> ExtractVirtualEntriesAsync(
        IReadOnlyList<string> virtualPaths,
        string destinationDirectory,
        ArchiveOperationOptions? options,
        CancellationToken token = default)
    {
        if (virtualPaths.Count == 0)
            return ArchiveExtractionResult.Empty;

        token.ThrowIfCancellationRequested();
        var budgets = (options ?? new ArchiveOperationOptions()).EffectiveBudgets;

        return await Task.Run(async () =>
        {
            Directory.CreateDirectory(destinationDirectory);
            var extractedPaths = new List<string>();
            var skippedUnsafeCount = 0;
            var skippedCount = 0;
            var budget = new DecompressionBudget(budgets);

            try
            {
                var grouped = GroupVirtualPathsForExtraction(
                    virtualPaths,
                    budgets,
                    ref skippedUnsafeCount,
                    ref skippedCount);

                foreach (var (mountKey, group) in grouped)
                {
                    skippedUnsafeCount += await ExtractGroupedArchiveAsync(
                        mountKey,
                        group,
                        destinationDirectory,
                        extractedPaths,
                        options,
                        budget,
                        token).ConfigureAwait(false);
                }

                var notice = skippedUnsafeCount > 0
                    ? $"Skipped {skippedUnsafeCount} unsafe archive {(skippedUnsafeCount == 1 ? "entry" : "entries")}."
                    : null;

                return new ArchiveExtractionResult(extractedPaths, skippedUnsafeCount, skippedCount, notice);
            }
            catch
            {
                foreach (var path in extractedPaths)
                    TryDeleteFile(path);
                throw;
            }
        }, token).ConfigureAwait(false);
    }

    private static Dictionary<string, (string Host, IReadOnlyList<string> Layers, List<string> Prefixes)> GroupVirtualPathsForExtraction(
        IReadOnlyList<string> virtualPaths,
        ArchiveBudgets budgets,
        ref int skippedUnsafeCount,
        ref int skippedCount)
    {
        // Group selections by their full archive mount chain (host + nested layers)
        // so each nested archive layer is unpacked only once per batch.
        var grouped = new Dictionary<string, (string Host, IReadOnlyList<string> Layers, List<string> Prefixes)>(StringComparer.Ordinal);
        foreach (var virtualPath in virtualPaths)
        {
            if (!ArchivePath.TryParseLayers(virtualPath, out var hostArchive, out var layers, out var inner))
            {
                skippedCount++;
                continue;
            }

            if (layers.Count > budgets.MaxNestingDepth)
                throw new ArchiveBudgetExceededException(
                    $"Archive nesting depth ({layers.Count}) exceeds the maximum allowed depth of {budgets.MaxNestingDepth}.");

            var normalizedInner = string.Empty;
            if (!string.IsNullOrEmpty(inner))
            {
                if (!ArchivePath.IsSafeInnerPath(inner, out normalizedInner))
                {
                    skippedUnsafeCount++;
                    continue;
                }
            }

            var mountKey = BuildMountPrefix(hostArchive, layers);
            if (!grouped.TryGetValue(mountKey, out var group))
            {
                group = (hostArchive, layers, new List<string>());
                grouped[mountKey] = group;
            }

            group.Prefixes.Add(normalizedInner);
        }

        return grouped;
    }

    private async Task<int> ExtractGroupedArchiveAsync(
        string mountKey,
        (string Host, IReadOnlyList<string> Layers, List<string> Prefixes) group,
        string destinationDirectory,
        List<string> extractedPaths,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(group.Host))
            return 0;

        var comparison = ArchivePath.GetEntryComparison(group.Host);
        await using var opened = await OpenNestedChainAsync(
            group.Host,
            group.Layers,
            options,
            budget,
            token).ConfigureAwait(false);
        if (opened is null)
            return 0;

        var skippedUnsafeCount = 0;
        // Materialise the matching safe keys first so password retry can reopen cleanly if needed.
        var matchedKeys = CollectMatchedExtractionKeys(
            opened.Archive,
            group.Prefixes,
            comparison,
            destinationDirectory,
            ref skippedUnsafeCount,
            token);
        if (matchedKeys.Count == 0)
            return skippedUnsafeCount;

        skippedUnsafeCount += await CopyMatchedExtractionKeysAsync(
            opened,
            mountKey,
            matchedKeys,
            destinationDirectory,
            extractedPaths,
            comparison,
            options,
            budget,
            token).ConfigureAwait(false);
        return skippedUnsafeCount;
    }

    private static List<string> CollectMatchedExtractionKeys(
        IArchive archive,
        List<string> prefixes,
        StringComparison comparison,
        string destinationDirectory,
        ref int skippedUnsafeCount,
        CancellationToken token)
    {
        var matchedKeys = new List<string>();
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.LinkTarget is not null || !ArchivePath.IsSafeInnerPath(entry.Key, out var safeKey))
            {
                skippedUnsafeCount++;
                continue;
            }

            if (!prefixes.Any(prefix => EntryMatches(safeKey, prefix, comparison)))
                continue;

            if (entry.IsDirectory)
            {
                TryCreateSafeDirectory(safeKey, destinationDirectory);
                continue;
            }

            matchedKeys.Add(safeKey);
        }

        return matchedKeys;
    }

    private async Task<int> CopyMatchedExtractionKeysAsync(
        OpenedArchiveScope opened,
        string mountKey,
        List<string> matchedKeys,
        string destinationDirectory,
        List<string> extractedPaths,
        StringComparison comparison,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        CancellationToken token)
    {
        var skippedUnsafeCount = 0;
        foreach (var safeKey in matchedKeys)
        {
            token.ThrowIfCancellationRequested();
            var destPath = ResolveSafeDestinationPath(safeKey, destinationDirectory);
            if (destPath is null)
            {
                skippedUnsafeCount++;
                continue;
            }

            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            var partFile = destPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
            try
            {
                await CopyEntryToFileWithPasswordAsync(
                    opened.ArchivePath,
                    safeKey,
                    opened.ArchiveName,
                    mountKey + safeKey,
                    partFile,
                    comparison,
                    options,
                    budget,
                    token).ConfigureAwait(false);

                File.Move(partFile, destPath, overwrite: false);
                extractedPaths.Add(destPath);
            }
            catch
            {
                TryDeleteFile(partFile);
                throw;
            }
        }

        return skippedUnsafeCount;
    }

    public async ValueTask<ArchiveSearchResult> SearchAsync(
        string virtualRootPath,
        string query,
        ArchiveSearchOptions? options = null,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(query)
            || !ArchivePath.TryParseLayers(virtualRootPath, out var hostArchive, out var nestedArchives, out var innerFilter))
        {
            return ArchiveSearchResult.Empty;
        }

        var effectiveOptions = options ?? new ArchiveSearchOptions();
        var budgets = effectiveOptions.EffectiveBudgets;
        if (nestedArchives.Count > budgets.MaxNestingDepth)
            throw new ArchiveBudgetExceededException(
                $"Archive nesting depth ({nestedArchives.Count}) exceeds the maximum allowed depth of {budgets.MaxNestingDepth}.");

        var parsed = SearchQueryParser.Parse(query);
        var searchTerm = query.Trim();

        return await Task.Run(async () =>
        {
            var state = new ArchiveSearchState();
            var budget = new DecompressionBudget(budgets);
            var opOptions = new ArchiveOperationOptions(budgets, effectiveOptions.PasswordProvider);

            await using var opened = await OpenNestedChainAsync(
                hostArchive,
                nestedArchives,
                opOptions,
                budget,
                token).ConfigureAwait(false);
            if (opened is null)
                return ArchiveSearchResult.Empty;

            var mountPrefix = BuildMountPrefix(hostArchive, nestedArchives);
            var normalizedFilter = innerFilter.Replace('\\', '/').Trim('/');
            var filterPrefix = string.IsNullOrEmpty(normalizedFilter) ? string.Empty : normalizedFilter + "/";

            await SearchArchiveRecursiveAsync(
                opened.Archive,
                hostArchive,
                mountPrefix,
                filterPrefix,
                nestedArchives.Count,
                parsed,
                searchTerm,
                effectiveOptions,
                budget,
                state,
                token).ConfigureAwait(false);

            return new ArchiveSearchResult(state.Items, state.ScannedCount, state.UnreadableCount, state.Capped, state.Notice);
        }, token).ConfigureAwait(false);
    }

    private async Task SearchArchiveRecursiveAsync(
        IArchive archive,
        string hostArchive,
        string mountPrefix,
        string filterPrefix,
        int currentDepth,
        ParsedSearchQuery parsed,
        string searchTerm,
        ArchiveSearchOptions options,
        DecompressionBudget budget,
        ArchiveSearchState state,
        CancellationToken token)
    {
        var comparison = ArchivePath.GetEntryComparison(hostArchive);
        var budgets = options.EffectiveBudgets;

        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (state.Items.Count >= budgets.MaxSearchMatches || state.ScannedCount >= budgets.MaxEntryCount)
            {
                state.Capped = true;
                return;
            }

            if (!await ProcessSearchEntryAsync(
                    entry,
                    hostArchive,
                    mountPrefix,
                    filterPrefix,
                    currentDepth,
                    parsed,
                    searchTerm,
                    options,
                    budget,
                    state,
                    comparison,
                    budgets,
                    token).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task<bool> ProcessSearchEntryAsync(
        IArchiveEntry entry,
        string hostArchive,
        string mountPrefix,
        string filterPrefix,
        int currentDepth,
        ParsedSearchQuery parsed,
        string searchTerm,
        ArchiveSearchOptions options,
        DecompressionBudget budget,
        ArchiveSearchState state,
        StringComparison comparison,
        ArchiveBudgets budgets,
        CancellationToken token)
    {
        if (entry.LinkTarget is not null || !ArchivePath.IsSafeInnerPath(entry.Key, out var safeKey))
        {
            state.UnreadableCount++;
            return true;
        }

        if (!string.IsNullOrEmpty(filterPrefix)
            && !safeKey.StartsWith(filterPrefix, comparison))
        {
            return true;
        }

        state.ScannedCount++;
        var name = Path.GetFileName(safeKey);
        var virtualEntryPath = mountPrefix + safeKey + (entry.IsDirectory ? "/" : string.Empty);
        var parentDir = ArchivePath.GetParent(virtualEntryPath);

        var nameMatched = name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
            || safeKey.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);
        var contentSnippet = await TrySearchEntryContentsAsync(
            entry,
            name,
            nameMatched,
            searchTerm,
            options,
            budgets,
            budget,
            state,
            safeKey,
            token).ConfigureAwait(false);
        if (state.Capped)
            return false;

        if (nameMatched || contentSnippet is not null)
            AddSearchMatch(entry, name, virtualEntryPath, parentDir, parsed, contentSnippet, state);

        return await TrySearchNestedArchiveAsync(
            entry,
            hostArchive,
            mountPrefix,
            safeKey,
            name,
            currentDepth,
            parsed,
            searchTerm,
            options,
            budget,
            state,
            budgets,
            token).ConfigureAwait(false);
    }

    private async Task<ContentMatchSnippet?> TrySearchEntryContentsAsync(
        IArchiveEntry entry,
        string name,
        bool nameMatched,
        string searchTerm,
        ArchiveSearchOptions options,
        ArchiveBudgets budgets,
        DecompressionBudget budget,
        ArchiveSearchState state,
        string safeKey,
        CancellationToken token)
    {
        if (!CanSearchEntryContents(entry, name, nameMatched, options, budgets))
            return null;

        try
        {
            return await TryFindContentMatchAsync(
                entry,
                searchTerm,
                budgets.MaxContentSearchBytesPerFile,
                budget,
                token).ConfigureAwait(false);
        }
        catch (ArchiveBudgetExceededException)
        {
            state.Capped = true;
            state.Notice = "Archive decompression budget reached while searching.";
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.UnreadableCount++;
            logger.LogDebug(ex, "Skipped unreadable archive member during search: '{Key}'", safeKey);
            return null;
        }
    }

    private static bool CanSearchEntryContents(
        IArchiveEntry entry,
        string name,
        bool nameMatched,
        ArchiveSearchOptions options,
        ArchiveBudgets budgets)
        => !entry.IsDirectory
           && !nameMatched
           && options.SearchContents
           && !entry.IsEncrypted
           && !ArchivePath.HasArchiveExtension(name)
           && entry.Size is > 0 and <= int.MaxValue
           && entry.Size <= budgets.MaxContentSearchBytesPerFile;

    private static void AddSearchMatch(
        IArchiveEntry entry,
        string name,
        string virtualEntryPath,
        string? parentDir,
        ParsedSearchQuery parsed,
        ContentMatchSnippet? contentSnippet,
        ArchiveSearchState state)
    {
        var highlights = SearchMatchHighlighter.FindNameHighlights(name, parsed);
        var fsEntry = new FileSystemEntry(
            virtualEntryPath,
            name,
            entry.IsDirectory,
            entry.IsDirectory ? 0L : entry.Size,
            entry.LastModifiedTime ?? DateTime.MinValue,
            entry.IsDirectory ? string.Empty : Path.GetExtension(name));

        var context = new SearchMatchContext(
            contentSnippet?.Text,
            contentSnippet?.LineNumber,
            highlights,
            parentDir);

        state.Items.Add(new SearchMatchItem(fsEntry, context));
    }

    private async Task<bool> TrySearchNestedArchiveAsync(
        IArchiveEntry entry,
        string hostArchive,
        string mountPrefix,
        string safeKey,
        string name,
        int currentDepth,
        ParsedSearchQuery parsed,
        string searchTerm,
        ArchiveSearchOptions options,
        DecompressionBudget budget,
        ArchiveSearchState state,
        ArchiveBudgets budgets,
        CancellationToken token)
    {
        if (!ShouldSearchNestedArchive(entry, name, currentDepth, options, budgets))
            return true;

        if (entry.IsEncrypted)
        {
            state.UnreadableCount++;
            return true;
        }

        string? scratchDir = null;
        try
        {
            scratchDir = CreateOperationScratchDir();
            var nestedFile = Path.Combine(scratchDir, MakeUniqueTempFileName(safeKey));
            await using (var src = await entry.OpenEntryStreamAsync(token).ConfigureAwait(false))
            await using (var dst = File.Create(nestedFile))
            {
                await CopyBoundedAsync(src, dst, budget, token).ConfigureAwait(false);
            }

            var (nestedOpenPath, nestedScratch) = await MaterializeReadableArchiveAsync(
                nestedFile,
                budget,
                token).ConfigureAwait(false);
            try
            {
                using var nestedArchive = ArchiveFactory.OpenArchive(new FileInfo(nestedOpenPath));
                var nestedMount = mountPrefix + safeKey + ArchivePath.NestedSeparator;
                await SearchArchiveRecursiveAsync(
                    nestedArchive,
                    hostArchive,
                    nestedMount,
                    string.Empty,
                    currentDepth + 1,
                    parsed,
                    searchTerm,
                    options,
                    budget,
                    state,
                    token).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteDirectory(nestedScratch);
            }

            return true;
        }
        catch (ArchiveBudgetExceededException)
        {
            state.Capped = true;
            state.Notice = "Archive decompression budget reached while searching nested archives.";
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            state.UnreadableCount++;
            logger.LogDebug(ex, "Skipped unreadable nested archive during search: '{Key}'", safeKey);
            return true;
        }
        finally
        {
            TryDeleteDirectory(scratchDir);
        }
    }

    private static bool ShouldSearchNestedArchive(
        IArchiveEntry entry,
        string name,
        int currentDepth,
        ArchiveSearchOptions options,
        ArchiveBudgets budgets)
        => !entry.IsDirectory
           && options.SearchNestedArchives
           && ArchivePath.HasArchiveExtension(name)
           && currentDepth < budgets.MaxNestingDepth;

    private sealed class ArchiveSearchState
    {
        public List<SearchMatchItem> Items { get; } = [];
        public int ScannedCount { get; set; }
        public int UnreadableCount { get; set; }
        public bool Capped { get; set; }
        public string? Notice { get; set; }
    }

    private static async Task<ContentMatchSnippet?> TryFindContentMatchAsync(
        IArchiveEntry entry,
        string searchTerm,
        int maxBytes,
        DecompressionBudget budget,
        CancellationToken token)
    {
        await using var stream = await entry.OpenEntryStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream((int)Math.Min(entry.Size, maxBytes));
        await CopyBoundedAsync(stream, buffer, budget, token, maxBytes).ConfigureAwait(false);

        var bytes = buffer.GetBuffer();
        var length = (int)buffer.Length;
        // Skip binary files quickly by checking for NUL bytes in the first 4 KiB.
        var probeLen = Math.Min(length, 4096);
        if (Array.IndexOf(bytes, (byte)0, 0, probeLen) >= 0)
            return null;

        var text = Encoding.UTF8.GetString(bytes, 0, length);
        var lineNumber = 1;
        var lineStart = 0;
        while (lineStart < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
                lineEnd = text.Length;

            var lineLength = lineEnd - lineStart;
            if (lineLength > 0 && text[lineStart + lineLength - 1] == '\r')
                lineLength--;

            var line = text.Substring(lineStart, lineLength);
            if (line.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 140)
                    trimmed = trimmed[..140] + "…";
                return new ContentMatchSnippet(trimmed, lineNumber);
            }

            lineStart = lineEnd + 1;
            lineNumber++;
        }

        return null;
    }

    private async Task<OpenedArchiveScope?> OpenNestedChainAsync(
        string hostArchive,
        IReadOnlyList<string> nestedArchives,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        CancellationToken token)
    {
        if (!File.Exists(hostArchive))
            return null;

        string? scratchDir = null;
        string? hostScratchDir = null;
        string? layerScratchDir = null;
        IArchive? currentArchive = null;
        var currentFilePath = hostArchive;
        var currentDisplayName = Path.GetFileName(hostArchive);
        var currentVirtualPath = ArchivePath.Mount(hostArchive);

        try
        {
            var (hostOpenPath, materializedHostScratch) = await MaterializeReadableArchiveAsync(
                hostArchive,
                budget,
                token).ConfigureAwait(false);
            hostScratchDir = materializedHostScratch;
            currentFilePath = hostOpenPath;

            currentArchive = await OpenArchiveWithPasswordAsync(
                currentFilePath,
                currentDisplayName,
                currentVirtualPath,
                options,
                token).ConfigureAwait(false);

            if (nestedArchives.Count == 0)
                return new OpenedArchiveScope(currentArchive, currentFilePath, currentDisplayName, hostScratchDir, null, TryDeleteDirectory);

            scratchDir = CreateOperationScratchDir();
            var comparison = ArchivePath.GetEntryComparison(hostArchive);

            for (var i = 0; i < nestedArchives.Count; i++)
            {
                var previousArchive = currentArchive
                    ?? throw new InvalidOperationException("The host archive was not opened.");
                currentArchive = null;
                var openedLayer = await OpenNextNestedLayerAsync(
                    nestedArchives[i],
                    i,
                    scratchDir,
                    previousArchive,
                    currentFilePath,
                    currentDisplayName,
                    currentVirtualPath,
                    comparison,
                    options,
                    budget,
                    hostScratchDir,
                    layerScratchDir,
                    token).ConfigureAwait(false);
                if (openedLayer is null)
                    return null;

                currentArchive = openedLayer.Value.Archive;
                currentFilePath = openedLayer.Value.FilePath;
                currentDisplayName = openedLayer.Value.DisplayName;
                currentVirtualPath = openedLayer.Value.VirtualPath;
                layerScratchDir = openedLayer.Value.LayerScratchDir;
            }

            return new OpenedArchiveScope(
                currentArchive ?? throw new InvalidOperationException("The nested archive chain was not opened."),
                currentFilePath,
                currentDisplayName,
                scratchDir,
                hostScratchDir,
                TryDeleteDirectory,
                layerScratchDir);
        }
        catch
        {
            currentArchive?.Dispose();
            TryDeleteDirectory(scratchDir);
            TryDeleteDirectory(hostScratchDir);
            TryDeleteDirectory(layerScratchDir);
            throw;
        }
    }

    private async Task<(IArchive Archive, string FilePath, string DisplayName, string VirtualPath, string? LayerScratchDir)?> OpenNextNestedLayerAsync(
        string layerKey,
        int layerIndex,
        string scratchDir,
        IArchive currentArchive,
        string currentFilePath,
        string currentDisplayName,
        string currentVirtualPath,
        StringComparison comparison,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        string? hostScratchDir,
        string? layerScratchDir,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ArchivePath.IsSafeInnerPath(layerKey, out var safeLayerKey))
        {
            currentArchive.Dispose();
            TryDeleteDirectory(scratchDir);
            TryDeleteDirectory(hostScratchDir);
            TryDeleteDirectory(layerScratchDir);
            return null;
        }

        var extractedLayerPath = Path.Combine(scratchDir, $"layer_{layerIndex}_{MakeUniqueTempFileName(safeLayerKey)}");
        var layerVirtualPath = currentVirtualPath + safeLayerKey;

        if (!ArchiveContainsSafeKey(currentArchive, safeLayerKey, comparison, token))
        {
            currentArchive.Dispose();
            TryDeleteDirectory(scratchDir);
            TryDeleteDirectory(hostScratchDir);
            TryDeleteDirectory(layerScratchDir);
            return null;
        }

        await CopyEntryToFileWithPasswordAsync(
            currentFilePath,
            safeLayerKey,
            currentDisplayName,
            layerVirtualPath,
            extractedLayerPath,
            comparison,
            options,
            budget,
            token).ConfigureAwait(false);

        currentArchive.Dispose();
        TryDeleteDirectory(layerScratchDir);

        var displayName = Path.GetFileName(safeLayerKey);
        var virtualPath = layerVirtualPath + ArchivePath.NestedSeparator;

        var (layerOpenPath, materializedLayerScratch) = await MaterializeReadableArchiveAsync(
            extractedLayerPath,
            budget,
            token).ConfigureAwait(false);

        var archive = await OpenArchiveWithPasswordAsync(
            layerOpenPath,
            displayName,
            virtualPath,
            options,
            token).ConfigureAwait(false);
        return (archive, layerOpenPath, displayName, virtualPath, materializedLayerScratch);
    }

    private static bool ArchiveContainsSafeKey(
        IArchive archive,
        string safeLayerKey,
        StringComparison comparison,
        CancellationToken token)
    {
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDirectory || entry.LinkTarget is not null)
                continue;
            if (!ArchivePath.IsSafeInnerPath(entry.Key, out var entrySafeKey))
                continue;
            if (!entrySafeKey.Equals(safeLayerKey, comparison))
                continue;

            return true;
        }

        return false;
    }

    private static async Task<(string OpenPath, string? ScratchDir)> MaterializeReadableArchiveAsync(
        string archiveFilePath,
        DecompressionBudget budget,
        CancellationToken token)
    {
        if (ArchiveFormats.GetKind(archiveFilePath) != ArchiveKind.TarGZip)
            return (archiveFilePath, null);

        // SharpCompress cannot open a gzip-compressed TAR as a random-access archive.
        var scratchDir = Path.Combine(AppPaths.TempRoot, "ops", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchDir);
        var tarPath = Path.Combine(scratchDir, "contents.tar");
        try
        {
            await using var file = ArchiveReader.OpenSequential(archiveFilePath);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            await using var destination = File.Create(tarPath);
            await CopyBoundedAsync(gzip, destination, budget, token).ConfigureAwait(false);
            return (tarPath, scratchDir);
        }
        catch
        {
            try
            {
                if (Directory.Exists(scratchDir))
                    Directory.Delete(scratchDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static void TryCreateSafeDirectory(string safeKey, string destinationDirectory)
    {
        var destPath = Path.Combine(
            destinationDirectory,
            safeKey.Replace('/', Path.DirectorySeparatorChar));
        var fullDest = Path.GetFullPath(destPath);
        var fullBase = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullDest.StartsWith(fullBase, PathUtilities.GetComparison(fullBase)))
            return;

        Directory.CreateDirectory(destPath);
    }

    private static async Task<IArchive> OpenArchiveWithPasswordAsync(
        string archiveFilePath,
        string displayName,
        string virtualPath,
        ArchiveOperationOptions? options,
        CancellationToken token)
    {
        try
        {
            return ArchiveFactory.OpenArchive(new FileInfo(archiveFilePath));
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            if (options?.PasswordProvider is null)
                throw new ArchivePasswordRequiredException($"Archive '{displayName}' requires a password.");

            for (var attempt = 0; attempt < MaxPasswordAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var password = await options.PasswordProvider(
                    new ArchivePasswordRequest(displayName, virtualPath, IsRetry: attempt > 0),
                    token).ConfigureAwait(false);
                if (password is null)
                    throw new OperationCanceledException("Password prompt cancelled.", token);

                try
                {
                    return ArchiveFactory.OpenArchive(
                        new FileInfo(archiveFilePath),
                        new ReaderOptions { Password = password });
                }
                catch (Exception retryEx) when (IsPasswordError(retryEx) && attempt + 1 < MaxPasswordAttempts)
                {
                    // Retry with a fresh prompt without retaining the previous password.
                }
            }

            throw new ArchivePasswordRequiredException($"Incorrect password for archive '{displayName}'.");
        }
    }

    private static async Task CopyEntryToFileWithPasswordAsync(
        string archiveFilePath,
        string safeKey,
        string displayName,
        string virtualPath,
        string destinationFilePath,
        StringComparison comparison,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        CancellationToken token)
    {
        string? password = null;
        for (var attempt = 0; attempt <= MaxPasswordAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (await TryCopyOpenedEntryAsync(
                        archiveFilePath,
                        safeKey,
                        displayName,
                        virtualPath,
                        destinationFilePath,
                        comparison,
                        options,
                        budget,
                        password,
                        token).ConfigureAwait(false) is { } promptedPassword)
                {
                    password = promptedPassword;
                    continue;
                }

                return;
            }
            catch (Exception ex) when (IsPasswordError(ex))
            {
                password = await RetryCopyPasswordAsync(
                    destinationFilePath,
                    displayName,
                    virtualPath,
                    options,
                    attempt,
                    token).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string?> TryCopyOpenedEntryAsync(
        string archiveFilePath,
        string safeKey,
        string displayName,
        string virtualPath,
        string destinationFilePath,
        StringComparison comparison,
        ArchiveOperationOptions? options,
        DecompressionBudget budget,
        string? password,
        CancellationToken token)
    {
        var readerOptions = password is null ? null : new ReaderOptions { Password = password };
        using var archive = readerOptions is null
            ? ArchiveFactory.OpenArchive(new FileInfo(archiveFilePath))
            : ArchiveFactory.OpenArchive(new FileInfo(archiveFilePath), readerOptions);

        var entry = FindSafeArchiveEntry(archive, safeKey, comparison);
        if (entry is null)
            throw new FileNotFoundException("Archive entry was not found.", safeKey);

        if (entry.IsEncrypted && password is null)
            return await PromptArchivePasswordAsync(displayName, virtualPath, options, isRetry: false, token).ConfigureAwait(false);

        await using var src = await entry.OpenEntryStreamAsync(token).ConfigureAwait(false);
        await using var dst = File.Create(destinationFilePath);
        await CopyBoundedAsync(src, dst, budget, token).ConfigureAwait(false);
        return null;
    }

    private static IArchiveEntry? FindSafeArchiveEntry(
        IArchive archive,
        string safeKey,
        StringComparison comparison)
        => archive.Entries.FirstOrDefault(e =>
            !e.IsDirectory
            && e.LinkTarget is null
            && ArchivePath.IsSafeInnerPath(e.Key, out var k)
            && k.Equals(safeKey, comparison));

    private static async Task<string> PromptArchivePasswordAsync(
        string displayName,
        string virtualPath,
        ArchiveOperationOptions? options,
        bool isRetry,
        CancellationToken token)
    {
        if (options?.PasswordProvider is null)
            throw new ArchivePasswordRequiredException($"Archive member '{displayName}' requires a password.");

        var password = await options.PasswordProvider(
            new ArchivePasswordRequest(displayName, virtualPath, IsRetry: isRetry),
            token).ConfigureAwait(false);
        if (password is null)
            throw new OperationCanceledException("Password prompt cancelled.", token);

        return password;
    }

    private static async Task<string> RetryCopyPasswordAsync(
        string destinationFilePath,
        string displayName,
        string virtualPath,
        ArchiveOperationOptions? options,
        int attempt,
        CancellationToken token)
    {
        if (File.Exists(destinationFilePath))
            File.Delete(destinationFilePath);

        if (attempt >= MaxPasswordAttempts)
            throw new ArchivePasswordRequiredException($"Incorrect password for archive '{displayName}'.");

        return await PromptArchivePasswordAsync(displayName, virtualPath, options, isRetry: attempt > 0, token)
            .ConfigureAwait(false);
    }

    private static bool IsPasswordError(Exception ex)
        => ex is SharpCompress.Common.CryptographicException
            or System.Security.Cryptography.CryptographicException
            || (ex.Message?.Contains("password", StringComparison.OrdinalIgnoreCase) ?? false)
            || (ex.InnerException is not null && IsPasswordError(ex.InnerException));

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        DecompressionBudget budget,
        CancellationToken token,
        int? perStreamLimit = null)
    {
        var buffer = new byte[8192];
        long writtenForStream = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
                return;

            writtenForStream += read;
            if (perStreamLimit.HasValue && writtenForStream > perStreamLimit.Value)
                throw new ArchiveBudgetExceededException("Archive member exceeds the per-file size limit.");

            budget.ConsumeBytes(read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
    }

    private static string? ResolveSafeDestinationPath(string safeKey, string destinationDirectory)
    {
        var destPath = Path.Combine(
            destinationDirectory,
            safeKey.Replace('/', Path.DirectorySeparatorChar));

        var fullDest = Path.GetFullPath(destPath);
        var fullBase = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullDest.StartsWith(fullBase, PathUtilities.GetComparison(fullBase)))
            return null;

        if (File.Exists(destPath))
            destPath = FileOperationPathHelper.EnsureUniqueFilePath(destPath);

        return destPath;
    }

    private static async Task<string?> ExtractEntryToDestinationAsync(
        IArchiveEntry entry,
        string safeKey,
        string destinationDirectory,
        DecompressionBudget budget,
        CancellationToken token)
    {
        var destPath = ResolveSafeDestinationPath(safeKey, destinationDirectory);
        if (destPath is null)
            return null;

        var destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var partFile = destPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            await using (var src = await entry.OpenEntryStreamAsync(token).ConfigureAwait(false))
            await using (var dst = File.Create(partFile))
            {
                await CopyBoundedAsync(src, dst, budget, token).ConfigureAwait(false);
            }

            File.Move(partFile, destPath, overwrite: false);
            return destPath;
        }
        catch
        {
            if (File.Exists(partFile))
                File.Delete(partFile);
            throw;
        }
    }

    private static string BuildMountPrefix(string hostArchive, IReadOnlyList<string> nestedArchives)
    {
        var prefix = ArchivePath.Mount(hostArchive);
        foreach (var layer in nestedArchives)
            prefix += layer.Replace('\\', '/').Trim('/') + ArchivePath.NestedSeparator;
        return prefix;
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

    private IReadOnlyList<FileSystemEntry> EnumerateOpenedArchive(
        IArchive archive,
        string hostArchivePath,
        string mountPrefix,
        string innerFilter,
        DecompressionBudget budget,
        CancellationToken token)
    {
        using var poolList = new ArrayPoolList<FileSystemEntry>(128);
        var normalizedFilter = innerFilter.Replace('\\', '/').Trim('/');
        var filterPrefix = string.IsNullOrEmpty(normalizedFilter) ? string.Empty : normalizedFilter + "/";
        var comparison = ArchivePath.GetEntryComparison(hostArchivePath);
        var seenChildren = new HashSet<string>(ArchivePath.GetEntryComparer(hostArchivePath));

        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            budget.ConsumeEntry();

            if (entry.LinkTarget is not null || !ArchivePath.IsSafeInnerPath(entry.Key, out var key))
                continue;

            if (!key.StartsWith(filterPrefix, comparison))
                continue;

            var tail = key[filterPrefix.Length..].TrimEnd('/');
            if (string.IsNullOrEmpty(tail))
                continue;

            if (TryCreateEnumeratedChild(seenChildren, entry, mountPrefix, filterPrefix, tail) is { } child)
                poolList.Add(child);
        }

        return poolList.ToArray();
    }

    private static FileSystemEntry? TryCreateEnumeratedChild(
        HashSet<string> seenChildren,
        IArchiveEntry entry,
        string mountPrefix,
        string filterPrefix,
        string tail)
    {
        var slash = tail.IndexOf('/');
        if (slash < 0)
            return TryCreateEnumeratedLeaf(seenChildren, entry, mountPrefix, filterPrefix, tail);

        var child = tail[..slash];
        if (!seenChildren.Add(child))
            return null;

        return new FileSystemEntry(
            mountPrefix + filterPrefix + child + "/",
            child,
            true,
            0L,
            DateTime.MinValue,
            string.Empty);
    }

    private static FileSystemEntry? TryCreateEnumeratedLeaf(
        HashSet<string> seenChildren,
        IArchiveEntry entry,
        string mountPrefix,
        string filterPrefix,
        string tail)
    {
        if (entry.IsDirectory)
        {
            if (!seenChildren.Add(tail))
                return null;

            return new FileSystemEntry(
                mountPrefix + filterPrefix + tail + "/",
                tail,
                true,
                0L,
                entry.LastModifiedTime ?? DateTime.MinValue,
                string.Empty);
        }

        if (!seenChildren.Add(tail))
            return null;

        return new FileSystemEntry(
            mountPrefix + filterPrefix + tail,
            tail,
            false,
            entry.Size,
            entry.LastModifiedTime ?? DateTime.MinValue,
            Path.GetExtension(tail));
    }

    private sealed class DecompressionBudget(ArchiveBudgets budgets)
    {
        private long _bytes;
        private int _entries;

        public void ConsumeBytes(int count)
        {
            _bytes += count;
            if (_bytes > budgets.MaxDecompressedBytes)
                throw new ArchiveBudgetExceededException(
                    $"Archive decompression exceeded the {budgets.MaxDecompressedBytes:N0}-byte safety budget.");
        }

        public void ConsumeEntry()
        {
            _entries++;
            if (_entries > budgets.MaxEntryCount)
                throw new ArchiveBudgetExceededException(
                    $"Archive entry count exceeded the {budgets.MaxEntryCount:N0}-entry safety budget.");
        }
    }

    private sealed class OpenedArchiveScope(
        IArchive archive,
        string archivePath,
        string archiveName,
        string? scratchDir,
        string? extraScratchDir,
        Action<string?> cleanupDirectory,
        string? layerScratchDir = null) : IAsyncDisposable
    {
        public IArchive Archive { get; } = archive;
        public string ArchivePath { get; } = archivePath;
        public string ArchiveName { get; } = archiveName;

        public ValueTask DisposeAsync()
        {
            Archive.Dispose();
            cleanupDirectory(scratchDir);
            cleanupDirectory(extraScratchDir);
            cleanupDirectory(layerScratchDir);
            return ValueTask.CompletedTask;
        }
    }
}
