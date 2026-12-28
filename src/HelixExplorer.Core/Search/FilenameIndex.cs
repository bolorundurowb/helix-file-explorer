using System.Collections.Concurrent;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Settings;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Core.Search;

/// <summary>Process-local metadata index. A root is searchable only after a complete, watched scan.</summary>
public sealed class FilenameIndex : IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly IFilenameIndexSource? _source;
    private readonly ILogger<FilenameIndex> _logger;
    private readonly object _gate = new();
    private readonly object _configurationGate = new();
    private readonly Dictionary<string, RootIndex> _roots = new(PathUtilities.PathComparer);
    private volatile FilenameIndexConfiguration _configuration;
    private volatile bool _disposed;

    public FilenameIndex(ISettingsStore settings, ILogger<FilenameIndex> logger, IFilenameIndexSource? source = null)
    {
        _settings = settings;
        _source = source;
        _logger = logger;
        _configuration = NormaliseConfiguration(settings.Load().FilenameIndex ?? FilenameIndexConfiguration.Empty);
        StartRoots();
    }

    public FilenameIndexConfiguration Configuration => _configuration;

    public IReadOnlyList<FilenameIndexStatus> Status
    {
        get
        {
            lock (_gate)
                return _configuration.Roots.Select(root => _roots.TryGetValue(root, out var index)
                    ? _configuration.Paused ? index.Status with { State = FilenameIndexState.Paused } : index.Status
                    : new FilenameIndexStatus(root, _configuration.Paused ? FilenameIndexState.Paused : FilenameIndexState.Disabled, 0, null)).ToArray();
        }
    }

    public event Action? Changed;
    public event Action? ConfigurationChanged;

    public Task ConfigureAsync(FilenameIndexConfiguration configuration) => UpdateAsync(_ => configuration);

    public Task UpdateAsync(Func<FilenameIndexConfiguration, FilenameIndexConfiguration> update) => Task.Run(() =>
    {
        lock (_configurationGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var configuration = NormaliseConfiguration(update(_configuration));
            _settings.Update(settings => settings.FilenameIndex = configuration);
            lock (_gate)
            {
                if (_disposed)
                    return;
                var pauseExisting = configuration.Enabled && configuration.Paused &&
                    configuration.Roots.SequenceEqual(_configuration.Roots, PathUtilities.PathComparer) &&
                    configuration.Exclusions.SequenceEqual(_configuration.Exclusions, PathUtilities.PathComparer);
                StopRoots(clear: !pauseExisting);
                _configuration = configuration;
                StartRoots();
            }
        }
        ConfigurationChanged?.Invoke();
        Changed?.Invoke();
    });

    public Task RebuildAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (_disposed || _configuration.Paused || !_configuration.Enabled)
                return;
            StopRoots();
            StartRoots();
        }
        Changed?.Invoke();
    });

    public Task<SearchBatch?> SearchAsync(string root, string query, SearchOptions options, CancellationToken token)
        => Task.Run(() => Search(root, query, options, token), token);

    private SearchBatch? Search(string root, string query, SearchOptions options, CancellationToken token)
    {
        RootIndex? index;
        lock (_gate)
        {
            if (!_configuration.Enabled || _configuration.Paused || _source is null ||
                _configuration.Exclusions.Any(excluded => PathUtilities.IsSameOrChildPath(excluded, root)))
                return null;
            _roots.TryGetValue(root, out index);
        }

        var parsed = SearchQueryParser.Parse(query);
        if (parsed.IsEmpty)
            return new SearchBatch([], 0, 0, false, true);
        if (index is null || parsed.ContentTerms.Count > 0 || !index.TrySearch(parsed, options, token, out var batch))
            return null;
        lock (_gate)
            return _roots.TryGetValue(root, out var current) && ReferenceEquals(index, current) && !_configuration.Paused ? batch : null;
    }

    private static FilenameIndexConfiguration NormaliseConfiguration(FilenameIndexConfiguration configuration) => configuration with
    {
        Roots = Normalise(configuration.Roots ?? []),
        Exclusions = Normalise(configuration.Exclusions ?? [])
    };

    private static string[] Normalise(IEnumerable<string> paths) => paths
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(PathUtilities.NormalizePath).Distinct(PathUtilities.PathComparer).ToArray();

    private void StartRoots()
    {
        if (!_configuration.Enabled || _configuration.Paused)
            return;
        foreach (var root in _configuration.Roots)
        {
            var index = new RootIndex(root, _configuration.Exclusions, _source, _logger, () => Changed?.Invoke());
            _roots.Add(root, index);
            index.Start();
        }
    }

    private void StopRoots(bool clear = true)
    {
        foreach (var index in _roots.Values)
            index.Dispose();
        if (clear)
            _roots.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopRoots();
        }
    }

    private sealed class RootIndex(string root, string[] exclusions, IFilenameIndexSource? source,
        ILogger logger, Action changed) : IDisposable
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _stop = new();
        private Task? _worker;
        private int _stopping;
        private readonly ConcurrentQueue<string> _pending = new();
        private readonly SemaphoreSlim _signal = new(0, 1);
        private const int MaxPendingChanges = 4096;
        private int _pendingCount;
        private Dictionary<string, IndexedFile> _entries = new(PathUtilities.PathComparer);
        private volatile FilenameIndexState _state = FilenameIndexState.Building;
        private int _invalid = 1;
        private volatile FilenameIndexStatus? _publishedStatus;

        public FilenameIndexStatus Status => (_publishedStatus ?? new(root, _state, 0, null)) with { State = _state };

        public void Start()
        {
            _worker = Task.Run(RunAsync);
            FireAndForgetSafe.Run(_worker, logger);
        }

        private void OnChange(string? path)
        {
            if (Volatile.Read(ref _stopping) != 0 || (path is not null && Excluded(path)))
                return;
            if (path is null || PathUtilities.PathsEqual(path, root))
                Interlocked.Exchange(ref _invalid, 1);
            else if (Interlocked.Increment(ref _pendingCount) <= MaxPendingChanges)
                _pending.Enqueue(path);
            else
            {
                Interlocked.Decrement(ref _pendingCount);
                Interlocked.Exchange(ref _invalid, 1);
            }

            if (_state == FilenameIndexState.Ready)
            {
                _state = FilenameIndexState.Updating;
                changed();
            }
            if (_signal.CurrentCount == 0)
            {
                try { _signal.Release(); }
                catch (SemaphoreFullException) { }
            }
        }

        private HashSet<string> DrainPending()
        {
            var paths = new HashSet<string>(PathUtilities.PathComparer);
            while (_pending.TryDequeue(out var path))
            {
                Interlocked.Decrement(ref _pendingCount);
                paths.Add(path);
            }
            return paths;
        }

        private bool Excluded(string path) => exclusions.Any(exclusion => PathUtilities.IsSameOrChildPath(exclusion, path));

        private async Task RunAsync()
        {
            var token = _stop.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (source is null || !source.Supports(root))
                    {
                        await FallBackToDirectSearchAsync(token).ConfigureAwait(false);
                        continue;
                    }

                    using var watcher = source.Watch(root, OnChange);
                    Interlocked.Exchange(ref _invalid, 1);
                    await WatchRootAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    logger.LogDebug(ex, "Index unavailable for {Root}", root);
                    await FallBackToDirectSearchAsync(token).ConfigureAwait(false);
                }
            }
        }

        private async Task FallBackToDirectSearchAsync(CancellationToken token)
        {
            _state = FilenameIndexState.DirectSearch;
            changed();
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
        }

        private async Task WatchRootAsync(CancellationToken token)
        {
            var nextReconcile = DateTimeOffset.UtcNow;
            while (!token.IsCancellationRequested)
            {
                if (NeedsRebuild(nextReconcile))
                    nextReconcile = Rebuild(token);

                ApplyPendingChanges(token);
                PublishScanState();
                if (HasPendingWork())
                    continue;

                await WaitForSignalAsync(nextReconcile, token).ConfigureAwait(false);
            }
        }

        private bool NeedsRebuild(DateTimeOffset nextReconcile)
            => Interlocked.Exchange(ref _invalid, 0) != 0 || DateTimeOffset.UtcNow >= nextReconcile;

        private DateTimeOffset Rebuild(CancellationToken token)
        {
            if (source is null || !source.Supports(root))
                throw new IOException(DomainStrings.Get("IndexedRootUnavailable"));

            _state = FilenameIndexState.Building;
            changed();
            DrainPending();
            lock (_sync) _entries = new(PathUtilities.PathComparer);
            var fresh = new Dictionary<string, IndexedFile>(PathUtilities.PathComparer);
            foreach (var entry in source.Enumerate(root, root, false, Excluded, token))
            {
                if (!Excluded(entry.Entry.FullPath))
                    fresh[entry.Entry.FullPath] = entry;
                if ((fresh.Count & 8191) == 0 && fresh.Count > 0)
                {
                    _publishedStatus = new(root, _state, fresh.Count, _publishedStatus?.Updated);
                    changed();
                }
            }

            lock (_sync) _entries = fresh;
            return DateTimeOffset.UtcNow.AddMinutes(10);
        }

        private void ApplyPendingChanges(CancellationToken token)
        {
            foreach (var path in DrainPending())
            {
                token.ThrowIfCancellationRequested();
                var replacement = EnumerateReplacement(path, token);
                lock (_sync)
                    ReplacePath(path, replacement);
            }
        }

        private IndexedFile[] EnumerateReplacement(string path, CancellationToken token)
            => Excluded(path) || source is null
                ? []
                : source.Enumerate(root, path, true, Excluded, token)
                    .Where(entry => !Excluded(entry.Entry.FullPath)).ToArray();

        private void ReplacePath(string path, IndexedFile[] replacement)
        {
            if (_entries.TryGetValue(path, out var previous) && previous.Entry.IsDirectory)
            {
                foreach (var key in _entries.Keys.Where(key => PathUtilities.IsSameOrChildPath(path, key)).ToArray())
                    _entries.Remove(key);
            }
            else
                _entries.Remove(path);

            foreach (var entry in replacement)
                _entries[entry.Entry.FullPath] = entry;
        }

        private void PublishScanState()
        {
            lock (_sync)
            {
                _state = HasPendingWork() ? FilenameIndexState.Updating : FilenameIndexState.Ready;
                _publishedStatus = new(root, _state, _entries.Count, DateTimeOffset.Now);
            }

            changed();
        }

        private bool HasPendingWork()
            => Volatile.Read(ref _pendingCount) != 0 || Volatile.Read(ref _invalid) != 0;

        private async Task WaitForSignalAsync(DateTimeOffset nextReconcile, CancellationToken token)
        {
            var remaining = nextReconcile - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
                await _signal.WaitAsync(remaining, token).ConfigureAwait(false);
        }

        public bool TrySearch(ParsedSearchQuery parsed, SearchOptions options, CancellationToken token, out SearchBatch? batch)
        {
            batch = null;
            if (_state != FilenameIndexState.Ready || source is null)
                return false;
            if (!source.Supports(root))
            {
                OnChange(null);
                return false;
            }

            lock (_sync)
            {
                if (!IsSearchable())
                    return false;

                batch = CollectMatches(parsed, options, token);
                return IsSearchable();
            }
        }

        private bool IsSearchable()
            => _state == FilenameIndexState.Ready
               && Volatile.Read(ref _pendingCount) == 0
               && Volatile.Read(ref _invalid) == 0;

        private SearchBatch CollectMatches(ParsedSearchQuery parsed, SearchOptions options, CancellationToken token)
        {
            var items = new List<SearchMatchItem>();
            var prefixLength = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
            var scanned = 0;
            var capped = false;
            foreach (var indexed in _entries.Values)
            {
                token.ThrowIfCancellationRequested();
                if (!TryCreateMatch(indexed, parsed, options, prefixLength, ref scanned, out var match))
                    continue;
                if (items.Count >= options.MaxResults)
                {
                    capped = true;
                    break;
                }

                items.Add(match);
            }

            return new SearchBatch(items, scanned, 0, capped, true);
        }

        private static bool TryCreateMatch(
            IndexedFile indexed,
            ParsedSearchQuery parsed,
            SearchOptions options,
            int prefixLength,
            ref int scanned,
            out SearchMatchItem match)
        {
            match = null!;
            var entry = indexed.Entry;
            if ((!options.IncludeHiddenAndSystem && indexed.HiddenOrSystem) ||
                !SearchQueryEvaluator.MatchesMetadata(entry, parsed))
                return false;

            var relative = entry.FullPath[prefixLength..];
            if (options.MaxDepth != int.MaxValue && relative.Count(c => c == Path.DirectorySeparatorChar) > options.MaxDepth)
                return false;

            scanned++;
            if (!SearchQueryEvaluator.MatchesName(entry, parsed, relative.Replace(Path.DirectorySeparatorChar, '/')))
                return false;

            match = new SearchMatchItem(entry, new SearchMatchContext(null, null,
                SearchMatchHighlighter.FindNameHighlights(entry.Name, parsed), Path.GetDirectoryName(entry.FullPath)));
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0)
                return;
            _stop.Cancel();
            FireAndForgetSafe.Run(ReleaseWorkerAsync(), logger);
        }

        private async Task ReleaseWorkerAsync()
        {
            try
            {
                if (_worker is not null)
                    await _worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally { _stop.Dispose(); }
        }
    }
}
