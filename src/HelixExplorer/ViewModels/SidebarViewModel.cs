using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels;

public sealed class SidebarViewModel : ObservableObject, IDisposable
{
    private readonly IQuickAccessProvider quickAccess;
    private readonly FileVisualService visuals;
    private readonly IFileSystemProvider? fileSystem;

    private readonly CancellationTokenScope _pinChecks = new();
    private readonly ILogger _logger;
    internal Task PinRefresh { get; private set; } = Task.CompletedTask;

    public SidebarViewModel(
        IQuickAccessProvider quickAccess,
        FileVisualService visuals,
        IFileSystemProvider? fileSystem = null,
        ILogger<SidebarViewModel>? logger = null)
    {
        _logger = logger ?? NullLogger<SidebarViewModel>.Instance;
        this.quickAccess = quickAccess;
        this.visuals = visuals;
        this.fileSystem = fileSystem;
        visuals.AssociationsChanged += OnAssociationsChanged;
    }

    public void Dispose()
    {
        _pinChecks.Dispose();
        visuals.AssociationsChanged -= OnAssociationsChanged;
    }

    private void OnAssociationsChanged(object? sender, EventArgs e)
        => FireAndForgetSafe.Run(LoadIconsAsync, _logger);

    public ObservableCollection<SidebarItemViewModel> Items { get; } = new();

    public void Rebuild(
        IReadOnlyList<VolumeInfo> volumes,
        IReadOnlyList<string>? pinnedPaths,
        IReadOnlyList<string>? unpinnedPaths,
        IReadOnlyList<NetworkLocationInfo>? networkLocations = null,
        string? selectedPath = null,
        IReadOnlyList<string>? sectionOrder = null,
        IReadOnlyList<string>? collapsedSections = null,
        IReadOnlyList<string>? hiddenSections = null,
        bool isRail = false,
        IReadOnlyList<PinnedItem>? pinnedItems = null)
    {
        var built = SidebarFactory.Build(
            quickAccess,
            volumes,
            pinnedPaths,
            unpinnedPaths,
            networkLocations,
            selectedPath,
            sectionOrder,
            collapsedSections,
            hiddenSections,
            isRail,
            pinnedItems,
            static _ => true);

        Items.Clear();
        foreach (var item in built)
            Items.Add(item);

        PinRefresh = FavouriteAvailability.RefreshAsync(built.Where(item => item.Kind == SidebarItemKind.Pinned),
            item => item.Path!, (item, missing) => item.IsMissing = missing, fileSystem, _pinChecks.Renew());
        FireAndForgetSafe.Run(PinRefresh, _logger);
        FireAndForgetSafe.Run(LoadIconsAsync, _logger);
    }

    public async Task LoadIconsAsync()
    {
        foreach (var item in Items.ToArray())
        {
            if (!item.IsNavigable || string.IsNullOrEmpty(item.Path) || item.UsesVectorIcon || item.IsMissing)
                continue;

            try
            {
                var icon = await visuals.GetBitmapAsync(
                    item.Path,
                    isDirectory: true,
                    size: 16,
                    preferThumbnail: false,
                    CancellationToken.None).ConfigureAwait(true);
                item.Icon = icon;
            }
            catch
            {
                item.Icon = null;
            }
        }
    }

    public bool TryPin(string path, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(path) || !DirectoryExists(path))
            return false;

        return PinnedPathHelper.TryPin(settings, GetDefaultPinnedEntries(), path);
    }

    public bool TryUnpin(string path, AppSettings settings, out RemovedPinRecord? removed)
        => PinnedPathHelper.TryUnpin(settings, GetDefaultPinnedEntries(), path, out removed);

    public bool TryUnpin(string path, AppSettings settings)
        => TryUnpin(path, settings, out _);

    public bool TryUndoRemove(RemovedPinRecord removed, AppSettings settings)
        => PinnedPathHelper.TryUndoRemove(settings, GetDefaultPinnedEntries(), removed);

    public bool TrySetAlias(string path, string? alias, AppSettings settings)
        => PinnedPathHelper.TrySetAlias(settings, GetDefaultPinnedEntries(), path, alias);

    public bool TryRestoreAlias(string path, AppSettings settings)
        => PinnedPathHelper.TryRestoreAlias(settings, GetDefaultPinnedEntries(), path);

    public bool CanMovePin(SidebarItemViewModel? item, int delta, AppSettings settings)
    {
        if (item is null || item.Kind != SidebarItemKind.Pinned || string.IsNullOrEmpty(item.Path))
            return false;

        return PinnedPathHelper.CanMovePin(settings, GetDefaultPinnedEntries(), item.Path, delta);
    }

    public bool TryMovePin(string path, int delta, AppSettings settings)
        => PinnedPathHelper.TryMovePin(settings, GetDefaultPinnedEntries(), path, delta);

    public bool TryReorderPin(string sourcePath, string targetPath, AppSettings settings)
        => PinnedPathHelper.TryReorderPin(settings, GetDefaultPinnedEntries(), sourcePath, targetPath);

    public bool CanUnpin(SidebarItemViewModel? item, AppSettings settings)
    {
        if (item is null || !item.IsNavigable || string.IsNullOrEmpty(item.Path))
            return false;

        return PinnedPathHelper.IsVisibleInSidebar(
            settings,
            GetDefaultPinnedPaths(),
            item.Path);
    }

    public bool CanPin(SidebarItemViewModel? item, AppSettings settings)
    {
        if (item is null || !item.IsNavigable || string.IsNullOrEmpty(item.Path))
            return false;

        if (item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return false;

        return !PinnedPathHelper.IsPinnedOrDefault(
            settings,
            GetDefaultPinnedPaths(),
            item.Path);
    }

    public bool CanPinPath(string? path, AppSettings settings)
    {
        if (string.IsNullOrEmpty(path) || ShellPath.IsShellPath(path))
            return false;

        return !PinnedPathHelper.IsPinnedOrDefault(
            settings,
            GetDefaultPinnedPaths(),
            path);
    }

    public void UpdateSelection(string path, bool isHome)
    {
        foreach (var item in Items.ToArray())
        {
            if (item.IsSectionHeader)
                continue;

            if (item.Kind == SidebarItemKind.Home)
            {
                item.IsSelected = isHome;
                continue;
            }

            item.IsSelected = !string.IsNullOrEmpty(item.Path)
                && PathUtilities.PathsEqual(item.Path, path);
        }
    }

    public void NotifyFolderColorsChanged()
    {
        foreach (var item in Items.ToArray())
        {
            if (item.IsNavigable)
                item.NotifyFolderColorChanged();
        }
    }

    private bool DirectoryExists(string path)
        => fileSystem?.DirectoryExists(path) ?? Directory.Exists(path);

    private IReadOnlyList<(string Path, string DisplayName)> GetDefaultPinnedEntries()
        => quickAccess.GetPinnedDefaults()
            .Where(t => !string.IsNullOrEmpty(t.Path))
            .Select(t => (t.Path, t.DisplayName))
            .ToList();

    private IReadOnlyList<string> GetDefaultPinnedPaths()
        => quickAccess.GetPinnedDefaults()
            .Select(t => t.Path)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();
}
