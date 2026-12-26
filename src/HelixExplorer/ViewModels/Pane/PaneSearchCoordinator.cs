using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Pane;

/// <summary>
/// Owns recursive and multi-location streaming search debounce, cancellation and generation-guarded
/// batch delivery for a pane. Current-folder filtering stays on the listing path.
/// </summary>
public sealed class PaneSearchCoordinator(ILogger<PaneSearchCoordinator> logger, FilenameIndex? filenameIndex = null) : IDisposable
{
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(200);

    private CancellationTokenSource? _searchCts;
    private long _generation;
    private bool _disposed;

    public FilenameIndex? Index => filenameIndex;

    public long CurrentGeneration => Volatile.Read(ref _generation);

    public bool ResultsCapped { get; private set; }

    public bool IsSearching { get; private set; }

    public long NextGeneration() => Interlocked.Increment(ref _generation);

    public void Cancel()
    {
        Interlocked.Increment(ref _generation);
        var cts = Interlocked.Exchange(ref _searchCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        IsSearching = false;
        ResultsCapped = false;
    }

    public void StartSearch(
        IFileSystemProvider fileSystem,
        string path,
        string query,
        SearchOptions options,
        Action<IReadOnlyList<FileSystemEntry>, bool> onResults,
        Func<bool> isAlive)
        => StartSearchRoots(fileSystem, [path], query, options, onResults, isAlive);

    public void StartSearchRoots(
        IFileSystemProvider fileSystem,
        IReadOnlyList<string> rootPaths,
        string query,
        SearchOptions options,
        Action<IReadOnlyList<FileSystemEntry>, bool> onResults,
        Func<bool> isAlive)
    {
        var all = new List<FileSystemEntry>();
        StartStreamingSearchRoots(
            fileSystem,
            rootPaths,
            query,
            options,
            onBatch: (_, batch) =>
            {
                foreach (var item in batch.Items)
                    all.Add(item.Entry);
                onResults(all.ToList(), batch.Capped);
            },
            isAlive: isAlive);
    }

    public long StartStreamingSearchRoots(
        IFileSystemProvider fileSystem,
        IReadOnlyList<string> rootPaths,
        string query,
        SearchOptions options,
        Action<long, SearchBatch> onBatch,
        Func<bool> isAlive,
        TimeSpan? debounce = null)
    {
        Cancel();
        if (_disposed || string.IsNullOrWhiteSpace(query) || rootPaths.Count == 0)
            return CurrentGeneration;

        var validRoots = rootPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(PathUtilities.PathComparer)
            .ToList();
        if (validRoots.Count == 0)
            return CurrentGeneration;

        var generation = Interlocked.Increment(ref _generation);
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        IsSearching = true;
        FireAndForgetSafe.Run(
            RunStreamingAsync(
                fileSystem,
                validRoots,
                query.Trim(),
                options,
                generation,
                debounce ?? SearchDebounce,
                onBatch,
                isAlive,
                cts),
            logger);
        return generation;
    }

    /// <summary>
    /// Guards batch application against stale or out-of-order deliveries from superseded searches.
    /// </summary>
    public bool IsGenerationCurrent(long generation)
        => !_disposed && generation == Volatile.Read(ref _generation);

    private async Task RunStreamingAsync(
        IFileSystemProvider fileSystem,
        IReadOnlyList<string> rootPaths,
        string query,
        SearchOptions options,
        long generation,
        TimeSpan debounce,
        Action<long, SearchBatch> onBatch,
        Func<bool> isAlive,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            if (debounce > TimeSpan.Zero)
                await Task.Delay(debounce, ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested || !isAlive() || !IsGenerationCurrent(generation))
                return;

            var seen = new HashSet<string>(PathUtilities.PathComparer);
            var totalMatched = 0;
            var totalScanned = 0;
            var totalUnreadable = 0;
            var capped = false;

            for (var r = 0; r < rootPaths.Count; r++)
            {
                ct.ThrowIfCancellationRequested();
                var remaining = Math.Max(1, options.MaxResults - totalMatched);
                var perRootOptions = options with { MaxResults = remaining };
                var isLastRoot = r == rootPaths.Count - 1;

                await foreach (var part in SearchRootAsync(fileSystem, rootPaths[r], query, perRootOptions, ct).ConfigureAwait(true))
                {
                    if (ct.IsCancellationRequested || !isAlive() || !IsGenerationCurrent(generation))
                        return;

                    var deduped = new List<SearchMatchItem>(part.Items.Count);
                    foreach (var item in part.Items)
                    {
                        if (seen.Add(item.Entry.FullPath))
                        {
                            deduped.Add(item);
                            totalMatched++;
                        }
                    }

                    totalScanned += part.ScannedCount;
                    totalUnreadable += part.UnreadableCount;
                    if (part.Capped || totalMatched >= options.MaxResults)
                        capped = true;

                    var final = (part.IsFinal && isLastRoot) || capped;
                    ResultsCapped = capped;
                    if (final)
                        IsSearching = false;

                    onBatch(generation, new SearchBatch(deduped, totalScanned, totalUnreadable, capped, final));

                    if (capped)
                        return;
                }
            }

            if (IsSearching && IsGenerationCurrent(generation) && isAlive())
            {
                IsSearching = false;
                onBatch(generation, new SearchBatch([], totalScanned, totalUnreadable, capped, IsFinal: true));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(cts, Interlocked.CompareExchange(ref _searchCts, null, cts)))
            {
                IsSearching = false;
                cts.Dispose();
            }
        }
    }

