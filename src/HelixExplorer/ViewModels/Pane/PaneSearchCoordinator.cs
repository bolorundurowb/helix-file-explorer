using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Pane;

/// <summary>
/// Owns recursive and multi-location search debounce/cancellation for a pane. Current-folder filtering
/// stays on the listing path.
/// </summary>
public sealed class PaneSearchCoordinator(ILogger<PaneSearchCoordinator> logger) : IDisposable
{
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _searchCts;
    private bool _disposed;

    public bool ResultsCapped { get; private set; }

    public void Cancel()
    {
        var cts = Interlocked.Exchange(ref _searchCts, null);
        if (cts is null)
            return;

        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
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
        Cancel();
        if (_disposed || string.IsNullOrWhiteSpace(query) || rootPaths.Count == 0)
            return;

        var validRoots = rootPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validRoots.Count == 0)
            return;

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        FireAndForgetSafe.Run(
            RunAsync(fileSystem, validRoots, query.Trim(), options, onResults, isAlive, cts),
            logger);
    }

    private async Task RunAsync(
        IFileSystemProvider fileSystem,
        IReadOnlyList<string> rootPaths,
        string query,
        SearchOptions options,
        Action<IReadOnlyList<FileSystemEntry>, bool> onResults,
        Func<bool> isAlive,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            await Task.Delay(SearchDebounce, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || !isAlive())
                return;

            if (rootPaths.Count == 1)
            {
                var single = await fileSystem.SearchRecursiveAsync(rootPaths[0], query, options, ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested || !isAlive())
                    return;

                ResultsCapped = single.Capped;
                onResults(single.Entries, single.Capped);
                return;
            }

            var combined = new List<FileSystemEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var capped = false;

            foreach (var root in rootPaths)
            {
                ct.ThrowIfCancellationRequested();
                var remaining = Math.Max(1, options.MaxResults - combined.Count);
                var perRootOptions = options with { MaxResults = remaining };
                var part = await fileSystem.SearchRecursiveAsync(root, query, perRootOptions, ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested || !isAlive())
                    return;

                foreach (var entry in part.Entries)
                {
                    if (seen.Add(entry.FullPath))
                        combined.Add(entry);
                }

                if (part.Capped || combined.Count >= options.MaxResults)
                {
                    capped = true;
                    break;
                }
            }

            ResultsCapped = capped;
            onResults(combined, capped);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(cts, Interlocked.CompareExchange(ref _searchCts, null, cts)))
                cts.Dispose();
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
