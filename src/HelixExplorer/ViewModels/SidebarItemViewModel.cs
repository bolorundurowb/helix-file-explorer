using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.ViewModels;

public sealed partial class SidebarItemViewModel : ObservableObject
{
    public SidebarItemViewModel(
        string title,
        string? path,
        SidebarItemKind kind,
        bool isSectionHeader = false,
        bool isSelected = false,
        string? toolTip = null,
        string? sectionId = null,
        bool isCollapsed = false,
        bool isRail = false)
    {
        Title = title;
        Path = path;
        Kind = kind;
        IsSectionHeader = isSectionHeader;
        IsSelected = isSelected;
        ToolTip = toolTip;
        SectionId = sectionId;
        IsCollapsed = isCollapsed;
        IsRail = isRail;
    }

    public string Title { get; }
    public string? Path { get; }
    public string? ToolTip { get; }
    public string EffectiveToolTip => ToolTip ?? Title;
    public string? SectionId { get; }
    public bool IsCollapsed { get; }
    public bool IsRail { get; }
    public bool ShowsLabel => !IsRail;

    internal void NotifyFolderColorChanged()
    {
        OnPropertyChanged(nameof(Path));
    }

    public SidebarItemKind Kind { get; }
    public bool IsSectionHeader { get; }
    public bool IsNavigable => !IsSectionHeader && !string.IsNullOrEmpty(Path);
    public bool IsHomeItem => Kind == SidebarItemKind.Home;
    public bool IsRecycleBinItem => ShellPath.IsRecycleBin(Path);
    /// <summary>
    /// The Network root has no shell glyph, so it keeps the wireframe globe instead of a folder.
    /// </summary>
    public bool IsNetworkRootItem => Kind == SidebarItemKind.Network && NetworkPath.IsNetworkRoot(Path);
    /// <summary>
    /// Home, Recycle Bin, and the Network root use branded vector icons; other items prefer shell bitmaps.
    /// </summary>
    public bool UsesVectorIcon => IsHomeItem || IsRecycleBinItem || IsNetworkRootItem;
    /// <summary>
    /// Discovered network rows that never receive a shell bitmap use the same globe, not the folder fallback.
    /// </summary>
    public bool ShowsGlobeIcon => Kind == SidebarItemKind.Network && !HasIcon;
    public bool ShowsFolderFallback => !HasIcon && !UsesVectorIcon && !ShowsGlobeIcon;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(ShowsFolderFallback))]
    [NotifyPropertyChangedFor(nameof(ShowsGlobeIcon))]
    private Bitmap? _icon;

    [ObservableProperty]
    private bool _isDropTarget;

    public bool HasIcon => Icon is not null;
}

public enum SidebarItemKind
{
    Section,
    Home,
    Pinned,
    Drive,
    Network
}

public static class SidebarSectionIds
{
    public const string Pinned = "pinned";
    public const string Drives = "drives";
    public const string Network = "network";

    public static IReadOnlyList<string> DefaultOrder { get; } = [Pinned, Drives, Network];

    public static List<string> NormalizeOrder(IReadOnlyList<string>? configured)
    {
        var result = new List<string>(DefaultOrder.Count);
        if (configured is not null)
        {
            foreach (var id in configured)
            {
                if (DefaultOrder.Contains(id, StringComparer.OrdinalIgnoreCase) &&
                    !result.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(id.ToLowerInvariant());
                }
            }
        }

        foreach (var id in DefaultOrder)
        {
            if (!result.Contains(id, StringComparer.OrdinalIgnoreCase))
                result.Add(id);
        }

        return result;
    }
}