    private async IAsyncEnumerable<SearchBatch> SearchRootAsync(IFileSystemProvider fileSystem, string root, string query, SearchOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        if (options.UseFilenameIndex && !options.SearchFileContents && filenameIndex is not null &&
            await filenameIndex.SearchAsync(root, query, options, token).ConfigureAwait(false) is { } indexed)
        {
            yield return indexed;
            yield break;
        }
        if (!options.UseFilenameIndex)
        {
            await foreach (var batch in fileSystem.StreamSearchRecursiveAsync(root, query, options, token).ConfigureAwait(false))
                yield return batch;
            yield break;
        }

        await using var direct = fileSystem.StreamSearchRecursiveAsync(root, query, options, token).GetAsyncEnumerator(token);
        // Direct enumeration can be synchronous until the first batch, especially on Windows.
        while (await Task.Run(async () => await direct.MoveNextAsync().ConfigureAwait(false), token).ConfigureAwait(false))
            yield return direct.Current;
    }

    public long StartArchiveSearch(
        IArchiveProvider archive,
        string virtualRootPath,
        string query,
        ArchiveSearchOptions? options,
        Action<long, SearchBatch> onBatch,
        Func<bool> isAlive,
        TimeSpan? debounce = null)
    {
        Cancel();
        if (_disposed || string.IsNullOrWhiteSpace(query) || !ArchivePath.IsVirtual(virtualRootPath))
            return CurrentGeneration;

        var generation = Interlocked.Increment(ref _generation);
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        IsSearching = true;
        FireAndForgetSafe.Run(
            RunArchiveSearchAsync(archive, virtualRootPath, query, options, generation, cts, onBatch, isAlive, debounce ?? SearchDebounce),
            logger,
            "PaneSearchCoordinator.RunArchiveSearchAsync");
        return generation;
    }

    private async Task RunArchiveSearchAsync(
        IArchiveProvider archive,
        string virtualRootPath,
        string query,
        ArchiveSearchOptions? options,
        long generation,
        CancellationTokenSource cts,
        Action<long, SearchBatch> onBatch,
        Func<bool> isAlive,
        TimeSpan debounce)
    {
        try
        {
            if (debounce > TimeSpan.Zero)
                await Task.Delay(debounce, cts.Token).ConfigureAwait(false);

            if (!IsGenerationCurrent(generation) || !isAlive())
                return;

            var result = await archive.SearchAsync(virtualRootPath, query, options, cts.Token).ConfigureAwait(false);
            if (!IsGenerationCurrent(generation) || !isAlive())
                return;

            ResultsCapped = result.Capped;
            IsSearching = false;
            onBatch(generation, new SearchBatch(
                result.Items,
                result.ScannedCount,
                result.UnreadableCount,
                result.Capped,
                IsFinal: true));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(cts, Interlocked.CompareExchange(ref _searchCts, null, cts)))
            {
                IsSearching = false;
                cts.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Cancel();
    }
}
