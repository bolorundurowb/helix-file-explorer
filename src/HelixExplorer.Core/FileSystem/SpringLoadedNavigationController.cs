using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.FileSystem;

public enum SpringLoadedTargetKind
{
    Folder,
    Breadcrumb,
    Favourite,
    Tab
}

public readonly record struct SpringLoadedTarget(
    SpringLoadedTargetKind Kind,
    string Key,
    string DisplayName,
    string? DestinationPath = null);

public sealed record SpringLoadedPaneSnapshot(
    string PaneKey,
    string Path,
    IReadOnlyList<string> SelectedPaths);

public sealed record SpringLoadedSessionSnapshot(
    string OriginalTabKey,
    string OriginalTabTitle,
    string OriginalActivePaneKey,
    IReadOnlyList<SpringLoadedPaneSnapshot> Panes);

/// <summary>
/// Coordinates delayed ("spring-loaded") navigation while dragging files over folders,
/// breadcrumbs, favourites or tabs. Leaving a target before <see cref="HoverDelay"/> cancels
/// activation; cancelling the drag restores the pre-drag snapshot; committing a drop keeps the
/// navigated destination. Never performs file transfers itself.
/// </summary>
public sealed class SpringLoadedNavigationController : IDisposable
{
    public static readonly TimeSpan DefaultHoverDelay = TimeSpan.FromMilliseconds(650);

    private readonly IDelayScheduler _scheduler;
    private IDisposable? _pendingTimer;
    private bool _disposed;

    public SpringLoadedNavigationController(IDelayScheduler scheduler, TimeSpan? hoverDelay = null)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        HoverDelay = hoverDelay is { } delay && delay > TimeSpan.Zero ? delay : DefaultHoverDelay;
    }

    public TimeSpan HoverDelay { get; }

    public SpringLoadedTarget? ArmedTarget { get; private set; }

    public bool HasNavigated { get; private set; }

    public SpringLoadedSessionSnapshot? Snapshot { get; private set; }

    public string? LastActivatedDisplayName { get; private set; }

    public int ActivationCount { get; private set; }

    public event EventHandler? StateChanged;

    public void Hover(
        SpringLoadedTarget target,
        Func<SpringLoadedSessionSnapshot> captureSnapshot,
        Action<SpringLoadedTarget> activateTarget)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(captureSnapshot);
        ArgumentNullException.ThrowIfNull(activateTarget);

        if (string.IsNullOrWhiteSpace(target.Key))
            return;

        // Keeping the existing timer running while the pointer moves inside the same target
        // prevents repeated DragOver events from resetting the hover countdown.
        if (ArmedTarget is { } current && current == target)
            return;

        CancelPendingTimer();
        ArmedTarget = target;
        StateChanged?.Invoke(this, EventArgs.Empty);

        _pendingTimer = _scheduler.Schedule(HoverDelay, () =>
        {
            if (_disposed || ArmedTarget != target)
                return;

            CancelPendingTimer();
            ArmedTarget = null;

            if (!HasNavigated)
            {
                Snapshot = captureSnapshot();
                HasNavigated = true;
            }

            ActivationCount++;
            LastActivatedDisplayName = target.DisplayName;
            activateTarget(target);
            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Leave(string? targetKey = null)
    {
        if (_disposed || ArmedTarget is not { } armed)
            return;

        if (targetKey is not null && !string.Equals(armed.Key, targetKey, StringComparison.Ordinal))
            return;

        CancelPendingTimer();
        ArmedTarget = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CommitDrop()
    {
        if (_disposed)
            return;

        var changed = ArmedTarget is not null || HasNavigated || Snapshot is not null;
        CancelPendingTimer();
        ArmedTarget = null;
        HasNavigated = false;
        Snapshot = null;
        LastActivatedDisplayName = null;
        ActivationCount = 0;

        if (changed)
            StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Cancel(Action<SpringLoadedSessionSnapshot> restoreSnapshot)
    {
        ArgumentNullException.ThrowIfNull(restoreSnapshot);

        if (_disposed)
            return false;

        var changed = ArmedTarget is not null || HasNavigated || Snapshot is not null;
        CancelPendingTimer();
        ArmedTarget = null;

        var snapshot = Snapshot;
        var shouldRestore = HasNavigated && snapshot is not null;

        HasNavigated = false;
        Snapshot = null;
        LastActivatedDisplayName = null;
        ActivationCount = 0;

        if (shouldRestore)
            restoreSnapshot(snapshot!);

        if (changed)
            StateChanged?.Invoke(this, EventArgs.Empty);

        return shouldRestore;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelPendingTimer();
        ArmedTarget = null;
        Snapshot = null;
        HasNavigated = false;
        LastActivatedDisplayName = null;
    }

    private void CancelPendingTimer()
    {
        _pendingTimer?.Dispose();
        _pendingTimer = null;
    }
}
