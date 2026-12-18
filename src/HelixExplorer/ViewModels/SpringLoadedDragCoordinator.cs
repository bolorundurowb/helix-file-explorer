using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;

namespace HelixExplorer.ViewModels;

/// <summary>
/// Bridges drag-hover targets (folders, breadcrumbs, favourites, tabs) with
/// <see cref="SpringLoadedNavigationController"/>, owning target highlight flags,
/// reversible window snapshots and the unobtrusive navigation status strip.
/// </summary>
public sealed partial class SpringLoadedDragCoordinator : ObservableObject, IDisposable
{
    private readonly SpringLoadedNavigationController _controller;
    private readonly Func<IReadOnlyList<TabViewModel>> _getTabs;
    private readonly Func<TabViewModel?> _getSelectedTab;
    private readonly Action<TabViewModel> _setSelectedTab;
    private readonly Func<PaneViewModel?> _getActivePane;

    private Action? _clearArmedHighlight;
    private string? _originDisplayName;
    private bool _disposed;

    public SpringLoadedDragCoordinator(
        IDelayScheduler scheduler,
        Func<IReadOnlyList<TabViewModel>> getTabs,
        Func<TabViewModel?> getSelectedTab,
        Action<TabViewModel> setSelectedTab,
        Func<PaneViewModel?> getActivePane,
        TimeSpan? hoverDelay = null)
    {
        _controller = new SpringLoadedNavigationController(scheduler, hoverDelay);
        _getTabs = getTabs;
        _getSelectedTab = getSelectedTab;
        _setSelectedTab = setSelectedTab;
        _getActivePane = getActivePane;
        _controller.StateChanged += OnControllerStateChanged;
    }

    public bool IsActive => IsArmed || HasNavigated;

    public bool IsArmed => _controller.ArmedTarget is not null;

    public bool HasNavigated => _controller.HasNavigated;

    public SpringLoadedTarget? ArmedTarget => _controller.ArmedTarget;

    public int ActivationCount => _controller.ActivationCount;

    [ObservableProperty]
    private string _statusTitle = string.Empty;

    [ObservableProperty]
    private string _statusDetail = string.Empty;

    [ObservableProperty]
    private string _restoreLabel = "Return to previous folder";

    public void HoverFolder(PaneViewModel pane, EntryItemViewModel entry, IReadOnlyList<string>? draggedPaths = null)
    {
        if (_disposed || !entry.IsDirectory || string.IsNullOrWhiteSpace(entry.FullPath))
            return;

        if (PathUtilities.PathsEqual(pane.CurrentPath, entry.FullPath) || !IsEligibleDestination(entry.FullPath, draggedPaths))
        {
            LeaveTarget();
            return;
        }

        var key = $"folder:{pane.PaneId:N}:{entry.FullPath}";
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Folder, key, entry.Name, entry.FullPath);

        if (_controller.ArmedTarget == target)
            return;

