using HelixExplorer.Localization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using System.Diagnostics;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Session;
using HelixExplorer.ViewModels.Pane;

namespace HelixExplorer.ViewModels;

public sealed partial class TabViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardService _clipboard;
    private readonly FileOpenCoordinator _fileOpen;
    private readonly IPaneViewModelFactory _paneFactory;
    private readonly HomePageViewModel _home;
    private readonly SettingsPageViewModel? _settings;
    private readonly LinkedNavigationCoordinator _linkedNav = new();
    private readonly CancellationTokenScope _compareScope = new();
    private bool _isPropagatingLinkedNav;
    private bool _hoverToolTipSuppressed;
    private bool _showHiddenFiles;
    private bool _showFileExtensions = true;
    private DirectorySortMode _directorySort = DirectorySortMode.MixedWithFiles;
    private bool _disposed;

    public TabViewModel(
        IClipboardService clipboard,
        FileOpenCoordinator fileOpen,
        IPaneViewModelFactory paneFactory,
        HomePageViewModel home,
        TabKind kind = TabKind.Browser,
        SettingsPageViewModel? settings = null)
    {
        _clipboard = clipboard;
        _fileOpen = fileOpen;
        _paneFactory = paneFactory;
        _home = home;
        _settings = settings;
        Kind = kind;
        _clipboard.Changed += OnClipboardChanged;
        LeftPane = CreatePane();
        _activePane = LeftPane;
        if (kind == TabKind.Browser)
            LeftPane.IsActive = true;

        UpdateTitle();
    }

    public Guid TabId { get; } = Guid.NewGuid();

    public TabKind Kind { get; }

    public HomePageViewModel Home => _home;

    public SettingsPageViewModel? Settings => _settings;

    public bool IsBrowserTab => Kind == TabKind.Browser;

    public bool IsSettingsTab => Kind == TabKind.Settings;

    public event EventHandler? CloseRequested;
    public event EventHandler? CloseTabsToRightRequested;
    public event EventHandler? CloseTabsToLeftRequested;
    public event EventHandler? CloseOtherTabsRequested;
    public event EventHandler? DuplicateRequested;
    public event EventHandler? SelectionChanged;

    private void OnPaneSelectionChanged(object? sender, EventArgs e)
        => SelectionChanged?.Invoke(this, EventArgs.Empty);

    private void OnPaneDirectoryContentsChanged(object? sender, EventArgs e)
    {
        if (IsComparingFolders)
            ClearComparison();

        if (!IsDualPane || RightPane is null || sender is not PaneViewModel source)
            return;

        var sibling = ReferenceEquals(source, LeftPane) ? RightPane : LeftPane;
        if (sibling is null || string.IsNullOrEmpty(sibling.CurrentPath))
            return;

        // A rename refreshes only the pane it happened in; the sibling's own watcher is debounced, so
        // it can linger on a stale entry long enough for a retry to fail on the no-longer-existing path.
        if (PathUtilities.PathsEqual(source.CurrentPath, sibling.CurrentPath))
            _ = sibling.RefreshAsync(showLoading: false);
    }

    private void OnClipboardChanged(object? sender, EventArgs e)
    {
        LeftPane.RefreshCutState();
        RightPane?.RefreshCutState();
    }
    public event EventHandler? Navigated;
    public event EventHandler? SortChanged;
    public event EventHandler? LayoutChanged;

    private void OnPaneSortChanged(object? sender, EventArgs e)
        => SortChanged?.Invoke(this, EventArgs.Empty);

    private void OnPaneLayoutChanged(object? sender, EventArgs e)
        => LayoutChanged?.Invoke(this, EventArgs.Empty);

    public PaneViewModel LeftPane { get; }

    [ObservableProperty] private PaneViewModel? _rightPane;

    [ObservableProperty] private PaneViewModel _activePane;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSinglePane))]
    [NotifyCanExecuteChangedFor(nameof(SwapPanesCommand))]
    [NotifyCanExecuteChangedFor(nameof(FlipOrientationCommand))]
    private bool _isDualPane;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHorizontalSplit))]
    private PaneSplitOrientation _orientation = PaneSplitOrientation.Vertical;

    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private bool _isDropTarget;
    [ObservableProperty] private bool _isSpringLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabOpacity), nameof(TabToolTip), nameof(HoverToolTip))]
    private bool _isSuspended;

    public DateTimeOffset LastActiveUtc { get; set; } = DateTimeOffset.UtcNow;

    public double TabOpacity => IsSuspended ? 0.72 : 1.0;

    public bool HasActiveEdits => IsEditingLabel || LeftPane.HasActiveEdits || (RightPane?.HasActiveEdits == true);

    public bool HasActiveOperations => LeftPane.HasActiveWork || (RightPane?.HasActiveWork == true);

    public int RetainedVisualCount => LeftPane.RetainedVisualCount + (RightPane?.RetainedVisualCount ?? 0);

    public int RetainedEntryCount => LeftPane.RetainedEntryCount + (RightPane?.RetainedEntryCount ?? 0);

    public int ActiveWatcherCount => (LeftPane.IsWatcherActive ? 1 : 0) + (RightPane?.IsWatcherActive == true ? 1 : 0);

    public string PreviewPrimaryPath => IsSettingsTab
        ? UiStrings.Get("ApplicationPreferences")
        : LeftPane.IsHome ? UiStrings.Get("Home") : LeftPane.CurrentPath;

    public string? PreviewSecondaryPath => IsDualPane && RightPane is not null
        ? (RightPane.IsHome ? UiStrings.Get("Home") : RightPane.CurrentPath)
        : null;

    public bool HasPreviewSecondaryPath => !string.IsNullOrEmpty(PreviewSecondaryPath);

    public string PreviewStatusLine
    {
        get
        {
            if (IsSettingsTab)
                return UiStrings.Get("Settings");

            var leftSummary = LeftPane.PreviewStatusSummary;
            if (!IsDualPane || RightPane is null)
                return string.IsNullOrEmpty(leftSummary) ? UiStrings.Get("Folder") : leftSummary;

            var rightSummary = RightPane.PreviewStatusSummary;
            return string.IsNullOrEmpty(rightSummary)
                ? leftSummary
                : $"{leftSummary} · {rightSummary}";
        }
    }

    public string PreviewSelectionLine
    {
        get
        {
            var count = ActivePane.PreviewSelectionCount;
            return count > 0 ? UiStrings.Format("Selected", count) : string.Empty;
        }
    }

    public bool HasPreviewSelection => !string.IsNullOrEmpty(PreviewSelectionLine);

    public string PreviewSampleEntries => IsSettingsTab ? string.Empty : ActivePane.PreviewSampleEntries;

    public bool HasPreviewSampleEntries => !string.IsNullOrEmpty(PreviewSampleEntries);

    public void SuspendResources()
    {
        if (_disposed || !IsBrowserTab || IsSuspended || HasActiveEdits || HasActiveOperations)
            return;

        LeftPane.SuspendInactiveResources();
        RightPane?.SuspendInactiveResources();
        IsSuspended = LeftPane.IsSuspended || (RightPane?.IsSuspended == true);
    }

    public async Task ReactivateAsync()
    {
        if (_disposed || !IsSuspended)
            return;

        IsSuspended = false;
        await LeftPane.ReactivateAfterSuspensionAsync().ConfigureAwait(true);
        if (RightPane is not null)
            await RightPane.ReactivateAfterSuspensionAsync().ConfigureAwait(true);
    }

    internal void NotifyPreviewMetadataChanged()
    {
        OnPropertyChanged(nameof(PreviewPrimaryPath));
        OnPropertyChanged(nameof(PreviewSecondaryPath));
        OnPropertyChanged(nameof(HasPreviewSecondaryPath));
        OnPropertyChanged(nameof(PreviewStatusLine));
        OnPropertyChanged(nameof(PreviewSelectionLine));
        OnPropertyChanged(nameof(HasPreviewSelection));
        OnPropertyChanged(nameof(PreviewSampleEntries));
        OnPropertyChanged(nameof(HasPreviewSampleEntries));
    }
    [ObservableProperty] private bool _isEditingLabel;
    [ObservableProperty] private string _labelDraft = string.Empty;
    [ObservableProperty] private string? _label;
    [ObservableProperty] private string? _ancestor;
    [ObservableProperty] private string _folderTitle = UiStrings.Get("NewTab2");
    [ObservableProperty] private string? _groupId;
    [ObservableProperty] private string? _groupName;

    public string Title => Label ?? (Ancestor is null ? FolderTitle : $"{FolderTitle} · {Ancestor}");
    public bool HasLabel => Label is not null;
    public bool HasGroup => !string.IsNullOrWhiteSpace(GroupId);
    public bool HasGroupName => !string.IsNullOrWhiteSpace(GroupName);
    public string SearchSubtitle => IsDualPane && RightPane is not null
        ? $"{LeftPane.CurrentPath} | {RightPane.CurrentPath}"
        : LeftPane.CurrentPath;
    public string TabToolTip => HasGroupName
        ? string.IsNullOrEmpty(SearchSubtitle) ? $"{Title} ({GroupName})" : $"{Title} ({GroupName})\n{SearchSubtitle}"
        : string.IsNullOrEmpty(SearchSubtitle) ? Title : $"{Title}\n{SearchSubtitle}";

    // The preview card already shows the title and path, so the plain tooltip is only useful
    // when those summaries are turned off.
    public string? HoverToolTip => _hoverToolTipSuppressed ? null : TabToolTip;

    internal void SetHoverToolTipSuppressed(bool suppressed)
    {
        if (_hoverToolTipSuppressed == suppressed)
            return;

        _hoverToolTipSuppressed = suppressed;
        OnPropertyChanged(nameof(HoverToolTip));
    }

    private void NotifyTabToolTipChanged()
    {
        OnPropertyChanged(nameof(TabToolTip));
        OnPropertyChanged(nameof(HoverToolTip));
    }

    internal event EventHandler? HeaderChanged;
    internal event EventHandler? MoveEarlierRequested;
    internal event EventHandler? MoveLaterRequested;

    partial void OnIsPinnedChanged(bool value)
    {
        NotifyTabIconPropertiesChanged();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnAncestorChanged(string? value)
    {
        OnPropertyChanged(nameof(Title));
        NotifyTabToolTipChanged();
    }

    partial void OnGroupIdChanged(string? value)
    {
        OnPropertyChanged(nameof(HasGroup));
        RemoveFromGroupCommand.NotifyCanExecuteChanged();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnGroupNameChanged(string? value)
    {
        OnPropertyChanged(nameof(HasGroupName));
        NotifyTabToolTipChanged();
    }

    partial void OnLabelChanged(string? value)
    {
        OnPropertyChanged(nameof(HasLabel));
        OnPropertyChanged(nameof(Title));
        NotifyTabToolTipChanged();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(HasGroup))]
    private void RemoveFromGroup()
    {
        GroupId = null;
        GroupName = null;
    }

    [RelayCommand]
    private void MoveEarlier() => MoveEarlierRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void MoveLater() => MoveLaterRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void TogglePin() => IsPinned = !IsPinned;

    [RelayCommand]
    private void RenameTab()
    {
        LabelDraft = Label ?? FolderTitle;
        IsEditingLabel = true;
    }

    public void FinishLabelEdit(bool commit)
    {
        if (!IsEditingLabel)
            return;

        if (commit)
            Label = string.IsNullOrWhiteSpace(LabelDraft) ? null : LabelDraft.Trim();

        IsEditingLabel = false;
    }

    [RelayCommand]
    private void ResetLabel() => Label = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TintBrush))]
    [NotifyPropertyChangedFor(nameof(HasTint))]
    private Color? _tint;

    public bool IsSinglePane => !IsDualPane;
    public bool IsHorizontalSplit => Orientation == PaneSplitOrientation.Horizontal;
    public bool HasTint => Tint.HasValue;
    public IBrush? TintBrush => Tint is { } c ? new SolidColorBrush(c) : null;

    public bool ShowsSettingsIcon => IsSettingsTab && !IsPinned;
    public bool ShowsHomeIcon => !IsPinned && IsBrowserTab && ActivePane.IsHome;

    public bool ShowsFolderIcon => !IsPinned && !IsSettingsTab && !ShowsHomeIcon;

    private PaneViewModel CreatePane()
    {
        var pane = _paneFactory.Create();
        pane.IsDualPane = IsDualPane;
        pane.SortChanged += OnPaneSortChanged;
        pane.LayoutChanged += OnPaneLayoutChanged;
        pane.Navigated += OnPaneNavigated;
        pane.EntryActivated += OnEntryActivated;
        pane.OpenInNewTabRequested += OnOpenInNewTabRequested;
        pane.OpenInOtherPaneRequested += OnOpenInOtherPaneRequested;
        pane.CopyToOtherPaneRequested += OnPaneCopyToOtherPaneRequested;
        pane.MoveToOtherPaneRequested += OnPaneMoveToOtherPaneRequested;
        pane.PinPathRequested += OnPanePinPathRequested;
        pane.AnalyzeStorageRequested += OnPaneAnalyzeStorageRequested;
        pane.SelectionChanged += OnPaneSelectionChanged;
        pane.DirectoryContentsChanged += OnPaneDirectoryContentsChanged;
        pane.ActivationRequested += OnPaneActivationRequested;
        pane.ApplyViewSettings(_showHiddenFiles, _showFileExtensions, _directorySort);
        return pane;
    }

    public void ApplyViewSettings(bool showHiddenFiles, bool showFileExtensions, DirectorySortMode directorySort)
    {
        _showHiddenFiles = showHiddenFiles;
        _showFileExtensions = showFileExtensions;
        _directorySort = directorySort;
        LeftPane.ApplyViewSettings(showHiddenFiles, showFileExtensions, directorySort);
        RightPane?.ApplyViewSettings(showHiddenFiles, showFileExtensions, directorySort);
    }

    private void OnEntryActivated(object? sender, FileSystemEntry entry)
    {
        if (sender is PaneViewModel pane)
            _fileOpen.Open(entry.FullPath, message => pane.StatusText = message);
    }

    public event EventHandler<string>? OpenInNewTabRequested;
    public event EventHandler<(string Path, bool Pin)>? PinPathRequested;
    public event EventHandler<string>? AnalyzeStorageRequested;

    private void OnOpenInNewTabRequested(object? sender, string path)
        => OpenInNewTabRequested?.Invoke(this, path);

    internal void OnOpenInOtherPaneRequested(object? sender, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        // Resolve the requesting pane before ToggleDualPane(): splitting reassigns ActivePane to the
        // new right pane, so deriving "the other pane" from ActivePane afterwards inverts the target.
        var source = sender as PaneViewModel ?? ActivePane;

        if (!IsDualPane)
            ToggleDualPane();

        var target = ReferenceEquals(source, LeftPane) ? RightPane : LeftPane;

        // No other pane means no target: navigating the source pane instead would silently move the
        // user away from the folder they were looking at.
        if (target is null || ReferenceEquals(target, source))
            return;

        target.NavigateTo(path);
        ActivePane = target;
    }

    private void OnPanePinPathRequested(object? sender, (string Path, bool Pin) args)
        => PinPathRequested?.Invoke(this, args);

    private void OnPaneAnalyzeStorageRequested(object? sender, string path)
        => AnalyzeStorageRequested?.Invoke(this, path);

    private void OnPaneNavigated(object? sender, EventArgs e)
    {
        if (IsComparingFolders)
            ClearComparison();

        OnPropertyChanged(nameof(SearchSubtitle));
        NotifyTabToolTipChanged();

        if (!_isPropagatingLinkedNav
            && IsDualPane
            && RightPane is not null
            && _linkedNav.State == LinkedNavigationState.Linked
            && sender is PaneViewModel sourcePane)
        {
            var fromLeft = ReferenceEquals(sourcePane, LeftPane);
            var peerPane = fromLeft ? RightPane : LeftPane;
            var decision = _linkedNav.ResolvePeerNavigation(fromLeft, sourcePane.CurrentPath, LeftPane.DirectoryExists);
            NotifyLinkedNavigationChanged();

            if (decision.Action == LinkedNavigationAction.NavigatePeer
                && !string.IsNullOrEmpty(decision.PeerPath)
                && !PathUtilities.PathsEqual(peerPane.CurrentPath, decision.PeerPath))
            {
                _isPropagatingLinkedNav = true;
                try
                {
                    var preservedViewMode = peerPane.ViewMode;
                    peerPane.NavigateTo(decision.PeerPath);
                    if (peerPane.ViewMode != preservedViewMode)
                        peerPane.SetViewModeCommand.Execute(preservedViewMode);
                }
                finally
                {
                    _isPropagatingLinkedNav = false;
                }
            }
        }

        // Dual-pane titles need either pane; single-pane chrome still keys off ActivePane.
        UpdateTitle();
        if (ReferenceEquals(sender, ActivePane))
            Navigated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnActivePaneChanged(PaneViewModel? oldValue, PaneViewModel newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
            oldValue.IsActive = false;
        newValue.IsActive = true;
        UpdateTitle();
        Navigated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnOrientationChanged(PaneSplitOrientation value) { }

    partial void OnRightPaneChanged(PaneViewModel? oldValue, PaneViewModel? newValue)
    {
    }

    partial void OnIsDualPaneChanged(bool value)
    {
        LeftPane.IsDualPane = value;
        if (RightPane is not null)
            RightPane.IsDualPane = value;
        UpdateTitle();
    }

    public bool CanCopyToOtherPane
    {
        get
        {
            if (!IsDualPane || RightPane is null)
                return false;

            var target = ReferenceEquals(ActivePane, LeftPane) ? RightPane : LeftPane;
            return ActivePane.CanModifySelection() && target.CanAcceptFileDrop && !string.IsNullOrEmpty(target.CurrentPath);
        }
    }

    public bool CanMoveToOtherPane => CanCopyToOtherPane;

    public async Task CopyToOtherPaneAsync(PaneViewModel? sourcePane = null, IReadOnlyList<string>? paths = null)
    {
        if (!IsDualPane || RightPane is null)
            return;

        var source = sourcePane ?? ActivePane;
        var target = ReferenceEquals(source, LeftPane) ? RightPane : LeftPane;
        if (target is null || !target.CanAcceptFileDrop || string.IsNullOrEmpty(target.CurrentPath))
            return;

        var itemsToCopy = paths ?? source.SelectedEntries.Select(e => e.FullPath).ToList();
        if (itemsToCopy.Count == 0)
            return;

        await target.HandleDropAsync(itemsToCopy, target.CurrentPath, isCopy: true).ConfigureAwait(true);
    }

    public async Task MoveToOtherPaneAsync(PaneViewModel? sourcePane = null, IReadOnlyList<string>? paths = null)
    {
        if (!IsDualPane || RightPane is null)
            return;

        var source = sourcePane ?? ActivePane;
        var target = ReferenceEquals(source, LeftPane) ? RightPane : LeftPane;
        if (target is null || !target.CanAcceptFileDrop || string.IsNullOrEmpty(target.CurrentPath))
            return;

        var itemsToMove = paths ?? source.SelectedEntries.Select(e => e.FullPath).ToList();
        if (itemsToMove.Count == 0)
            return;

        await target.HandleDropAsync(itemsToMove, target.CurrentPath, isCopy: false).ConfigureAwait(true);
        await source.RefreshAsync(showLoading: false).ConfigureAwait(true);
    }

    private async void OnPaneCopyToOtherPaneRequested(object? sender, IReadOnlyList<string> paths)
    {
        try
        {
            await CopyToOtherPaneAsync(sender as PaneViewModel, paths).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to copy to other pane: {ex.Message}");
        }
    }

    private async void OnPaneMoveToOtherPaneRequested(object? sender, IReadOnlyList<string> paths)
    {
        try
        {
            await MoveToOtherPaneAsync(sender as PaneViewModel, paths).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to move to other pane: {ex.Message}");
        }
    }

    partial void OnTintChanged(Color? value) { }

    public void SetActivePane(PaneViewModel pane)
    {
        if (ReferenceEquals(pane, ActivePane))
            return;
        if (ReferenceEquals(pane, LeftPane) || ReferenceEquals(pane, RightPane))
            ActivePane = pane;
    }

    [RelayCommand]
    private void ToggleDualPane()
    {
        if (IsDualPane)
        {
            UnlinkNavigation();
            ClearComparison();
            if (ReferenceEquals(ActivePane, RightPane) && RightPane is not null)
                LeftPane.NavigateTo(RightPane.CurrentPath);

            DisposeRightPane();
            ActivePane = LeftPane;
            IsDualPane = false;
        }
        else
        {
            var right = CreatePane();
            right.IsSelectionActive = LeftPane.IsSelectionActive;
            RightPane = right;
            IsDualPane = true;
            right.RestoreFrom(new PaneSnapshot
            {
                Path = LeftPane.CurrentPath,
                ViewMode = LeftPane.ViewMode,
                SortColumn = LeftPane.SortColumn,
                SortDescending = LeftPane.SortDescending,
                DirectorySort = LeftPane.DirectorySort,
                ThumbnailSize = LeftPane.ThumbnailSize
            });
            ActivePane = right;
        }
    }

    [RelayCommand(CanExecute = nameof(IsDualPane))]
    private void SwapPanes()
    {
        if (!IsDualPane || RightPane is null)
            return;

        var leftPath = LeftPane.CurrentPath;
        var rightPath = RightPane.CurrentPath;
        _isPropagatingLinkedNav = true;
        try
        {
            LeftPane.NavigateTo(rightPath);
            RightPane.NavigateTo(leftPath);
            if (_linkedNav.State == LinkedNavigationState.Linked)
                _linkedNav.Link(_linkedNav.RightRoot, _linkedNav.LeftRoot);
        }
        finally
        {
            _isPropagatingLinkedNav = false;
        }
        NotifyLinkedNavigationChanged();
    }

    public bool IsLinkedNavigation => _linkedNav.State == LinkedNavigationState.Linked;

    public bool IsLinkedNavigationPaused => _linkedNav.State == LinkedNavigationState.Paused;

    public bool HasLinkedNavigation => _linkedNav.State != LinkedNavigationState.Unlinked;

    public string LinkedNavigationSummary => _linkedNav.State switch
    {
        LinkedNavigationState.Linked => UiStrings.Get("LinkedNavigationActiveMatchingSubfoldersOpenTogether"),
        LinkedNavigationState.Paused => _linkedNav.PausedReason,
        _ => string.Empty,
    };

    [RelayCommand(CanExecute = nameof(IsDualPane))]
    private void ToggleLinkedNavigation()
    {
        if (!IsDualPane || RightPane is null)
            return;

        if (_linkedNav.State != LinkedNavigationState.Unlinked)
        {
            UnlinkNavigation();
            return;
        }

        _linkedNav.Link(LeftPane.CurrentPath, RightPane.CurrentPath);
        NotifyLinkedNavigationChanged();
    }

    [RelayCommand]
    private void UnlinkNavigation()
    {
        if (_linkedNav.State == LinkedNavigationState.Unlinked)
            return;

        _linkedNav.Unlink();
        NotifyLinkedNavigationChanged();
    }

    [RelayCommand]
    private void RelinkHere()
    {
        if (!IsDualPane || RightPane is null)
            return;

        _linkedNav.Link(LeftPane.CurrentPath, RightPane.CurrentPath);
        NotifyLinkedNavigationChanged();
    }

    [RelayCommand]
    private void ReturnToLinkedRoots()
    {
        if (!IsDualPane || RightPane is null)
            return;

        if (!_linkedNav.TryResumeToRoots(out var leftRoot, out var rightRoot))
            return;

        _isPropagatingLinkedNav = true;
        try
        {
            if (!PathUtilities.PathsEqual(LeftPane.CurrentPath, leftRoot))
                LeftPane.NavigateTo(leftRoot);
            if (!PathUtilities.PathsEqual(RightPane.CurrentPath, rightRoot))
                RightPane.NavigateTo(rightRoot);
        }
        finally
        {
            _isPropagatingLinkedNav = false;
        }

        NotifyLinkedNavigationChanged();
    }

    private void NotifyLinkedNavigationChanged()
    {
        OnPropertyChanged(nameof(IsLinkedNavigation));
        OnPropertyChanged(nameof(IsLinkedNavigationPaused));
        OnPropertyChanged(nameof(HasLinkedNavigation));
        OnPropertyChanged(nameof(LinkedNavigationSummary));
    }

    [ObservableProperty]
    private bool _isComparingFolders;

    [ObservableProperty]
    private string _comparisonSummary = string.Empty;

    [ObservableProperty]
    private FolderComparisonResult? _lastComparison;

    [RelayCommand(CanExecute = nameof(IsDualPane))]
    private async Task CompareFoldersAsync()
    {
        if (!IsDualPane || RightPane is null)
            return;

        var token = _compareScope.Renew();
        var leftRevision = LeftPane.ListingRevision;
        var rightRevision = RightPane.ListingRevision;
        var leftSnapshot = LeftPane.CaptureEntrySnapshot();
        var rightSnapshot = RightPane.CaptureEntrySnapshot();

        var comparison = PathUtilities.GetComparison(LeftPane.CurrentPath) == StringComparison.OrdinalIgnoreCase
            && PathUtilities.GetComparison(RightPane.CurrentPath) == StringComparison.OrdinalIgnoreCase
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        FolderComparisonResult result;
        try
        {
            result = await Task.Run(
                () => FolderMetadataComparer.Compare(leftSnapshot, rightSnapshot, comparison, token),
                token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed
            || token.IsCancellationRequested
            || !IsDualPane
            || RightPane is null
            || LeftPane.ListingRevision != leftRevision
            || RightPane.ListingRevision != rightRevision)
        {
            return;
        }

        LeftPane.ApplyComparisonStatuses(result.LeftStatuses);
        RightPane.ApplyComparisonStatuses(result.RightStatuses);
        LastComparison = result;
        ComparisonSummary = result.SummaryText;
        IsComparingFolders = true;
    }

    public event EventHandler? OpenFolderSyncRequested;

    [RelayCommand(CanExecute = nameof(IsDualPane))]
    private void OpenFolderSync() => OpenFolderSyncRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ClearComparison()
    {
        _compareScope.Cancel();
        LeftPane.ClearComparisonStatuses();
        RightPane?.ClearComparisonStatuses();
        LastComparison = null;
        ComparisonSummary = string.Empty;
        IsComparingFolders = false;
    }

    [RelayCommand]
    private void SelectLeftDifferences()
    {
        if (!IsComparingFolders)
            return;

        SetActivePane(LeftPane);
        LeftPane.SelectComparisonDifferences();
    }

    [RelayCommand]
    private void SelectRightDifferences()
    {
        if (!IsComparingFolders || RightPane is null)
            return;

        SetActivePane(RightPane);
        RightPane.SelectComparisonDifferences();
    }

    [RelayCommand(CanExecute = nameof(IsDualPane))]
    private void FlipOrientation()
        => Orientation = Orientation == PaneSplitOrientation.Vertical
            ? PaneSplitOrientation.Horizontal
            : PaneSplitOrientation.Vertical;

    [RelayCommand]
    private void SetTint(string? hex)
        => Tint = string.IsNullOrWhiteSpace(hex) ? null : Color.Parse(hex);

    [RelayCommand]
    private void ClearTint() => Tint = null;

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseTabsToRightCommand))]
    private bool _hasTabsToRight;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseTabsToLeftCommand))]
    private bool _hasTabsToLeft;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseOtherTabsCommand))]
    private bool _hasOtherTabs;

    [RelayCommand(CanExecute = nameof(CanCloseTabsToRight))]
    private void CloseTabsToRight() => CloseTabsToRightRequested?.Invoke(this, EventArgs.Empty);

    private bool CanCloseTabsToRight() => HasTabsToRight;

    [RelayCommand(CanExecute = nameof(CanCloseTabsToLeft))]
    private void CloseTabsToLeft() => CloseTabsToLeftRequested?.Invoke(this, EventArgs.Empty);

    private bool CanCloseTabsToLeft() => HasTabsToLeft;

    [RelayCommand(CanExecute = nameof(CanCloseOtherTabs))]
    private void CloseOtherTabs() => CloseOtherTabsRequested?.Invoke(this, EventArgs.Empty);

    private bool CanCloseOtherTabs() => HasOtherTabs;

    [RelayCommand]
    private void Duplicate() => DuplicateRequested?.Invoke(this, EventArgs.Empty);

    private void UpdateTitle()
    {
        if (IsSettingsTab)
        {
            FolderTitle = UiStrings.Get("Settings");
            NotifyTabIconPropertiesChanged();
            return;
        }

        if (IsDualPane && RightPane is not null)
        {
            FolderTitle = $"{DescribePath(LeftPane.CurrentPath)} | {DescribePath(RightPane.CurrentPath)}";
            NotifyTabIconPropertiesChanged();
            return;
        }

        if (ActivePane.IsHome)
        {
            FolderTitle = UiStrings.Get("Home");
            NotifyTabIconPropertiesChanged();
            return;
        }

        FolderTitle = DescribePath(ActivePane.CurrentPath);
        NotifyTabIconPropertiesChanged();
    }

    private void NotifyTabIconPropertiesChanged()
    {
        OnPropertyChanged(nameof(Title));
        HeaderChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(ShowsSettingsIcon));
        OnPropertyChanged(nameof(ShowsHomeIcon));
        OnPropertyChanged(nameof(ShowsFolderIcon));
    }

    private static string DescribePath(string path)
    {
        if (string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal))
            return UiStrings.Get("Home");

        if (string.IsNullOrEmpty(path))
            return UiStrings.Get("NewTab2");

        if (ArchivePath.IsVirtual(path)
            && ArchivePath.TryParseLayers(path, out var archiveFile, out var nestedLayers, out var inner))
        {
            var archiveName = nestedLayers.Count > 0
                ? Path.GetFileName(nestedLayers[^1])
                : Path.GetFileName(archiveFile);
            if (string.IsNullOrEmpty(inner))
                return archiveName;

            var innerName = inner.TrimEnd('/', '\\');
            var lastSlash = innerName.LastIndexOf('/');
            var leaf = lastSlash < 0 ? innerName : innerName[(lastSlash + 1)..];
            return string.IsNullOrEmpty(leaf) ? archiveName : $"{archiveName}:{leaf}";
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + Path.DirectorySeparatorChar;

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    public TabSnapshot CreateSnapshot() => new()
    {
        LeftPane = LeftPane.CreateSnapshot(),
        RightPane = RightPane?.CreateSnapshot(),
        IsDualPane = IsDualPane,
        IsRightPaneActive = ReferenceEquals(ActivePane, RightPane),
        Orientation = Orientation,
        IsPinned = IsPinned,
        Label = Label,
        TintArgb = Tint?.ToUInt32(),
        GroupId = GroupId
    };

    public void RestoreFrom(TabSnapshot snapshot)
    {
        IsPinned = snapshot.IsPinned;
        Label = snapshot.Label;
        Tint = snapshot.TintArgb is { } argb ? Color.FromUInt32(argb) : null;
        GroupId = snapshot.GroupId;
        Orientation = snapshot.Orientation;

        if (snapshot.IsDualPane)
        {
            var right = RightPane ?? CreatePane();
            RightPane = right;
            IsDualPane = true;
            right.RestoreFrom(snapshot.RightPane ?? new PaneSnapshot());
            ActivePane = snapshot.IsRightPaneActive ? right : LeftPane;
        }

        LeftPane.RestoreFrom(snapshot.LeftPane);
    }

    private void DisposeRightPane()
    {
        if (RightPane is null)
            return;
        DetachPane(RightPane);
        RightPane.Dispose();
        RightPane = null;
    }

    private void DetachPane(PaneViewModel pane)
    {
        pane.SortChanged -= OnPaneSortChanged;
        pane.LayoutChanged -= OnPaneLayoutChanged;
        pane.Navigated -= OnPaneNavigated;
        pane.EntryActivated -= OnEntryActivated;
        pane.OpenInNewTabRequested -= OnOpenInNewTabRequested;
        pane.OpenInOtherPaneRequested -= OnOpenInOtherPaneRequested;
        pane.CopyToOtherPaneRequested -= OnPaneCopyToOtherPaneRequested;
        pane.MoveToOtherPaneRequested -= OnPaneMoveToOtherPaneRequested;
        pane.PinPathRequested -= OnPanePinPathRequested;
        pane.AnalyzeStorageRequested -= OnPaneAnalyzeStorageRequested;
        pane.SelectionChanged -= OnPaneSelectionChanged;
        pane.DirectoryContentsChanged -= OnPaneDirectoryContentsChanged;
        pane.ActivationRequested -= OnPaneActivationRequested;
    }

    private void OnPaneActivationRequested(object? sender, EventArgs e)
    {
        if (sender is PaneViewModel pane)
            SetActivePane(pane);
    }

    public void RefreshFolderColorBindings()
    {
        LeftPane.RefreshFolderColorBindings();
        RightPane?.RefreshFolderColorBindings();
    }

    public void SetSelectionActive(bool isActive)
    {
        LeftPane.IsSelectionActive = isActive;
        if (RightPane is not null)
            RightPane.IsSelectionActive = isActive;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _compareScope.Dispose();
        _clipboard.Changed -= OnClipboardChanged;
        DetachPane(LeftPane);
        LeftPane.Dispose();
        DisposeRightPane();
    }
}
