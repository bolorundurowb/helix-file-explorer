namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Resolves a filesystem path to a canonical storage identity (for example a drive letter,
/// UNC share root or mount point) so competing heavy transfers on the same physical/logical
/// volume are serialised without blocking unrelated volumes.
/// </summary>
public interface IStorageIdentityResolver
{
    string ResolveStorageId(string path);
}

public sealed class PathRootStorageIdentityResolver : IStorageIdentityResolver
{
    public static PathRootStorageIdentityResolver Instance { get; } = new();

    public string ResolveStorageId(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "unknown";

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            var normalized = trimmed.Replace('/', '\\').TrimStart('\\');
            var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return $@"\\{parts[0].ToUpperInvariant()}\{parts[1].ToUpperInvariant()}";
            return parts.Length == 1 ? $@"\\{parts[0].ToUpperInvariant()}" : "unc";
        }

        var root = Path.GetPathRoot(trimmed);
        if (string.IsNullOrWhiteSpace(root))
            return "default";

        return root.TrimEnd('\\', '/').ToUpperInvariant() switch
        {
            "" => "/",
            var id => id
        };
    }
}

public sealed record FileOperationQueueOptions(
    long HeavyTransferThresholdBytes = 64L * 1024 * 1024,
    int MaxSmallJobsPerVolume = 2);

public enum QueuedOperationState
{
    Queued,
    Running,
    Completed,
    Cancelled,
}

public sealed record QueuedFileOperationRequest(
    Guid Id,
    Guid OwnerWindowId,
    FileOperationKind Kind,
    string Title,
    IReadOnlyList<string> SourcePaths,
    string? DestinationPath,
    long EstimatedBytes,
    Guid? DependsOnOperationId = null);

public sealed record QueueOperationSnapshot(
    Guid Id,
    Guid OwnerWindowId,
    FileOperationKind Kind,
    string Title,
    string? SourceSummary,
    string? DestinationPath,
    long EstimatedBytes,
    QueuedOperationState State,
    IReadOnlyList<string> StorageIds,
    bool IsHeavy,
    int QueuePosition,
    bool CanMoveUp,
    bool CanMoveDown);

public interface IFileOperationQueueScheduler
{
    bool IsAllPaused { get; }

    event EventHandler? QueueChanged;

    IReadOnlyList<QueueOperationSnapshot> GetSnapshot(Guid? ownerWindowId = null);

    Task<T> EnqueueAsync<T>(
        QueuedFileOperationRequest request,
        Func<CancellationToken, Task<T>> work,
        Action? onPause = null,
        Action? onResume = null,
        CancellationToken externalCancellation = default);

    bool MoveQueued(Guid operationId, int delta);

    void PauseAll();

    void ResumeAll();

    bool Cancel(Guid operationId);
}

/// <summary>
/// Process-wide file operation scheduler that separates scheduling policy from I/O.
/// Serialises competing heavy transfers per storage identity while allowing unrelated volumes
/// and small independent jobs to proceed, guarantees each job starts at most once, and preserves
/// explicit and path-based dependencies across reordering and cancellation.
/// </summary>
public sealed class FileOperationQueueScheduler : IFileOperationQueueScheduler
{
    private readonly IStorageIdentityResolver _storageResolver;
    private readonly FileOperationQueueOptions _options;
    private readonly Lock _gate = new();
    private readonly List<ScheduledJob> _queued = [];
    private readonly Dictionary<Guid, ScheduledJob> _running = [];
    private readonly Dictionary<Guid, ScheduledJob> _all = [];
    private bool _isAllPaused;

    public FileOperationQueueScheduler(
        IStorageIdentityResolver? storageResolver = null,
        FileOperationQueueOptions? options = null)
    {
        _storageResolver = storageResolver ?? PathRootStorageIdentityResolver.Instance;
        _options = options ?? new FileOperationQueueOptions();
    }

    public bool IsAllPaused
    {
        get
        {
            lock (_gate)
                return _isAllPaused;
        }
    }

    public event EventHandler? QueueChanged;

