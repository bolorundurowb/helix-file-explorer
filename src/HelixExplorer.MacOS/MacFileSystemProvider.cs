using HelixExplorer.Core.Collections;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Filtering;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Sorting;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

namespace HelixExplorer.MacOS;

public sealed class MacFileSystemProvider(
    IShellFolderEnumerator shell,
    ILogger<MacFileSystemProvider> logger)
    : IFileSystemProvider
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple
    };

    public async ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return DirectoryListing.Empty;

        if (ShellPath.IsShellPath(path))
            return await shell.EnumerateListingAsync(path, cancellationToken).ConfigureAwait(false);

        var resolved = ResolvePath(path);
        if (NetworkPath.IsNetworkRoot(resolved))
        {
            var listing = await shell.EnumerateListingAsync(ShellPath.Network, cancellationToken).ConfigureAwait(false);
            return new DirectoryListing(resolved, listing.Entries, listing.IsPartial);
        }

        var entries = await Task.Run(() => Enumerate(resolved, cancellationToken), cancellationToken).ConfigureAwait(false);
        return new DirectoryListing(resolved, entries);
    }

    public async ValueTask<SearchResult> SearchRecursiveAsync(
        string path,
        string query,
        SearchOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path) || string.IsNullOrWhiteSpace(query))
            return SearchResult.Empty;

        var resolved = ResolvePath(path);
        var entries = new List<FileSystemEntry>(Math.Min(options.MaxResults, 256));
        var capped = false;
        await foreach (var batch in StreamSearchRecursiveAsync(resolved, query.Trim(), options, cancellationToken).ConfigureAwait(false))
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
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path) || string.IsNullOrWhiteSpace(query))
        {
            yield return new SearchBatch([], 0, 0, Capped: false, IsFinal: true);
            yield break;
        }

        var resolved = ResolvePath(path);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = lifetime.Token;
        var channel = Channel.CreateBounded<SearchBatch>(new BoundedChannelOptions(2)
        {
            SingleReader = true,
            SingleWriter = true
        });
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var batch in StreamSearchRecursiveAsyncCore(resolved, query.Trim(), options, token).ConfigureAwait(false))
                    await channel.Writer.WriteAsync(batch, token).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);
        try
        {
            await foreach (var batch in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return batch;
        }
        finally
        {
            lifetime.Cancel();
            await producer.ConfigureAwait(false);
        }
    }

    public string ExpandPathVariables(string path)
        => path == "~" ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : path.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
                : Environment.ExpandEnvironmentVariables(path);

    public bool IsApplicationBundle(string path)
        => path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(path);

    public StringComparer PathComparer => PathUtilities.PathComparer;

    public bool IsValidFileName(string name)
        => !string.IsNullOrWhiteSpace(name) && name is not "." and not ".."
           && name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) < 0
           && System.Text.Encoding.UTF8.GetByteCount(name) <= 255;

    public string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || ShellPath.IsShellPath(path) || NetworkPath.IsNetworkRoot(path) || PathUtilities.Classify(path) == PathKind.Remote)
            return path;
        try { return Path.GetFullPath(ExpandPathVariables(path)); }
        catch (ArgumentException) { return path; }
    }

    public bool DirectoryExists(string path)
        => ShellPath.IsShellPath(path) || NetworkPath.IsNetworkRoot(path) || Directory.Exists(ResolvePath(path));

    public bool FileExists(string path) => File.Exists(ResolvePath(path));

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
            IgnoreInaccessible = false,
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
                if (!options.IncludeHiddenAndSystem && info.Name.StartsWith('.'))
                    continue;
                if (isDir && depth < options.MaxDepth && info.LinkTarget is null && !info.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                    dirQueue.Enqueue((info.FullName, depth + 1));

                var entry = ReadSearchEntry(info, isDir, ref batchUnreadable);

                if (!SearchQueryEvaluator.MatchesMetadata(entry, parsed))
                    continue;

                var relative = info.FullName.Length > rootPrefixLength
                    ? info.FullName[(rootPrefixLength + 1)..]
                    : info.Name;

                var nameMatches = !parsed.HasNamePredicates
                                  || SearchQueryEvaluator.MatchesName(entry, parsed, relative);

                if (explicitContentTerms.Count > 0 && !nameMatches)
                    continue;

                ContentMatchSnippet? snippet = null;
                if (explicitContentTerms.Count > 0 || !nameMatches)
                {
                    if ((explicitContentTerms.Count == 0 && fallbackContentNeedle is null)
                        || isDir || !FileContentSearcher.IsSearchableExtension(entry.Extension)
                        || !CanReadContent(info.FullName))
                        continue;

                    var content = await MatchContentAsync(info.FullName, explicitContentTerms, fallbackContentNeedle, options, token)
                        .ConfigureAwait(false);
                    if (content.Unreadable)
                        batchUnreadable++;
                    if (content.Snippet is null)
                        continue;
                    snippet = content.Snippet;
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

    private FileSystemEntry ReadSearchEntry(FileSystemInfo info, bool isDirectory, ref int unreadable)
    {
        long size = 0;
        var modified = DateTime.MinValue;
        try
        {
            modified = info.LastWriteTimeUtc;
            if (!isDirectory && info is FileInfo file)
                size = file.Length;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            unreadable++;
            logger.LogDebug(ex, "Failed to read metadata for '{Path}' during search", info.FullName);
        }

        var extension = isDirectory && !info.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            ? string.Empty : info.Extension;
        var isHidden = (info.Attributes & FileAttributes.Hidden) != 0 || info.Name.StartsWith('.');
        return new FileSystemEntry(info.FullName, info.Name, isDirectory, size, modified, extension, isHidden);
    }

    // Called only when a content match is required, so ordinary name matches stay synchronous.
    // Explicit content predicates must all match; fallback content search uses one needle.
    private async ValueTask<(ContentMatchSnippet? Snippet, bool Unreadable)> MatchContentAsync(
        string path, IReadOnlyList<string> terms, string? fallbackNeedle, SearchOptions options, CancellationToken token)
    {
        try
        {
            if (terms.Count == 0)
            {
                var match = await FileContentSearcher.FindSnippetAsync(path, fallbackNeedle!,
                    options.MaxContentBytes, options.MaxSnippetLength, token).ConfigureAwait(false);
                return (match, false);
            }

            ContentMatchSnippet? firstMatch = null;
            for (var i = 0; i < terms.Count; i++)
            {
                var match = await FileContentSearcher.FindSnippetAsync(path, terms[i],
                    options.MaxContentBytes, options.MaxSnippetLength, token).ConfigureAwait(false);
                if (match is null)
                    return (null, false);
                firstMatch ??= match;
            }
            return (firstMatch, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Unreadable file '{Path}' during content search", path);
            return (null, true);
        }
    }

    private static bool CanReadContent(string path)
        => MacNative.LStat(path, out var info) == 0 && info.IsRegular && !info.IsDataless;

    private IReadOnlyList<FileSystemEntry> Enumerate(string path, CancellationToken token)
    {
        using var entries = new ArrayPoolList<FileSystemEntry>(128);

        try
        {
            var dir = new DirectoryInfo(path);
            // IgnoreInaccessible swallows access denied on the share root itself, so a share that needs
            // credentials would list as empty and never reach the prompt.
            var infos = dir.EnumerateFileSystemInfos("*", Options);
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

                var ext = isDir && !info.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? string.Empty : info.Extension;
                var isHidden = (info.Attributes & FileAttributes.Hidden) != 0 || info.Name.StartsWith('.');
                entries.Add(new FileSystemEntry(info.FullName, info.Name, isDir, size, modified, ext, isHidden));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException)
        {
            logger.LogError(ex, "Enumerate failed on '{Path}'", path);
            // Surface UNC failures so the pane can show Access denied / unavailable instead of an empty folder.
            throw;
        }

        var snapshot = entries.ToArray();
        Array.Sort(snapshot, FileSystemEntryComparer.For(SortColumn.Name, descending: false));
        return snapshot;
    }
}
