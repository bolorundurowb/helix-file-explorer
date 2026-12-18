using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Session;

namespace HelixExplorer.ViewModels;

/// <summary>
/// Tracks tab activity timestamps using an injectable clock and reclaims expensive visuals,
/// listings and filesystem watchers from idle background tabs under the user's configured policy.
/// </summary>
public sealed class TabResourceCoordinator : IDisposable
{
    public static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private readonly IDelayScheduler _scheduler;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<IReadOnlyList<TabViewModel>> _getTabs;
    private readonly Func<TabViewModel?> _getSelectedTab;
    private readonly Func<bool> _hasActiveWindowOperations;
    private readonly Func<InactiveTabReclamationMode> _getMode;
    private IDisposable? _sweepTimer;
    private bool _disposed;

    public TabResourceCoordinator(
        IDelayScheduler scheduler,
        Func<DateTimeOffset> clock,
        Func<IReadOnlyList<TabViewModel>> getTabs,
        Func<TabViewModel?> getSelectedTab,
        Func<bool> hasActiveWindowOperations,
        Func<InactiveTabReclamationMode> getMode)
    {
        _scheduler = scheduler;
        _clock = clock;
        _getTabs = getTabs;
        _getSelectedTab = getSelectedTab;
        _hasActiveWindowOperations = hasActiveWindowOperations;
        _getMode = getMode;
        ScheduleNextSweep();
    }

    public void Touch(TabViewModel? tab)
    {
        if (tab is not null)
            tab.LastActiveUtc = _clock();
    }

    public Task HandleTabActivatedAsync(TabViewModel? previous, TabViewModel? current)
    {
        var now = _clock();
        if (previous is not null)
            previous.LastActiveUtc = now;

        if (current is null)
            return Task.CompletedTask;

        current.LastActiveUtc = now;
        return current.IsSuspended ? current.ReactivateAsync() : Task.CompletedTask;
    }

    public int ReclaimIdleTabs()
    {
        if (_disposed)
            return 0;

        var mode = _getMode();
        if (mode == InactiveTabReclamationMode.Off)
            return 0;

        var tabs = _getTabs();
        var selected = _getSelectedTab();
        var windowBusy = _hasActiveWindowOperations();
        var candidates = new List<TabReclamationCandidate>(tabs.Count);
        var lookup = new Dictionary<Guid, TabViewModel>(tabs.Count);

        foreach (var tab in tabs)
        {
            lookup[tab.TabId] = tab;
            candidates.Add(new TabReclamationCandidate(
                tab.TabId,
                tab.IsBrowserTab,
                ReferenceEquals(tab, selected),
                tab.IsSuspended,
                windowBusy || tab.HasActiveOperations,
                tab.HasActiveEdits,
                tab.LastActiveUtc));
        }

        var toSuspend = InactiveTabReclamationEvaluator.SelectTabsToSuspend(candidates, mode, _clock());
        var suspendedCount = 0;
        foreach (var id in toSuspend)
        {
            if (lookup.TryGetValue(id, out var tab))
            {
                tab.SuspendResources();
                if (tab.IsSuspended)
                    suspendedCount++;
            }
        }

        return suspendedCount;
    }

    public void NotifyPolicyChanged() => ScheduleNextSweep();

    private void ScheduleNextSweep()
    {
        _sweepTimer?.Dispose();
        _sweepTimer = null;

        if (_disposed || _getMode() == InactiveTabReclamationMode.Off)
            return;

        _sweepTimer = _scheduler.Schedule(SweepInterval, () =>
        {
            if (_disposed)
                return;

            ReclaimIdleTabs();
            ScheduleNextSweep();
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _sweepTimer?.Dispose();
        _sweepTimer = null;
    }
}
