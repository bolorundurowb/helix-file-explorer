using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels;

public sealed partial class HomePageViewModel : ObservableObject, IDisposable
{
    private readonly IQuickAccessProvider _quickAccess;
    private readonly IVolumeProvider _volumes;
    private readonly ISettingsStore _settingsStore;
    private readonly IMessenger _messenger;
    private readonly IFileSystemProvider? _fileSystem;
    private readonly FileVisualService? _visuals;
    private readonly IFolderIconService? _folderIcons;
    private readonly IFolderColorService? _folderColors;
    private readonly AppSettingsCoordinator? _settings;
    private readonly FileOpenCoordinator? _fileOpen;
    private readonly ILogger _logger;
    private readonly HomeSection _files = new("files", "Recent files");
    private readonly HomeSection _folders = new("folders", "Recent folders");
    private readonly HomeSection _pins = new("pins", "Favourites");
    private readonly HomeSection _drives = new("drives", "Drives");
    private readonly HomeSection _network = new("network", "Network locations");
    private readonly List<string> _recentFiles = [];
    private bool _disposed;

    public HomePageViewModel(
        IQuickAccessProvider quickAccess,
        IVolumeProvider volumes,
        ISettingsStore settingsStore,
        IMessenger messenger,
        FileVisualService? visuals = null,
        IFolderIconService? folderIcons = null,
        IFolderColorService? folderColors = null,
        AppSettingsCoordinator? settings = null,
        FileOpenCoordinator? fileOpen = null,
        ILogger<HomePageViewModel>? logger = null,
        IFileSystemProvider? fileSystem = null)
    {
        _quickAccess = quickAccess;
        _volumes = volumes;
        _settingsStore = settingsStore;
        _messenger = messenger;
        _fileSystem = fileSystem;
        _visuals = visuals;
        _folderIcons = folderIcons;
        _folderColors = folderColors;
        _settings = settings;
        _fileOpen = fileOpen;
        _logger = logger ?? NullLogger<HomePageViewModel>.Instance;
        if (_folderIcons is not null)
            _folderIcons.IconsChanged += OnFolderIconsChanged;
        if (_folderColors is not null)
            _folderColors.ColorsChanged += OnFolderColorsChanged;
        if (_fileOpen is not null)
            _fileOpen.FileOpened += OnFileOpened;

        var preferences = Preferences;
        _isList = preferences.HomeListView;
        HomeSection[] available = [_files, _folders, _pins, _drives, _network];
        foreach (var section in available.OrderBy(s =>
            preferences.HomeSectionOrder.IndexOf(s.Id) is var index && index >= 0 ? index : int.MaxValue))
        {
            section.Enabled = !preferences.HiddenHomeSections.Contains(section.Id);
            section.PropertyChanged += OnSectionChanged;
            Sections.Add(section);
        }

        RefreshPins();
        RefreshDrives();
    }

    public ObservableCollection<HomeSection> Sections { get; } = [];
    public HomeSection Workspaces { get; } = new("workspaces", "Workspaces");
    public IReadOnlyList<VolumeInfo> Volumes { get; private set; } = [];
    public IReadOnlyList<string> RecentFilePaths => _recentFiles;
    public bool IsEmpty => !Sections.Any(s => s.IsVisible);
    public bool HasHistory => _files.Items.Count > 0 || _folders.Items.Count > 0;
    public event EventHandler? HistoryCleared;
    public event EventHandler? DrivesChanged;

