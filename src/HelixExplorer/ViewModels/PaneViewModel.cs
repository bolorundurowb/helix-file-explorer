using HelixExplorer.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Sorting;
using HelixExplorer.Services;
using HelixExplorer.Localization;
using HelixExplorer.ViewModels.Pane;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed partial class PaneViewModel :
    ObservableObject,
    IDisposable,
    IPaneRefreshHost,
    IPaneInlineRenameHost,
    IPaneThumbnailHost
{
    public const double MinThumbnailSize = 32;
    public const double MaxThumbnailSize = 256;

    private readonly IFileSystemProvider _fileSystem;
    private readonly IArchiveProvider _archive;
    private readonly IFolderColorService _folderColors;
    private readonly IFolderIconService _folderIcons;
    private readonly IFolderViewPreferencesService _folderViewPrefs;
    private readonly IClipboardService _clipboard;
    private readonly IUiHost _uiHost;
    private readonly IGitProvider _git;
    private readonly IFileChangeWatcher _watcher;
    private readonly IUiThreadDispatcher _dispatcher;
    private readonly ISettingsStore _settingsStore;
    private readonly IQuickAccessProvider _quickAccess;
    private readonly IUserDialogService _dialogs;
    private readonly IWindowHostService _windowHost;
    private readonly IShellFolderEnumerator _shellEnumerator;
    private readonly IFileOperationHistory _history;
    private readonly ILogger<PaneViewModel> _logger;
    private readonly IExternalFileDragService? _externalFileDragService;
    private readonly IExternalFileDragPayloadBuilder? _dragPayloadBuilder;
    private readonly IFileOperationReporter _reporter;
    private readonly ISearchLibraryStore? _searchLibrary;
    private readonly INetworkConnectionService? _networkConnections;
    private readonly CancellationTokenScope _networkNavigationScope = new();
    private readonly CancellationTokenScope _millerScope = new();
    private readonly PaneSelectionModel _selection = new();
    private readonly PaneNavigationController _navigation;
    private readonly PaneListingCoordinator _listing = new();
    private readonly PaneTypeAheadModel _typeAhead = new();
    private readonly PaneFileOperationCoordinator _fileOperations;
    private readonly PaneRefreshCoordinator _refreshCoordinator;
    private readonly PaneSearchCoordinator _searchCoordinator;
    private readonly PaneShellActionCoordinator _shellActions;
    private readonly PaneThumbnailCoordinator _thumbnails;
    private readonly PaneInlineRenameCoordinator _inlineRename;
    private bool _syncingSelectedEntry;

    /// <summary>Entry the pending navigation wants focused once the destination listing publishes.</summary>
    private string? _pendingFocusPath;
    private IReadOnlyList<FileSystemEntry> _allEntries = Array.Empty<FileSystemEntry>();
    private IReadOnlyList<FileSystemEntry> _directoryEntries = Array.Empty<FileSystemEntry>();

    private static readonly SearchOptions DefaultSearchOptions = SearchOptions.Default with
    {
        SearchFileContents = true
    };

    private GitStatusSnapshot _gitSnapshot = GitStatusSnapshot.Empty;
    private bool _disposed;
    private bool _commandNotifyPending;
    private bool _isRecycleBinWatcherSubscribed;
    private bool _hasPastePayload;
    private bool _suppressFolderPrefPersist;

    /// <summary>
    /// Extract and compress raise the overlay themselves. While this is set, a refresh they
    /// started must not turn it back on: <c>showLoading: false</c> never clears the flag.
    /// </summary>
    private bool _archiveOverlayHeld;
    private bool _hasFreshListing;
    private string? _refreshFaultMessage;
    private bool _refreshFaultAccessDenied;
    private CancellationTokenSource? _folderPrefPersistCts;

    private readonly HashSet<string> _collapsedGroupKeys = new(StringComparer.Ordinal);
    private readonly GridGroupPresenter _gridPresenter = new();

    /// <summary>
    /// Instant the current listing was bucketed against. Reused when rebuilding <see cref="GridItems"/>
    /// so headers cannot disagree with the sort about where "today" ends.
    /// </summary>
    private DateTime _groupingUtcNow = DateTime.UtcNow;

    public PaneViewModel(PaneViewModelDependencies dependencies)
    {
        _fileSystem = dependencies.FileSystem;
        _archive = dependencies.Archive;
        _folderColors = dependencies.FolderColors;
        _folderIcons = dependencies.FolderIcons;
        _folderViewPrefs = dependencies.FolderViewPreferences;
        _clipboard = dependencies.Clipboard;
        _uiHost = dependencies.UiHost;
        _git = dependencies.Git;
        _watcher = dependencies.Watcher;
        _dispatcher = dependencies.Dispatcher;
        _settingsStore = dependencies.SettingsStore;
        _quickAccess = dependencies.QuickAccess;
        _dialogs = dependencies.Dialogs;
        _windowHost = dependencies.WindowHost;
        _shellEnumerator = dependencies.ShellEnumerator;
        _history = dependencies.History;
        _logger = dependencies.Logger;
        _externalFileDragService = dependencies.ExternalFileDragService;
        _dragPayloadBuilder = dependencies.DragPayloadBuilder;
        _reporter = dependencies.OperationReporter;
        _searchLibrary = dependencies.SearchLibrary;
        _networkConnections = dependencies.NetworkConnections;
        _navigation = new PaneNavigationController(dependencies.FileSystem, dependencies.Archive);
        _fileOperations = dependencies.CoordinatorFactory.CreateFileOperationCoordinator();
        _refreshCoordinator = dependencies.CoordinatorFactory.CreateRefreshCoordinator();
        _searchCoordinator = dependencies.CoordinatorFactory.CreateSearchCoordinator();
        if (_searchCoordinator.Index is { } index)
            index.ConfigurationChanged += OnIndexConfigurationChanged;
        _shellActions = dependencies.CoordinatorFactory.CreateShellActionCoordinator();
        _thumbnails = dependencies.CoordinatorFactory.CreateThumbnailCoordinator();
        _inlineRename = dependencies.CoordinatorFactory.CreateInlineRenameCoordinator();
        _watcher.Changed += OnWatcherChanged;
        _clipboard.Changed += OnClipboardChanged;

        // PaneSelectionModel owns SelectedEntries and the per-entry IsSelected flags, and raises this
        // once per selection operation. Reacting to individual collection changes instead made every
        // range extension re-sync all entries and the native list control per added item.
        _selection.SelectionChanged += OnSelectionModelChanged;
        InitializeSearchLibrary();
    }

    private void OnRecycleBinChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _dispatcher.Post(() =>
        {
            if (!_disposed && IsRecycleBin)
                _refreshCoordinator.NotifyContentChanged(this);
        });
    }

    private void OnSelectionModelChanged(object? sender, EventArgs e)
    {
        _syncingSelectedEntry = true;
        try
        {
            SelectedEntry = _selection.SelectedEntry;
        }
        finally
        {
            _syncingSelectedEntry = false;
        }

        SelectedCount = _selection.SelectedCount;
        UpdateSelectionSummary();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyCommandsCanExecuteChanged();
    }

    public event EventHandler? Navigated;
    public event EventHandler? SortChanged;
    public event EventHandler? LayoutChanged;
    public event EventHandler<FileSystemEntry>? EntryActivated;
    public event EventHandler<string>? OpenInNewTabRequested;
    public event EventHandler<string>? OpenInOtherPaneRequested;
    public event EventHandler<string>? AnalyzeStorageRequested;
    public event EventHandler<IReadOnlyList<string>>? CopyToOtherPaneRequested;
    public event EventHandler<IReadOnlyList<string>>? MoveToOtherPaneRequested;
    public event EventHandler? SelectionChanged;

    /// <summary>
    /// Raised when the user starts acting on this pane through a surface that does not press inside its host
    /// (such as a keyboard-opened context menu), so the owning tab can make it the active pane.
    /// </summary>
    public event EventHandler? ActivationRequested;

    public void RequestActivation() => ActivationRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Raised after a file operation changed the pane's directory contents, so the owning tab can
    /// refresh a sibling pane showing the same folder (its own watcher lags behind the debounce).
    /// </summary>
    public event EventHandler? DirectoryContentsChanged;

    /// <summary>Native drag-out to external targets; injected via <see cref="PaneViewModelFactory"/>.</summary>
    public IExternalFileDragService? ExternalFileDragService => _externalFileDragService;

    /// <summary>Builds the Avalonia drag payload; injected via <see cref="PaneViewModelFactory"/>.</summary>
    public IExternalFileDragPayloadBuilder? DragPayloadBuilder => _dragPayloadBuilder;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyToOtherPaneCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveToOtherPaneCommand))]
    private bool _isDualPane;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailsView))]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    [NotifyPropertyChangedFor(nameof(IsMillerView))]
    [NotifyPropertyChangedFor(nameof(IsArchive))]
    [NotifyPropertyChangedFor(nameof(ArchiveBannerTitle))]
    [NotifyPropertyChangedFor(nameof(ArchiveBannerSummary))]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHome))]
    [NotifyPropertyChangedFor(nameof(IsFileSystem))]
    [NotifyPropertyChangedFor(nameof(IsPathMode))]
    private PaneLocationKind _locationKind = PaneLocationKind.FileSystem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPathMode))]
    [NotifyPropertyChangedFor(nameof(IsFilterMode))]
    [NotifyPropertyChangedFor(nameof(IsSearchMode))]
    [NotifyPropertyChangedFor(nameof(CanMoveToNewFolder))]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveToNewFolderCommand))]
    [NotifyPropertyChangedFor(nameof(IsHomeMode))]
    [NotifyPropertyChangedFor(nameof(IsQueryMode))]
    [NotifyPropertyChangedFor(nameof(IsFilterActive))]
    [NotifyPropertyChangedFor(nameof(OmnibarQueryPlaceholder))]
    private OmnibarMode _omnibarMode = OmnibarMode.Path;

    public bool IsPathMode => OmnibarMode == OmnibarMode.Path && (IsFileSystem || IsShellNamespace);
    public bool IsFilterMode => OmnibarMode == OmnibarMode.Filter;
    public bool IsSearchMode => OmnibarMode == OmnibarMode.Search;
    public bool IsQueryMode => OmnibarMode is OmnibarMode.Filter or OmnibarMode.Search;
    public bool IsHomeMode => OmnibarMode == OmnibarMode.Home || IsHome;

    public string OmnibarQueryPlaceholder => OmnibarMode switch
    {
        OmnibarMode.Filter => UiStrings.Get("FilterThisFolderGlobsOk"),
        OmnibarMode.Search => UiStrings.Get("SearchFilesAndContent"),
        _ => string.Empty
    };

    [ObservableProperty] private long _listingSizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailsView))]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    [NotifyPropertyChangedFor(nameof(IsMillerView))]
    private LayoutMode _viewMode = LayoutMode.Details;
    [ObservableProperty] private SortColumn _sortColumn = SortColumn.Name;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty]
    private DirectorySortMode _directorySort = DirectorySortMode.MixedWithFiles;
    [ObservableProperty] private int _itemCount;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isListingRefreshActive;
    [ObservableProperty] private string? _selectionSummary;
    [ObservableProperty] private PaneContentState _contentState = PaneContentState.Ready;
    [ObservableProperty] private bool _isShowingCachedListing;
    [ObservableProperty] private DateTimeOffset? _cachedListingCapturedAtUtc;
    [ObservableProperty] private string _cachedListingBannerTitle = UiStrings.NetworkOfflineCachedTitle;
    [ObservableProperty] private string _cachedListingTimestampText = string.Empty;
    [ObservableProperty] private string? _cachedListingError;
    [ObservableProperty] private string _contentTitle = string.Empty;
    [ObservableProperty] private string _contentDetail = string.Empty;
    [ObservableProperty] private bool _hasContentDetail;
    [ObservableProperty] private bool _showClearFilterAction;
    [ObservableProperty] private bool _showRetryAction;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isEditingPath;
    [ObservableProperty] private string _editablePath = string.Empty;
    [ObservableProperty] private EntryItemViewModel? _selectedEntry;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isSelectionActive = true;
    [ObservableProperty] private double _thumbnailSize = 72;
    [ObservableProperty] private bool _isRenaming;
    [ObservableProperty] private string _renameText = string.Empty;

    [ObservableProperty] private GitStatus _repositoryStatus = GitStatus.Empty;
    [ObservableProperty] private bool _isBranchFlyoutOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterActive))]
    private string _filterText = string.Empty;

    [ObservableProperty] private bool _showHiddenFiles;
    [ObservableProperty] private bool _showFileExtensions = true;

    /// <summary>True when Filter mode has a query (current-folder listing filter).</summary>
    public bool IsFilterActive => IsFilterMode && !string.IsNullOrWhiteSpace(FilterText);

    /// <summary>True when Search mode has a query (recursive results published into the pane).</summary>
    public bool IsSearchActive => IsSearchMode && !string.IsNullOrWhiteSpace(FilterText);

    public string ItemCountText => PanePresentation.ItemCountText(ItemCount);

    public bool IsContentPlaceholderVisible => ContentState != PaneContentState.Ready;

    public bool IsEmptyState => ContentState == PaneContentState.Empty;

    public bool IsNoMatchesState => ContentState == PaneContentState.NoMatches;

    public bool IsAccessDeniedState => ContentState == PaneContentState.AccessDenied;

    public bool IsUnavailableState => ContentState == PaneContentState.Unavailable;

    /// <summary>Esc can cancel a listing that has not raised the bar yet. Extract keeps the overlay.</summary>
    public bool CanStopLoading => IsListingRefreshActive && !_archiveOverlayHeld;

    public bool ShowStopLoading => IsLoading && CanStopLoading;

    partial void OnItemCountChanged(int value) => OnPropertyChanged(nameof(ItemCountText));

    partial void OnContentStateChanged(PaneContentState value)
    {
        OnPropertyChanged(nameof(IsContentPlaceholderVisible));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(IsNoMatchesState));
        OnPropertyChanged(nameof(IsAccessDeniedState));
        OnPropertyChanged(nameof(IsUnavailableState));
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowStopLoading));

    partial void OnIsListingRefreshActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStopLoading));
        OnPropertyChanged(nameof(ShowStopLoading));
    }

    partial void OnIsShowingCachedListingChanged(bool value)
    {
        OnPropertyChanged(nameof(HasSelectionForOps));
        OnPropertyChanged(nameof(CanCreateFolderHere));
        OnPropertyChanged(nameof(CanSelectAllHere));
        OnPropertyChanged(nameof(CanAcceptFileDrop));
        NotifyCommandsCanExecuteChanged();
    }

    public bool IsDetailsView => ViewMode == LayoutMode.Details;
    public bool IsListView => ViewMode == LayoutMode.List;
    public bool IsGridView => ViewMode == LayoutMode.Grid;
    public bool IsMillerView => ViewMode == LayoutMode.Miller;
    public bool IsArchive => ArchivePath.IsVirtual(CurrentPath);

    public string ArchiveBannerTitle
    {
        get
        {
            if (!IsArchive)
                return string.Empty;

            var depth = ArchivePath.GetNestingDepth(CurrentPath);
            return depth > 0
                ? UiStrings.Format("NestedArchiveDepth", depth, ArchiveBudgets.Default.MaxNestingDepth)
                : UiStrings.Get("BrowsingArchive");
        }
    }

    public string ArchiveBannerSummary
    {
        get
        {
            if (!IsArchive)
                return string.Empty;

            return SelectedEntries.Count > 0
                ? UiStrings.Format("ArchiveBannerSelected", SelectedEntries.Count)
                : UiStrings.Get("SelectFilesToExtractOrDragOut");
        }
    }

    private ArchiveOperationOptions CreateArchiveOperationOptions()
        => new(ArchiveBudgets.Default, PromptArchivePasswordAsync);

    private ArchiveSearchOptions CreateArchiveSearchOptions()
        => new(SearchContents: true, SearchNestedArchives: true, ArchiveBudgets.Default, PromptArchivePasswordAsync);

    private async ValueTask<string?> PromptArchivePasswordAsync(ArchivePasswordRequest request, CancellationToken token)
    {
        var message = request.IsRetry
            ? UiStrings.Format("IncorrectPasswordForArchive", request.ArchiveName)
            : UiStrings.Format("EnterPasswordToUnlockArchive", request.ArchiveName);
        return await _dialogs.PromptPasswordAsync(
            UiStrings.Get("PasswordRequired"),
            message,
            confirmLabel: UiStrings.Get("Unlock"),
            cancellationToken: token).ConfigureAwait(true);
    }
    public bool IsHome => LocationKind == PaneLocationKind.Home;
    public bool IsFileSystem => LocationKind == PaneLocationKind.FileSystem;
    public bool IsShellNamespace => LocationKind == PaneLocationKind.ShellNamespace;
    public bool IsRecycleBin => ShellPath.IsRecycleBin(CurrentPath);

    /// <summary>
    /// Filter and search need a flat in-memory listing. The Recycle Bin qualifies but stays a shell
    /// namespace so watchers, paste, and folder-pref writes remain off.
    /// </summary>
    private bool CanQueryListing => IsFileSystem || IsRecycleBin;

    /// <summary>
    /// Recursive search cannot walk a <c>shell:</c> path, so search there narrows the loaded listing instead.
    /// </summary>
    private bool UsesInListSearch => IsSearchMode && !IsFileSystem;

    private bool IsListingFiltered => IsFilterMode || UsesInListSearch;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand))]
    private bool _canGoBack;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoForwardCommand))]
    private bool _canGoForward;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoUpCommand))]
    private bool _canGoUp;

    /// <summary>
    /// Flat, filtered, sorted source of truth. File operations, selection, and the non-grid layouts
    /// always read this — never <see cref="GridItems"/>.
    /// </summary>
    public ObservableCollection<EntryItemViewModel> Entries { get; } = new ResettableObservableCollection<EntryItemViewModel>();

    /// <summary>
    /// Presentation projection consumed by Grid view only: the same
    /// <see cref="EntryItemViewModel"/> instances as <see cref="Entries"/>, interleaved with
    /// <see cref="GroupHeaderViewModel"/> bands when grouping is on. Left empty for other layouts so
    /// large listings do not pay for a mirror nobody renders.
    /// </summary>
    public ObservableCollection<object> GridItems { get; } = new ResettableObservableCollection<object>();

    public ObservableCollection<EntryItemViewModel> SelectedEntries => _selection.SelectedEntries;

    IReadOnlyList<EntryItemViewModel> IPaneInlineRenameHost.SelectedEntries => SelectedEntries;

    public ObservableCollection<string> Branches { get; } = new();

    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = new();

    partial void OnCurrentPathChanged(string value)
    {
        ClearRenameState();
        ClearMoveToNewFolder();
        _typeAhead.Reset();
        var isHomeRoute = string.Equals(value, PaneConstants.HomeRoute, StringComparison.Ordinal);
        LocationKind = isHomeRoute
            ? PaneLocationKind.Home
            : ShellPath.IsShellPath(value)
                ? PaneLocationKind.ShellNamespace
                : PaneLocationKind.FileSystem;

        CanGoUp = PaneNavigationController.CanNavigateUp(
            value,
            isHome: isHomeRoute,
            isShellNamespace: LocationKind == PaneLocationKind.ShellNamespace);

        // Drop stale listing state before chrome/filter work so ClearFilter cannot republish
        // the previous folder's entries under the new CurrentPath.
        ClearListingState();
        _listing.ClearEntryPool();
        _millerScope.Cancel();
        _thumbnails.UpdateVisibleViewport(this, []);

        if (!isHomeRoute && !_suppressFolderPrefPersist)
            ApplyFolderViewPreferences(value);

        RebuildBreadcrumbs(isHomeRoute ? string.Empty : value);
        EditablePath = isHomeRoute ? string.Empty : value;
        ClearFilter();
        RepositoryStatus = GitStatus.Empty;
        _gitSnapshot = GitStatusSnapshot.Empty;
        _refreshCoordinator.CancelGitRefresh();
        StartWatchingPath(isHomeRoute || IsArchive || ShellPath.IsShellPath(value) ? string.Empty : value);
        UpdateRecycleBinWatcher();
        RefreshPasteAvailability();
        NotifyCommandsCanExecuteChanged();

        if (isHomeRoute)
        {
            OmnibarMode = OmnibarMode.Home;
            StatusText = string.Empty;
            Navigated?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (OmnibarMode == OmnibarMode.Home)
            OmnibarMode = OmnibarMode.Path;

        FireAndForgetSafe.Run(RefreshAsync(showLoading: true), _logger);
    }

    private void ClearListingState()
    {
        _directoryEntries = Array.Empty<FileSystemEntry>();
        _allEntries = Array.Empty<FileSystemEntry>();
        Entries.Clear();
        GridItems.Clear();
        _gridPresenter.Reset();

        // Clear through the model so the range anchor is dropped too: it used to survive a folder
        // change, letting the first Shift+Click in the new listing extend from a stale origin.
        _selection.Clear();
        _refreshFaultMessage = null;
        _refreshFaultAccessDenied = false;
        IsShowingCachedListing = false;
        CachedListingCapturedAtUtc = null;
        CachedListingTimestampText = string.Empty;
        CachedListingError = null;
        _hasFreshListing = false;
        ItemCount = 0;
        TotalCount = 0;
        ListingSizeBytes = 0;
        UpdateContentPresentation();
    }

    private void UpdateRecycleBinWatcher()
    {
        var shouldWatch = IsRecycleBin;
        if (shouldWatch == _isRecycleBinWatcherSubscribed)
            return;

        if (shouldWatch)
        {
            _shellEnumerator.RecycleBinChanged += OnRecycleBinChanged;
            _shellEnumerator.StartRecycleBinWatcher();
            _isRecycleBinWatcherSubscribed = true;
        }
        else
        {
            _shellEnumerator.RecycleBinChanged -= OnRecycleBinChanged;
            _shellEnumerator.StopRecycleBinWatcher();
            _isRecycleBinWatcherSubscribed = false;
        }
    }

    partial void OnLocationKindChanged(PaneLocationKind value)
    {
        if (value == PaneLocationKind.Home)
            OmnibarMode = OmnibarMode.Home;
        else if (OmnibarMode == OmnibarMode.Home)
            OmnibarMode = OmnibarMode.Path;
    }

    public void NavigateToHome()
    {
        _networkNavigationScope.Cancel();
        if (IsHome)
            return;

        RecordNavigation(PaneConstants.HomeRoute);
    }

    partial void OnSortColumnChanged(SortColumn value)
    {
        ApplySortAndPublish();
        SortChanged?.Invoke(this, EventArgs.Empty);
        SchedulePersistFolderViewPreferences();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        ApplySortAndPublish();
        SortChanged?.Invoke(this, EventArgs.Empty);
        SchedulePersistFolderViewPreferences();
    }

    partial void OnDirectorySortChanged(DirectorySortMode value)
    {
        ApplySortAndPublish();
        SortChanged?.Invoke(this, EventArgs.Empty);
        SchedulePersistFolderViewPreferences();
    }

    [ObservableProperty] private GroupByMode _groupBy = GroupByMode.None;

    /// <summary>Grouping is a Grid-only feature; menus bind to this to stay hidden elsewhere.</summary>
    public bool IsGroupingActive => IsGridView && GroupBy != GroupByMode.None;

    partial void OnGroupByChanged(GroupByMode value)
    {
        NotifyGroupOptionProperties();

        // Bucket order is the primary sort key, so a mode change reorders the flat listing too.
        ApplySortAndPublish();
        SortChanged?.Invoke(this, EventArgs.Empty);
        SchedulePersistFolderViewPreferences();
    }

    [RelayCommand]
    private void ToggleGroupCollapsed(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return;

        if (!_collapsedGroupKeys.Remove(key))
            _collapsedGroupKeys.Add(key);

        RebuildGridItems();
        SchedulePersistFolderViewPreferences();
    }

    private void NotifyGroupOptionProperties()
        => OnPropertyChanged(nameof(IsGroupingActive));

    private void RebuildGridItems()
    {
        if (!IsGridView)
        {
            // Nothing renders GridItems outside Grid view; drop the references so they can be collected.
            if (GridItems.Count > 0)
                GridItems.Clear();
            return;
        }

        ObservableCollectionDiff.Apply(
            GridItems,
            _gridPresenter.Build(Entries, GroupBy, _groupingUtcNow, _collapsedGroupKeys));
    }

    partial void OnFilterTextChanged(string value)
    {
        UpdateParsedQuery(value);
        OnPropertyChanged(nameof(IsFilterActive));
        OnPropertyChanged(nameof(IsSearchActive));

        if (IsFilterMode)
        {
            _searchCoordinator.Cancel();
            _allEntries = _directoryEntries;
            ApplySortAndPublish();
            return;
        }

        if (IsSearchMode)
        {
            if (string.IsNullOrWhiteSpace(value) || UsesInListSearch)
            {
                CancelSearch();
                _allEntries = _directoryEntries;
                ApplySortAndPublish();
                return;
            }

            var options = DefaultSearchOptions with
            {
                IncludeHiddenAndSystem = ShowHiddenFiles,
                SearchFileContents = !IsIndexedScope,
                UseFilenameIndex = IsIndexedScope,
                MaxDepth = IsIndexedScope ? int.MaxValue : DefaultSearchOptions.MaxDepth,
                ExcludedDirectories = IsIndexedScope ? _searchCoordinator.Index?.Configuration.Exclusions ?? [] : []
            };
            _streamedSearchEntries.Clear();
            _searchMatchContexts.Clear();
            IsSearchStreaming = true;
            IsSearchCapped = false;
            SearchScannedCount = 0;
            SearchUnreadableCount = 0;

            _activeSearchGeneration = IsArchive
                ? _searchCoordinator.StartArchiveSearch(
                    _archive,
                    CurrentPath,
                    value,
                    CreateArchiveSearchOptions(),
                    onBatch: (generation, batch) => TryApplySearchBatch(generation, batch),
                    isAlive: () => !_disposed && IsSearchMode)
                : _searchCoordinator.StartStreamingSearchRoots(
                    _fileSystem,
                    GetEffectiveSearchRoots(),
                    value,
                    options,
                    onBatch: (generation, batch) => TryApplySearchBatch(generation, batch),
                    isAlive: () => !_disposed && IsSearchMode);
            OnPropertyChanged(nameof(HasSearchStatusBanner));
            OnPropertyChanged(nameof(SearchStatusBannerText));
            return;
        }

        CancelSearch();
    }

    private void CancelSearch()
    {
        _searchCoordinator.Cancel();
        ResetStreamingSearchState();
    }

    partial void OnThumbnailSizeChanged(double value)
    {
        var clamped = _thumbnails.ApplySizeChange(new PaneThumbnailSizeChange(
            value,
            IsGridView,
            () => RequestEntryVisuals(reloadExisting: true),
            () => LayoutChanged?.Invoke(this, EventArgs.Empty),
            SchedulePersistFolderViewPreferences));
        if (Math.Abs(clamped - value) > double.Epsilon)
            ThumbnailSize = clamped;
    }

    partial void OnViewModeChanged(LayoutMode value)
        => _thumbnails.ApplyViewModeChange(new PaneThumbnailViewModeChange(
            value == LayoutMode.Grid,
            () => RequestEntryVisuals(reloadExisting: true),
            RebuildGridItems,
            NotifyGroupOptionProperties,
            () => LayoutChanged?.Invoke(this, EventArgs.Empty),
            SchedulePersistFolderViewPreferences));

    private void ApplyFolderViewPreferences(string path)
    {
        if (ShellPath.IsShellPath(path) || ArchivePath.IsVirtual(path))
            return;

        _suppressFolderPrefPersist = true;
        try
        {
            if (_folderViewPrefs.TryGet(path, out var prefs))
            {
                ViewMode = prefs.ViewMode;
                SortColumn = prefs.SortColumn;
                SortDescending = prefs.SortDescending;
                DirectorySort = prefs.DirectorySort;
                ThumbnailSize = Math.Clamp(prefs.ThumbnailSize, MinThumbnailSize, MaxThumbnailSize);
                ApplyGroupingPreferences(prefs.GroupBy, prefs.CollapsedGroupKeys);
                return;
            }

            var settings = _settingsStore.Load();
            ViewMode = settings.DefaultViewMode;
            SortColumn = SortColumn.Name;
            SortDescending = false;
            DirectorySort = settings.DirectorySort;
            ThumbnailSize = Math.Clamp(settings.DefaultThumbnailSize, MinThumbnailSize, MaxThumbnailSize);
            ApplyGroupingPreferences(GroupByMode.None, null);
        }
        finally
        {
            _suppressFolderPrefPersist = false;
        }
    }

    private void ApplyGroupingPreferences(GroupByMode mode, IReadOnlyList<string>? collapsedKeys)
    {
        _collapsedGroupKeys.Clear();
        if (collapsedKeys is not null)
        {
            foreach (var key in collapsedKeys)
            {
                if (!string.IsNullOrEmpty(key))
                    _collapsedGroupKeys.Add(key);
            }
        }

        _gridPresenter.Reset();
        GroupBy = mode;

        // Assigning the same mode does not raise OnGroupByChanged, so mirror its notifications here.
        NotifyGroupOptionProperties();
    }

    private void SchedulePersistFolderViewPreferences()
    {
        if (_suppressFolderPrefPersist || _disposed || IsHome || IsShellNamespace || IsArchive)
            return;

        var path = CurrentPath;
        if (string.IsNullOrWhiteSpace(path))
            return;

        try { _folderPrefPersistCts?.Cancel(); } catch (ObjectDisposedException) { }
        _folderPrefPersistCts?.Dispose();
        var cts = new CancellationTokenSource();
        _folderPrefPersistCts = cts;
        FireAndForgetSafe.Run(PersistFolderViewPreferencesAsync(path, cts), _logger);
    }

    private async Task PersistFolderViewPreferencesAsync(string path, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(300, cts.Token).ConfigureAwait(true);
            if (_disposed || !ReferenceEquals(_folderPrefPersistCts, cts))
                return;
            if (!PathUtilities.PathsEqual(path, CurrentPath))
                return;

            _folderViewPrefs.Set(path, new FolderViewPreferences
            {
                ViewMode = ViewMode,
                SortColumn = SortColumn,
                SortDescending = SortDescending,
                DirectorySort = DirectorySort,
                ThumbnailSize = ThumbnailSize,
                GroupBy = GroupBy,
                CollapsedGroupKeys = [.. _collapsedGroupKeys]
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_folderPrefPersistCts, cts))
            {
                _folderPrefPersistCts = null;
                cts.Dispose();
            }
        }
    }

    partial void OnSelectedEntryChanged(EntryItemViewModel? value)
    {
        // Set from the selection model itself: nothing to reconcile.
        if (value is null || _syncingSelectedEntry)
            return;

        // An external assignment (single active item) must go through the model so the collection and
        // the per-entry flags stay consistent with it.
        if (SelectedEntries.Count <= 1
            && (SelectedEntries.Count == 0 || !ReferenceEquals(SelectedEntries[0], value)))
        {
            _selection.SelectSingle(value, Entries);
        }
    }

    private void OnWatcherChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        _dispatcher.Post(() =>
        {
            if (_disposed || string.IsNullOrEmpty(CurrentPath))
                return;

            _refreshCoordinator.NotifyContentChanged(this);
        });
    }

    public void UpdateSelection(IList<EntryItemViewModel> entries)
        => _selection.UpdateSelection(entries, Entries);

    /// <summary>
    /// Applies a selection change the list control already made (Shift+Down on the DataGrid reports a
    /// single added row). Keeps keyboard range extension independent of how much is already selected.
    /// </summary>
    public void ApplyNativeSelectionDelta(
        IReadOnlyList<EntryItemViewModel> added,
        IReadOnlyList<EntryItemViewModel> removed)
        => _selection.ApplyNativeDelta(added, removed, Entries);

    /// <summary>
    /// Raised when the pane wants the view to scroll an entry into view (type-ahead match, focus
    /// restored after navigation). The view owns scrolling; the pane only names the target.
    /// </summary>
    public event EventHandler<EntryItemViewModel>? BringEntryIntoViewRequested;

    private void RequestBringIntoView(EntryItemViewModel entry)
        => BringEntryIntoViewRequested?.Invoke(this, entry);

    public void SelectEntry(EntryItemViewModel entry, KeyModifiers modifiers)
    {
        if (modifiers.HasFlag(PlatformGestures.PrimaryModifier))
            _selection.Toggle(entry, Entries);
        else if (modifiers.HasFlag(KeyModifiers.Shift) && SelectedEntry is not null)
            _selection.SelectRange(entry, Entries);
        else
            _selection.SelectSingle(entry, Entries);
    }

    public void SelectGridNavigationTarget(EntryItemViewModel entry, KeyModifiers modifiers)
        => SelectEntry(entry, modifiers);

    public void SelectByBounds(IReadOnlyList<EntryItemViewModel> hits, bool additive)
        => _selection.SelectByBounds(hits, Entries, additive);

    /// <summary>
    /// Type-to-select over the current listing. Returns the entry that became selected, or null when
    /// the input was not searchable or nothing matched (the selection is then left untouched).
    /// </summary>
    public EntryItemViewModel? TypeAheadSelect(string? text)
    {
        // Miller view owns its own per-column lists, and Home is not a listing at all.
        if (IsHome || IsMillerView || Entries.Count == 0)
            return null;

        var currentIndex = SelectedEntry is null ? -1 : IndexOfEntry(SelectedEntry);
        var index = _typeAhead.Resolve(text, Entries, currentIndex, DateTime.UtcNow);
        if (index < 0)
            return null;

        var target = Entries[index];
        _selection.SelectSingle(target, Entries);
        RequestBringIntoView(target);
        return target;
    }

    private int IndexOfEntry(EntryItemViewModel entry)
    {
        for (var i = 0; i < Entries.Count; i++)
        {
            if (ReferenceEquals(Entries[i], entry))
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Reconciles <see cref="EntryItemViewModel.IsSelected"/> across the whole listing. Only needed
    /// after a publish (pooled entries can carry stale flags); ordinary selection changes are applied
    /// per entry by <see cref="PaneSelectionModel"/>. Cut state is deliberately not touched here — it
    /// is refreshed on clipboard changes and once per publish.
    /// </summary>
    private void SyncEntrySelectionFlags()
    {
        var selected = new HashSet<EntryItemViewModel>(SelectedEntries);
        foreach (var entry in Entries)
        {
            var isSelected = selected.Contains(entry);
            if (entry.IsSelected != isSelected)
                entry.IsSelected = isSelected;
        }
    }

    public void RefreshCutState()
    {
        foreach (var entry in Entries)
            RefreshCutState(entry);
    }

    private void RefreshCutState(EntryItemViewModel entry)
    {
        var isCut = ClipboardCutState.IsPathCut(_clipboard, entry.FullPath);
        if (entry.IsCut != isCut)
            entry.IsCut = isCut;
    }

    public void SelectAll()
        => _selection.SelectAll(Entries);

    public void ClearSelection()
    {
        // Without a cursor there is nothing for the buffer to continue from.
        _typeAhead.Reset();
        _selection.Clear();
    }

    public void InvertSelection()
        => _selection.Invert(Entries);

    public bool HasSelectionForOps => CanModifySelection();

    public bool HasSelectionForDelete => CanDelete();

    public bool HasSelectionForDeletePerm => CanDeletePermanently();

    public bool HasSingleSelectionForOps => CanRename();

    public bool CanPasteHere => CanPaste();

    public bool CanCreateFolderHere => CanModifyHere() && !string.IsNullOrEmpty(CurrentPath);

    public bool CanSelectAllHere => CanModifyHere() && Entries.Count > 0;

    public Guid PaneId { get; } = Guid.NewGuid();

    private HashSet<string>? _pendingSelectionRestore;
    private string? _pendingSelectedEntryPath;
    private double? _pendingScrollRestore;
    private bool _isWatcherActive;
    private string[] _suspendedSelectedPaths = [];
    private string? _suspendedSelectedEntryPath;
    private string _cachedSummaryStatus = string.Empty;
    private string _cachedSampleEntries = string.Empty;

    [ObservableProperty]
    private bool _isSuspended;

    public double SavedScrollOffset { get; set; }

    public event EventHandler<double>? ScrollRestoreRequested;

    public bool IsWatcherActive => _isWatcherActive;

    public int RetainedVisualCount => Entries.Count(entry => entry.EntryImage is not null);

    public int RetainedEntryCount => Entries.Count;

    public bool HasActiveEdits => IsRenaming || MoveFolderEditor is not null;

    public bool HasActiveWork => IsLoading || IsSearchActive;

    public string PreviewStatusSummary => !string.IsNullOrEmpty(StatusText)
        ? StatusText
        : !string.IsNullOrEmpty(_cachedSummaryStatus)
            ? _cachedSummaryStatus
            : IsHome ? UiStrings.Get("Home") : string.Empty;

    public string PreviewSampleEntries
    {
        get
        {
            if (Entries.Count > 0)
                return string.Join(" · ", Entries.Take(3).Select(e => e.Name));
            return _cachedSampleEntries;
        }
    }

    public int PreviewSelectionCount => SelectedEntries.Count > 0
        ? SelectedEntries.Count
        : _suspendedSelectedPaths.Length;

    /// <summary>
    /// Releases expensive idle resources (cached bitmaps, directory entries, grid items and filesystem
    /// watchers) while retaining lightweight metadata, selection and scroll offset for reactivation.
    /// </summary>
    public void SuspendInactiveResources()
    {
        if (_disposed || IsSuspended || IsHome || HasActiveEdits || HasActiveWork)
            return;

        _suspendedSelectedPaths = SelectedEntries.Select(e => e.FullPath).ToArray();
        _suspendedSelectedEntryPath = SelectedEntry?.FullPath ?? _suspendedSelectedPaths.FirstOrDefault();
        _cachedSummaryStatus = StatusText;
        _cachedSampleEntries = Entries.Count > 0
            ? string.Join(" · ", Entries.Take(3).Select(e => e.Name))
            : _cachedSampleEntries;

        StopWatching();
        _refreshCoordinator.CancelGitRefresh();
        _thumbnails.ReleaseVisuals(this);

        _selection.ReplaceSelection(Array.Empty<EntryItemViewModel>(), Array.Empty<EntryItemViewModel>(), preferredSingle: null);
        Entries.Clear();
        GridItems.Clear();
        _directoryEntries = [];
        _allEntries = [];
        IsSuspended = true;
    }

    /// <summary>
    /// Restores watcher ownership, refreshes the current directory to capture any external changes
    /// that happened while suspended, and restores the prior selection and scroll position.
    /// </summary>
    public async Task ReactivateAfterSuspensionAsync()
    {
        if (_disposed || !IsSuspended)
            return;

        IsSuspended = false;

        if (_suspendedSelectedPaths.Length > 0)
        {
            _pendingSelectionRestore = new HashSet<string>(_suspendedSelectedPaths, PathUtilities.PathComparer);
            _pendingSelectedEntryPath = _suspendedSelectedEntryPath;
            _suspendedSelectedPaths = [];
            _suspendedSelectedEntryPath = null;
        }

        if (SavedScrollOffset > 0)
            _pendingScrollRestore = SavedScrollOffset;

        if (!IsHome && !string.IsNullOrEmpty(CurrentPath) && !IsArchive && !IsShellNamespace)
            StartWatchingPath(CurrentPath);

        if (!IsHome && !string.IsNullOrEmpty(CurrentPath))
            await RefreshAsync(showLoading: false).ConfigureAwait(true);
    }

    private void StartWatchingPath(string path)
    {
        _watcher.Watch(path);
        _isWatcherActive = !string.IsNullOrEmpty(path);
    }

    private void StopWatching()
    {
        _watcher.Stop();
        _isWatcherActive = false;
    }

    public bool CanAcceptFileDrop => CanModifyHere() && !string.IsNullOrEmpty(CurrentPath);

    public void RestoreNavigationSnapshot(string path, IReadOnlyList<string> selectedPaths)
    {
        var isTargetHome = string.IsNullOrWhiteSpace(path)
            || string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal);

        if (isTargetHome)
        {
            _pendingSelectionRestore = null;
            _pendingSelectedEntryPath = null;
            if (!IsHome)
                NavigateToHome();
            return;
        }

        var desired = selectedPaths.Count > 0
            ? new HashSet<string>(selectedPaths, PathUtilities.PathComparer)
            : null;
        var preferred = selectedPaths.Count > 0 ? selectedPaths[0] : null;

        if (!IsHome && PathUtilities.PathsEqual(CurrentPath, path))
        {
            _pendingSelectionRestore = null;
            _pendingSelectedEntryPath = null;
            RestoreSelection(Entries, desired, preferred);
            UpdateSelectionSummary();
            return;
        }

        _pendingSelectionRestore = desired;
        _pendingSelectedEntryPath = preferred;
        NavigateTo(path);
    }

    public void NavigateTo(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        _networkNavigationScope.Cancel();
        if (PathUtilities.Classify(path) == PathKind.Remote)
        {
            FireAndForgetSafe.Run(ConnectAndNavigateAsync(path, _networkNavigationScope.Renew()), _logger);
            return;
        }

        var resolved = _navigation.ResolveDestination(path, CurrentPath);
        if (PathUtilities.PathsEqual(resolved, CurrentPath))
            return;

        RecordNavigation(resolved);
    }

    private async Task ConnectAndNavigateAsync(string path, CancellationToken token)
    {
        try
        {
            var connected = _networkConnections is null ? null
                : await _networkConnections.ResolveConnectedPathAsync(path, token).ConfigureAwait(true);
            if (_disposed || token.IsCancellationRequested)
                return;
            if (string.IsNullOrEmpty(connected))
            {
                ShowUnavailablePath(UiStrings.NetworkConnectionFailed);
                return;
            }
            var resolved = _navigation.ResolveDestination(connected, CurrentPath);
            if (!PathUtilities.PathsEqual(resolved, CurrentPath))
                RecordNavigation(resolved);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not connect to the requested network location");
            if (!_disposed && !token.IsCancellationRequested)
                ShowUnavailablePath(UiStrings.NetworkConnectionFailed);
        }
    }

    private void RecordNavigation(string resolved)
    {
        var origin = CurrentPath;
        PrepareNavigation(PaneNavigationKind.Forward, origin, resolved);

        var transition = _navigation.RecordForward(origin, resolved);
        CurrentPath = transition.Path;
        CanGoBack = transition.CanGoBack;
        CanGoForward = transition.CanGoForward;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        _networkNavigationScope.Cancel();
        var origin = CurrentPath;
        var transition = _navigation.GoBack(origin);
        if (transition is null)
            return;

        PrepareNavigation(PaneNavigationKind.History, origin, transition.Value.Path);
        CurrentPath = transition.Value.Path;
        CanGoBack = transition.Value.CanGoBack;
        CanGoForward = transition.Value.CanGoForward;
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward()
    {
        _networkNavigationScope.Cancel();
        var origin = CurrentPath;
        var transition = _navigation.GoForward(origin);
        if (transition is null)
            return;

        PrepareNavigation(PaneNavigationKind.History, origin, transition.Value.Path);
        CurrentPath = transition.Value.Path;
        CanGoBack = transition.Value.CanGoBack;
        CanGoForward = transition.Value.CanGoForward;
    }

    /// <summary>
    /// Captures where the user was before leaving <paramref name="origin"/> and decides what to focus
    /// on arrival. Must run before <see cref="CurrentPath"/> is assigned: that setter drops the listing.
    /// </summary>
    private void PrepareNavigation(PaneNavigationKind kind, string origin, string destination)
    {
        if (!IsHome && !string.IsNullOrEmpty(origin))
        {
            _navigation.RememberFocus(
                origin,
                SelectedEntry?.FullPath ?? SelectedEntries.FirstOrDefault()?.FullPath);
        }

        _pendingFocusPath = _navigation.ResolveFocusOnEnter(kind, origin, destination);
    }

    /// <summary>
    /// Selects the entry this navigation asked to focus, once, on the first publish that actually has a
    /// listing. Skipped when something is already selected so a watcher refresh, sort, filter or F5
    /// cannot move the user's selection.
    /// </summary>
    private void ApplyPendingFocus(IReadOnlyList<EntryItemViewModel> entries)
    {
        if (_pendingFocusPath is not { } focusPath)
            return;

        // An empty publish happens on the way into a folder (state cleared before the listing arrives);
        // keep the request pending for the real one.
        if (entries.Count == 0)
            return;

        _pendingFocusPath = null;
        if (SelectedEntries.Count > 0)
            return;

        foreach (var entry in entries)
        {
            if (!PathUtilities.PathsEqual(entry.FullPath, focusPath))
                continue;

            _selection.SelectSingle(entry, Entries);
            RequestBringIntoView(entry);
            return;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        if (IsHome || !CanGoUp)
            return;

        if (IsShellNamespace)
        {
            NavigateToHome();
            return;
        }

        NavigateTo("..");
    }

    [RelayCommand]
    private Task Refresh() => RefreshAsync(showLoading: true);

    [RelayCommand]
    private void StopLoading()
    {
        // Extract and compress own IsLoading. Stop only cancels a directory listing.
        if (_archiveOverlayHeld)
            return;

        _refreshCoordinator.CancelRefresh();
        IsLoading = false;
    }

    public Task RefreshAsync() => RefreshAsync(showLoading: true);

    public Task RefreshAsync(bool showLoading)
        => _refreshCoordinator.RefreshAsync(this, showLoading);

    public void RefreshFolderColorBindings()
    {
        foreach (var item in Entries)
        {
            if (item.IsDirectory)
                item.NotifyFolderColorChanged();
        }
    }

    private void ApplySortAndPublish()
        => ((IPaneRefreshHost)this).ApplySortAndPublish(new ListingPublishRequest
        {
            AllEntries = _allEntries,
            GitSnapshot = _gitSnapshot,
            ShowHiddenFiles = ShowHiddenFiles,
            ShowFileExtensions = ShowFileExtensions,
            IsFilterVisible = IsListingFiltered,
            FilterText = FilterText,
            SortColumn = SortColumn,
            SortDescending = SortDescending,
            DirectorySort = DirectorySort,
            GroupBy = GroupBy,
            GroupingUtcNow = DateTime.UtcNow
        });

    ListingPublishResult IPaneRefreshHost.ApplySortAndPublish(ListingPublishRequest request)
    {
        // Always replace the directory cache (including empty listings) so a failed/empty
        // refresh cannot leave a previous folder's entries to be republished later.
        // Search overlays must not clobber the underlying directory listing.
        if (!IsSearchActive || UsesInListSearch)
        {
            _directoryEntries = request.AllEntries;
            if (!IsFilterActive)
                _allEntries = request.AllEntries;
        }

        // Capture selection by stable path so it survives sort/filter/refresh within the same folder.
        HashSet<string>? previouslySelected = SelectedEntries.Count > 0
            ? new HashSet<string>(SelectedEntries.Select(e => e.FullPath), PathUtilities.PathComparer)
            : null;
        var previousSelectedEntryPath = SelectedEntry?.FullPath;

        var result = _listing.ApplySortAndPublish(request);

        if (result.Entries.Count > 0 && _pendingSelectionRestore is { } pendingRestore)
        {
            previouslySelected = pendingRestore;
            previousSelectedEntryPath = _pendingSelectedEntryPath;
            _pendingSelectionRestore = null;
            _pendingSelectedEntryPath = null;
            _pendingFocusPath = null;
        }

        _groupingUtcNow = request.GroupingUtcNow;
        TotalCount = result.TotalCount;
        ListingSizeBytes = result.ListingSizeBytes;
        ClearRenameStateIfTargetGone(result.Entries);
        SyncEntriesCollection(result.Entries);
        ApplySearchContextsToEntries(result.Entries);
        RebuildGridItems();
        RefreshCutState();
        ItemCount = result.ItemCount;
        RestoreSelection(result.Entries, previouslySelected, previousSelectedEntryPath);
        ApplyPendingFocus(result.Entries);
        if (result.Entries.Count > 0 && _pendingScrollRestore is { } scrollOffset)
        {
            _pendingScrollRestore = null;
            ScrollRestoreRequested?.Invoke(this, scrollOffset);
        }
        UpdateStatusText();
        _hasFreshListing = _refreshFaultMessage is null;
        UpdateSelectionSummary();
        UpdateContentPresentation();
        _thumbnails.RequestEntryVisuals(this, result.VisualTargets);
        return result;
    }

    private void UpdateSelectionSummary()
    {
        OnPropertyChanged(nameof(CanOpenContainingFolder));
        if (SelectedEntries.Count == 0)
        {
            SelectionSummary = null;
            return;
        }

        var parts = new SelectionSizePart[SelectedEntries.Count];
        for (var i = 0; i < SelectedEntries.Count; i++)
        {
            var entry = SelectedEntries[i];
            parts[i] = new SelectionSizePart(entry.IsDirectory, entry.SizeBytes);
        }

        SelectionSummary = PanePresentation.SelectionSummary(parts);
    }

    private void UpdateContentPresentation()
    {
        var state = PanePresentation.ResolveContentState(
            IsHome,
            _hasFreshListing,
            _refreshFaultMessage is not null,
            _refreshFaultAccessDenied,
            ItemCount,
            IsFilterActive || IsSearchActive);
        var copy = PanePresentation.DescribeContent(
            state,
            FilterText,
            _refreshFaultMessage,
            isNetworkLocationWithoutCache: !IsShowingCachedListing && NetworkPath.IsNetworkLocation(CurrentPath));
        ContentState = state;
        ContentTitle = copy.Title;
        ContentDetail = copy.Detail ?? string.Empty;
        HasContentDetail = copy.Detail is not null;
        ShowClearFilterAction = copy.ShowClearFilter;
        ShowRetryAction = copy.ShowRetry;
    }

    private void RestoreSelection(
        IReadOnlyList<EntryItemViewModel> entries,
        HashSet<string>? selectedPaths,
        string? selectedEntryPath)
    {
        if (selectedPaths is null || selectedPaths.Count == 0)
        {
            _selection.ReplaceSelection(Array.Empty<EntryItemViewModel>(), entries, preferredSingle: null);

            // A publish can hand us pooled entries that were selected before the listing changed, so
            // one flag sweep is still needed here — unlike ordinary selection changes, which the
            // selection model applies per entry.
            SyncEntrySelectionFlags();
            return;
        }

        var restored = new List<EntryItemViewModel>();
        EntryItemViewModel? single = null;
        foreach (var entry in entries)
        {
            if (!selectedPaths.Contains(entry.FullPath))
                continue;

            restored.Add(entry);
            if (selectedEntryPath is not null
                && PathUtilities.PathsEqual(entry.FullPath, selectedEntryPath))
            {
                single = entry;
            }
        }

        _selection.ReplaceSelection(restored, entries, single);
        SyncEntrySelectionFlags();
    }

    private void SyncEntriesCollection(IReadOnlyList<EntryItemViewModel> nextEntries)
        => ObservableCollectionDiff.Apply(Entries, nextEntries);

    private void RequestEntryVisuals(
        IReadOnlyList<EntryItemViewModel>? targets = null,
        bool reloadExisting = false)
        => _thumbnails.RequestEntryVisuals(this, targets, reloadExisting);

    internal void UpdateVisibleViewport(IReadOnlyList<EntryItemViewModel> visibleEntries)
        => _dispatcher.Post(() => _thumbnails.UpdateVisibleViewport(this, visibleEntries));

    private void UpdateStatusText()
    {
        if (IsSearchActive && _searchCoordinator.ResultsCapped)
        {
            StatusText = UiStrings.Format("ShowingFirstMatches", DefaultSearchOptions.MaxResults);
            return;
        }

        if (IsFilterActive)
        {
            StatusText = UiStrings.Format("FilteredOf", ItemCount, TotalCount);
            return;
        }

        if (IsSearchActive)
        {
            StatusText = ItemCount == 1 ? UiStrings.Get("1SearchResult") : UiStrings.Format("SearchResults", ItemCount);
            return;
        }

        var size = FileSizeFormatter.FormatBinary(ListingSizeBytes);
        StatusText = UiStrings.Format(ItemCount == 1 ? "ItemsOne" : "ItemsOther", ItemCount, size);
    }

    public void ActivateSelected()
    {
        if (SelectedEntry is { } item)
            ActivateEntry(item);
    }

    public void ActivateEntry(EntryItemViewModel item) => ActivateEntry(item.Entry);

    public void ActivateEntry(FileSystemEntry entry)
    {
        if (entry.IsDirectory && !_fileSystem.IsApplicationBundle(entry.FullPath))
        {
            NavigateTo(entry.FullPath);
            return;
        }

        if (!IsShowingCachedListing
            && ((ArchivePath.IsVirtual(entry.FullPath) && ArchivePath.HasArchiveExtension(entry.Name))
                || _archive.IsArchiveFile(entry.FullPath)))
        {
            NavigateTo(ArchivePath.IsVirtual(entry.FullPath) ? ArchivePath.Mount(entry.FullPath) : entry.FullPath);
            return;
        }

        if (IsShowingCachedListing)
            return;

        EntryActivated?.Invoke(this, entry);
    }

    public async Task<IReadOnlyList<EntryItemViewModel>> EnumerateMillerChildrenAsync(string path)
    {
        var token = _millerScope.Renew();
        IReadOnlyList<FileSystemEntry> entries;
        try
        {
            if (ArchivePath.IsVirtual(path))
                entries = await _archive.EnumerateAsync(path, token).ConfigureAwait(true);
            else
                entries = (await _fileSystem.GetDirectoryContentsAsync(path, token).ConfigureAwait(true)).Entries;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Miller column listing failed for '{Path}'", path);
            entries = Array.Empty<FileSystemEntry>();
        }

        var buffer = new List<FileSystemEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (!ShowHiddenFiles && entry.IsHidden)
                continue;

            buffer.Add(entry);
        }

        buffer.Sort(FileSystemEntryComparer.For(SortColumn, SortDescending, DirectorySort));
        return buffer.ConvertAll(entry => new EntryItemViewModel(entry, ShowFileExtensions));
    }

    public void ApplyViewSettings(bool showHiddenFiles, bool showFileExtensions, DirectorySortMode directorySort)
    {
        var hiddenChanged = ShowHiddenFiles != showHiddenFiles;
        var extensionsChanged = ShowFileExtensions != showFileExtensions;
        var directorySortChanged = DirectorySort != directorySort;
        ShowHiddenFiles = showHiddenFiles;
        ShowFileExtensions = showFileExtensions;

        // Assigning DirectorySort raises OnDirectorySortChanged, which republishes on its own,
        // so only publish explicitly for the other changes.
        if (directorySortChanged)
            DirectorySort = directorySort;
        else if (hiddenChanged)
            ApplySortAndPublish();
        else if (extensionsChanged)
            RefreshDisplayNames();
    }

    public void RefreshListingPresentation() => ApplySortAndPublish();

    private void RefreshDisplayNames()
    {
        foreach (var entry in Entries)
            entry.SetShowFileExtensions(ShowFileExtensions);
    }

    public async Task<IReadOnlyList<string>> ResolvePhysicalPathsAsync(IReadOnlyList<string> paths)
    {
        var result = new List<string>(paths.Count);
        var options = CreateArchiveOperationOptions();
        foreach (var path in paths)
        {
            if (ArchivePath.IsVirtual(path))
            {
                try
                {
                    var extracted = await _archive.ExtractEntryAsync(path, options).ConfigureAwait(true);
                    if (!string.IsNullOrEmpty(extracted))
                        result.Add(extracted);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is ArchiveBudgetExceededException or ArchivePasswordRequiredException)
                {
                    _reporter.Fail(ex.Message);
                    break;
                }
            }
            else if (File.Exists(path) || Directory.Exists(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    internal string ExpandPathVariables(string path) => _fileSystem.ExpandPathVariables(path);

    internal bool DirectoryExists(string path) => _fileSystem.DirectoryExists(path);

    internal int ListingRevision { get; private set; }

    internal FileSystemEntry[] CaptureEntrySnapshot()
        => Entries.Select(e => e.Entry).ToArray();

    internal void ApplyComparisonStatuses(IReadOnlyDictionary<string, FolderComparisonStatus> statuses)
    {
        foreach (var entry in Entries)
        {
            entry.ComparisonStatus = statuses.TryGetValue(entry.FullPath, out var status)
                ? status
                : FolderComparisonStatus.None;
        }
    }

    internal void ClearComparisonStatuses()
    {
        foreach (var entry in Entries)
            entry.ComparisonStatus = FolderComparisonStatus.None;
    }

    internal int SelectComparisonDifferences()
    {
        var differences = Entries.Where(e => FolderMetadataComparer.IsDifference(e.ComparisonStatus)).ToList();
        UpdateSelection(differences);
        return differences.Count;
    }

    public void CommitEditablePath()
    {
        IsEditingPath = false;
        if (string.IsNullOrWhiteSpace(EditablePath))
            return;

        var target = ExpandPathVariables(EditablePath.Trim());
        if (string.IsNullOrWhiteSpace(target))
            return;

        // Make manual UNC entry first-class: canonicalize \\server, //server/share, trailing slashes,
        // and duplicated separators so typed/pasted network paths navigate predictably even when
        // discovery is unavailable.
        if (NetworkPath.IsUnc(target))
            target = NetworkPath.Normalize(target);

        // A local path that is not a folder stays on the current location and uses the unavailable
        // state. An empty listing would look like a real folder. UNC, shell, and archive paths keep
        // their existing navigation.
        if (!ShellPath.IsShellPath(target)
            && !ArchivePath.IsVirtual(target)
            && !NetworkPath.IsUnc(target)
            && PathUtilities.Classify(target) != PathKind.Remote)
        {
            try
            {
                var localTarget = target;
                if (!Path.IsPathRooted(localTarget))
                {
                    if (IsHome
                        || string.IsNullOrEmpty(CurrentPath)
                        || CurrentPath == PaneConstants.HomeRoute)
                    {
                        ShowUnavailablePath(UiStrings.FolderNotFound);
                        return;
                    }

                    localTarget = Path.Combine(CurrentPath, localTarget);
                }

                var resolved = _fileSystem.ResolvePath(localTarget);
                if (!_archive.IsArchiveFile(resolved) && !_fileSystem.DirectoryExists(resolved))
                {
                    var message = _fileSystem.FileExists(resolved)
                        ? UiStrings.PathIsNotADirectory
                        : UiStrings.FolderNotFound;
                    ShowUnavailablePath(message);
                    return;
                }
            }
            catch
            {
                ShowUnavailablePath(UiStrings.FolderNotFound);
                return;
            }
        }

        NavigateTo(target);
    }

    private void ShowUnavailablePath(string message)
    {
        _refreshFaultMessage = message;
        _refreshFaultAccessDenied = false;
        UpdateContentPresentation();
        StatusText = message;
    }

    public void CancelEditablePath()
    {
        IsEditingPath = false;
        EditablePath = CurrentPath;
    }

    public void BeginEditPath()
    {
        EditablePath = CurrentPath;
        IsEditingPath = true;
    }

    [RelayCommand]
    private void ToggleFilter() => EnterFilterMode();

    [RelayCommand]
    public void EnterFilterMode()
    {
        if (!CanQueryListing)
            return;

        // The listing the buffer was matched against is about to change.
        _typeAhead.Reset();
        CancelSearch();
        SearchScope = SearchScopeKind.CurrentFolder;
        OmnibarMode = OmnibarMode.Filter;
        _allEntries = _directoryEntries;
        ApplySortAndPublish();
    }

    [RelayCommand]
    public void EnterSearchMode()
    {
        if (!CanQueryListing)
            return;

        _typeAhead.Reset();
        if (SearchScope == SearchScopeKind.CurrentFolder)
            SearchScope = SearchScopeKind.Subfolders;
        OmnibarMode = OmnibarMode.Search;
        if (!string.IsNullOrWhiteSpace(FilterText))
            OnFilterTextChanged(FilterText);
    }

    [RelayCommand]
    public void ExitSearchMode() => ClearFilter();

    [RelayCommand]
    private void ClearActiveFilter() => ClearFilter();

    public void ClearFilter()
    {
        _typeAhead.Reset();
        CancelSearch();
        var hadQuery = !string.IsNullOrWhiteSpace(FilterText);
        var wasFilterOrSearch = OmnibarMode is OmnibarMode.Filter or OmnibarMode.Search;

        if (FilterText.Length != 0)
            FilterText = string.Empty;

        OmnibarMode = IsHome ? OmnibarMode.Home : OmnibarMode.Path;
        _allEntries = _directoryEntries;

        if (hadQuery || wasFilterOrSearch)
            ApplySortAndPublish();
    }

    [RelayCommand]
    public void SetViewMode(LayoutMode mode) => ViewMode = mode;

    [RelayCommand]
    private void CycleViewMode()
        => ViewMode = ViewMode switch
        {
            LayoutMode.Details => LayoutMode.List,
            LayoutMode.List => LayoutMode.Grid,
            LayoutMode.Grid => LayoutMode.Miller,
            _ => LayoutMode.Details
        };

    public void AdjustThumbnailSize(double delta)
        => ThumbnailSize = Math.Clamp(ThumbnailSize + delta, MinThumbnailSize, MaxThumbnailSize);

    private void OnClipboardChanged(object? sender, EventArgs e)
    {
        RefreshCutState();
        RefreshPasteAvailability();
    }

    public void RefreshPasteAvailability()
        => FireAndForgetSafe.Run(RefreshPasteAvailabilityAsync(), _logger);

    public async Task RefreshPasteAvailabilityAsync()
    {
        var hasPayload = await _fileOperations.HasPastePayloadAsync().ConfigureAwait(true);
        if (_disposed || _hasPastePayload == hasPayload)
            return;

        _hasPastePayload = hasPayload;
        PasteCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanModifySelection))]
    private void Cut()
    {
        if (SelectedEntries.Count == 0)
            return;

        var paths = SelectedEntries.Select(e => e.FullPath).ToList();
        _clipboard.SetCut(paths, CurrentPath);
        FireAndForgetSafe.Run(_fileOperations.PublishToOsClipboardAsync(paths, ClipboardOperation.Cut), _logger);
        RefreshCutState();
        NotifyCommandsCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanModifySelection))]
    private void Copy()
    {
        if (SelectedEntries.Count == 0)
            return;

        var paths = SelectedEntries.Select(e => e.FullPath).ToList();
        _clipboard.SetCopy(paths, CurrentPath);
        FireAndForgetSafe.Run(_fileOperations.PublishToOsClipboardAsync(paths, ClipboardOperation.Copy), _logger);
        PasteCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    private Task Paste()
        => !CanCreateFolderHere || IsRenaming ? Task.CompletedTask : _fileOperations.PasteAsync(
            CurrentPath,
            () => RefreshAsync(showLoading: false),
            t => StatusText = t,
            RenameCreatedItem);

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task Delete()
    {
        if (SelectedEntries.Count == 0)
            return Task.CompletedTask;

        // Items already in the bin can only be destroyed. Sending a $R item through the recycle path
        // again makes the shell fail the whole batch with E_UNEXPECTED ("Catastrophic failure") the
        // moment one of them needs elevation, so Delete here means Explorer's permanent delete.
        if (IsRecycleBin)
            return DeletePermanently();

        return _fileOperations.DeleteAsync(
            SelectedEntries.Select(e => e.FullPath).ToList(),
            permanently: false,
            () => RefreshAsync(showLoading: false),
            t => StatusText = t);
    }

    [RelayCommand(CanExecute = nameof(CanDeletePermanently))]
    private async Task DeletePermanently()
    {
        if (SelectedEntries.Count == 0)
            return;

        var count = SelectedEntries.Count;
        var singleName = count == 1 ? SelectedEntries[0].Name : null;
        var confirmed = await _dialogs.ConfirmAsync(
            UiStrings.PermanentlyDeleteTitle,
            UiStrings.PermanentlyDeleteMessage(singleName, count),
            confirmLabel: UiStrings.DeletePermanentlyButton,
            cancelLabel: UiStrings.CancelButton,
            destructive: true);
        if (!confirmed)
            return;

        await _fileOperations.DeleteAsync(
            SelectedEntries.Select(e => e.FullPath).ToList(),
            permanently: true,
            () => RefreshAsync(showLoading: false),
            t => StatusText = t);
    }

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void BeginRename() => _inlineRename.Begin(this);

    [RelayCommand]
    private Task CommitRename() => _inlineRename.CommitAsync(this);

    [RelayCommand]
    private void CancelRename() => ClearRenameState();

    private void ClearRenameState() => _inlineRename.Clear(this);

    /// <summary>
    /// Clears an in-progress rename only when its target is no longer in the listing being published.
    /// A watcher-triggered refresh that re-publishes the same folder (for example right after New
    /// Folder drops a new entry into rename mode) must not dismiss the editor.
    /// </summary>
    private void ClearRenameStateIfTargetGone(IReadOnlyList<EntryItemViewModel> nextEntries)
    {
        if (!IsRenaming)
        {
            ClearRenameState();
            return;
        }

        var targetPath = Entries.FirstOrDefault(e => e.IsRenaming)?.FullPath;
        if (string.IsNullOrEmpty(targetPath)
            || !nextEntries.Any(e => PathUtilities.PathsEqual(e.FullPath, targetPath)))
        {
            ClearRenameState();
        }
    }

    public async Task RefreshAfterRenameAsync(string oldPath)
    {
        _listing.RemoveFromPool(oldPath);
        await RefreshAsync(showLoading: false).ConfigureAwait(true);
        ListingRevision++;
        ClearComparisonStatuses();
        DirectoryContentsChanged?.Invoke(this, EventArgs.Empty);
    }

    public static int GetRenameBaseNameLength(string name, bool isDirectory)
        => PaneInlineRenameCoordinator.GetBaseNameLength(name, isDirectory);

    [RelayCommand(CanExecute = nameof(CanModifyHere))]
    private async Task NewFolder()
    {
        if (string.IsNullOrEmpty(CurrentPath) || IsArchive)
            return;

        var createdPath = await _fileOperations.CreateFolderAsync(
            CurrentPath,
            refreshAsync: () => RefreshAsync(showLoading: false),
            setStatusText: text => StatusText = text).ConfigureAwait(true);

        RenameCreatedItem(createdPath);
    }

    private string[]? _moveToNewFolderSources;
    [ObservableProperty] private string _moveFolderName = string.Empty;
    [ObservableProperty] private string? _moveFolderError;

    public PaneViewModel? MoveFolderEditor => _moveToNewFolderSources is null ? null : this;

    public bool CanMoveToNewFolder => CanCreateFolderHere && !IsSearchMode && SelectedEntries.Count > 0;

    [RelayCommand(CanExecute = nameof(CanMoveToNewFolder))]
    private void BeginMoveToNewFolder()
    {
        if (!CanMoveToNewFolder || IsRenaming || MoveFolderEditor is not null || ConfirmMoveToNewFolderCommand.IsRunning)
            return;

        if (SelectedEntries.Any(entry => !PathUtilities.PathsEqual(
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.FullPath)), CurrentPath)))
            return;

        _moveToNewFolderSources = SelectedEntries.Select(entry => Path.TrimEndingDirectorySeparator(entry.FullPath)).ToArray();
        MoveFolderName = UiStrings.NewFolderDefaultName;
        MoveFolderError = null;
        OnPropertyChanged(nameof(MoveFolderEditor));
    }

    [RelayCommand]
    private void CancelMoveToNewFolder()
    {
        if (!ConfirmMoveToNewFolderCommand.IsRunning)
            ClearMoveToNewFolder();
    }

    private void ClearMoveToNewFolder()
    {
        if (_moveToNewFolderSources is null)
            return;

        _moveToNewFolderSources = null;
        OnPropertyChanged(nameof(MoveFolderEditor));
    }

    [RelayCommand]
    private async Task ConfirmMoveToNewFolder()
    {
        if (_moveToNewFolderSources is not { } sources)
            return;

        var parent = CurrentPath;
        var result = await _fileOperations.MoveToNewFolderAsync(parent, MoveFolderName, sources).ConfigureAwait(true);
        if (_disposed || !ReferenceEquals(_moveToNewFolderSources, sources))
            return;

        if (result.Error is not null)
        {
            MoveFolderError = result.Error;
            return;
        }

        ClearMoveToNewFolder();
        await RefreshAfterMoveToNewFolderAsync(parent, result.Folder, result.Status).ConfigureAwait(true);
    }

    private async Task RefreshAfterMoveToNewFolderAsync(string parent, string? folder, string? status)
    {
        await RefreshAsync(showLoading: false).ConfigureAwait(true);
        if (_disposed || !PathUtilities.PathsEqual(CurrentPath, parent))
            return;

        if (status is not null)
            StatusText = status;

        var entry = folder is null ? null : Entries.FirstOrDefault(item => PathUtilities.PathsEqual(item.FullPath, folder));
        if (entry is not null)
        {
            UpdateSelection([entry]);
            RequestBringIntoView(entry);
        }
        ListingRevision++;
        ClearComparisonStatuses();
        DirectoryContentsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RenameCreatedItem(string? createdPath)
    {
        if (_disposed || IsRenaming || string.IsNullOrEmpty(createdPath))
            return;

        var entry = Entries.FirstOrDefault(e => PathUtilities.PathsEqual(e.FullPath, createdPath));
        if (entry is null)
            return;

        UpdateSelection([entry]);
        RequestBringIntoView(entry);
        _inlineRename.Begin(this);
    }

    [RelayCommand(CanExecute = nameof(CanCompressSelection))]
    private async Task CompressToZip()
    {
        var sources = SelectedEntries
            .Select(e => e.FullPath)
            .Where(path => !ArchivePath.IsVirtual(path))
            .ToList();
        if (sources.Count == 0 || string.IsNullOrEmpty(CurrentPath))
            return;

        var hostDir = PaneFileOperationCoordinator.GetPhysicalHostDirectory(CurrentPath, IsArchive);
        if (string.IsNullOrEmpty(hostDir))
            return;

        var zipName = sources.Count == 1
            ? Path.GetFileNameWithoutExtension(sources[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + ".zip"
            : UiStrings.DefaultArchiveName;
        var destination = PaneFileOperationCoordinator.GetUniquePath(Path.Combine(hostDir, zipName));

        var created = false;
        _archiveOverlayHeld = true;
        try
        {
            IsLoading = true;
            _reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.CreatingArchive);
            await _archive.CreateZipAsync(sources, destination).ConfigureAwait(true);

            // Sources are carried on the batch because redoing a compress has to rebuild the archive,
            // and the zip path alone does not say what went into it.
            _history.Push(new FileOperationBatch(
                UndoableOperationKind.Compress,
                UiStrings.UndoCompressDescription(Path.GetFileName(destination)),
                [new FileOperationChange(hostDir, destination)])
            {
                Sources = sources
            });

            _reporter.Complete(FileOperationKind.Copy, sources.Count, UiStrings.CreatedArchive(Path.GetFileName(destination)));
            created = true;
            await RefreshAsync(showLoading: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CompressToZip failed: {ex.Message}");
            // A refresh that throws after the archive exists must not report the compress as failed.
            if (!created)
                _reporter.Fail(UiStrings.CompressToZipFailed);
        }
        finally
        {
            // A throw from the refresh used to skip the success-path clear and could leave the
            // overlay up if the catch itself failed before its own clear. Same release as extract.
            await ReleaseArchiveOverlayAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExtractSelection))]
    private async Task ExtractHere()
    {
        var physicalArchives = SelectedEntries
            .Select(e => e.FullPath)
            .Where(path => !ArchivePath.IsVirtual(path) && _archive.IsArchiveFile(path))
            .ToList();
        var virtualPaths = SelectedEntries
            .Select(e => e.FullPath)
            .Where(ArchivePath.IsVirtual)
            .ToList();

        if (physicalArchives.Count == 0 && virtualPaths.Count == 0)
            return;

        var extracted = false;
        _archiveOverlayHeld = true;
        try
        {
            IsLoading = true;
            _reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.Extracting);
            var extractChanges = new List<FileOperationChange>();

            await ExtractPhysicalArchivesHereAsync(physicalArchives, extractChanges).ConfigureAwait(true);

            if (virtualPaths.Count > 0
                && !await ExtractVirtualEntriesHereAsync(virtualPaths, extractChanges).ConfigureAwait(true))
                return;

            RecordExtractUndo(physicalArchives, virtualPaths, extractChanges);

            _reporter.Complete(FileOperationKind.Copy, physicalArchives.Count + virtualPaths.Count, UiStrings.Extracted);
            extracted = true;

            if (!IsArchive)
                await RefreshAsync(showLoading: false).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _reporter.Fail(UiStrings.Get("ExtractionCancelled"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ExtractHere failed: {ex.Message}");
            if (!extracted)
                _reporter.Fail(ex is ArchiveBudgetExceededException or ArchivePasswordRequiredException ? ex.Message : UiStrings.ExtractFailed);
        }
        finally
        {
            // showLoading: false never clears the flag raised above. Every exit, including the
            // unknown-host return and a failed extract, drops it here. The release waits out a
            // refresh this operation already queued so that refresh cannot turn the overlay back on.
            await ReleaseArchiveOverlayAsync().ConfigureAwait(true);
        }
    }

    private async Task ExtractPhysicalArchivesHereAsync(
        IReadOnlyList<string> physicalArchives,
        List<FileOperationChange> extractChanges)
    {
        foreach (var archivePath in physicalArchives)
        {
            var hostDir = Path.GetDirectoryName(archivePath);
            if (string.IsNullOrEmpty(hostDir))
                continue;

            var destination = PaneFileOperationCoordinator.GetUniqueDirectory(Path.Combine(
                hostDir,
                Path.GetFileNameWithoutExtension(archivePath)));
            await _archive.ExtractArchiveToDirectoryAsync(archivePath, destination).ConfigureAwait(true);

            // One folder per archive, so undo recycles the folder rather than the extracted tree.
            extractChanges.Add(new FileOperationChange(archivePath, destination));
        }
    }

    private async Task<bool> ExtractVirtualEntriesHereAsync(
        IReadOnlyList<string> virtualPaths,
        List<FileOperationChange> extractChanges)
    {
        var hostDir = PaneFileOperationCoordinator.GetPhysicalHostDirectory(CurrentPath, IsArchive);
        if (string.IsNullOrEmpty(hostDir))
        {
            _reporter.Fail(UiStrings.ExtractLocationUnknown);
            return false;
        }

        // Extracting into an existing folder gives no list of what it created, and walking the
        // extracted tree to find out would be expensive. Diffing the top level before and
        // after is cheap and yields exactly the entries undo needs to remove.
        var before = SnapshotTopLevelNames(hostDir);
        var result = await _archive.ExtractVirtualEntriesAsync(
            virtualPaths,
            hostDir,
            CreateArchiveOperationOptions()).ConfigureAwait(true);

        foreach (var created in SnapshotTopLevelNames(hostDir).Except(before, before.Comparer))
            extractChanges.Add(new FileOperationChange(hostDir, Path.Combine(hostDir, created)));

        if (!string.IsNullOrEmpty(result.Notice))
            _reporter.Complete(FileOperationKind.Copy, result.ExtractedPaths.Count, result.Notice);

        return true;
    }

    private void RecordExtractUndo(
        IReadOnlyList<string> physicalArchives,
        IReadOnlyList<string> virtualPaths,
        List<FileOperationChange> extractChanges)
    {
        if (extractChanges.Count == 0)
            return;

        _history.Push(new FileOperationBatch(
            UndoableOperationKind.Extract,
            UiStrings.UndoExtractDescription(extractChanges.Count),
            extractChanges)
        {
            Sources = [.. physicalArchives, .. virtualPaths]
        });
    }

    [RelayCommand(CanExecute = nameof(CanExtractSelection))]
    private async Task ExtractTo()
    {
        var physicalArchives = SelectedEntries
            .Select(e => e.FullPath)
            .Where(path => !ArchivePath.IsVirtual(path) && _archive.IsArchiveFile(path))
            .ToList();
        var virtualPaths = SelectedEntries
            .Select(e => e.FullPath)
            .Where(ArchivePath.IsVirtual)
            .ToList();

        if (physicalArchives.Count == 0 && virtualPaths.Count == 0)
            return;

        var initialDir = PaneFileOperationCoordinator.GetPhysicalHostDirectory(CurrentPath, IsArchive);
        var destinationDir = await _dialogs.PickFolderAsync(UiStrings.Get("ExtractSelectedItemsTo"), initialDir).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(destinationDir))
            return;

        var extracted = false;
        _archiveOverlayHeld = true;
        try
        {
            IsLoading = true;
            _reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.Extracting);
            var options = CreateArchiveOperationOptions();
            var extractChanges = new List<FileOperationChange>();

            foreach (var archivePath in physicalArchives)
            {
                var destination = PaneFileOperationCoordinator.GetUniqueDirectory(Path.Combine(
                    destinationDir,
                    Path.GetFileNameWithoutExtension(archivePath)));
                await _archive.ExtractArchiveToDirectoryAsync(archivePath, destination).ConfigureAwait(true);
                extractChanges.Add(new FileOperationChange(archivePath, destination));
            }

            if (virtualPaths.Count > 0)
            {
                var before = SnapshotTopLevelNames(destinationDir);
                await _archive.ExtractVirtualEntriesAsync(virtualPaths, destinationDir, options).ConfigureAwait(true);
                foreach (var created in SnapshotTopLevelNames(destinationDir).Except(before, before.Comparer))
                    extractChanges.Add(new FileOperationChange(destinationDir, Path.Combine(destinationDir, created)));
            }

            if (extractChanges.Count > 0)
            {
                _history.Push(new FileOperationBatch(
                    UndoableOperationKind.Extract,
                    UiStrings.UndoExtractDescription(extractChanges.Count),
                    extractChanges)
                {
                    Sources = [.. physicalArchives, .. virtualPaths]
                });
            }

            _reporter.Complete(FileOperationKind.Copy, physicalArchives.Count + virtualPaths.Count, UiStrings.Extracted);
            extracted = true;
        }
        catch (OperationCanceledException)
        {
            _reporter.Fail(UiStrings.Get("ExtractionCancelled"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ExtractTo failed: {ex.Message}");
            if (!extracted)
                _reporter.Fail(ex is ArchiveBudgetExceededException or ArchivePasswordRequiredException ? ex.Message : UiStrings.ExtractFailed);
        }
        finally
        {
            await ReleaseArchiveOverlayAsync().ConfigureAwait(true);
        }
    }

    private async Task ReleaseArchiveOverlayAsync()
    {
        IsLoading = false;
        try
        {
            // Same priority as PaneRefreshCoordinator's SetLoading posts. Jobs already queued by
            // the refresh run first, while the hold still rejects SetLoading(true).
            await _dispatcher.InvokeAsync(static () => { })
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            // Dispatcher is going away. The flag is already clear.
        }
        finally
        {
            _archiveOverlayHeld = false;
        }
    }

    /// <summary>
    /// Immediate child names of <paramref name="directory"/>, for before/after diffing.
    /// </summary>
    private static HashSet<string> SnapshotTopLevelNames(string directory)
    {
        try
        {
            return new HashSet<string>(
                Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .OfType<string>(),
                PathUtilities.GetComparison(directory) == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable directory just means no undo entry for this extract, not a failed extract.
            return [];
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetFolderColor))]
    private void SetFolderColor(string? hex)
    {
        if (SelectedEntries.Count != 1 || string.IsNullOrWhiteSpace(hex))
            return;

        var path = SelectedEntries[0].FullPath;
        if (!SelectedEntries[0].IsDirectory || ArchivePath.IsVirtual(path))
            return;

        var color = Avalonia.Media.Color.Parse(hex);
        _folderColors.SetColor(path, color.ToUInt32());
        StatusText = UiStrings.FolderColored(SelectedEntries[0].Name);
    }

    [RelayCommand(CanExecute = nameof(CanSetFolderColor))]
    private void ClearFolderColor()
    {
        if (SelectedEntries.Count != 1)
            return;

        var path = SelectedEntries[0].FullPath;
        _folderColors.RemoveColor(path);
        StatusText = UiStrings.FolderColorCleared(SelectedEntries[0].Name);
    }

    private bool CanSetFolderColor()
        => CanModifySelection()
           && SelectedEntries.Count == 1
           && SelectedEntries[0].IsDirectory
           && !ArchivePath.IsVirtual(SelectedEntries[0].FullPath);

    [RelayCommand(CanExecute = nameof(CanSetFolderIcon))]
    private async Task SetFolderIconAsync()
    {
        if (SelectedEntries.Count != 1)
            return;

        var entry = SelectedEntries[0];
        var path = entry.FullPath;
        var sourcePath = await _dialogs.PickFolderIconAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(sourcePath))
            return;

        string? created = null;
        try
        {
            _folderIcons.TryGetIconFile(path, out var oldIconFile);
            created = await FolderIconFiles.CopyAsPngAsync(sourcePath).ConfigureAwait(true);
            _folderIcons.SetIcon(path, created);
            created = null;
            FolderIconFiles.Delete(oldIconFile);
            StatusText = UiStrings.FolderIconChanged(entry.Name);
        }
        catch (Exception ex)
        {
            FolderIconFiles.Delete(created);
            await _dialogs.ShowErrorAsync(UiStrings.SetFolderIconFailed, ex.Message).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetFolderIcon))]
    private void ClearFolderIcon()
    {
        if (SelectedEntries.Count != 1)
            return;

        var path = SelectedEntries[0].FullPath;
        _folderIcons.TryGetIconFile(path, out var oldIconFile);
        _folderIcons.RemoveIcon(path);
        FolderIconFiles.Delete(oldIconFile);
        StatusText = UiStrings.FolderIconCleared(SelectedEntries[0].Name);
    }

    private bool CanSetFolderIcon()
        => CanModifySelection()
           && SelectedEntries.Count == 1
           && SelectedEntries[0].IsDirectory
           && !ArchivePath.IsVirtual(SelectedEntries[0].FullPath);

    private bool CanOpenSelection()
        => HasSelection() && (!IsShowingCachedListing || SelectedEntries.All(e => e.IsDirectory));

    [RelayCommand(CanExecute = nameof(CanOpenSelection))]
    private void Open()
    {
        if (SelectedEntries.Count == 1)
            ActivateEntry(SelectedEntries[0]);
    }

    [RelayCommand(CanExecute = nameof(HasSingleSelection))]
    private void OpenInNewTab()
    {
        if (SelectedEntries.Count != 1)
            return;

        var entry = SelectedEntries[0];
        OpenInNewTabRequested?.Invoke(this, entry.IsDirectory ? entry.FullPath : Path.GetDirectoryName(entry.FullPath) ?? CurrentPath);
    }

    [RelayCommand(CanExecute = nameof(HasSingleSelection))]
    private void OpenInNewWindow()
    {
        if (SelectedEntries.Count != 1)
            return;

        var entry = SelectedEntries[0];
        var path = entry.IsDirectory ? entry.FullPath : Path.GetDirectoryName(entry.FullPath) ?? entry.FullPath;
        FireAndForgetSafe.Run(_windowHost.OpenWindowAsync(path, restoreSession: false), _logger);
    }

    [RelayCommand(CanExecute = nameof(HasSingleSelection))]
    private void OpenInOtherPane()
    {
        if (SelectedEntries.Count != 1)
            return;

        var entry = SelectedEntries[0];
        OpenInOtherPaneRequested?.Invoke(this, entry.IsDirectory ? entry.FullPath : Path.GetDirectoryName(entry.FullPath) ?? CurrentPath);
    }

    [RelayCommand(CanExecute = nameof(CanTransferToOtherPane))]
    private void CopyToOtherPane()
    {
        if (!CanTransferToOtherPane())
            return;

        var paths = SelectedEntries.Select(e => e.FullPath).ToList();
        CopyToOtherPaneRequested?.Invoke(this, paths);
    }

    [RelayCommand(CanExecute = nameof(CanTransferToOtherPane))]
    private void MoveToOtherPane()
    {
        if (!CanTransferToOtherPane())
            return;

        var paths = SelectedEntries.Select(e => e.FullPath).ToList();
        MoveToOtherPaneRequested?.Invoke(this, paths);
    }

    public bool CanTransferToOtherPane()
        => IsDualPane && CanModifySelection();

    [RelayCommand(CanExecute = nameof(CanOpenInTerminal))]
    private void OpenInTerminal()
    {
        var dirPath = SelectedEntries.Count == 1 && SelectedEntries[0].IsDirectory
            ? SelectedEntries[0].FullPath
            : CurrentPath;

        _shellActions.TryOpenInTerminal(dirPath, _reporter.Fail);
    }

    private bool CanOpenInTerminal()
    {
        if (IsArchive || IsHome || IsShowingCachedListing || string.IsNullOrEmpty(CurrentPath))
            return false;

        if (SelectedEntries.Count == 0)
            return true;

        if (SelectedEntries.Count == 1 && SelectedEntries[0].IsDirectory)
            return true;

        return false;
    }

    [RelayCommand(CanExecute = nameof(CanPinSelection))]
    private void PinToSidebar()
    {
        if (SelectedEntries.Count != 1 || !SelectedEntries[0].IsDirectory)
            return;

        PinPathRequested?.Invoke(this, (SelectedEntries[0].FullPath, true));
    }

    [RelayCommand(CanExecute = nameof(CanUnpinSelection))]
    private void UnpinFromSidebar()
    {
        if (SelectedEntries.Count != 1 || !SelectedEntries[0].IsDirectory)
            return;

        PinPathRequested?.Invoke(this, (SelectedEntries[0].FullPath, false));
    }

    public event EventHandler<(string Path, bool Pin)>? PinPathRequested;

    public void NotifyPinStateChanged()
    {
        PinToSidebarCommand.NotifyCanExecuteChanged();
        UnpinFromSidebarCommand.NotifyCanExecuteChanged();
    }

    private bool CanPinSelection()
    {
        if (SelectedEntries.Count != 1 || !SelectedEntries[0].IsDirectory)
            return false;

        var settings = _settingsStore.Load();
        var defaults = GetDefaultPinnedPaths();
        return !PinnedPathHelper.IsPinnedOrDefault(
            settings.PinnedPaths,
            settings.UnpinnedPaths,
            defaults,
            SelectedEntries[0].FullPath);
    }

    private bool CanUnpinSelection()
    {
        if (SelectedEntries.Count != 1 || !SelectedEntries[0].IsDirectory)
            return false;

        var settings = _settingsStore.Load();
        var defaults = GetDefaultPinnedPaths();
        return PinnedPathHelper.IsVisibleInSidebar(
            settings.PinnedPaths,
            settings.UnpinnedPaths,
            defaults,
            SelectedEntries[0].FullPath);
    }

    private IReadOnlyList<string> GetDefaultPinnedPaths()
        => _quickAccess.GetPinnedDefaults()
            .Select(t => t.Path)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();

    [RelayCommand]
    private async Task OpenBranchFlyout()
    {
        if (!RepositoryStatus.IsRepository || string.IsNullOrEmpty(CurrentPath))
            return;

        try
        {
            var branches = await _git.ListBranchesAsync(CurrentPath).ConfigureAwait(true);
            Branches.Clear();
            foreach (var branch in branches)
                Branches.Add(branch);
            IsBranchFlyoutOpen = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OpenBranchFlyout failed: {ex.Message}");
            _reporter.Fail(UiStrings.ListBranchesFailed);
        }
    }

    [RelayCommand]
    private async Task CheckoutBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || string.IsNullOrEmpty(CurrentPath))
            return;

        IsBranchFlyoutOpen = false;
        try
        {
            var ok = await _git.CheckoutBranchAsync(CurrentPath, branch).ConfigureAwait(true);
            if (!ok)
            {
                _reporter.Fail(UiStrings.CheckoutBranchFailed(branch));
                return;
            }

            await RefreshAsync(showLoading: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CheckoutBranch failed: {ex.Message}");
            _reporter.Fail(UiStrings.CheckoutBranchFailed(branch));
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopyPath))]
    private async Task CopyPath()
    {
        if (!CanCopyPath())
            return;

        try
        {
            string text;
            string note;
            if (SelectedEntries.Count > 0)
            {
                text = string.Join(Environment.NewLine, SelectedEntries.Select(e => e.FullPath));
                note = SelectedEntries.Count == 1 ? UiStrings.PathCopied : UiStrings.PathsCopied;
            }
            else
            {
                text = CurrentPath;
                note = UiStrings.PathCopied;
            }

            await _uiHost.SetClipboardTextAsync(text).ConfigureAwait(true);
            _reporter.Note(note);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CopyPath failed: {ex.Message}");
            _reporter.Fail(UiStrings.CopyPathFailed);
        }
    }

    /// <summary>
    /// Copy Path copies selected item paths, or the current folder path when nothing is selected.
    /// Disabled on the Home dashboard (no meaningful path).
    /// </summary>
    public bool CanCopyPath()
        => SelectedEntries.Count > 0
           || (!IsHome && !string.IsNullOrEmpty(CurrentPath));

    /// <summary>The selected folder, or the open folder when nothing is selected. Null when neither can be scanned.</summary>
    internal string? StorageTarget
    {
        get
        {
            if (!CanModifyHere() || string.IsNullOrEmpty(CurrentPath))
                return null;

            var target = SelectedEntries.Count switch
            {
                0 => Path.TrimEndingDirectorySeparator(CurrentPath),
                1 when SelectedEntries[0].IsDirectory => SelectedEntries[0].FullPath,
                _ => null,
            };
            return target is not null
                   && PathUtilities.Classify(target) is PathKind.Physical or PathKind.Unc
                   && !NetworkPath.IsNetworkRoot(target)
                   && !NetworkPath.IsServerRoot(target)
                ? target
                : null;
        }
    }

    private bool CanAnalyzeStorage() => StorageTarget is not null;

    [RelayCommand(CanExecute = nameof(CanAnalyzeStorage))]
    private void AnalyzeStorage()
    {
        if (StorageTarget is { } path)
            AnalyzeStorageRequested?.Invoke(this, path);
    }

    private bool CanShowProperties() => HasSingleSelection() && !IsShowingCachedListing;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private async Task ShowProperties()
    {
        if (SelectedEntries.Count != 1)
            return;

        await _shellActions.ShowPropertiesAsync(
            [SelectedEntries[0].FullPath],
            _uiHost.GetMainWindowHandle(),
            status => StatusText = status).ConfigureAwait(true);
    }

    public bool SupportsFinderActions => _shellActions.SupportsFinderActions;

    private bool CanShowFinderAction() => SupportsFinderActions && CanModifyHere() && HasSingleSelection();

    [RelayCommand(CanExecute = nameof(CanShowFinderAction))]
    private Task QuickLook() => _shellActions.ShowFinderActionAsync(SelectedEntries[0].FullPath, true, status => StatusText = status);

    [RelayCommand(CanExecute = nameof(CanShowFinderAction))]
    private Task OpenWith() => _shellActions.ShowFinderActionAsync(SelectedEntries[0].FullPath, false, status => StatusText = status);

    [RelayCommand(CanExecute = nameof(CanShowMoreOptions))]
    private async Task ShowMoreOptions()
    {
        if (IsArchive)
            return;

        if (SelectedEntries.Count == 0 && string.IsNullOrEmpty(CurrentPath))
            return;

        var paths = SelectedEntries.Select(e => e.FullPath).ToList();
        var (x, y) = _uiHost.GetPointerScreenPosition();
        await _shellActions.ShowMoreOptionsAsync(
            paths,
            CurrentPath,
            x,
            y,
            _uiHost.GetMainWindowHandle(),
            status => StatusText = status).ConfigureAwait(true);
    }

    private bool HasSelection() => SelectedEntries.Count > 0;

    private bool HasSingleSelection() => SelectedEntries.Count == 1;

    public bool CanModifyHere() => !IsArchive && !IsHome && !IsShellNamespace && !IsShowingCachedListing;

    public bool CanModifySelection() => CanModifyHere() && HasSelection();

    private bool CanDelete() => CanDeletePermanently();

    private bool CanDeletePermanently() => (CanModifyHere() || IsRecycleBin) && HasSelection();

    [RelayCommand(CanExecute = nameof(CanRestoreFromRecycleBin))]
    private async Task RestoreFromRecycleBin()
    {
        if (!IsRecycleBin || SelectedEntries.Count == 0)
            return;

        try
        {
            var failed = 0;
            foreach (var entry in SelectedEntries.ToArray())
            {
                var destination = entry.OriginalPath;
                if (string.IsNullOrEmpty(destination))
                {
                    var folder = await _dialogs.PickFolderAsync(UiStrings.RestoreDestination).ConfigureAwait(true);
                    if (string.IsNullOrEmpty(folder))
                    {
                        failed++;
                        continue;
                    }
                    destination = Path.Combine(folder, entry.Name);
                }

                // Restore reports failure rather than throwing, so one unrestorable item no longer
                // abandons the rest of the selection.
                if (!await _shellEnumerator.RestoreAsync(entry.FullPath, destination).ConfigureAwait(true))
                    failed++;
            }

            await RefreshAsync(showLoading: false);
            StatusText = failed == 0
                ? UiStrings.RestoredFromRecycleBin
                : UiStrings.RestorePartiallyFailed(failed);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync(UiStrings.RestoreFailed, ex.Message);
            StatusText = UiStrings.RestoreFailed;
        }
    }

    private bool CanRestoreFromRecycleBin() => IsRecycleBin && HasSelection();

    [RelayCommand(CanExecute = nameof(CanEmptyRecycleBin))]
    private async Task EmptyRecycleBin()
    {
        if (!IsRecycleBin)
            return;

        var confirmed = await _dialogs.ConfirmAsync(
            UiStrings.EmptyRecycleBinTitle,
            UiStrings.EmptyRecycleBinMessage,
            confirmLabel: UiStrings.EmptyRecycleBinButton,
            cancelLabel: UiStrings.CancelButton,
            destructive: true);
        if (!confirmed)
            return;

        try
        {
            await _shellEnumerator.EmptyRecycleBinAsync().ConfigureAwait(true);
            await RefreshAsync(showLoading: false);
            StatusText = UiStrings.RecycleBinEmptied;
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync(UiStrings.EmptyRecycleBinFailed, ex.Message);
        }
    }

    private bool CanEmptyRecycleBin() => IsRecycleBin;

    private bool CanShowMoreOptions() => CanModifyHere() && (HasSelection() || !string.IsNullOrEmpty(CurrentPath));

    private bool CanPaste() => _hasPastePayload && CanModifyHere() && !string.IsNullOrEmpty(CurrentPath);

    private bool CanRename() => CanModifySelection() && SelectedEntries.Count == 1;

    private bool CanCompressSelection()
        => CanModifySelection()
           && SelectedEntries.All(e => !ArchivePath.IsVirtual(e.FullPath));

    public bool CanCreateArchive => CanCompressSelection() && !string.IsNullOrEmpty(CurrentPath);

    /// <summary>
    /// The selected archive, or the one being browsed. Null when there is no single archive to act on.
    /// </summary>
    public string? ArchiveToCheck
    {
        get
        {
            if (IsShowingCachedListing)
                return null;
            if (IsArchive)
                return ArchivePath.TryParse(CurrentPath, out var mounted, out _) ? mounted : null;

            return CanModifyHere() && SelectedEntries is [{ IsDirectory: false } entry] && _archive.IsArchiveFile(entry.FullPath)
                ? entry.FullPath
                : null;
        }
    }

    public bool CanCheckArchive => ArchiveToCheck is not null;

    private bool CanExtractSelection()
        => HasSelection()
           && SelectedEntries.Any(e => _archive.IsArchiveFile(e.FullPath) || ArchivePath.IsVirtual(e.FullPath));

    partial void OnSelectedCountChanged(int value)
        => NotifyCommandsCanExecuteChanged();

    public void NotifyCommandsCanExecuteChanged()
    {
        // Coalesce bursts of selection changes into a single notification pass on the next dispatcher
        // cycle. A rubber-band drag or range-select can otherwise re-raise CanExecuteChanged on ~20
        // commands many times per gesture. All callers run on the UI thread.
        if (_commandNotifyPending || _disposed)
            return;

        _commandNotifyPending = true;
        _dispatcher.Post(RaiseCommandsCanExecuteChanged);
    }

    private void RaiseCommandsCanExecuteChanged()
    {
        _commandNotifyPending = false;
        if (_disposed)
            return;

        CutCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        DeletePermanentlyCommand.NotifyCanExecuteChanged();
        RestoreFromRecycleBinCommand.NotifyCanExecuteChanged();
        EmptyRecycleBinCommand.NotifyCanExecuteChanged();
        BeginRenameCommand.NotifyCanExecuteChanged();
        ShowMoreOptionsCommand.NotifyCanExecuteChanged();
        QuickLookCommand.NotifyCanExecuteChanged();
        OpenWithCommand.NotifyCanExecuteChanged();
        CompressToZipCommand.NotifyCanExecuteChanged();
        ExtractHereCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanCreateArchive));
        OnPropertyChanged(nameof(CanCheckArchive));
        ExtractToCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ArchiveBannerSummary));
        NewFolderCommand.NotifyCanExecuteChanged();
        BeginMoveToNewFolderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanMoveToNewFolder));
        SetFolderColorCommand.NotifyCanExecuteChanged();
        ClearFolderColorCommand.NotifyCanExecuteChanged();
        SetFolderIconCommand.NotifyCanExecuteChanged();
        ClearFolderIconCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        OpenInNewTabCommand.NotifyCanExecuteChanged();
        OpenInNewWindowCommand.NotifyCanExecuteChanged();
        OpenInOtherPaneCommand.NotifyCanExecuteChanged();
        CopyToOtherPaneCommand.NotifyCanExecuteChanged();
        MoveToOtherPaneCommand.NotifyCanExecuteChanged();
        PinToSidebarCommand.NotifyCanExecuteChanged();
        UnpinFromSidebarCommand.NotifyCanExecuteChanged();
        CopyPathCommand.NotifyCanExecuteChanged();
        ShowPropertiesCommand.NotifyCanExecuteChanged();
        AnalyzeStorageCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        OpenInTerminalCommand.NotifyCanExecuteChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public string? ResolveDropDestination(EntryItemViewModel? targetEntry)
    {
        if (!CanAcceptFileDrop)
            return null;

        if (targetEntry is { IsDirectory: true } && !ArchivePath.IsVirtual(targetEntry.FullPath))
            return targetEntry.FullPath;

        return CurrentPath;
    }

    public Task HandleDropAsync(IReadOnlyList<string> paths, string destinationPath, bool isCopy)
    {
        if (!CanAcceptFileDrop || string.IsNullOrEmpty(destinationPath))
            return Task.CompletedTask;

        return _fileOperations.HandleDropAsync(
            destinationPath,
            paths,
            isCopy,
            () => RefreshAsync(showLoading: false),
            t => StatusText = t);
    }

    public PaneSnapshot CreateSnapshot() => new()
    {
        Path = IsHome ? string.Empty : CurrentPath,
        ViewMode = ViewMode,
        SortColumn = SortColumn,
        SortDescending = SortDescending,
        DirectorySort = DirectorySort,
        ThumbnailSize = ThumbnailSize,
        GroupBy = GroupBy
    };

    public void RestoreFrom(PaneSnapshot snapshot)
    {
        _suppressFolderPrefPersist = true;
        try
        {
            ViewMode = snapshot.ViewMode;
            SortColumn = snapshot.SortColumn;
            SortDescending = snapshot.SortDescending;
            DirectorySort = snapshot.DirectorySort;
            ThumbnailSize = Math.Clamp(snapshot.ThumbnailSize, MinThumbnailSize, MaxThumbnailSize);
            GroupBy = snapshot.GroupBy;

            if (!string.IsNullOrWhiteSpace(snapshot.Path))
                NavigateTo(snapshot.Path);
            else
                NavigateToHome();
        }
        finally
        {
            _suppressFolderPrefPersist = false;
        }
    }

    private void RebuildBreadcrumbs(string path)
    {
        Breadcrumbs.Clear();
        foreach (var crumb in PaneNavigationController.BuildBreadcrumbs(path))
            Breadcrumbs.Add(crumb);
    }

    bool IPaneRefreshHost.IsDisposed => _disposed;

    bool IPaneThumbnailHost.IsDisposed => _disposed;

    IReadOnlyList<EntryItemViewModel> IPaneThumbnailHost.Entries => Entries;

    string IPaneRefreshHost.CurrentPath => CurrentPath;

    bool IPaneRefreshHost.IsHome => IsHome;

    bool IPaneRefreshHost.IsArchive => IsArchive;
    ArchiveOperationOptions? IPaneRefreshHost.GetArchiveOperationOptions() => CreateArchiveOperationOptions();

    bool IPaneRefreshHost.IsShellNamespace => IsShellNamespace;

    bool IPaneRefreshHost.ShowHiddenFiles => ShowHiddenFiles;

    bool IPaneRefreshHost.ShowFileExtensions => ShowFileExtensions;

    bool IPaneRefreshHost.IsFilterVisible => IsListingFiltered;

    string IPaneRefreshHost.FilterText => FilterText;

    SortColumn IPaneRefreshHost.SortColumn => SortColumn;

    bool IPaneRefreshHost.SortDescending => SortDescending;

    DirectorySortMode IPaneRefreshHost.DirectorySort => DirectorySort;

    GroupByMode IPaneRefreshHost.GroupBy => GroupBy;

    void IPaneRefreshHost.SetLoading(bool loading)
    {
        // Extract/compress own the overlay for the operation. A refresh they started must not
        // raise it again after they have cleared it.
        if (loading && _archiveOverlayHeld)
            return;

        IsLoading = loading;
    }

    void IPaneRefreshHost.SetRefreshActive(bool active) => IsListingRefreshActive = active;

    void IPaneRefreshHost.SetRefreshFault(string? message, bool accessDenied)
    {
        _refreshFaultMessage = string.IsNullOrWhiteSpace(message) ? null : message;
        _refreshFaultAccessDenied = accessDenied && _refreshFaultMessage is not null;
    }

    void IPaneRefreshHost.SetCachedListingState(bool isCached, DateTimeOffset? capturedAtUtc, string? errorMessage)
    {
        IsShowingCachedListing = isCached;
        CachedListingCapturedAtUtc = isCached ? capturedAtUtc : null;
        CachedListingError = isCached ? errorMessage : null;
        CachedListingTimestampText = isCached && capturedAtUtc is { } timestamp
            ? UiStrings.NetworkOfflineCachedTimestamp(
                PanePresentation.FormatModified(
                    timestamp.UtcDateTime,
                    DateTime.UtcNow,
                    TimeZoneInfo.Local,
                    System.Globalization.CultureInfo.CurrentCulture))
            : string.Empty;
    }

    void IPaneRefreshHost.SetStatusText(string text) => StatusText = text;

    void IPaneRefreshHost.OnNavigated() => Navigated?.Invoke(this, EventArgs.Empty);

    void IPaneRefreshHost.ApplyGitSnapshot(GitStatusSnapshot snapshot, GitStatus status)
    {
        _gitSnapshot = snapshot;
        RepositoryStatus = status;
        ApplyGitStatusesToEntries();
    }

    void IPaneRefreshHost.StopWatcher() => StopWatching();

    void IPaneRefreshHost.RestartWatcher()
    {
        if (!_disposed && !IsSuspended && !string.IsNullOrEmpty(CurrentPath) && !IsArchive && !IsShellNamespace && !IsShowingCachedListing)
            StartWatchingPath(CurrentPath);
    }

    void IPaneRefreshHost.RequestRefresh()
        => FireAndForgetSafe.Run(RefreshAsync(showLoading: false), _logger);

    private void ApplyGitStatusesToEntries()
    {
        foreach (var item in Entries)
        {
            var status = _gitSnapshot.GetStatusForPath(item.FullPath);
            if (item.GitStatus != status)
                item.GitStatus = status;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;
        CancelSearch();
        _networkNavigationScope.Dispose();
        _millerScope.Dispose();
        StopWatching();
        _thumbnails.ReleaseVisuals(this);
        ClearListingState();
        _listing.ClearEntryPool();
        _thumbnails.Dispose();
        try { _folderPrefPersistCts?.Cancel(); } catch (ObjectDisposedException) { }
        _folderPrefPersistCts?.Dispose();
        _folderPrefPersistCts = null;
        _selection.SelectionChanged -= OnSelectionModelChanged;
        DisposeSearchLibrary();
        _clipboard.Changed -= OnClipboardChanged;
        _watcher.Changed -= OnWatcherChanged;
        _watcher.Dispose();
        if (_isRecycleBinWatcherSubscribed)
        {
            _shellEnumerator.RecycleBinChanged -= OnRecycleBinChanged;
            _shellEnumerator.StopRecycleBinWatcher();
            _isRecycleBinWatcherSubscribed = false;
        }
        if (_searchCoordinator.Index is { } index)
            index.ConfigurationChanged -= OnIndexConfigurationChanged;
        _searchCoordinator.Dispose();
        _refreshCoordinator.Dispose();
        IsLoading = false;
    }
}

public readonly record struct BreadcrumbSegment(string DisplayName, string Path, bool IsLast);
