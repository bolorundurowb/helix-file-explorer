using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;
using HelixExplorer.Input;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable, INetworkLocationHost
{
    private readonly IThemeService _themeService;
    private readonly IAccentBrushService _accentBrushes;
    private readonly IQuickAccessProvider _quickAccess;
    private readonly IClipboardService _clipboard;
    private readonly FileOpenCoordinator _fileOpen;
    private readonly IFolderColorService _folderColors;
    private readonly IVolumeChangeWatcher _volumeWatcher;
    private readonly IPaneViewModelFactory _paneFactory;
    private readonly AppSettingsCoordinator _settingsCoordinator;
    private readonly SidebarViewModel _sidebar;
    private readonly CommandPaletteService _commandPalette;
    private readonly TabSessionCoordinator _tabSession;
    private readonly FileOperationReporter _operationReporter;
    private readonly StatusCentreCoordinator _statusCentre;
    private readonly FileOperationUndoService _undo;
    private readonly IUserDialogService _dialogs;
    private readonly HomePageViewModel _homePage;
    private readonly SettingsPageViewModel _settingsPage;
    private readonly WindowLayoutCoordinator _windowLayout;
    private readonly NetworkLocationCoordinator _networkCoordinator;
    private readonly IMessenger _messenger;
    private readonly IWindowHostService _windowHost;
    private readonly ClosedTabHistory _closedTabs = new();
    private readonly string _homePath;
    private readonly List<string> _recentPaths = new();
    private bool _disposed;
    private TabViewModel? _lastBrowserTab;

    public FilenameIndex FilenameIndex { get; }
    internal IUiThreadDispatcher IndexUiDispatcher { get; }

    public SpringLoadedDragCoordinator SpringLoadedDrag { get; }

    public TabResourceCoordinator TabResources { get; }

    internal Task PendingTabReactivation { get; private set; } = Task.CompletedTask;

    public MainWindowViewModel(MainWindowViewModelDependencies dependencies)
    {
        FilenameIndex = dependencies.FilenameIndex;
        IndexUiDispatcher = dependencies.UiDispatcher;
        FileShelf = dependencies.FileShelf;
        FilePreview = dependencies.FilePreview;
        _workspaceSettings = dependencies.SettingsStore;
        _batchFileSystem = dependencies.FileSystem;
        _batchOperations = dependencies.FileOperations;
        _batchHistory = dependencies.FileHistory;
        _themeService = dependencies.ThemeService;
        _accentBrushes = dependencies.AccentBrushes;
        _quickAccess = dependencies.QuickAccess;
        _clipboard = dependencies.Clipboard;
        _fileOpen = dependencies.FileOpen;
        _folderColors = dependencies.FolderColors;
        _volumeWatcher = dependencies.VolumeWatcher;
        _paneFactory = dependencies.PaneFactory;
        _settingsCoordinator = dependencies.SettingsCoordinator;
        _sidebar = dependencies.Sidebar;
        _commandPalette = dependencies.CommandPalette;
        _tabSession = dependencies.TabSession;
        _operationReporter = dependencies.OperationReporter;
        _undo = dependencies.Undo;
        _dialogs = dependencies.Dialogs;
        OperationReporter = dependencies.OperationReporter;
        _statusCentre = new StatusCentreCoordinator(
            _operationReporter,
            // The archive check shows its own progress and result, which the card would cover.
            () => IsCommandPaletteOpen || IsArchiveCheckOpen,
            attention: dependencies.Attention);
        _statusCentre.PropertyChanged += OnStatusCentrePropertyChanged;
        _homePage = dependencies.HomePage;
        _windowLayout = dependencies.WindowLayout;
        _networkCoordinator = dependencies.NetworkLocations;
        _messenger = dependencies.Messenger;
        _windowHost = dependencies.WindowHost;
        _settingsPage = new SettingsPageViewModel(this, _messenger, _dialogs, _quickAccess.GetPath(KnownFolderKind.Downloads));
        _settingsPage.AttachIndex();
        _batchLogger = dependencies.Logger;
        SpringLoadedDrag = new SpringLoadedDragCoordinator(
            dependencies.DelayScheduler,
            () => Tabs,
            () => SelectedTab,
            tab => SelectedTab = tab,
            () => ActivePane);
        _messenger.Register<MainWindowViewModel, GlobalNavigationRequestMessage>(this, static (r, m) => r.HandleGlobalNavigation(m));
        _messenger.Register<MainWindowViewModel, OpenUrlRequestMessage>(this, static (r, m) => r.OpenUrl(m.Url));
        _messenger.Register<MainWindowViewModel, PinAliasRenameRequestMessage>(this, static (r, m) => r.RenamePinnedItem(m.Path, m.Alias));
        _messenger.Register<MainWindowViewModel, PinAliasRestoreRequestMessage>(this, static (r, m) => r.RestorePinnedItemLabel(m.Path));
        _messenger.Register<MainWindowViewModel, PinMoveRequestMessage>(this, static (r, m) => r.MovePinnedItem(m.Path, m.Delta));
        _messenger.Register<MainWindowViewModel, PinRemoveRequestMessage>(this, static (r, m) => r.UnpinPath(m.Path));
        _undo.Changed += OnHistoryChanged;

        _homePath = _quickAccess.GetPath(KnownFolderKind.Home)
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var settings = GetSettings();
        SidebarWidth = Math.Clamp(settings.SidebarWidth, 200, 450);
        _isSidebarRail = settings.IsSidebarRail;
        ShowHiddenFiles = settings.ShowHiddenFiles;
        ShowFileExtensions = settings.ShowFileExtensions;
        DirectorySort = settings.DirectorySort;
        Theme = settings.Theme;
        _selectedLanguage = UiLanguage.Resolve(settings.UiLanguage);
        Density = settings.Density;
        InterfaceScale = settings.InterfaceScale;
        UiFont = settings.UiFont;
        SizeDisplay = settings.SizeDisplay;
        DefaultViewMode = settings.DefaultViewMode;
        DefaultThumbnailSize = Math.Clamp(settings.DefaultThumbnailSize, PaneViewModel.MinThumbnailSize, PaneViewModel.MaxThumbnailSize);
        DefaultDualPane = settings.DefaultDualPane;
        SwitchToNewTabOnOpen = settings.SwitchToNewTabOnOpen;
        ApplyStartupSettings(settings);
        DefaultSplitOrientation = settings.DefaultSplitOrientation;
        AccentColorArgb = settings.AccentColorArgb;
        LoadKeyboardShortcuts(settings);
        AutoCheckForUpdates = settings.AutoCheckForUpdates;
        UpdateChannel = settings.UpdateChannel;
        _tabOrientation = settings.TabOrientation;
        _showTabPreviews = settings.ShowTabPreviews;
        ApplyInactiveTabReclamation(settings.InactiveTabReclamation);
        TabResources = new TabResourceCoordinator(
            dependencies.DelayScheduler,
            dependencies.UtcClock,
            () => Tabs,
            () => SelectedTab,
            () => OperationReporter.HasActive,
            () => InactiveTabReclamation);
        FolderSync = new FolderSyncViewModel(
            dependencies.FolderTreeSyncEngine,
            dependencies.FileHistory,
            () => IsFolderSyncOpen = false,
            async () =>
            {
                if (SelectedTab is { IsDualPane: true, RightPane: { } right } tab)
                {
                    await tab.LeftPane.RefreshAsync().ConfigureAwait(true);
                    await right.RefreshAsync().ConfigureAwait(true);
                }
            });
        ArchiveCreation = new ArchiveCreationViewModel(
            dependencies.Archives,
            dependencies.FileSystem,
            _dialogs,
            _operationReporter,
            dependencies.FileHistory,
            dependencies.Logger,
            () => IsArchiveCreationOpen = false);
        ArchiveCheck = new ArchiveCheckViewModel(
            dependencies.Archives,
            _dialogs,
            _operationReporter,
            dependencies.Logger,
            () => IsArchiveCheckOpen = false);
        InitializeStorageAnalysis(dependencies);
        DuplicateFiles = new DuplicateFilesViewModel(
            dependencies.DuplicateFileFinder,
            dependencies.FileOperations,
            dependencies.CoordinatorFactory.CreateFileOperationCoordinator(),
            dependencies.OperationReporter,
            dependencies.Dialogs,
            dependencies.Logger,
            () => SizeDisplay,
            OpenDuplicateLocation,
            RefreshVisiblePanesAsync,
            () => IsDuplicateFilesOpen = false);
        InitializePreviewPane(dependencies, settings);

        _accentBrushes.ApplyCustomAccent(AccentColorArgb);
        _themeService.ThemeChanged += OnThemeServiceChanged;

        _homePage.HistoryCleared += OnHistoryCleared;
        _homePage.DrivesChanged += OnDrivesChanged;
        _sidebar.Rebuild(
            _homePage.Volumes,
            settings.PinnedPaths,
            settings.UnpinnedPaths,
            sectionOrder: settings.SidebarSectionOrder,
            collapsedSections: settings.CollapsedSidebarSections,
            hiddenSections: settings.HiddenSidebarSections,
            isRail: _isSidebarRail,
            pinnedItems: settings.PinnedItems);
        _networkCoordinator.AvailabilityChanged += OnNetworkAvailabilityChanged;
        _networkCoordinator.Start(this);

        _folderColors.ColorsChanged += OnFolderColorsChanged;
        _volumeWatcher.VolumesChanged += OnVolumesChanged;
        _volumeWatcher.Start();
        Tabs.CollectionChanged += OnTabsCollectionChanged;
    }

    public static string AppDefaultTerminalGesture => PlatformGestures.Default("Ctrl+OemTilde");

    public IReadOnlyDictionary<string, string> KeyboardShortcuts { get; private set; } = new Dictionary<string, string>();

    public string OpenInTerminalGesture
    {
        get => CommandRegistry.ResolveGesture(CommandRegistry.OpenInTerminalId, this);
        set => SetKeyboardShortcut(CommandRegistry.OpenInTerminalId, value);
    }

    private void LoadKeyboardShortcuts(AppSettings settings)
    {
        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, value) in settings.KeyboardShortcuts ?? [])
            if (value == string.Empty || CommandRegistry.TryParseGesture(value, out _))
                shortcuts[id] = value;
        if (!shortcuts.ContainsKey(CommandRegistry.OpenInTerminalId)
            && settings.OpenInTerminalGesture != "Ctrl+OemTilde"
            && CommandRegistry.TryParseGesture(settings.OpenInTerminalGesture, out _))
        {
            var legacy = settings.OpenInTerminalGesture;
            if (!CommandRegistry.Palette.Any(command => command.Id != CommandRegistry.OpenInTerminalId
                && CommandRegistry.TryParseGesture(command.Gesture, out var assigned)
                && CommandRegistry.TryParseGesture(legacy, out var candidate) && assigned == candidate))
                shortcuts[CommandRegistry.OpenInTerminalId] = legacy;
        }
        KeyboardShortcuts = shortcuts;
        if (settings.OpenInTerminalGesture != "Ctrl+OemTilde")
        {
            _settingsCoordinator.ScheduleSave(persisted =>
            {
                persisted.KeyboardShortcuts ??= new(StringComparer.Ordinal);
                if (shortcuts.TryGetValue(CommandRegistry.OpenInTerminalId, out var terminal))
                    persisted.KeyboardShortcuts.TryAdd(CommandRegistry.OpenInTerminalId, terminal);
                persisted.OpenInTerminalGesture = "Ctrl+OemTilde";
            });
        }
        OnPropertyChanged(nameof(KeyboardShortcuts));
    }

    public void SetKeyboardShortcut(string id, string? gesture, IReadOnlyList<string>? displaced = null)
    {
        if (gesture is { Length: > 0 } && !CommandRegistry.TryParseGesture(gesture, out _))
            return;
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal) { [id] = gesture };
        if (displaced is not null)
            foreach (var other in displaced)
                changes[other] = string.Empty;
        ApplyKeyboardShortcutChanges(changes);
    }

    public void ResetKeyboardShortcuts()
        => ApplyKeyboardShortcutChanges(KeyboardShortcuts.Keys.ToDictionary(id => id, _ => (string?)null));

    private void ApplyKeyboardShortcutChanges(Dictionary<string, string?> changes)
    {
        var next = new Dictionary<string, string>(KeyboardShortcuts);
        foreach (var (id, gesture) in changes)
        {
            if (gesture is null)
                next.Remove(id);
            else
                next[id] = gesture;
        }
        KeyboardShortcuts = next;
        _settingsCoordinator.ScheduleSave(settings =>
        {
            settings.KeyboardShortcuts ??= new(StringComparer.Ordinal);
            foreach (var (id, gesture) in changes)
            {
                if (gesture is null)
                    settings.KeyboardShortcuts.Remove(id);
                else
                    settings.KeyboardShortcuts[id] = gesture;
            }
            if (changes.ContainsKey(CommandRegistry.OpenInTerminalId))
                settings.OpenInTerminalGesture = "Ctrl+OemTilde";
        });
        OnPropertyChanged(nameof(KeyboardShortcuts));
        OnPropertyChanged(nameof(OpenInTerminalGesture));
        RefreshCommandPalette(CommandPaletteQuery);
    }

    [ObservableProperty]
    private bool _autoCheckForUpdates = true;

    partial void OnAutoCheckForUpdatesChanged(bool value)
        => _settingsCoordinator.ScheduleSave(settings => settings.AutoCheckForUpdates = value);

    [ObservableProperty]
    private UpdateChannel _updateChannel = UpdateChannel.Stable;

    partial void OnUpdateChannelChanged(UpdateChannel value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.UpdateChannel = value);

        // A status/URL from the previous channel's check would otherwise linger and
        // point at the wrong release until the user explicitly checks again.
        _settingsPage.ResetUpdateCheckState();
    }

    /// <summary>
    /// Proxies the active pane so one window-level <see cref="KeyBinding"/> works regardless of focus.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenInTerminalFromActivePane))]
    private void OpenInTerminal()
    {
        if (ActivePane is { } pane && pane.OpenInTerminalCommand.CanExecute(null))
            pane.OpenInTerminalCommand.Execute(null);
    }

    private bool CanOpenInTerminalFromActivePane()
    {
        if (IsCommandPaletteOpen || !CanUseGlobalFileShortcuts())
            return false;

        return ActivePane is { } pane
            && pane.OpenInTerminalCommand.CanExecute(null);
    }

    public void InitializeWindow(bool restoreSession, string? initialPath = null)
    {
        _windowLayout.Initialize(restoreSession);

        if (restoreSession)
        {
            RestoreSession();
        }
        else if (!string.IsNullOrWhiteSpace(initialPath))
        {
            var tab = CreateDefaultTab();
            tab.LeftPane.NavigateTo(initialPath);
            AddTab(tab);
            SelectedTab = tab;
        }
        else
        {
            AddTab(CreateDefaultTab());
            SelectedTab = Tabs[0];
        }

        _ = CheckForUpdatesInBackgroundAsync();
    }

    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (!AutoCheckForUpdates)
            return;

        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(true);

        if (_disposed || !AutoCheckForUpdates || _settingsPage.IsCheckingForUpdates)
            return;

        var command = _settingsPage.CheckForUpdatesCommand;
        if (command.CanExecute(null))
            await command.ExecuteAsync(null);

        if (!_disposed && _settingsPage.HasUpdate)
        {
            var wantsDownload = await _dialogs.ConfirmAsync(
                UiStrings.Get("UpdateAvailable"),
                UiStrings.Format("ANewVersionOfHelixExplorerIsAvailable", _settingsPage.UpdateStatus));
            if (!_disposed && wantsDownload)
            {
                OpenSettings();
                _settingsPage.SelectSection(_settingsPage.Sections.First(section => section.Key == "about"));
                if (_settingsPage.AvailableDownloads.Count == 1)
                    await _settingsPage.DownloadUpdateCommand.ExecuteAsync(null);
            }
        }
    }

    public bool ShouldRestoreWindowLayout => _windowLayout.ShouldRestore;

    public void ApplyWindowLayout(Avalonia.Controls.Window window) => _windowLayout.Apply(window);

    public void CaptureWindowLayout(Avalonia.Controls.Window window)
        => _windowLayout.Capture(new WindowLayoutCapture(
            window.Width,
            window.Height,
            window.Position.X,
            window.Position.Y,
            window.WindowState == Avalonia.Controls.WindowState.Maximized,
            SidebarWidth));

    public void SyncSidebarWidth(double width)
    {
        if (IsSidebarCollapsed)
            return;

        var clamped = WindowLayoutCoordinator.ClampSidebarWidth(width);
        if (Math.Abs(clamped - SidebarWidth) <= double.Epsilon)
            return;

        SidebarWidth = clamped;
    }

    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    public ObservableCollection<SidebarItemViewModel> SidebarItems => _sidebar.Items;

    public FileOperationReporter OperationReporter { get; }

    public StatusCentreCoordinator StatusCentre => _statusCentre;

    public bool IsDualPaneActive => SelectedTab?.IsDualPane == true;

    public ObservableCollection<CommandItem> FilteredCommands { get; } = new();

    [ObservableProperty] private bool _isCommandPaletteOpen;

    [ObservableProperty] private string _commandPaletteQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkBannerVisible))]
    private bool _isDiscoveringNetwork;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkBannerVisible))]
    private bool _hasNetworkNotice;

    [ObservableProperty]
    private string _networkBannerText = UiStrings.NetworkDiscoveryBanner;

    public bool IsNetworkBannerVisible => IsDiscoveringNetwork || HasNetworkNotice;

    bool INetworkLocationHost.IsDisposed => _disposed;

    private void OnNetworkAvailabilityChanged(object? sender, EventArgs e)
        => _networkCoordinator.UpdateNotice(this);

    private void NoteNetworkBrowsing(string? path)
        => _networkCoordinator.NoteBrowsing(this, path);

    private void RebuildSidebar()
        => RebuildSidebar(_networkCoordinator.Locations);

    public void RebuildSidebar(IReadOnlyList<NetworkLocationInfo> locations)
    {
        var settings = GetSettings();
        _sidebar.Rebuild(
            _homePage.Volumes,
            settings.PinnedPaths,
            settings.UnpinnedPaths,
            locations,
            ActivePane?.CurrentPath,
            settings.SidebarSectionOrder,
            settings.CollapsedSidebarSections,
            settings.HiddenSidebarSections,
            IsSidebarRail,
            settings.PinnedItems);
        OnPropertyChanged(nameof(HasHiddenSidebarSections));
    }

    private void OnVolumesChanged(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(RefreshDriveLists);

    /// <summary>
    /// Re-queries volumes for the sidebar and home dashboard (device plug/unplug or window activation).
    /// </summary>
    public void RefreshDriveLists()
    {
        if (_disposed)
            return;

        _homePage.RefreshDrives();
    }

    private void OnDrivesChanged(object? sender, EventArgs args) => RebuildSidebar();

    private void OnHistoryCleared(object? sender, EventArgs args)
    {
        _recentPaths.Clear();
        RefreshCommandPalette(CommandPaletteQuery);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePane))]
    [NotifyPropertyChangedFor(nameof(HasMultipleTabs))]
    [NotifyPropertyChangedFor(nameof(IsBrowserTab))]
    [NotifyPropertyChangedFor(nameof(IsSettingsTab))]
    [NotifyPropertyChangedFor(nameof(ShowFileToolbar))]
    [NotifyPropertyChangedFor(nameof(ShowBrowserChrome))]
    private TabViewModel? _selectedTab;

    public bool IsStatusCentreOpen => _statusCentre.IsOpen;

    public bool IsBrowserTab => SelectedTab?.IsBrowserTab ?? true;

    public bool IsSettingsTab => SelectedTab?.IsSettingsTab ?? false;

    public bool ShowFileToolbar => IsBrowserTab && ActivePane?.IsHome != true;

    public bool ShowBrowserChrome => IsBrowserTab;

    [ObservableProperty]
    private string _title = "Helix Explorer";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarColumnWidth))]
    private double _sidebarWidth = 325;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarColumnWidth))]
    [NotifyPropertyChangedFor(nameof(SidebarColumnMinWidth))]
    [NotifyPropertyChangedFor(nameof(SidebarColumnMaxWidth))]
    [NotifyPropertyChangedFor(nameof(ShowVerticalTabsInSidebar))]
    [NotifyPropertyChangedFor(nameof(ShowVerticalTabsRail))]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarColumnWidth))]
    [NotifyPropertyChangedFor(nameof(SidebarColumnMinWidth))]
    [NotifyPropertyChangedFor(nameof(SidebarColumnMaxWidth))]
    [NotifyPropertyChangedFor(nameof(ShowExpandedPinUndo))]
    [NotifyPropertyChangedFor(nameof(ShowRailPinUndo))]
    private bool _isSidebarRail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPinUndo))]
    [NotifyPropertyChangedFor(nameof(ShowExpandedPinUndo))]
    [NotifyPropertyChangedFor(nameof(ShowRailPinUndo))]
    [NotifyPropertyChangedFor(nameof(PendingPinUndoLabel))]
    [NotifyPropertyChangedFor(nameof(PendingPinUndoToolTip))]
    private RemovedPinRecord? _lastRemovedPin;

    internal Task SidebarPinRefresh => _sidebar.PinRefresh;
    public bool HasPendingPinUndo => LastRemovedPin is not null;
    public bool ShowExpandedPinUndo => HasPendingPinUndo && !IsSidebarRail;
    public bool ShowRailPinUndo => HasPendingPinUndo && IsSidebarRail;
    public string? PendingPinUndoLabel => LastRemovedPin is { } removed
        ? UiStrings.FavouriteRemoved(removed.DisplayLabel)
        : null;
    public string? PendingPinUndoToolTip => LastRemovedPin is { } removed
        ? UiStrings.UndoRemoveFavourite(removed.DisplayLabel)
        : null;

    partial void OnIsSidebarRailChanged(bool value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.IsSidebarRail = value);
        RebuildSidebar();
        NotifyVerticalTabSidebarVisibility();
    }

    public bool HasHiddenSidebarSections => GetSettings().HiddenSidebarSections.Count > 0;

    // ColumnDefinition.Width is a GridLength and Avalonia has no double->GridLength conversion; binding a
    // double is silently dropped, leaving the column star-sized up to its MaxWidth regardless of the setting.
    public GridLength SidebarColumnWidth
    {
        get => new(SidebarColumnLayout.Resolve(SidebarWidth, IsSidebarCollapsed, IsSidebarRail).Width, GridUnitType.Pixel);
        set
        {
            if (IsSidebarCollapsed || IsSidebarRail || !value.IsAbsolute || double.IsNaN(value.Value) || value.Value <= 0)
                return;

            SidebarWidth = value.Value;
        }
    }

    public double SidebarColumnMinWidth => SidebarColumnLayout.Resolve(SidebarWidth, IsSidebarCollapsed, IsSidebarRail).MinWidth;

    public double SidebarColumnMaxWidth => SidebarColumnLayout.Resolve(SidebarWidth, IsSidebarCollapsed, IsSidebarRail).MaxWidth;

    public bool HasClosedTab => _closedTabs.Count > 0;

    public event EventHandler? EditPathRequested;

    public event EventHandler? WindowCloseRequested;

    [ObservableProperty]
    private LayoutMode _defaultViewMode = LayoutMode.Details;

    [ObservableProperty]
    private double _defaultThumbnailSize = 72;

    [ObservableProperty]
    private bool _defaultDualPane;

    /// <summary>
    /// Applies to the "Open in new tab" action only; <see cref="NewTabCommand"/> and Settings always
    /// switch, since the user asked for that tab directly.
    /// </summary>
    [ObservableProperty]
    private bool _switchToNewTabOnOpen = true;

    [ObservableProperty]
    private PaneSplitOrientation _defaultSplitOrientation = PaneSplitOrientation.Vertical;

    [ObservableProperty]
    private uint? _accentColorArgb;

    [ObservableProperty]
    private bool _isWindowActive = true;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _showFileExtensions = true;

    [ObservableProperty]
    private DirectorySortMode _directorySort = DirectorySortMode.MixedWithFiles;

    [ObservableProperty]
    private ThemeMode _theme = ThemeMode.System;

    [ObservableProperty]
    private UiLanguage _selectedLanguage = UiLanguage.Choices[0];

    partial void OnSelectedLanguageChanged(UiLanguage value)
        => _settingsCoordinator.ScheduleSave(settings => settings.UiLanguage = value.CultureName);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedUiFontOption))]
    private UiFontFamily _uiFont = UiFontFamily.System;

    public UiFontOption SelectedUiFontOption
    {
        get => UiFontCatalog.Options.FirstOrDefault(option => option.Value == UiFont)
               ?? UiFontCatalog.Options[0];
        set
        {
            if (value is null || value.Value == UiFont)
                return;

            UiFont = value.Value;
        }
    }

    [ObservableProperty]
    private SizeDisplayMode _sizeDisplay = SizeDisplayMode.Binary;

    public event Action<SizeDisplayMode>? SizeDisplayChanged;

    partial void OnShowHiddenFilesChanged(bool value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.ShowHiddenFiles = value);
        ApplyViewSettingsToTabs();
    }

    partial void OnShowFileExtensionsChanged(bool value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.ShowFileExtensions = value);
        ApplyViewSettingsToTabs();
    }

    partial void OnDirectorySortChanged(DirectorySortMode value)
    {
        OnPropertyChanged(nameof(FoldersFirst));
        _settingsCoordinator.ScheduleSave(settings => settings.DirectorySort = value);
        ApplyViewSettingsToTabs();
    }

    public bool FoldersFirst
    {
        get => DirectorySort == DirectorySortMode.FoldersFirst;
        set => DirectorySort = value ? DirectorySortMode.FoldersFirst : DirectorySortMode.MixedWithFiles;
    }

    [ObservableProperty] private LayoutDensity _density;
    [ObservableProperty] private int _interfaceScale = 100;

    public static int[] ScaleOptions { get; } = [90, 100, 110, 125];

    partial void OnDensityChanged(LayoutDensity value)
        => _settingsCoordinator.ScheduleSave(settings => settings.Density = value);

    partial void OnInterfaceScaleChanged(int value)
        => _settingsCoordinator.ScheduleSave(settings => settings.InterfaceScale = value);

    [RelayCommand]
    private void ResetAppearance()
    {
        Theme = ThemeMode.System;
        SelectedLanguage = UiLanguage.Choices[0];
        Density = LayoutDensity.Default;
        InterfaceScale = 100;
        UiFont = UiFontFamily.System;
        AccentColorArgb = null;
    }

    partial void OnThemeChanged(ThemeMode value)
        => _settingsCoordinator.ScheduleSave(settings => settings.Theme = value);

    partial void OnUiFontChanged(UiFontFamily value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.UiFont = value);
        OnPropertyChanged(nameof(SelectedUiFontOption));
    }

    partial void OnSizeDisplayChanged(SizeDisplayMode value)
    {
        _settingsCoordinator.ScheduleSave(settings => settings.SizeDisplay = value);
        SizeDisplayChanged?.Invoke(value);
        RefreshSizeDisplayOnAllPanes();
    }

    partial void OnSidebarWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, 200, 450);
        if (Math.Abs(clamped - value) > double.Epsilon)
        {
            SidebarWidth = clamped;
            return;
        }

        _settingsCoordinator.ScheduleSave(settings => settings.SidebarWidth = value);
        OnPropertyChanged(nameof(SidebarColumnWidth));
    }

    partial void OnDefaultViewModeChanged(LayoutMode value)
        => _settingsCoordinator.ScheduleSave(settings => settings.DefaultViewMode = value);

    partial void OnDefaultThumbnailSizeChanged(double value)
    {
        var clamped = Math.Clamp(value, PaneViewModel.MinThumbnailSize, PaneViewModel.MaxThumbnailSize);
        if (Math.Abs(clamped - value) > double.Epsilon)
        {
            DefaultThumbnailSize = clamped;
            return;
        }

        _settingsCoordinator.ScheduleSave(settings => settings.DefaultThumbnailSize = value);
    }

    partial void OnDefaultDualPaneChanged(bool value)
        => _settingsCoordinator.ScheduleSave(settings => settings.DefaultDualPane = value);

    partial void OnSwitchToNewTabOnOpenChanged(bool value)
        => _settingsCoordinator.ScheduleSave(settings => settings.SwitchToNewTabOnOpen = value);

    partial void OnDefaultSplitOrientationChanged(PaneSplitOrientation value)
        => _settingsCoordinator.ScheduleSave(settings => settings.DefaultSplitOrientation = value);

    partial void OnAccentColorArgbChanged(uint? value)
        => _settingsCoordinator.ScheduleSave(settings => settings.AccentColorArgb = value);

    private void OnThemeServiceChanged(ThemeMode _)
        => _accentBrushes.ApplyCustomAccent(AccentColorArgb);

    private AppSettings GetSettings() => _settingsCoordinator.Load();

    private void FlushSettings() => _settingsCoordinator.Flush();

    private void ApplyViewSettingsToTabs()
    {
        foreach (var tab in Tabs)
            tab.ApplyViewSettings(ShowHiddenFiles, ShowFileExtensions, DirectorySort);
    }

    private void RefreshSizeDisplayOnAllPanes()
    {
        foreach (var tab in Tabs)
        {
            tab.LeftPane.RefreshListingPresentation();
            tab.RightPane?.RefreshListingPresentation();
        }
    }

    public PaneViewModel? ActivePane => SelectedTab?.ActivePane;

    public bool HasMultipleTabs => Tabs.Count > 1;

    private void RestoreSession()
    {
        _tabSession.Restore(
            _recentPaths,
            _homePage.SetRecentFiles,
            () => CreateTab(applyDefaults: false),
            CreateDefaultTab,
            AddTab,
            tab => SelectedTab = tab,
            Tabs,
            RestoreTabGroups);
    }

    public void SaveSession()
        => _tabSession.Save(Tabs, SelectedTab, _recentPaths, _homePage.RecentFilePaths, CaptureTabGroupSnapshots());

    private TabViewModel CreateTab(TabKind kind = TabKind.Browser, bool applyDefaults = true)
    {
        var tab = new TabViewModel(
            _clipboard,
            _fileOpen,
            _paneFactory,
            _homePage,
            kind,
            kind == TabKind.Settings ? _settingsPage : null);
        TabResources.Touch(tab);
        tab.SetHoverToolTipSuppressed(ShowTabPreviews);
        tab.HeaderChanged += OnTabHeaderChanged;
        tab.MoveEarlierRequested += OnTabMoveEarlierRequested;
        tab.MoveLaterRequested += OnTabMoveLaterRequested;
        tab.CloseRequested += OnTabCloseRequested;
        tab.CloseTabsToRightRequested += OnCloseTabsToRightRequested;
        tab.CloseTabsToLeftRequested += OnCloseTabsToLeftRequested;
        tab.CloseOtherTabsRequested += OnCloseOtherTabsRequested;
        tab.DuplicateRequested += OnDuplicateTabRequested;
        tab.LayoutChanged += OnTabLayoutChanged;
        tab.Navigated += OnTabNavigated;
        tab.OpenInNewTabRequested += OnOpenInNewTabRequested;
        tab.OpenFolderSyncRequested += OnOpenFolderSyncRequested;
        tab.PinPathRequested += OnPinPathRequested;
        tab.AnalyzeStorageRequested += OnAnalyzeStorageRequested;
        tab.SelectionChanged += OnTabSelectionChanged;
        tab.SetSelectionActive(IsWindowActive);
        if (applyDefaults)
            ApplyDefaultTabLayout(tab);
        return tab;
    }

    private void ApplyDefaultTabLayout(TabViewModel tab)
    {
        tab.LeftPane.SetViewMode(DefaultViewMode);
        tab.LeftPane.ThumbnailSize = DefaultThumbnailSize;
        if (DefaultDualPane && !tab.IsDualPane)
            tab.ToggleDualPaneCommand.Execute(null);
    }

    partial void OnIsWindowActiveChanged(bool value)
    {
        if (value)
        {
            _networkCoordinator.RefreshAvailability();
            _networkCoordinator.UpdateNotice(this);
        }

        foreach (var tab in Tabs)
            tab.SetSelectionActive(value);
    }

    private void OnOpenInNewTabRequested(object? sender, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var tab = CreateTab();
        tab.LeftPane.NavigateTo(path);
        AddTab(tab);

        if (SwitchToNewTabOnOpen)
            SelectedTab = tab;
    }

    private TabViewModel CreateDefaultTab()
    {
        var tab = CreateTab();
        tab.LeftPane.NavigateToHome();
        return tab;
    }

    private void AddTab(TabViewModel tab)
    {
        tab.ApplyViewSettings(ShowHiddenFiles, ShowFileExtensions, DirectorySort);
        Tabs.Add(tab);
        OnPropertyChanged(nameof(HasMultipleTabs));
    }

    [RelayCommand]
    private void NewTab()
    {
        var tab = CreateDefaultTab();
        AddTab(tab);
        SelectedTab = tab;
    }

    [RelayCommand]
    private void CloseTab(TabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is not null && Tabs.Contains(tab))
            RememberClosedTab(tab);
        SelectedTab = _tabSession.CloseTab(
            Tabs,
            tab,
            SelectedTab,
            DetachTab,
            CreateDefaultTab,
            AddTab);
        OnPropertyChanged(nameof(HasMultipleTabs));
        NotifyClosedTabsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanReopenClosedTab))]
    private void ReopenClosedTab()
    {
        var snapshot = _closedTabs.TryPop();
        if (snapshot is null)
        {
            NotifyClosedTabsChanged();
            return;
        }

        OpenTabSnapshot(snapshot);
        NotifyClosedTabsChanged();
    }

    private bool CanReopenClosedTab() => HasClosedTab && !TextInputFocus.IsActive();

    private void RememberClosedTab(TabViewModel? tab)
    {
        if (tab is { IsBrowserTab: true })
            _closedTabs.Push(tab.CreateSnapshot());
    }

    private void OpenTabSnapshot(HelixExplorer.Core.Session.TabSnapshot snapshot)
    {
        var tab = CreateTab(applyDefaults: false);
        AddTab(tab);
        tab.RestoreFrom(snapshot);
        SelectedTab = tab;
    }

    private void OnDuplicateTabRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel { IsBrowserTab: true } tab && Tabs.Contains(tab))
            OpenTabSnapshot(tab.CreateSnapshot());
    }

    private void NotifyClosedTabsChanged()
    {
        OnPropertyChanged(nameof(HasClosedTab));
        ReopenClosedTabCommand.NotifyCanExecuteChanged();
    }

    private void DetachTab(TabViewModel tab)
    {
        tab.HeaderChanged -= OnTabHeaderChanged;
        tab.MoveEarlierRequested -= OnTabMoveEarlierRequested;
        tab.MoveLaterRequested -= OnTabMoveLaterRequested;
        tab.CloseRequested -= OnTabCloseRequested;
        tab.CloseTabsToRightRequested -= OnCloseTabsToRightRequested;
        tab.CloseTabsToLeftRequested -= OnCloseTabsToLeftRequested;
        tab.CloseOtherTabsRequested -= OnCloseOtherTabsRequested;
        tab.DuplicateRequested -= OnDuplicateTabRequested;
        tab.LayoutChanged -= OnTabLayoutChanged;
        tab.Navigated -= OnTabNavigated;
        tab.OpenInNewTabRequested -= OnOpenInNewTabRequested;
        tab.OpenFolderSyncRequested -= OnOpenFolderSyncRequested;
        tab.PinPathRequested -= OnPinPathRequested;
        tab.AnalyzeStorageRequested -= OnAnalyzeStorageRequested;
        tab.SelectionChanged -= OnTabSelectionChanged;
    }

    [RelayCommand]
    private void CloseSelectedTab() => CloseTab(SelectedTab);

    [RelayCommand]
    private void SelectNextTab() => CycleSelectedTab(1);

    [RelayCommand]
    private void SelectPreviousTab() => CycleSelectedTab(-1);

    public void CycleSelectedTab(int delta)
        => SelectedTab = _tabSession.CycleSelectedTab(Tabs, SelectedTab, delta);

    private void OnTabCloseRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            CloseTab(tab);
    }

    private void OnCloseTabsToRightRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            CloseTabsToRight(tab);
    }

    private void OnCloseTabsToLeftRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            CloseTabsToLeft(tab);
    }

    private void OnCloseOtherTabsRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            CloseOtherTabs(tab);
    }

    private void CloseTabsToRight(TabViewModel anchor)
        => CloseTabs(Range(anchor, after: true), anchor);

    private void CloseTabsToLeft(TabViewModel anchor)
        => CloseTabs(Range(anchor, after: false), anchor);

    private void CloseOtherTabs(TabViewModel anchor)
        => CloseTabs(Tabs.Where(t => !ReferenceEquals(t, anchor)).ToList(), anchor);

    private IReadOnlyList<TabViewModel> Range(TabViewModel anchor, bool after)
    {
        var index = Tabs.IndexOf(anchor);
        return index < 0
            ? []
            : after
                ? Tabs.Skip(index + 1).ToList()
                : Tabs.Take(index).ToList();
    }

    private void CloseTabs(IReadOnlyList<TabViewModel> closing, TabViewModel anchor)
    {
        if (closing.Count == 0 || !Tabs.Contains(anchor))
            return;

        foreach (var tab in closing)
        {
            if (tab.IsPinned)
                continue;

            RememberClosedTab(tab);
            Tabs.Remove(tab);
            DetachTab(tab);
            tab.Dispose();
        }

        if (SelectedTab is null || !Tabs.Contains(SelectedTab))
            SelectedTab = anchor;

        OnPropertyChanged(nameof(HasMultipleTabs));
        NotifyClosedTabsChanged();
    }

    /// <summary>Reorders a tab within the strip without changing the active tab.</summary>
    public void MoveTab(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Tabs.Count
            || toIndex < 0 || toIndex >= Tabs.Count
            || fromIndex == toIndex)
            return;

        // The tab strip ListBox sees Move as remove + insert, drops its selection and writes null back through the
        // SelectedTab binding. Left like that, the content host loses its DataContext and every IsVisible binding
        // under it falls back to true, drawing the settings page and both panes over each other.
        var selected = SelectedTab;
        Tabs.Move(fromIndex, toIndex);
        if (selected is not null && !ReferenceEquals(SelectedTab, selected))
            SelectedTab = selected;
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => RefreshTabHeaders();

    private void OnTabHeaderChanged(object? sender, EventArgs e) => RefreshTabHeaders();

    private void RefreshTabHeaders()
    {
        var first = Tabs.FirstOrDefault(t => !t.IsPinned);
        var last = Tabs.LastOrDefault(t => !t.IsPinned);
        var left = first is null ? Tabs.Count : Tabs.IndexOf(first);
        var right = last is null ? -1 : Tabs.IndexOf(last);
        TabTitles.Refresh(Tabs);
        UpdateWindowTitle();
        for (var i = 0; i < Tabs.Count; i++)
        {
            var tab = Tabs[i];
            tab.HasTabsToLeft = i > left;
            tab.HasTabsToRight = i < right;
            tab.HasOtherTabs = tab.HasTabsToLeft || tab.HasTabsToRight;
        }
        RebuildTabViews();
    }

    private void OnTabLayoutChanged(object? sender, EventArgs e) => NotifyLayoutChrome();

    private void OnTabNavigated(object? sender, EventArgs e)
    {
        if (sender is not TabViewModel tab || !ReferenceEquals(tab, SelectedTab))
            return;

        NoteNetworkBrowsing(tab.ActivePane?.CurrentPath);
        NoteNetworkBrowsing(tab.LeftPane.CurrentPath);
        if (tab.IsDualPane)
            NoteNetworkBrowsing(tab.RightPane?.CurrentPath);

        RecordRecent(tab.ActivePane?.CurrentPath);
        SyncChromeToActivePane();
        RebuildTabViews();
    }

    private void OnTabSelectionChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, SelectedTab))
            return;

        NotifyGlobalFileCommandsCanExecuteChanged();
        RefreshPreviewPane();
    }

    partial void OnSelectedTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (newValue?.IsBrowserTab == true)
            _lastBrowserTab = newValue;

        HideTabPreview();
        PendingTabReactivation = TabResources.HandleTabActivatedAsync(oldValue, newValue);
        FireAndForgetSafe.Run(PendingTabReactivation, _batchLogger);
        SyncChromeToActivePane();
        NotifyGlobalFileCommandsCanExecuteChanged();
        OnPropertyChanged(nameof(IsDualPaneActive));
        RebuildTabViews();
    }

    partial void OnCommandPaletteQueryChanged(string value) => RefreshCommandPalette(value);

    private void RefreshCommandPalette(string query)
        => _commandPalette.FilterInto(FilteredCommands, query, _recentPaths, this);

    private void RecordRecent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || string.Equals(path, PaneConstants.HomeRoute, StringComparison.Ordinal))
            return;

        _recentPaths.RemoveAll(p => PathUtilities.PathsEqual(p, path));
        _recentPaths.Insert(0, path);
        if (_recentPaths.Count > 12)
            _recentPaths.RemoveAt(_recentPaths.Count - 1);
    }

    private TabViewModel GetOrCreateBrowserTab()
    {
        if (SelectedTab?.IsBrowserTab == true)
            return SelectedTab;

        if (_lastBrowserTab is not null && Tabs.Contains(_lastBrowserTab))
        {
            SelectedTab = _lastBrowserTab;
            return _lastBrowserTab;
        }

        var existing = Tabs.FirstOrDefault(t => t.IsBrowserTab);
        if (existing is not null)
        {
            SelectedTab = existing;
            return existing;
        }

        var tab = CreateDefaultTab();
        AddTab(tab);
        SelectedTab = tab;
        return tab;
    }

    private void NavigateActivePane(Action<PaneViewModel> navigate)
    {
        navigate(GetOrCreateBrowserTab().ActivePane);
    }

    public void NavigateActive(string path) => NavigateActivePane(pane => pane.NavigateTo(path));

    [RelayCommand]
    private void ToggleCommandPalette()
    {
        IsCommandPaletteOpen = !IsCommandPaletteOpen;
        if (!IsCommandPaletteOpen)
            return;

        _statusCentre.Close();
        foreach (var tab in Tabs.Where(t => t.IsBrowserTab))
            RecordRecent(tab.ActivePane?.CurrentPath);

        CommandPaletteQuery = string.Empty;
        RefreshCommandPalette(string.Empty);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        IsCommandPaletteOpen = false;
        var existing = Tabs.FirstOrDefault(t => t.IsSettingsTab);
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var tab = CreateTab(TabKind.Settings);
        AddTab(tab);
        SelectedTab = tab;
    }

    [RelayCommand]
    private void CloseSettings()
    {
        var settingsTab = SelectedTab?.IsSettingsTab == true
            ? SelectedTab
            : Tabs.FirstOrDefault(t => t.IsSettingsTab);

        if (settingsTab is not null)
            CloseTab(settingsTab);
    }

    [RelayCommand]
    private void ToggleStatusCentre() => _statusCentre.Toggle();

    [RelayCommand]
    private void CloseStatusCentre() => _statusCentre.Close();

    [RelayCommand]
    private void OpenStatusDestination(string? destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            return;

        if (ActivePane is { } pane && SelectedTab?.IsBrowserTab == true)
        {
            pane.NavigateTo(destinationPath);
        }
        else
        {
            NewTabCommand.Execute(null);
            SelectedTab?.LeftPane.NavigateTo(destinationPath);
        }

        _statusCentre.Close();
    }

    [RelayCommand]
    private async Task UndoFromStatusCentreAsync()
    {
        if (OperationReporter.IsBusy || !_undo.CanUndo)
            return;

        await UndoCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task RetryFailedOperationAsync(OperationEntry? entry)
        => RetryFailedOperationCoreAsync(entry, pathChecker: null);

    internal async Task<FileOperationRetryRequest?> RetryFailedOperationCoreAsync(
        OperationEntry? entry,
        IRetryPathChecker? pathChecker = null)
    {
        if (entry?.RetryRequest is not { HasRetryableFailures: true } original || OperationReporter.IsBusy)
            return null;

        var plan = FileOperationRetryPlanner.PrepareRetry(original, pathChecker);
        if (plan.EligibleSources.Count == 0)
        {
            var preflightErrors = plan.PreflightIssues
                .Select(i => $"{Path.GetFileName(i.SourcePath)}: {i.Reason}")
                .ToList();
            var preflightReconciled = FileOperationRetryPlanner.ReconcileOutcome(original, plan, FileOperationResult.Empty);
            OperationReporter.RemoveCompleted(entry);
            OperationReporter.Fail(
                UiStrings.Get("NoFailedItemsCouldBeRetried"),
                preflightErrors,
                original.DestinationDirectory,
                preflightReconciled);
            return preflightReconciled;
        }

        var kind = plan.Kind;
        var destination = plan.DestinationDirectory ?? string.Empty;
        OperationReporter.Begin(
            kind,
            plan.EligibleSources.Count,
            UiStrings.Format(plan.EligibleSources.Count == 1 ? "RetryingFailedItemsOne" : "RetryingFailedItemsOther", plan.EligibleSources.Count),
            sourceSummary: plan.EligibleSources.Count == 1
                ? Path.GetFileName(plan.EligibleSources[0])
                : UiStrings.Format("FailedItems", plan.EligibleSources.Count),
            destinationPath: destination);

        FileOperationResult retryResult;
        try
        {
            var progress = new Progress<FileOperationProgress>(OperationReporter.Report);
            var conflicts = FileOperationUiHelper.CreateConflictResolver(_dialogs);
            var ct = OperationReporter.CancellationToken;

            retryResult = kind switch
            {
                FileOperationKind.Copy => await _batchOperations.CopyAsync(
                    plan.EligibleSources, destination, progress, conflicts, ct, OperationReporter).ConfigureAwait(true),
                FileOperationKind.Move => await _batchOperations.MoveAsync(
                    plan.EligibleSources, destination, progress, conflicts, ct, OperationReporter).ConfigureAwait(true),
                FileOperationKind.Delete => await _batchOperations.DeleteAsync(
                    plan.EligibleSources, permanently: false, progress, ct, OperationReporter).ConfigureAwait(true),
                _ => FileOperationResult.Empty,
            };
        }
        catch (OperationCanceledException)
        {
            OperationReporter.Cancelled(UiStrings.OperationCancelled);
            return null;
        }
        catch (Exception ex)
        {
            OperationReporter.Fail(UiStrings.Format("RetryFailed", ex.Message), [ex.Message], destination, original);
            return original;
        }

        if (retryResult.Changes.Count > 0 && kind is FileOperationKind.Copy or FileOperationKind.Move)
        {
            _batchHistory.Push(new FileOperationBatch(
                kind == FileOperationKind.Move ? UndoableOperationKind.Move : UndoableOperationKind.Copy,
                kind == FileOperationKind.Move
                    ? UiStrings.UndoMoveDescription(retryResult.Changes.Count)
                    : UiStrings.UndoCopyDescription(retryResult.Changes.Count),
                retryResult.Changes));
        }

        var reconciled = FileOperationRetryPlanner.ReconcileOutcome(original, plan, retryResult);
        OperationReporter.RemoveCompleted(entry);

        if (reconciled.FailedCount > 0)
        {
            var remainingErrors = reconciled.Outcomes
                .Where(o => o.Status == FileOperationItemStatus.Failed)
                .Select(o => $"{o.DisplayName}: {o.Reason ?? UiStrings.Get("Failed")}")
                .ToList();
            if (reconciled.SucceededCount > 0)
            {
                OperationReporter.CompletePartial(
                    kind,
                    reconciled.SucceededCount,
                    reconciled.FailedCount,
                    UiStrings.Format("RetryFinishedSucceededFailed", reconciled.SucceededCount, reconciled.FailedCount),
                    remainingErrors,
                    destination,
                    canUndo: retryResult.Changes.Count > 0,
                    retryRequest: reconciled);
            }
            else
            {
                OperationReporter.Fail(
                    UiStrings.Format(reconciled.FailedCount == 1 ? "RetryFailedForItemsOne" : "RetryFailedForItemsOther", reconciled.FailedCount),
                    remainingErrors,
                    destination,
                    retryRequest: reconciled);
            }
        }
        else
        {
            var summaryMessage = reconciled.SkippedCount > 0
                ? UiStrings.Format("RetryCompleteSucceededSkipped", reconciled.SucceededCount, reconciled.SkippedCount)
                : UiStrings.Format("RetryCompleteSucceeded", reconciled.SucceededCount);
            OperationReporter.Complete(
                kind,
                reconciled.SucceededCount,
                summaryMessage,
                destination,
                canUndo: retryResult.Changes.Count > 0,
                retryRequest: reconciled);
        }

        if (ActivePane is { } pane && SelectedTab?.IsBrowserTab == true)
            await pane.RefreshAsync().ConfigureAwait(true);

        return reconciled;
    }

    private void OnStatusCentrePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
            return;

        if (e.PropertyName == nameof(StatusCentreCoordinator.IsOpen))
            OnPropertyChanged(nameof(IsStatusCentreOpen));
    }

    [RelayCommand]
    private void ExecuteCommand(CommandItem? command)
    {
        if (command?.Execute is null)
            return;

        command.Execute(this);
        IsCommandPaletteOpen = false;
    }

    private void OnFolderColorsChanged(object? sender, EventArgs e)
    {
        _sidebar.NotifyFolderColorsChanged();

        foreach (var tab in Tabs)
            tab.RefreshFolderColorBindings();
    }

    private void UpdateWindowTitle()
    {
        Title = SelectedTab is null || string.IsNullOrEmpty(SelectedTab.Title)
            ? "Helix Explorer"
            : $"{SelectedTab.Title} - Helix Explorer";
    }

    private void SyncChromeToActivePane()
    {
        var path = SelectedTab?.ActivePane?.CurrentPath ?? string.Empty;
        UpdateSidebarSelection(path);
        RefreshHomeDashboard();
        UpdateWindowTitle();
        OnPropertyChanged(nameof(ActivePane));
        OnPropertyChanged(nameof(IsDualPaneActive));
        OnPropertyChanged(nameof(IsBrowserTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(ShowFileToolbar));
        OnPropertyChanged(nameof(ShowBrowserChrome));
        OnPropertyChanged(nameof(IsPreviewPaneVisible));
        OnPropertyChanged(nameof(IsRecycleBinActive));
        NotifyGlobalFileCommandsCanExecuteChanged();
        NotifyLayoutChrome();
        RefreshPreviewPane();
    }

    public bool IsRecycleBinActive => ActivePane?.IsRecycleBin == true;

    public bool IsDetailsViewActive => ActivePane?.IsDetailsView == true;
    public bool IsListViewActive => ActivePane?.IsListView == true;
    public bool IsGridViewActive => ActivePane?.IsGridView == true;
    public bool IsMillerViewActive => ActivePane?.IsMillerView == true;

    public double ActiveThumbnailSize
    {
        get => ActivePane?.ThumbnailSize ?? DefaultThumbnailSize;
        set
        {
            if (ActivePane is null)
                return;

            ActivePane.ThumbnailSize = value;
            OnPropertyChanged();
        }
    }

    private void NotifyLayoutChrome()
    {
        OnPropertyChanged(nameof(IsDetailsViewActive));
        OnPropertyChanged(nameof(IsListViewActive));
        OnPropertyChanged(nameof(IsGridViewActive));
        OnPropertyChanged(nameof(IsMillerViewActive));
        OnPropertyChanged(nameof(ActiveThumbnailSize));
        OnPropertyChanged(nameof(GroupButtonToolTip));
    }

    public string GroupButtonToolTip => IsGridViewActive ? UiStrings.Get("Group2") : UiStrings.Get("AvailableInGridView");

    private void RefreshHomeDashboard()
        => RefreshHomeDashboard(_networkCoordinator.Locations);

    public void RefreshHomeDashboard(IReadOnlyList<NetworkLocationInfo> locations)
    {
        _homePage.SetRecentFolders(_recentPaths);
        _homePage.SetNetworkLocations(locations);
    }

    private void HandleGlobalNavigation(GlobalNavigationRequestMessage message)
    {
        var path = message.Path;
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (PathUtilities.PathsEqual(path, _homePath))
        {
            NavigateActivePane(pane => pane.NavigateToHome());
            return;
        }

        NavigateActivePane(pane => pane.NavigateTo(path));
    }

    private void NotifyGlobalFileCommandsCanExecuteChanged()
    {
        CutCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        DeletePermanentlyCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        SelectAllCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        InvertSelectionCommand.NotifyCanExecuteChanged();
        CopyPathCommand.NotifyCanExecuteChanged();
        PinCurrentFolderCommand.NotifyCanExecuteChanged();
        OpenInTerminalCommand.NotifyCanExecuteChanged();
        RestoreFromRecycleBinCommand.NotifyCanExecuteChanged();
        EmptyRecycleBinCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        CopyToOtherPaneCommand.NotifyCanExecuteChanged();
        MoveToOtherPaneCommand.NotifyCanExecuteChanged();
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
        EditPathCommand.NotifyCanExecuteChanged();
        ShowPropertiesCommand.NotifyCanExecuteChanged();
        ReopenClosedTabCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleDualPane()
    {
        SelectedTab?.ToggleDualPaneCommand.Execute(null);
        OnPropertyChanged(nameof(IsDualPaneActive));
        NotifyGlobalFileCommandsCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void ToggleSidebarRail()
    {
        if (IsSidebarCollapsed)
            IsSidebarCollapsed = false;
        IsSidebarRail = !IsSidebarRail;
    }

    [RelayCommand]
    private void ToggleSidebarSectionCollapsed(string? sectionId)
    {
        if (string.IsNullOrWhiteSpace(sectionId))
            return;

        var settings = GetSettings();
        var collapsed = new List<string>(settings.CollapsedSidebarSections);
        if (!collapsed.RemoveAll(id => string.Equals(id, sectionId, StringComparison.OrdinalIgnoreCase)).Equals(0))
        {
            // Removed — now expanded.
        }
        else
        {
            collapsed.Add(sectionId.ToLowerInvariant());
        }

        settings.CollapsedSidebarSections = collapsed;
        _settingsCoordinator.ScheduleSave(s => s.CollapsedSidebarSections = [.. collapsed]);
        RebuildSidebar();
    }

    [RelayCommand]
    private void MoveSidebarSectionUp(string? sectionId) => MoveSidebarSection(sectionId, -1);

    [RelayCommand]
    private void MoveSidebarSectionDown(string? sectionId) => MoveSidebarSection(sectionId, 1);

    public void MoveSidebarSection(string? sectionId, int delta)
    {
        if (string.IsNullOrWhiteSpace(sectionId))
            return;

        var settings = GetSettings();
        var order = SidebarSectionIds.NormalizeOrder(settings.SidebarSectionOrder);
        var index = order.FindIndex(id => string.Equals(id, sectionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + delta < 0 || index + delta >= order.Count)
            return;

        var item = order[index];
        order.RemoveAt(index);
        order.Insert(index + delta, item);
        settings.SidebarSectionOrder = order;
        _settingsCoordinator.ScheduleSave(s => s.SidebarSectionOrder = [.. order]);
        RebuildSidebar();
    }

    public void ReorderSidebarSection(string sourceSectionId, string targetSectionId)
    {
        if (string.IsNullOrWhiteSpace(sourceSectionId) ||
            string.IsNullOrWhiteSpace(targetSectionId) ||
            string.Equals(sourceSectionId, targetSectionId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var settings = GetSettings();
        var order = SidebarSectionIds.NormalizeOrder(settings.SidebarSectionOrder);
        var sourceIndex = order.FindIndex(id => string.Equals(id, sourceSectionId, StringComparison.OrdinalIgnoreCase));
        var targetIndex = order.FindIndex(id => string.Equals(id, targetSectionId, StringComparison.OrdinalIgnoreCase));
        if (sourceIndex < 0 || targetIndex < 0)
            return;

        var item = order[sourceIndex];
        order.RemoveAt(sourceIndex);
        order.Insert(targetIndex, item);
        settings.SidebarSectionOrder = order;
        _settingsCoordinator.ScheduleSave(s => s.SidebarSectionOrder = [.. order]);
        RebuildSidebar();
    }

    [RelayCommand]
    private void HideSidebarSection(string? sectionId)
    {
        if (string.IsNullOrWhiteSpace(sectionId))
            return;

        var settings = GetSettings();
        var hidden = new List<string>(settings.HiddenSidebarSections);
        if (!hidden.Contains(sectionId, StringComparer.OrdinalIgnoreCase))
            hidden.Add(sectionId.ToLowerInvariant());

        settings.HiddenSidebarSections = hidden;
        _settingsCoordinator.ScheduleSave(s => s.HiddenSidebarSections = [.. hidden]);
        RebuildSidebar();
    }

    [RelayCommand]
    private void ResetSidebarSections()
    {
        var settings = GetSettings();
        settings.SidebarSectionOrder = [];
        settings.CollapsedSidebarSections = [];
        settings.HiddenSidebarSections = [];
        _settingsCoordinator.ScheduleSave(s =>
        {
            s.SidebarSectionOrder = [];
            s.CollapsedSidebarSections = [];
            s.HiddenSidebarSections = [];
        });
        RebuildSidebar();
    }

    public IReadOnlyList<string> GetSidebarSectionOrder()
        => SidebarSectionIds.NormalizeOrder(GetSettings().SidebarSectionOrder);

    public bool IsSidebarSectionVisible(string sectionId)
        => !GetSettings().HiddenSidebarSections.Contains(sectionId, StringComparer.OrdinalIgnoreCase);

    public void SetSidebarSectionVisible(string sectionId, bool visible)
    {
        if (string.IsNullOrWhiteSpace(sectionId))
            return;

        var settings = GetSettings();
        var hidden = new List<string>(settings.HiddenSidebarSections);
        if (visible)
            hidden.RemoveAll(id => string.Equals(id, sectionId, StringComparison.OrdinalIgnoreCase));
        else if (!hidden.Contains(sectionId, StringComparer.OrdinalIgnoreCase))
            hidden.Add(sectionId.ToLowerInvariant());

        settings.HiddenSidebarSections = hidden;
        _settingsCoordinator.ScheduleSave(s => s.HiddenSidebarSections = [.. hidden]);
        RebuildSidebar();
    }

    public event EventHandler? ToolbarLayoutChanged;

    public IReadOnlyList<string> GetToolbarCommandOrder()
        => ToolbarLayoutCatalog.NormalizeOrder(GetSettings().ToolbarCommandOrder);

    public bool IsToolbarCommandVisible(string commandId)
        => !GetSettings().HiddenToolbarCommands.Contains(commandId, StringComparer.Ordinal);

    public void SetToolbarCommandVisible(string commandId, bool visible)
    {
        if (string.IsNullOrWhiteSpace(commandId))
            return;

        var settings = GetSettings();
        var hidden = new List<string>(settings.HiddenToolbarCommands);
        if (visible)
            hidden.RemoveAll(id => string.Equals(id, commandId, StringComparison.Ordinal));
        else if (!hidden.Any(id => string.Equals(id, commandId, StringComparison.Ordinal)))
            hidden.Add(commandId);

        settings.HiddenToolbarCommands = hidden;
        _settingsCoordinator.ScheduleSave(s => s.HiddenToolbarCommands = [.. hidden]);
        ToolbarLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MoveToolbarCommand(string commandId, int delta)
    {
        if (string.IsNullOrWhiteSpace(commandId) || delta == 0)
            return;

        var settings = GetSettings();
        var order = ToolbarLayoutCatalog.NormalizeOrder(settings.ToolbarCommandOrder);
        var index = order.FindIndex(id => string.Equals(id, commandId, StringComparison.Ordinal));
        if (index < 0 || index + delta < 0 || index + delta >= order.Count)
            return;

        var item = order[index];
        order.RemoveAt(index);
        order.Insert(index + delta, item);
        settings.ToolbarCommandOrder = order;
        _settingsCoordinator.ScheduleSave(s => s.ToolbarCommandOrder = [.. order]);
        ToolbarLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ReorderToolbarCommand(string sourceCommandId, string targetCommandId)
    {
        if (string.IsNullOrWhiteSpace(sourceCommandId)
            || string.IsNullOrWhiteSpace(targetCommandId)
            || string.Equals(sourceCommandId, targetCommandId, StringComparison.Ordinal))
        {
            return;
        }

        var settings = GetSettings();
        var order = ToolbarLayoutCatalog.NormalizeOrder(settings.ToolbarCommandOrder);
        var sourceIndex = order.FindIndex(id => string.Equals(id, sourceCommandId, StringComparison.Ordinal));
        var targetIndex = order.FindIndex(id => string.Equals(id, targetCommandId, StringComparison.Ordinal));
        if (sourceIndex < 0 || targetIndex < 0)
            return;

        var item = order[sourceIndex];
        order.RemoveAt(sourceIndex);
        order.Insert(targetIndex, item);
        settings.ToolbarCommandOrder = order;
        _settingsCoordinator.ScheduleSave(s => s.ToolbarCommandOrder = [.. order]);
        ToolbarLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ResetToolbarLayout()
    {
        var settings = GetSettings();
        settings.ToolbarCommandOrder = [];
        settings.HiddenToolbarCommands = [];
        _settingsCoordinator.ScheduleSave(s =>
        {
            s.ToolbarCommandOrder = [];
            s.HiddenToolbarCommands = [];
        });
        ToolbarLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool CanGoBack()
        => !TextInputFocus.IsActive() && ActivePane?.GoBackCommand.CanExecute(null) == true;

    private bool CanGoForward()
        => !TextInputFocus.IsActive() && ActivePane?.GoForwardCommand.CanExecute(null) == true;

    private bool CanGoUp()
        => !TextInputFocus.IsActive() && ActivePane?.GoUpCommand.CanExecute(null) == true;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        if (ActivePane?.GoBackCommand.CanExecute(null) == true)
            ActivePane.GoBackCommand.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward()
    {
        if (ActivePane?.GoForwardCommand.CanExecute(null) == true)
            ActivePane.GoForwardCommand.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        if (ActivePane?.GoUpCommand.CanExecute(null) == true)
            ActivePane.GoUpCommand.Execute(null);
    }

    private bool CanEditPath()
        => !TextInputFocus.IsActive()
           && ActivePane is not null;

    [RelayCommand(CanExecute = nameof(CanEditPath))]
    private void EditPath()
    {
        if (ActivePane is not { } pane)
            return;

        pane.BeginEditPath();
        EditPathRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task NewWindow()
    {
        var pane = ActivePane;
        var path = pane is { IsHome: false } && !string.IsNullOrWhiteSpace(pane.CurrentPath)
            ? pane.CurrentPath
            : null;
        await _windowHost.OpenWindowAsync(path, restoreSession: false).ConfigureAwait(true);
    }

    private bool CanShowProperties()
        => !TextInputFocus.IsActive() && ActivePane?.ShowPropertiesCommand.CanExecute(null) == true;

    [RelayCommand(CanExecute = nameof(CanShowProperties))]
    private void ShowProperties()
    {
        var command = ActivePane?.ShowPropertiesCommand;
        if (command?.CanExecute(null) == true)
            command.Execute(null);
    }

    [RelayCommand]
    private void CloseWindow() => WindowCloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ToggleFilter() => FocusFilter();

    [RelayCommand]
    private void FocusFilter() => SelectedTab?.ActivePane?.EnterFilterModeCommand.Execute(null);

    [RelayCommand]
    private void FocusSearch() => SelectedTab?.ActivePane?.EnterSearchModeCommand.Execute(null);

    private bool CanUseGlobalFileShortcuts() => !TextInputFocus.IsActive() && ActivePane is not { IsRenaming: true };

    [RelayCommand]
    private void SetViewMode(LayoutMode mode) => SelectedTab?.ActivePane?.SetViewModeCommand.Execute(mode);

    private bool CanCutSelection() => CanUseGlobalFileShortcuts() && ActivePane?.HasSelectionForOps == true;

    private bool CanCopySelection() => CanUseGlobalFileShortcuts() && ActivePane?.HasSelectionForOps == true;

    private bool CanDeleteSelection() => CanUseGlobalFileShortcuts() && ActivePane?.HasSelectionForDelete == true;

    private bool CanDeletePermanentlySelection() => CanUseGlobalFileShortcuts() && ActivePane?.HasSelectionForDeletePerm == true;

    private bool CanRenameSelection() => CanUseGlobalFileShortcuts() && ActivePane?.HasSelectionForOps == true;

    private bool CanPasteSelection() => CanUseGlobalFileShortcuts() && ActivePane?.CanCreateFolderHere == true;

    private bool CanCreateFolder() => CanUseGlobalFileShortcuts() && ActivePane?.CanCreateFolderHere == true;

    private bool CanSelectAllEntries() => CanUseGlobalFileShortcuts() && ActivePane?.CanSelectAllHere == true;

    private bool CanClearSelection()
        => CanUseGlobalFileShortcuts() && ActivePane is { SelectedCount: > 0 };

    private bool CanInvertSelection() => CanSelectAllEntries();

    private bool CanCopyPathSelection() => CanUseGlobalFileShortcuts() && ActivePane?.CanCopyPath() == true;

    private bool CanPinCurrentFolder()
    {
        var path = ActivePane?.CurrentPath;
        if (string.IsNullOrEmpty(path) || ActivePane?.IsArchive == true)
            return false;

        return _sidebar.CanPinPath(path, GetSettings());
    }

    [RelayCommand(CanExecute = nameof(CanCutSelection))]
    private void Cut() => SelectedTab?.ActivePane?.CutCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(CanCopySelection))]
    private void Copy() => SelectedTab?.ActivePane?.CopyCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(CanPasteSelection))]
    private void Paste() => SelectedTab?.ActivePane?.PasteCommand.Execute(null);

    // RelayCommand.Execute skips CanExecute, and the command palette invokes these directly, so the
    // pane command is re-checked here to keep archives and shell folders from running a delete.
    [RelayCommand(CanExecute = nameof(CanDeleteSelection))]
    private void Delete()
    {
        var command = SelectedTab?.ActivePane?.DeleteCommand;
        if (command?.CanExecute(null) == true)
            command.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(CanDeletePermanentlySelection))]
    private void DeletePermanently()
    {
        var command = SelectedTab?.ActivePane?.DeletePermanentlyCommand;
        if (command?.CanExecute(null) == true)
            command.Execute(null);
    }

    private bool CanCopyToOtherPane()
        => CanUseGlobalFileShortcuts()
           && SelectedTab?.IsDualPane == true
           && SelectedTab.CanCopyToOtherPane;

    private bool CanMoveToOtherPane()
        => CanUseGlobalFileShortcuts()
           && SelectedTab?.IsDualPane == true
           && SelectedTab.CanMoveToOtherPane;

    [RelayCommand(CanExecute = nameof(CanCopyToOtherPane))]
    private async Task CopyToOtherPane()
    {
        if (SelectedTab is { } tab)
            await tab.CopyToOtherPaneAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanMoveToOtherPane))]
    private async Task MoveToOtherPane()
    {
        if (SelectedTab is { } tab)
            await tab.MoveToOtherPaneAsync().ConfigureAwait(true);
    }

    private bool CanRestoreFromRecycleBin()
        => CanUseGlobalFileShortcuts() && ActivePane?.RestoreFromRecycleBinCommand.CanExecute(null) == true;

    private bool CanEmptyRecycleBin()
        => CanUseGlobalFileShortcuts() && ActivePane?.EmptyRecycleBinCommand.CanExecute(null) == true;

    [RelayCommand(CanExecute = nameof(CanRestoreFromRecycleBin))]
    private void RestoreFromRecycleBin() => ActivePane?.RestoreFromRecycleBinCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(CanEmptyRecycleBin))]
    private void EmptyRecycleBin() => ActivePane?.EmptyRecycleBinCommand.Execute(null);

    private bool CanUndoFileOperation() => CanUseGlobalFileShortcuts() && _undo.CanUndo;

    private bool CanRedoFileOperation() => CanUseGlobalFileShortcuts() && _undo.CanRedo;

    /// <summary>Description of the pending undo, for a menu item or tooltip.</summary>
    public string? UndoDescription => _undo.UndoDescription;

    public string? RedoDescription => _undo.RedoDescription;

    [RelayCommand(CanExecute = nameof(CanUndoFileOperation))]
    private async Task Undo()
    {
        var status = await _undo.UndoAsync().ConfigureAwait(true);
        SetActivePaneStatus(status);
        await RefreshActivePaneAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanRedoFileOperation))]
    private async Task Redo()
    {
        var status = await _undo.RedoAsync().ConfigureAwait(true);
        SetActivePaneStatus(status);
        await RefreshActivePaneAsync().ConfigureAwait(true);
    }

    private void SetActivePaneStatus(string status)
    {
        if (ActivePane is { } pane)
            pane.StatusText = status;
    }

    /// <summary>
    /// Refreshes after an inverse, since the panes an undo touched may not be the active one and the
    /// directory watcher does not fire for every shell-mediated change.
    /// </summary>
    private async Task RefreshActivePaneAsync()
    {
        if (ActivePane is { } pane)
            await pane.RefreshAsync(showLoading: false).ConfigureAwait(true);
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        // History changes arrive from whichever window ran the operation, so marshal before touching
        // this window's command state.
        Dispatcher.UIThread.Post(() =>
        {
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(UndoDescription));
            OnPropertyChanged(nameof(RedoDescription));
        });
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelection))]
    private void Rename()
    {
        if (!TryBeginBatchRename())
            ActivePane?.BeginRenameCommand.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(CanCreateFolder))]
    private void NewFolder() => SelectedTab?.ActivePane?.NewFolderCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(CanSelectAllEntries))]
    private void SelectAll() => SelectedTab?.ActivePane?.SelectAll();

    [RelayCommand(CanExecute = nameof(CanClearSelection))]
    private void ClearSelection() => SelectedTab?.ActivePane?.ClearSelection();

    [RelayCommand(CanExecute = nameof(CanInvertSelection))]
    private void InvertSelection() => SelectedTab?.ActivePane?.InvertSelection();

    [RelayCommand(CanExecute = nameof(CanCopyPathSelection))]
    private void CopyPath() => ActivePane?.CopyPathCommand.Execute(null);

    [RelayCommand(CanExecute = nameof(CanPinCurrentFolder))]
    private void PinCurrentFolder()
    {
        var path = ActivePane?.CurrentPath;
        if (!string.IsNullOrEmpty(path))
            PinPath(path);
    }

    [RelayCommand]
    private void ToggleShowHiddenFiles() => ShowHiddenFiles = !ShowHiddenFiles;

    [RelayCommand]
    private void ToggleShowFileExtensions() => ShowFileExtensions = !ShowFileExtensions;

    private void UpdateSidebarSelection(string path)
        => _sidebar.UpdateSelection(path, ActivePane?.IsHome == true);

    [RelayCommand]
    private void NavigateSidebar(SidebarItemViewModel? item)
    {
        if (item is null || !item.IsNavigable || string.IsNullOrEmpty(item.Path))
            return;

        if (item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            NavigateActivePane(pane => pane.NavigateTo(item.Path));
            return;
        }

        if (item.Kind == SidebarItemKind.Home)
        {
            NavigateActivePane(pane => pane.NavigateToHome());
            return;
        }

        NavigateActivePane(pane => pane.NavigateTo(item.Path));
    }

    [RelayCommand]
    private void OpenSidebarInNewTab(SidebarItemViewModel? item)
    {
        if (item is null || !item.IsNavigable || string.IsNullOrEmpty(item.Path))
            return;

        if (item.Kind == SidebarItemKind.Home)
        {
            var tab = CreateDefaultTab();
            AddTab(tab);
            if (SwitchToNewTabOnOpen)
                SelectedTab = tab;
            return;
        }

        OnOpenInNewTabRequested(this, item.Path);
    }

    [RelayCommand]
    private void SetAccentColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            AccentColorArgb = null;
            return;
        }

        AccentColorArgb = AccentColorDefaults.FromHex(hex);
    }

    public void PinPath(string path)
    {
        var settings = GetSettings();
        if (!_sidebar.TryPin(path, settings))
            return;

        PersistPinnedSettings(settings);
    }

    public void UnpinPath(string path)
    {
        var settings = GetSettings();
        if (!_sidebar.TryUnpin(path, settings, out var removed))
            return;

        SetPendingPinUndo(removed);
        PersistPinnedSettings(settings);
    }

    [RelayCommand]
    private void UndoRemovePin()
    {
        if (LastRemovedPin is not { } removed)
            return;

        var settings = GetSettings();
        if (!_sidebar.TryUndoRemove(removed, settings))
            return;

        SetPendingPinUndo(null);
        PersistPinnedSettings(settings);
    }

    [RelayCommand]
    private void DismissRemovePinUndo() => SetPendingPinUndo(null);

    public void RenamePinnedItem(string path, string? alias)
    {
        var settings = GetSettings();
        if (!_sidebar.TrySetAlias(path, alias, settings))
            return;

        PersistPinnedSettings(settings);
    }

    public void RestorePinnedItemLabel(string path)
    {
        var settings = GetSettings();
        if (!_sidebar.TryRestoreAlias(path, settings))
            return;

        PersistPinnedSettings(settings);
    }

    public bool CanMovePinnedItem(SidebarItemViewModel? item, int delta)
        => _sidebar.CanMovePin(item, delta, GetSettings());

    public void MovePinnedItem(string path, int delta)
    {
        var settings = GetSettings();
        if (!_sidebar.TryMovePin(path, delta, settings))
            return;

        PersistPinnedSettings(settings);
    }

    public void ReorderPinnedItem(string sourcePath, string targetPath)
    {
        var settings = GetSettings();
        if (!_sidebar.TryReorderPin(sourcePath, targetPath, settings))
            return;

        PersistPinnedSettings(settings);
    }

    public void BeginSidebarRename(SidebarItemViewModel? item)
    {
        if (item is null || !item.CanRename)
            return;

        if (IsSidebarRail)
            IsSidebarRail = false;

        foreach (var entry in _sidebar.Items)
            entry.IsRenaming = false;

        var liveItem = _sidebar.Items.FirstOrDefault(i =>
            i.Kind == SidebarItemKind.Pinned &&
            !string.IsNullOrEmpty(i.Path) &&
            PathUtilities.PathsEqual(i.Path, item.Path!));
        if (liveItem is null)
            return;

        liveItem.EditAlias = liveItem.Title;
        liveItem.IsRenaming = true;
    }

    public void CommitSidebarRename(SidebarItemViewModel? item)
    {
        if (item is null || !item.IsRenaming || string.IsNullOrEmpty(item.Path))
            return;

        item.IsRenaming = false;
        RenamePinnedItem(item.Path, item.EditAlias);
    }

    public void CancelSidebarRename(SidebarItemViewModel? item)
    {
        if (item is null)
            return;

        item.IsRenaming = false;
    }

    private void SetPendingPinUndo(RemovedPinRecord? removed) => LastRemovedPin = removed;

    private void PersistPinnedSettings(AppSettings settings)
    {
        var pinnedItems = settings.PinnedItems.ToList();
        var pinnedPaths = settings.PinnedPaths.ToList();
        var unpinnedPaths = settings.UnpinnedPaths.ToList();
        _settingsCoordinator.ScheduleSave(s =>
        {
            s.PinnedItems = [.. pinnedItems];
            s.PinnedPaths = [.. pinnedPaths];
            s.UnpinnedPaths = [.. unpinnedPaths];
        });
        RebuildSidebar();
        _homePage.RefreshPins();
        SelectedTab?.ActivePane?.NotifyPinStateChanged();
    }

    public bool CanUnpinSidebarItem(SidebarItemViewModel? item)
        => _sidebar.CanUnpin(item, GetSettings());

    public bool CanPinSidebarItem(SidebarItemViewModel? item)
        => _sidebar.CanPin(item, GetSettings());

    private void OnPinPathRequested(object? sender, (string Path, bool Pin) args)
    {
        if (args.Pin)
            PinPath(args.Path);
        else
            UnpinPath(args.Path);
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        Theme = _themeService.CurrentMode switch
        {
            ThemeMode.Light => ThemeMode.Dark,
            ThemeMode.Dark => ThemeMode.System,
            _ => ThemeMode.Light
        };
    }

    public async Task HandleSidebarDropAsync(IReadOnlyList<string> paths, string destinationPath, bool isCopy)
    {
        SpringLoadedDrag.CommitDrop();
        var pane = GetOrCreateBrowserTab().ActivePane;
        if (pane is null || !pane.CanAcceptFileDrop)
            return;

        await pane.HandleDropAsync(paths, destinationPath, isCopy);
    }

    public async Task HandleTabDropAsync(TabViewModel tab, IReadOnlyList<string> paths, bool isCopy)
    {
        SpringLoadedDrag.CommitDrop();
        if (!tab.IsBrowserTab)
            return;

        var pane = tab.ActivePane;
        if (!pane.CanAcceptFileDrop || string.IsNullOrWhiteSpace(pane.CurrentPath))
            return;

        SelectedTab = tab;
        await pane.HandleDropAsync(paths, pane.CurrentPath, isCopy);
    }

    public void OpenUrl(string url) => _fileOpen.OpenUrl(url);

    public FolderSyncViewModel FolderSync { get; }

    [ObservableProperty]
    private bool _isFolderSyncOpen;

    private void OnOpenFolderSyncRequested(object? sender, EventArgs e)
        => FireAndForgetSafe.Run(OpenFolderSyncAsync(), _batchLogger, "open folder tree sync");

    [RelayCommand]
    public async Task OpenFolderSyncAsync()
    {
        if (SelectedTab is not { IsDualPane: true, RightPane: { } right } tab)
            return;

        var leftPath = tab.LeftPane.CurrentPath;
        var rightPath = right.CurrentPath;
        if (string.IsNullOrWhiteSpace(leftPath) || string.IsNullOrWhiteSpace(rightPath))
            return;

        IsFolderSyncOpen = true;
        await FolderSync.OpenForRootsAsync(leftPath, rightPath).ConfigureAwait(true);
    }

    [RelayCommand]
    private void CloseFolderSync()
    {
        FolderSync.CancelCompare();
        IsFolderSyncOpen = false;
    }

    public DuplicateFilesViewModel DuplicateFiles { get; }

    [ObservableProperty]
    private bool _isDuplicateFilesOpen;

    [RelayCommand]
    private void ShowDuplicateFiles()
    {
        var folder = ActivePane?.CurrentPath;
        DuplicateFiles.Prepare(
            PathUtilities.Classify(folder) is PathKind.Physical or PathKind.Unc ? folder : null,
            ShowHiddenFiles);
        IsDuplicateFilesOpen = true;
    }

    private void OpenDuplicateLocation(string filePath)
    {
        if (Path.GetDirectoryName(filePath) is not { Length: > 0 } folder)
            return;

        var tab = CreateTab();
        tab.LeftPane.RestoreNavigationSnapshot(folder, [filePath]);
        AddTab(tab);
        SelectedTab = tab;
    }

    private async Task RefreshVisiblePanesAsync()
    {
        if (SelectedTab is not { } tab)
            return;

        await tab.LeftPane.RefreshAsync(showLoading: false).ConfigureAwait(true);
        if (tab is { IsDualPane: true, RightPane: { } right })
            await right.RefreshAsync(showLoading: false).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _settingsPage.DownloadUpdateCancelCommand.Execute(null);
        _settingsPage.DetachIndex();
        _batchPreviewScope.Dispose();
        FolderSync.Dispose();
        ArchiveCheck.Dispose();
        StorageAnalysis.Dispose();
        DuplicateFiles.Dispose();

        _homePage.DrivesChanged -= OnDrivesChanged;
        _homePage.HistoryCleared -= OnHistoryCleared;
        _messenger.UnregisterAll(this);
        _networkCoordinator.AvailabilityChanged -= OnNetworkAvailabilityChanged;
        _networkCoordinator.Dispose();
        _folderColors.ColorsChanged -= OnFolderColorsChanged;
        _volumeWatcher.VolumesChanged -= OnVolumesChanged;
        _volumeWatcher.Dispose();
        _themeService.ThemeChanged -= OnThemeServiceChanged;
        _statusCentre.PropertyChanged -= OnStatusCentrePropertyChanged;
        _statusCentre.Dispose();
        PreviewPane.PropertyChanged -= OnPreviewPanePropertyChanged;
        PreviewPane.Dispose();
        TabResources.Dispose();
        SpringLoadedDrag.Dispose();
        _operationReporter.Dispose();

        // The history outlives this window, so a window that forgets to unsubscribe keeps its whole
        // view-model graph alive for the rest of the process.
        _undo.Changed -= OnHistoryChanged;

        // WindowHostService owns the session-save policy so secondary scoped windows do not
        // overwrite the persisted session when their scopes are disposed.
        FlushSettings();

        foreach (var tab in Tabs)
        {
            DetachTab(tab);
            tab.Dispose();
        }

        Tabs.CollectionChanged -= OnTabsCollectionChanged;
        Tabs.Clear();
    }
}