public static class SidebarFactory
{
    public static ObservableCollection<SidebarItemViewModel> Build(
        IQuickAccessProvider quickAccess,
        IReadOnlyList<VolumeInfo> volumes,
        IReadOnlyList<string>? userPinnedPaths = null,
        IReadOnlyList<string>? unpinnedPaths = null,
        IReadOnlyList<NetworkLocationInfo>? networkLocations = null,
        string? selectedPath = null,
        IReadOnlyList<string>? sectionOrder = null,
        IReadOnlyList<string>? collapsedSections = null,
        IReadOnlyList<string>? hiddenSections = null,
        bool isRail = false)
    {
        var items = new ObservableCollection<SidebarItemViewModel>();
        var collapsed = new HashSet<string>(collapsedSections ?? [], StringComparer.OrdinalIgnoreCase);
        var hidden = new HashSet<string>(hiddenSections ?? [], StringComparer.OrdinalIgnoreCase);
        var order = SidebarSectionIds.NormalizeOrder(sectionOrder);

        var homePath = quickAccess.GetPath(KnownFolderKind.Home);
        items.Add(new SidebarItemViewModel(
            "Home",
            homePath,
            SidebarItemKind.Home,
            isSelected: PathsEqual(homePath, selectedPath),
            isRail: isRail));

        foreach (var sectionId in order)
        {
            if (hidden.Contains(sectionId))
                continue;

            var isCollapsed = collapsed.Contains(sectionId);
            switch (sectionId)
            {
                case SidebarSectionIds.Pinned:
                    if (!isRail)
                        items.Add(new SidebarItemViewModel("Pinned", null, SidebarItemKind.Section, isSectionHeader: true, sectionId: sectionId, isCollapsed: isCollapsed));
                    if (isCollapsed)
                        break;

                    var defaultPaths = quickAccess.GetPinnedDefaults()
                        .Select(t => t.Path)
                        .Where(p => !string.IsNullOrEmpty(p))
                        .ToList();

                    var mergedPins = PinnedPathHelper.MergeUserPins(
                        userPinnedPaths ?? Array.Empty<string>(),
                        defaultPaths,
                        unpinnedPaths ?? Array.Empty<string>());

                    var knownByPath = quickAccess.GetPinnedDefaults()
                        .Where(t => !string.IsNullOrEmpty(t.Path))
                        .ToDictionary(t => NormalizePath(t.Path!), t => t, StringComparer.OrdinalIgnoreCase);

                    foreach (var (path, displayName) in mergedPins)
                    {
                        var title = displayName;
                        string? toolTip = null;

                        if (knownByPath.TryGetValue(NormalizePath(path), out var known))
                        {
                            title = known.DisplayName;
                            if (known.Kind == KnownFolderKind.RecycleBin)
                                toolTip = "Opens Recycle Bin in Helix Explorer";
                        }

                        items.Add(new SidebarItemViewModel(
                            title,
                            path,
                            SidebarItemKind.Pinned,
                            isSelected: PathsEqual(path, selectedPath),
                            toolTip: toolTip,
                            isRail: isRail));
                    }
                    break;

                case SidebarSectionIds.Drives:
                    if (!isRail)
                        items.Add(new SidebarItemViewModel("Drives", null, SidebarItemKind.Section, isSectionHeader: true, sectionId: sectionId, isCollapsed: isCollapsed));
                    if (isCollapsed)
                        break;

                    foreach (var volume in volumes)
                    {
                        items.Add(new SidebarItemViewModel(
                            volume.DisplayName,
                            volume.RootPath,
                            SidebarItemKind.Drive,
                            isSelected: PathsEqual(volume.RootPath, selectedPath),
                            isRail: isRail));
                    }
                    break;

                case SidebarSectionIds.Network:
                    if (!isRail)
                        items.Add(new SidebarItemViewModel("Network", null, SidebarItemKind.Section, isSectionHeader: true, sectionId: sectionId, isCollapsed: isCollapsed));
                    if (isCollapsed)
                        break;

                    if (networkLocations is { Count: > 0 })
                    {
                        foreach (var location in networkLocations)
                        {
                            items.Add(new SidebarItemViewModel(
                                location.DisplayName,
                                location.Path,
                                SidebarItemKind.Network,
                                isSelected: PathsEqual(location.Path, selectedPath),
                                isRail: isRail));
                        }
                    }
                    else
                    {
                        items.Add(new SidebarItemViewModel("Network", @"\\", SidebarItemKind.Network, isRail: isRail));
                    }
                    break;
            }
        }

        return items;
    }

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;
        return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
        => path.TrimEnd('\\', '/');
}