    [ObservableProperty] private bool _isList;
    [ObservableProperty] private bool _isCustomising;
    [ObservableProperty] private string? _openError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPinUndo))]
    [NotifyPropertyChangedFor(nameof(PendingPinUndoText))]
    private RemovedPinRecord? _pendingPinUndo;

    public bool HasPendingPinUndo => PendingPinUndo is not null;
    public string? PendingPinUndoText => PendingPinUndo is { } removed
        ? UiStrings.FavouriteRemovedFromFavourites(removed.DisplayLabel)
        : null;

    public void SetPendingPinUndo(RemovedPinRecord? removed) => PendingPinUndo = removed;

    private AppSettings Preferences => _settings?.Load() ?? _settingsStore.Load();

    private void Save(Action<AppSettings> mutation)
    {
        if (_settings is null)
            _settingsStore.Update(mutation);
        else
            _settings.ScheduleSave(mutation);
    }

    partial void OnIsListChanged(bool value) => Save(s => s.HomeListView = value);

    private void OnSectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(HomeSection.IsVisible))
            OnPropertyChanged(nameof(IsEmpty));
        if (args.PropertyName == nameof(HomeSection.Enabled))
        {
            var hidden = Sections.Where(s => !s.Enabled).Select(s => s.Id).ToList();
            Save(s => s.HiddenHomeSections = hidden);
        }
    }

    [RelayCommand]
    private void MoveUp(HomeSection section) => Move(section, -1);

    [RelayCommand]
    private void MoveDown(HomeSection section) => Move(section, 1);

    private void Move(HomeSection section, int delta)
    {
        var index = Sections.IndexOf(section);
        if (index < 0 || index + delta < 0 || index + delta >= Sections.Count)
            return;

        Sections.Move(index, index + delta);
        var order = Sections.Select(s => s.Id).ToList();
        Save(s => s.HomeSectionOrder = order);
    }

    public void Dispose()
    {
        _disposed = true;
        if (_folderIcons is not null)
            _folderIcons.IconsChanged -= OnFolderIconsChanged;
        if (_folderColors is not null)
            _folderColors.ColorsChanged -= OnFolderColorsChanged;
        if (_fileOpen is not null)
            _fileOpen.FileOpened -= OnFileOpened;
        foreach (var section in Sections)
            section.PropertyChanged -= OnSectionChanged;
    }

    private void OnFolderIconsChanged(object? sender, string path)
        => FireAndForgetSafe.Run(LoadIconsAsync, _logger);

    private void OnFolderColorsChanged(object? sender, EventArgs e)
    {
        foreach (HomeQuickAccessItem item in _pins.Items)
            item.NotifyFolderColorChanged();
    }

    public void RequestNavigate(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _messenger.Send(new GlobalNavigationRequestMessage(path));
    }

    [RelayCommand]
    private void OpenItem(string path) => RequestNavigate(path);

    [RelayCommand]
    private async Task OpenRecentAsync(HomeRecentItem item)
    {
        OpenError = null;
        if (item.IsFile && _fileOpen is not null)
            await _fileOpen.OpenAsync(item.FullPath, error => OpenError = error);
        else
            RequestNavigate(item.FullPath);
    }

    [RelayCommand]
    private void ClearHistory()
    {
        OpenError = null;
        SetRecentFiles([]);
        SetRecentFolders([]);
        HistoryCleared?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void BeginRenamePin(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsManageable)
            return;

        foreach (HomeQuickAccessItem pin in _pins.Items)
            pin.IsRenaming = false;

        item.EditAlias = item.Title;
        item.IsRenaming = true;
    }

    public void CommitRenamePin(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsRenaming)
            return;

        item.IsRenaming = false;
        _messenger.Send(new PinAliasRenameRequestMessage(item.Path, item.EditAlias));
    }

    public void CancelRenamePin(HomeQuickAccessItem? item)
    {
        if (item is null)
            return;

        item.IsRenaming = false;
    }

    [RelayCommand]
    private void RestorePinLabel(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsManageable || !item.HasCustomAlias)
            return;

        _messenger.Send(new PinAliasRestoreRequestMessage(item.Path));
    }

    [RelayCommand]
    private void MovePinUp(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsManageable)
            return;

        _messenger.Send(new PinMoveRequestMessage(item.Path, -1));
    }

    [RelayCommand]
    private void MovePinDown(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsManageable)
            return;

        _messenger.Send(new PinMoveRequestMessage(item.Path, 1));
    }

    [RelayCommand]
    private void RemovePin(HomeQuickAccessItem? item)
    {
        if (item is null || !item.IsManageable)
            return;

        _messenger.Send(new PinRemoveRequestMessage(item.Path));
    }

    [RelayCommand]
    private void UndoRemovePin() => _messenger.Send(new PinUndoRemoveRequestMessage());

    [RelayCommand]
    private void DismissRemovePinUndo() => _messenger.Send(new PinDismissUndoRequestMessage());

    public void RefreshPins()
    {
        var pins = new List<HomeQuickAccessItem>();
        var homePath = _quickAccess.GetPath(KnownFolderKind.Home);
        if (!string.IsNullOrEmpty(homePath))
            pins.Add(new HomeQuickAccessItem("Home", homePath, isManageable: false));

        var settings = Preferences;
        var defaults = _quickAccess.GetPinnedDefaults()
            .Where(t => !string.IsNullOrEmpty(t.Path))
            .Select(t => (t.Path, t.DisplayName))
            .ToList();

        var resolved = PinnedPathHelper.ResolvePins(
            settings,
            defaults,
            path => _fileSystem?.DirectoryExists(path) ?? Directory.Exists(path));

        foreach (var pin in resolved)
        {
            if (ShellPath.IsShellPath(pin.Path))
                continue;

            pins.Add(new HomeQuickAccessItem(
                pin.DisplayLabel,
                pin.Path,
                pin.DefaultLabel,
                pin.HasCustomAlias,
                pin.IsMissing,
                isManageable: true));
        }

        _pins.Items = pins;
        FireAndForgetSafe.Run(LoadIconsAsync, _logger);
    }

    private async Task LoadIconsAsync()
    {
        if (_visuals is null || _folderIcons is null)
            return;

        var pins = _pins.Items;
        foreach (HomeQuickAccessItem item in pins)
        {
            if (_disposed || pins != _pins.Items)
                return;

            if (!_folderIcons.TryGetIconFile(item.Path, out var iconFile) || string.IsNullOrEmpty(iconFile))
            {
                item.Icon = null;
                continue;
            }

            try
            {
                item.Icon = await _visuals.GetBitmapAsync(
                    item.Path, isDirectory: true, size: 40, preferThumbnail: false, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not load a favourite icon");
                item.Icon = null;
            }
        }
    }

    internal Task DriveRefresh { get; private set; } = Task.CompletedTask;

    public void RefreshDrives()
    {
        if (!DriveRefresh.IsCompleted)
            return;

        DriveRefresh = RefreshDrivesAsync();
        FireAndForgetSafe.Run(DriveRefresh, _logger);
    }

    private async Task RefreshDrivesAsync()
    {
        // A disconnected device may stall enumeration. Both surfaces share the last complete snapshot.
        var volumes = await Task.Run(_volumes.GetVolumes);
        if (_disposed || Volumes.SequenceEqual(volumes))
            return;

        Volumes = volumes;
        _drives.Items = volumes.Select(HomeDriveItem.Create).ToArray();
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetNetworkLocations(IReadOnlyList<NetworkLocationInfo> locations)
        => _network.Items = locations.Select(location => new HomeNetworkItem(location.DisplayName, location.Path)).ToArray();

    public void SetRecentFolders(IEnumerable<string> paths)
    {
        _folders.Items = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Take(12)
            .Select(p => new HomeRecentItem(p, false)).ToArray();
        OnPropertyChanged(nameof(HasHistory));
    }

    public void SetRecentFiles(IEnumerable<string> paths)
    {
        _recentFiles.Clear();
        _recentFiles.AddRange(paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12));
        PublishFiles();
    }

    private void OnFileOpened(object? sender, string path)
    {
        _recentFiles.RemoveAll(p => PathUtilities.PathsEqual(p, path));
        _recentFiles.Insert(0, path);
        if (_recentFiles.Count > 12)
            _recentFiles.RemoveAt(12);
        PublishFiles();
    }

    private void PublishFiles()
    {
        _files.Items = _recentFiles.Select(path => new HomeRecentItem(path, true)).ToArray();
        OnPropertyChanged(nameof(HasHistory));
    }
}