        SetArmedHighlight(() => entry.IsSpringLoading = false, () => entry.IsSpringLoading = true);
        _controller.Hover(target, CaptureSnapshot, _ =>
        {
            ClearArmedHighlight();
            pane.NavigateTo(entry.FullPath);
        });
    }

    public void HoverBreadcrumb(
        PaneViewModel pane,
        string path,
        string displayName,
        Action<bool>? setHighlight = null,
        IReadOnlyList<string>? draggedPaths = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(path))
            return;

        var isHome = string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal);
        if ((isHome && pane.IsHome)
            || (!isHome && PathUtilities.PathsEqual(pane.CurrentPath, path))
            || (!isHome && !IsEligibleDestination(path, draggedPaths)))
        {
            LeaveTarget();
            return;
        }

        var label = string.IsNullOrWhiteSpace(displayName) ? FormatLocationName(path) : displayName;
        var key = $"breadcrumb:{pane.PaneId:N}:{path}";
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Breadcrumb, key, label, path);

        if (_controller.ArmedTarget == target)
            return;

        SetArmedHighlight(() => setHighlight?.Invoke(false), () => setHighlight?.Invoke(true));
        _controller.Hover(target, CaptureSnapshot, _ =>
        {
            ClearArmedHighlight();
            if (isHome)
                pane.NavigateToHome();
            else
                pane.NavigateTo(path);
        });
    }

    public void HoverFavourite(SidebarItemViewModel item, IReadOnlyList<string>? draggedPaths = null)
    {
        if (_disposed || !item.IsNavigable || item.IsMissing || string.IsNullOrWhiteSpace(item.Path))
            return;

        var pane = _getActivePane();
        if (pane is null)
            return;

        if ((item.IsHomeItem && pane.IsHome)
            || (!item.IsHomeItem && PathUtilities.PathsEqual(pane.CurrentPath, item.Path))
            || (!item.IsHomeItem && !IsEligibleDestination(item.Path, draggedPaths)))
        {
            LeaveTarget();
            return;
        }

        var key = $"favourite:{item.Path}";
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Favourite, key, item.Title, item.Path);

        if (_controller.ArmedTarget == target)
            return;

        SetArmedHighlight(() => item.IsSpringLoading = false, () => item.IsSpringLoading = true);
        _controller.Hover(target, CaptureSnapshot, _ =>
        {
            ClearArmedHighlight();
            if (item.IsHomeItem)
                pane.NavigateToHome();
            else
                pane.NavigateTo(item.Path);
        });
    }

    public void HoverTab(TabViewModel tab)
    {
        if (_disposed || !tab.IsBrowserTab)
            return;

        if (ReferenceEquals(tab, _getSelectedTab()))
        {
            LeaveTarget();
            return;
        }

        var key = $"tab:{tab.TabId:N}";
        var target = new SpringLoadedTarget(SpringLoadedTargetKind.Tab, key, tab.Title, tab.ActivePane.CurrentPath);

        if (_controller.ArmedTarget == target)
            return;

        SetArmedHighlight(() => tab.IsSpringLoading = false, () => tab.IsSpringLoading = true);
        _controller.Hover(target, CaptureSnapshot, _ =>
        {
            ClearArmedHighlight();
            _setSelectedTab(tab);
        });
    }

    public void LeaveTarget(string? key = null)
    {
        if (_disposed)
            return;

        if (key is null || (_controller.ArmedTarget is { } armed && string.Equals(armed.Key, key, StringComparison.Ordinal)))
            ClearArmedHighlight();

        _controller.Leave(key);
    }

    public void CommitDrop()
    {
        if (_disposed)
            return;

        ClearArmedHighlight();
        _originDisplayName = null;
        _controller.CommitDrop();
    }

    [RelayCommand(CanExecute = nameof(HasNavigated))]
    public void RestoreOrigin() => Cancel();

    public bool Cancel()
    {
        if (_disposed)
            return false;

        ClearArmedHighlight();
        var restored = _controller.Cancel(ApplySnapshot);
        _originDisplayName = null;
        return restored;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ClearArmedHighlight();
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.Dispose();
    }

    internal static bool IsEligibleDestination(string destinationPath, IReadOnlyList<string>? draggedPaths)
    {
        if (draggedPaths is null || draggedPaths.Count == 0)
            return true;

        var normalizedDest = PathUtilities.NormalizePath(destinationPath).TrimEnd('\\', '/');
        foreach (var source in draggedPaths)
        {
            if (string.IsNullOrWhiteSpace(source))
                continue;

            var normalizedSource = PathUtilities.NormalizePath(source).TrimEnd('\\', '/');
            if (string.Equals(normalizedDest, normalizedSource, StringComparison.OrdinalIgnoreCase))
                return false;

            if (normalizedDest.Length > normalizedSource.Length
                && normalizedDest.StartsWith(normalizedSource, StringComparison.OrdinalIgnoreCase)
                && normalizedDest[normalizedSource.Length] is '\\' or '/')
            {
                return false;
            }
        }

        return true;
    }

    private SpringLoadedSessionSnapshot CaptureSnapshot()
    {
        var tabs = _getTabs();
        var selectedTab = _getSelectedTab();
        var activePane = _getActivePane();
        var panes = new List<SpringLoadedPaneSnapshot>();

        foreach (var tab in tabs)
        {
            if (!tab.IsBrowserTab)
                continue;

            panes.Add(CapturePane(tab.LeftPane));
            if (tab.RightPane is { } right)
                panes.Add(CapturePane(right));
        }

        _originDisplayName = activePane is null
            ? selectedTab?.Title ?? "previous folder"
            : activePane.IsHome
                ? "Home"
                : FormatLocationName(activePane.CurrentPath);

        return new SpringLoadedSessionSnapshot(
            OriginalTabKey: selectedTab?.TabId.ToString("N") ?? string.Empty,
            OriginalTabTitle: selectedTab?.Title ?? string.Empty,
            OriginalActivePaneKey: activePane?.PaneId.ToString("N") ?? string.Empty,
            Panes: panes);
    }

    private static SpringLoadedPaneSnapshot CapturePane(PaneViewModel pane)
    {
        var path = pane.IsHome ? PaneConstants.HomeRoute : pane.CurrentPath;
        var selected = pane.SelectedEntries.Select(e => e.FullPath).ToArray();
        return new SpringLoadedPaneSnapshot(pane.PaneId.ToString("N"), path, selected);
    }

    private void ApplySnapshot(SpringLoadedSessionSnapshot snapshot)
    {
        var tabs = _getTabs();
        var paneLookup = new Dictionary<string, PaneViewModel>(StringComparer.Ordinal);
        TabViewModel? originalTab = null;

        foreach (var tab in tabs)
        {
            if (string.Equals(tab.TabId.ToString("N"), snapshot.OriginalTabKey, StringComparison.Ordinal))
                originalTab = tab;

            if (!tab.IsBrowserTab)
                continue;

            paneLookup[tab.LeftPane.PaneId.ToString("N")] = tab.LeftPane;
            if (tab.RightPane is { } right)
                paneLookup[right.PaneId.ToString("N")] = right;
        }

        foreach (var paneSnapshot in snapshot.Panes)
        {
            if (paneLookup.TryGetValue(paneSnapshot.PaneKey, out var pane))
                pane.RestoreNavigationSnapshot(paneSnapshot.Path, paneSnapshot.SelectedPaths);
        }

        if (originalTab is not null)
        {
            _setSelectedTab(originalTab);
            if (paneLookup.TryGetValue(snapshot.OriginalActivePaneKey, out var activePane)
                && (ReferenceEquals(activePane, originalTab.LeftPane) || ReferenceEquals(activePane, originalTab.RightPane)))
            {
                originalTab.SetActivePane(activePane);
            }
        }
    }

    private void SetArmedHighlight(Action clear, Action apply)
    {
        ClearArmedHighlight();
        apply();
        _clearArmedHighlight = clear;
    }

    private void ClearArmedHighlight()
    {
        _clearArmedHighlight?.Invoke();
        _clearArmedHighlight = null;
    }

    private void OnControllerStateChanged(object? sender, EventArgs e)
    {
        if (_controller.ArmedTarget is { } armed)
        {
            StatusTitle = $"Opening '{armed.DisplayName}'…";
            StatusDetail = HasNavigated
                ? $"Started in {_originDisplayName ?? "previous folder"}. Keep holding to open, move away to cancel, or press Esc to return."
                : "Keep holding over this target to open it, or move away to cancel.";
        }
        else if (HasNavigated)
        {
            var current = _controller.LastActivatedDisplayName ?? "destination";
            var origin = _originDisplayName ?? "previous folder";
            StatusTitle = "Navigated during drag";
            StatusDetail = $"From {origin} to {current}. Drop to transfer here, or press Esc to return.";
            RestoreLabel = $"Return to {origin}";
        }
        else
        {
            StatusTitle = string.Empty;
            StatusDetail = string.Empty;
            RestoreLabel = "Return to previous folder";
        }

        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsArmed));
        OnPropertyChanged(nameof(HasNavigated));
        OnPropertyChanged(nameof(ArmedTarget));
        RestoreOriginCommand.NotifyCanExecuteChanged();
    }

    private static string FormatLocationName(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal))
            return "Home";

        var trimmed = path.TrimEnd('\\', '/');
        if (trimmed.Length == 0)
            return path;

        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
    }
}
