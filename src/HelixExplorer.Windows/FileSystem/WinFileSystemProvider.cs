using HelixExplorer.Core.Collections;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Filtering;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Sorting;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinFileSystemProvider(
    IShellFolderEnumerator shell,
    INetworkConnectionService networkConnections,
    ILogger<WinFileSystemProvider> logger)
    : IFileSystemProvider
{
    private const int ErrorAccessDenied = unchecked((int)0x80070005);
    private const int ErrorLogonFailure = unchecked((int)0x8007052E);

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple
    };

    public async ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path))
            return DirectoryListing.Empty;

        if (ShellPath.IsShellPath(path))
        {
            var shellEntries = await shell.EnumerateAsync(path, cancellationToken).ConfigureAwait(false);
            return new DirectoryListing(path, shellEntries);
        }

        var resolved = ResolvePath(path);
        if (NetworkPath.IsNetworkRoot(resolved))
        {
            var shellEntries = await shell.EnumerateAsync(ShellPath.Network, cancellationToken).ConfigureAwait(false);
            return new DirectoryListing(NetworkPath.Root, NormalizeShellNetworkEntries(shellEntries));
        }

        if (NetworkPath.IsServerRoot(resolved))
        {
            var shares = await EnumerateServerSharesAsync(resolved, cancellationToken).ConfigureAwait(false);
            return new DirectoryListing(resolved, shares);
        }

        var entries = await EnumeratePathAsync(resolved, cancellationToken).ConfigureAwait(false);
        return new DirectoryListing(resolved, entries);
    }

    private async Task<IReadOnlyList<FileSystemEntry>> EnumerateServerSharesAsync(
        string serverRoot,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(
                () => WinNetworkShareEnumerator.EnumerateShares(serverRoot, logger, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            if (!await networkConnections.EnsureConnectedAsync(serverRoot, cancellationToken).ConfigureAwait(false))
                throw;

            return await Task.Run(
                () => WinNetworkShareEnumerator.EnumerateShares(serverRoot, logger, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<FileSystemEntry>> EnumeratePathAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => Enumerate(path, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (NetworkPath.IsUnc(path) && IsCredentialFailure(ex))
        {
            if (!await networkConnections.EnsureConnectedAsync(path, cancellationToken).ConfigureAwait(false))
                throw;

            return await Task.Run(() => Enumerate(path, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    // Matched by HResult only: message text is localized, and loose "access" matching pulled ordinary
    // SMB errors into the credential prompt.
    private static bool IsCredentialFailure(Exception ex)
        => ex is UnauthorizedAccessException
           || (ex is IOException io && io.HResult is ErrorAccessDenied or ErrorLogonFailure);

    public async ValueTask<SearchResult> SearchRecursiveAsync(
        string path,
        string query,
        SearchOptions options,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path) || string.IsNullOrWhiteSpace(query))
            return SearchResult.Empty;

        var resolved = ResolvePath(path);
        var entries = new List<FileSystemEntry>(Math.Min(options.MaxResults, 256));
        var capped = false;
        await foreach (var batch in StreamSearchRecursiveAsyncCore(resolved, query.Trim(), options, cancellationToken).ConfigureAwait(false))
        {
            foreach (var item in batch.Items)
                entries.Add(item.Entry);
            if (batch.Capped)
                capped = true;
        }

        return new SearchResult(entries, capped);
    }

    public async IAsyncEnumerable<SearchBatch> StreamSearchRecursiveAsync(
        string path,
        string query,
        SearchOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path) || string.IsNullOrWhiteSpace(query))
        {
            yield return new SearchBatch([], 0, 0, Capped: false, IsFinal: true);
            yield break;
        }

        var resolved = ResolvePath(path);
        await foreach (var batch in StreamSearchRecursiveAsyncCore(resolved, query.Trim(), options, cancellationToken).ConfigureAwait(false))
            yield return batch;
    }

    public string ExpandPathVariables(string path) => Environment.ExpandEnvironmentVariables(path);

    public StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;

    public bool IsValidFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.EndsWith('.') || name.EndsWith(' ')
            || name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        var dot = name.IndexOf('.');
        var device = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            return false;

        return device.Length != 4 || !(device.StartsWith("COM", StringComparison.Ordinal)
            || device.StartsWith("LPT", StringComparison.Ordinal)) || !"123456789¹²³".Contains(device[3]);
    }

    public string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        if (ShellPath.IsShellPath(path))
            return path;

        if (NetworkPath.IsUnc(path))
        {
            var normalized = NetworkPath.Normalize(path);
            // "hostname (DS423+)" is a shell comment, not a server name. Drop it before WNet sees it.
            if (NetworkPath.IsServerRoot(normalized))
                return NetworkPath.ServerRootFromShell(normalized, normalized) ?? normalized;

            return normalized;
        }

        try
        {
            var full = Path.GetFullPath(path);
            if (full.Length == 2 && full[1] == ':')
                full += Path.DirectorySeparatorChar;
            return full;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "ResolvePath failed for '{Path}'", path);
            return path;
        }
    }

    public bool DirectoryExists(string path)
        => ShellPath.IsShellPath(path)
           || NetworkPath.IsUnc(path)
           || (!string.IsNullOrEmpty(path) && Directory.Exists(path));

    public bool FileExists(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

    private static IReadOnlyList<FileSystemEntry> NormalizeShellNetworkEntries(IReadOnlyList<FileSystemEntry> entries)
    {
        var normalized = new List<FileSystemEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var path = NetworkPath.ServerRootFromShell(entry.FullPath, entry.Name);
            if (path is null)
                continue;

            normalized.Add(entry with { FullPath = path, IsDirectory = true, Extension = string.Empty });
        }

        normalized.Sort(FileSystemEntryComparer.For(SortColumn.Name, descending: false));
        return normalized;
    }

    private async IAsyncEnumerable<SearchBatch> StreamSearchRecursiveAsyncCore(
        string path,
        string query,
        SearchOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var parsed = SearchQueryParser.Parse(query);
        if (parsed.IsEmpty)
        {
            yield return new SearchBatch([], 0, 0, Capped: false, IsFinal: true);
            yield break;
        }

        var batchSize = Math.Max(1, options.StreamBatchSize);
        var batchBuffer = new List<SearchMatchItem>(batchSize);
        var totalMatched = 0;
        var batchScanned = 0;
        var batchUnreadable = 0;

        var dirQueue = new Queue<(string Dir, int Depth)>();
        dirQueue.Enqueue((path, 0));

        var explicitContentTerms = parsed.ContentTerms;
        var fallbackContentNeedle = explicitContentTerms.Count == 0
                                    && options.SearchFileContents
                                    && parsed.Globs.Count == 0
                                    && (parsed.Phrases.Count > 0 || parsed.Terms.Count > 0)
            ? (parsed.Phrases.Count > 0 ? parsed.Phrases[0] : string.Join(' ', parsed.Terms))
            : null;

        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = options.IncludeHiddenAndSystem
                ? 0
                : FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
            MatchType = MatchType.Simple,
        };

        var capped = false;
        var rootPrefixLength = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;

        while (dirQueue.Count > 0 && !capped)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, depth) = dirQueue.Dequeue();
            if (options.ExcludedDirectories.Count > 0 && options.ExcludedDirectories.Any(excluded => PathUtilities.IsSameOrChildPath(excluded, currentDir)))
                continue;

            IEnumerable<FileSystemInfo> children;
            try
            {
                children = new DirectoryInfo(currentDir).EnumerateFileSystemInfos("*", opts);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                batchUnreadable++;
                logger.LogDebug(ex, "Skipping inaccessible directory '{Directory}' during search", currentDir);
                continue;
            }

            using var enumerator = children.GetEnumerator();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                FileSystemInfo info;
                try
                {
                    if (!enumerator.MoveNext())
                        break;
                    info = enumerator.Current;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    batchUnreadable++;
                    logger.LogDebug(ex, "Skipping inaccessible entry under '{Directory}' during search", currentDir);
                    break;
                }

                if (options.ExcludedDirectories.Count > 0 && options.ExcludedDirectories.Any(excluded => PathUtilities.IsSameOrChildPath(excluded, info.FullName)))
                    continue;
                batchScanned++;
                var isDir = (info.Attributes & FileAttributes.Directory) != 0;
                if (isDir && depth < options.MaxDepth &&
                    (!options.UseFilenameIndex || (info.Attributes & FileAttributes.ReparsePoint) == 0))
                    dirQueue.Enqueue((info.FullName, depth + 1));

                long size = 0;
                DateTime modified = DateTime.MinValue;
                try
                {
                    modified = info.LastWriteTimeUtc;
                    if (!isDir && info is FileInfo fi)
                        size = fi.Length;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    batchUnreadable++;
                    logger.LogDebug(ex, "Failed to read metadata for '{Path}' during search", info.FullName);
                }

                var ext = isDir ? string.Empty : info.Extension;
                var isHidden = (info.Attributes & FileAttributes.Hidden) != 0;
                var entry = new FileSystemEntry(info.FullName, info.Name, isDir, size, modified, ext, isHidden);

                if (!SearchQueryEvaluator.MatchesMetadata(entry, parsed))
                    continue;

                var relative = info.FullName.Length > rootPrefixLength
                    ? info.FullName[(rootPrefixLength + 1)..].Replace('\\', '/')
                    : info.Name;

                var nameMatches = !parsed.HasNamePredicates
                                  || SearchQueryEvaluator.MatchesName(entry, parsed, relative);

                ContentMatchSnippet? snippet = null;
                if (explicitContentTerms.Count > 0)
                {
                    if (!nameMatches || isDir || !FileContentSearcher.IsSearchableExtension(ext) || !WinFilePreviewSource.IsAvailableLocally(info.Attributes))
                        continue;

                    var allContentMatched = true;
                    for (var c = 0; c < explicitContentTerms.Count; c++)
                    {
                        try
                        {
                            var found = await FileContentSearcher.FindSnippetAsync(
                                info.FullName,
                                explicitContentTerms[c],
                                options.MaxContentBytes,
                                options.MaxSnippetLength,
                                token).ConfigureAwait(false);
                            if (found is null)
                            {
                                allContentMatched = false;
                                break;
                            }

                            snippet ??= found;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            batchUnreadable++;
                            allContentMatched = false;
                            logger.LogDebug(ex, "Unreadable file '{Path}' during content search", info.FullName);
                            break;
                        }
                    }

                    if (!allContentMatched)
                        continue;
                }
                else if (!nameMatches)
                {
                    if (fallbackContentNeedle is null
                        || isDir
                        || !FileContentSearcher.IsSearchableExtension(ext) || !WinFilePreviewSource.IsAvailableLocally(info.Attributes))
                    {
                        continue;
                    }

                    try
                    {
                        snippet = await FileContentSearcher.FindSnippetAsync(
                            info.FullName,
                            fallbackContentNeedle,
                            options.MaxContentBytes,
                            options.MaxSnippetLength,
                            token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        batchUnreadable++;
                        logger.LogDebug(ex, "Unreadable file '{Path}' during content search", info.FullName);
                        continue;
                    }

                    if (snippet is null)
                        continue;
                }

                var context = new SearchMatchContext(
                    snippet?.Text,
                    snippet?.LineNumber,
                    SearchMatchHighlighter.FindNameHighlights(info.Name, parsed),
                    Path.GetDirectoryName(info.FullName));
                batchBuffer.Add(new SearchMatchItem(entry, context));
                totalMatched++;

                if (totalMatched >= options.MaxResults)
                {
                    capped = true;
                    break;
                }

                if (batchBuffer.Count >= batchSize)
                {
                    yield return new SearchBatch(
                        batchBuffer.ToList(),
                        batchScanned,
                        batchUnreadable,
                        Capped: false,
                        IsFinal: false);
                    batchBuffer.Clear();
                    batchScanned = 0;
                    batchUnreadable = 0;
                }
            }
        }

        yield return new SearchBatch(
            batchBuffer.ToList(),
            batchScanned,
            batchUnreadable,
            capped,
            IsFinal: true);
    }

    private IReadOnlyList<FileSystemEntry> Enumerate(string path, CancellationToken token)
    {
        using var entries = new ArrayPoolList<FileSystemEntry>(128);

        try
        {
            var dir = new DirectoryInfo(path);
            // IgnoreInaccessible swallows access denied on the share root itself, so a share that needs
            // credentials would list as empty and never reach the prompt.
            var infos = NetworkPath.IsUnc(path)
                ? dir.EnumerateFileSystemInfos()
                : dir.EnumerateFileSystemInfos("*", Options);
            foreach (var info in infos)
            {
                token.ThrowIfCancellationRequested();

                var isDir = (info.Attributes & FileAttributes.Directory) != 0;
                long size = 0;
                DateTime modified;
                try
                {
                    modified = info.LastWriteTimeUtc;
                    if (!isDir && info is FileInfo fi)
                        size = fi.Length;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    logger.LogWarning(ex, "Skipping inaccessible entry '{FullName}'", info.FullName);
                    modified = DateTime.MinValue;
                }

                var ext = isDir ? string.Empty : info.Extension;
                var isHidden = (info.Attributes & FileAttributes.Hidden) != 0;
                entries.Add(new FileSystemEntry(info.FullName, info.Name, isDir, size, modified, ext, isHidden));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException)
        {
            logger.LogError(ex, "Enumerate failed on '{Path}'", path);
            // Surface UNC failures so the pane can show Access denied / unavailable instead of an empty folder.
            if (NetworkPath.IsUnc(path))
                throw;
        }

        var snapshot = entries.ToArray();
        Array.Sort(snapshot, FileSystemEntryComparer.For(SortColumn.Name, descending: false));
        return snapshot;
    }
}