    public IReadOnlyList<QueueOperationSnapshot> GetSnapshot(Guid? ownerWindowId = null)
    {
        lock (_gate)
        {
            var result = new List<QueueOperationSnapshot>(_running.Count + _queued.Count);

            foreach (var job in _running.Values)
            {
                if (ownerWindowId is { } owner && job.Request.OwnerWindowId != owner)
                    continue;
                result.Add(ToSnapshot(job, queuePosition: -1, canMoveUp: false, canMoveDown: false));
            }

            for (var i = 0; i < _queued.Count; i++)
            {
                var job = _queued[i];
                if (ownerWindowId is { } owner && job.Request.OwnerWindowId != owner)
                    continue;

                var canUp = i > 0 && CanSwapLocked(i, i - 1);
                var canDown = i < _queued.Count - 1 && CanSwapLocked(i, i + 1);
                result.Add(ToSnapshot(job, queuePosition: i, canUp, canDown));
            }

            return result;
        }
    }

    public Task<T> EnqueueAsync<T>(
        QueuedFileOperationRequest request,
        Func<CancellationToken, Task<T>> work,
        Action? onPause = null,
        Action? onResume = null,
        CancellationToken externalCancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(work);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
        var storageIds = ResolveAllStorageIds(request);
        var isHeavy = request.EstimatedBytes >= _options.HeavyTransferThresholdBytes;
        var sourceSummary = request.SourcePaths.Count > 0
            ? Path.GetDirectoryName(request.SourcePaths[0]) ?? Path.GetFileName(request.SourcePaths[0])
            : null;

        var job = new ScheduledJob(
            request,
            storageIds,
            isHeavy,
            sourceSummary,
            linkedCts,
            onPause,
            onResume,
            async token =>
            {
                try
                {
                    var value = await work(token).ConfigureAwait(false);
                    tcs.TrySetResult(value);
                }
                catch (OperationCanceledException oce)
                {
                    tcs.TrySetCanceled(oce.CancellationToken.IsCancellationRequested ? oce.CancellationToken : token);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            },
            () => tcs.TrySetCanceled(linkedCts.Token));

        if (externalCancellation.CanBeCanceled)
            externalCancellation.Register(() => Cancel(request.Id));

        lock (_gate)
        {
            if (linkedCts.IsCancellationRequested)
            {
                job.State = QueuedOperationState.Cancelled;
                job.NotifyCancelled();
                linkedCts.Dispose();
                return tcs.Task;
            }

            _all[request.Id] = job;
            _queued.Add(job);
            PumpLocked();
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        return tcs.Task;
    }

    public bool MoveQueued(Guid operationId, int delta)
    {
        if (delta == 0)
            return false;

        var moved = false;
        lock (_gate)
        {
            var index = _queued.FindIndex(j => j.Request.Id == operationId);
            if (index < 0)
                return false;

            var target = Math.Clamp(index + delta, 0, _queued.Count - 1);
            if (target == index)
                return false;

            var step = target > index ? 1 : -1;
            var current = index;
            while (current != target)
            {
                var next = current + step;
                if (!CanSwapLocked(current, next))
                    break;

                (_queued[current], _queued[next]) = (_queued[next], _queued[current]);
                current = next;
                moved = true;
            }

            if (moved)
                PumpLocked();
        }

        if (moved)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return moved;
    }

    public void PauseAll()
    {
        List<Action>? pauseCallbacks = null;
        lock (_gate)
        {
            if (_isAllPaused)
                return;
            _isAllPaused = true;
            foreach (var job in _running.Values)
            {
                if (job.OnPause is { } cb)
                {
                    pauseCallbacks ??= [];
                    pauseCallbacks.Add(cb);
                }
            }
        }

        if (pauseCallbacks is not null)
        {
            foreach (var cb in pauseCallbacks)
                cb();
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResumeAll()
    {
        List<Action>? resumeCallbacks = null;
        lock (_gate)
        {
            if (!_isAllPaused)
                return;
            _isAllPaused = false;
            foreach (var job in _running.Values)
            {
                if (job.OnResume is { } cb)
                {
                    resumeCallbacks ??= [];
                    resumeCallbacks.Add(cb);
                }
            }

            PumpLocked();
        }

        if (resumeCallbacks is not null)
        {
            foreach (var cb in resumeCallbacks)
                cb();
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Cancel(Guid operationId)
    {
        ScheduledJob? queuedJob = null;
        CancellationTokenSource? runningCts = null;

        lock (_gate)
        {
            var idx = _queued.FindIndex(j => j.Request.Id == operationId);
            if (idx >= 0)
            {
                queuedJob = _queued[idx];
                _queued.RemoveAt(idx);
                queuedJob.State = QueuedOperationState.Cancelled;
                _all.Remove(operationId);
                PumpLocked();
            }
            else if (_running.TryGetValue(operationId, out var active))
            {
                runningCts = active.Cts;
            }
            else
            {
                return false;
            }
        }

        if (queuedJob is not null)
        {
            queuedJob.Cts.Cancel();
            queuedJob.NotifyCancelled();
            queuedJob.Cts.Dispose();
            QueueChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        if (runningCts is not null)
        {
            try
            {
                runningCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            QueueChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    private void PumpLocked()
    {
        if (_isAllPaused || _queued.Count == 0)
            return;

        // Walk in FIFO order so earlier waiting jobs on a volume are never starved by later ones.
        var blockedHeavyVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < _queued.Count;)
        {
            var candidate = _queued[i];

            if (candidate.Started != 0)
            {
                _queued.RemoveAt(i);
                continue;
            }

            if (HasUnfinishedDependencyLocked(candidate, i))
            {
                if (candidate.IsHeavy)
                    blockedHeavyVolumes.UnionWith(candidate.StorageIds);
                i++;
                continue;
            }

            if (!CanStartNowLocked(candidate, blockedHeavyVolumes))
            {
                // Preserve FIFO fairness per volume: if an earlier heavy job is waiting for a
                // volume, later heavy jobs touching that same volume must not jump ahead.
                if (candidate.IsHeavy)
                    blockedHeavyVolumes.UnionWith(candidate.StorageIds);
                i++;
                continue;
            }

            if (Interlocked.Exchange(ref candidate.Started, 1) != 0)
            {
                _queued.RemoveAt(i);
                continue;
            }

            _queued.RemoveAt(i);
            candidate.State = QueuedOperationState.Running;
            _running[candidate.Request.Id] = candidate;
            StartJob(candidate);
        }
    }

    private void StartJob(ScheduledJob job)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await job.ExecuteAsync(job.Cts.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _running.Remove(job.Request.Id);
                    _all.Remove(job.Request.Id);
                    job.State = job.Cts.IsCancellationRequested
                        ? QueuedOperationState.Cancelled
                        : QueuedOperationState.Completed;
                    PumpLocked();
                }

                job.Cts.Dispose();
                QueueChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private bool HasUnfinishedDependencyLocked(ScheduledJob candidate, int candidateQueueIndex)
    {
        if (candidate.Request.DependsOnOperationId is { } depId && _all.ContainsKey(depId))
            return true;

        foreach (var active in _running.Values)
        {
            if (HasPathOverlap(active.Request, candidate.Request))
                return true;
        }

        for (var earlier = 0; earlier < candidateQueueIndex; earlier++)
        {
            if (HasPathOverlap(_queued[earlier].Request, candidate.Request))
                return true;
        }

        return false;
    }

    private bool CanStartNowLocked(ScheduledJob candidate, HashSet<string> blockedHeavyVolumes)
    {
        if (candidate.IsHeavy)
        {
            foreach (var vol in candidate.StorageIds)
            {
                if (blockedHeavyVolumes.Contains(vol))
                    return false;

                foreach (var active in _running.Values)
                {
                    if (active.IsHeavy && active.StorageIds.Contains(vol, StringComparer.OrdinalIgnoreCase))
                        return false;
                }
            }

            return true;
        }

        // Small jobs can proceed alongside heavy transfers on the same volume up to MaxSmallJobsPerVolume.
        foreach (var vol in candidate.StorageIds)
        {
            var smallOnVol = 0;
            foreach (var active in _running.Values)
            {
                if (!active.IsHeavy && active.StorageIds.Contains(vol, StringComparer.OrdinalIgnoreCase))
                    smallOnVol++;
            }

            if (smallOnVol >= _options.MaxSmallJobsPerVolume)
                return false;
        }

        return true;
    }

    private bool CanSwapLocked(int indexA, int indexB)
    {
        var earlierIdx = Math.Min(indexA, indexB);
        var laterIdx = Math.Max(indexA, indexB);
        var earlier = _queued[earlierIdx];
        var later = _queued[laterIdx];

        // Never reorder a job ahead of its explicit dependency or overlapping path predecessor.
        if (later.Request.DependsOnOperationId == earlier.Request.Id)
            return false;

        return !HasPathOverlap(earlier.Request, later.Request);
    }

    private static bool HasPathOverlap(QueuedFileOperationRequest first, QueuedFileOperationRequest second)
    {
        var firstPaths = CollectNormalizedPaths(first);
        var secondPaths = CollectNormalizedPaths(second);

        foreach (var a in firstPaths)
        {
            foreach (var b in secondPaths)
            {
                if (PathsConflict(a, b))
                    return true;
            }
        }

        return false;
    }

    private static List<string> CollectNormalizedPaths(QueuedFileOperationRequest request)
    {
        var list = new List<string>(request.SourcePaths.Count + 1);
        foreach (var src in request.SourcePaths)
        {
            if (!string.IsNullOrWhiteSpace(src))
                list.Add(NormalizePath(src));
        }

        if (!string.IsNullOrWhiteSpace(request.DestinationPath))
            list.Add(NormalizePath(request.DestinationPath!));

        return list;
    }

    private static string NormalizePath(string path)
        => path.Trim().Replace('/', '\\').TrimEnd('\\');

    private static bool PathsConflict(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;

        return IsDescendant(a, b) || IsDescendant(b, a);
    }

    private static bool IsDescendant(string parent, string candidate)
        => candidate.Length > parent.Length
           && candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
           && candidate[parent.Length] == '\\';

    private IReadOnlyList<string> ResolveAllStorageIds(QueuedFileOperationRequest request)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var src in request.SourcePaths)
        {
            if (!string.IsNullOrWhiteSpace(src))
                set.Add(_storageResolver.ResolveStorageId(src));
        }

        if (!string.IsNullOrWhiteSpace(request.DestinationPath))
            set.Add(_storageResolver.ResolveStorageId(request.DestinationPath!));

        if (set.Count == 0)
            set.Add("default");

        return [.. set];
    }

    private static QueueOperationSnapshot ToSnapshot(ScheduledJob job, int queuePosition, bool canMoveUp, bool canMoveDown)
        => new(
            job.Request.Id,
            job.Request.OwnerWindowId,
            job.Request.Kind,
            job.Request.Title,
            job.SourceSummary,
            job.Request.DestinationPath,
            job.Request.EstimatedBytes,
            job.State,
            job.StorageIds,
            job.IsHeavy,
            queuePosition,
            canMoveUp,
            canMoveDown);

    private sealed class ScheduledJob(
        QueuedFileOperationRequest request,
        IReadOnlyList<string> storageIds,
        bool isHeavy,
        string? sourceSummary,
        CancellationTokenSource cts,
        Action? onPause,
        Action? onResume,
        Func<CancellationToken, Task> executeAsync,
        Action notifyCancelled)
    {
        public QueuedFileOperationRequest Request { get; } = request;
        public IReadOnlyList<string> StorageIds { get; } = storageIds;
        public bool IsHeavy { get; } = isHeavy;
        public string? SourceSummary { get; } = sourceSummary;
        public CancellationTokenSource Cts { get; } = cts;
        public Action? OnPause { get; } = onPause;
        public Action? OnResume { get; } = onResume;
        public Func<CancellationToken, Task> ExecuteAsync { get; } = executeAsync;
        public Action NotifyCancelled { get; } = notifyCancelled;
        public QueuedOperationState State { get; set; } = QueuedOperationState.Queued;
        public int Started;
    }
}