public sealed partial class HomeQuickAccessItem(
    string title,
    string path,
    string? defaultLabel = null,
    bool hasCustomAlias = false,
    bool isMissing = false,
    bool isManageable = true) : ObservableObject
{
    public string Title { get; } = title;
    public string Path { get; } = path;
    public string DefaultLabel { get; } = defaultLabel ?? title;
    public bool HasCustomAlias { get; } = hasCustomAlias;
    public bool IsMissing { get; } = isMissing;
    public bool IsManageable { get; } = isManageable;
    public double ContentOpacity => IsMissing ? 0.62 : 1.0;

    public string? Subtitle => IsMissing
        ? UiStrings.MissingFavouriteTarget
        : HasCustomAlias ? DefaultLabel : null;

    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);

    public string EffectiveToolTip => IsMissing
        ? $"{UiStrings.MissingFavouriteTarget}\n{Path}"
        : HasCustomAlias ? $"{Title} ({DefaultLabel})\n{Path}" : Path;

    internal void NotifyFolderColorChanged() => OnPropertyChanged(nameof(Path));

    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private bool _isRenaming;
    [ObservableProperty] private string _editAlias = string.Empty;
}

public sealed record HomeDriveItem(string Label, string RootPath, string UsageText, double UsedFraction, bool IsReady, bool HasUsage)
{
    public static HomeDriveItem Create(VolumeInfo volume)
    {
        var hasUsage = volume.IsReady && volume.TotalBytes > 0;
        var fraction = hasUsage ? Math.Clamp(1 - volume.FreeBytes / (double)volume.TotalBytes, 0, 1) : 0;
        var usage = hasUsage
            ? $"{FileSizeFormatter.FormatBinary(volume.FreeBytes)} free of {FileSizeFormatter.FormatBinary(volume.TotalBytes)}"
            : volume.IsReady ? "Capacity unknown" : "Not ready";
        if (fraction >= 0.9)
            usage = $"Low space · {usage}";
        return new(volume.DisplayName, volume.RootPath, usage, fraction, volume.IsReady, hasUsage);
    }
}

public sealed record HomeNetworkItem(string Title, string Path);

public sealed record HomeRecentItem(string FullPath, bool IsFile)
{
    public string Name { get; } = Path.GetFileName(Path.TrimEndingDirectorySeparator(FullPath)) is { Length: > 0 } name
        ? name : FullPath;
    public string DirectoryPath { get; } = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(FullPath)) ?? FullPath;
}
