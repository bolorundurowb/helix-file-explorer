using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Localization;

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
        bool isRail = false,
        string? defaultTitle = null,
        bool hasCustomAlias = false,
        bool isMissing = false)
    {
        Title = title;
        DefaultTitle = defaultTitle ?? title;
        Path = path;
        Kind = kind;
        IsSectionHeader = isSectionHeader;
        IsSelected = isSelected;
        ToolTip = toolTip;
        SectionId = sectionId;
        IsCollapsed = isCollapsed;
        IsRail = isRail;
        HasCustomAlias = hasCustomAlias;
        IsMissing = isMissing;
    }

    public string Title { get; }
    public string DefaultTitle { get; }
    public string? Path { get; }
    public string? ToolTip { get; }
    public string EffectiveToolTip => IsMissing ? $"{UiStrings.MissingFavouriteTarget}\n{Path}" : ToolTip ?? Title;
    public string? SectionId { get; }
    public bool IsCollapsed { get; }
    public bool IsRail { get; }
    public bool HasCustomAlias { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMissingIndicator), nameof(ContentOpacity), nameof(EffectiveToolTip))]
    private bool _isMissing;
    public bool ShowsLabel => !IsRail;
    public bool ShowsMissingIndicator => IsMissing && !IsRail;
    public double ContentOpacity => IsMissing ? 0.62 : 1.0;
    public bool CanRename => Kind == SidebarItemKind.Pinned && !string.IsNullOrEmpty(Path);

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
    public KnownFolderKind? KnownFolder { get; init; }
    public DriveType? VolumeType { get; init; }
    public bool StartsRailGroup { get; internal set; }
    public bool ShowsLocationIcon => !HasIcon && !UsesVectorIcon && (KnownFolder is not null || VolumeType is not null);
    public bool ShowsFolderFallback => !HasIcon && !UsesVectorIcon && !ShowsGlobeIcon && !ShowsLocationIcon;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(ShowsLocationIcon))]
    [NotifyPropertyChangedFor(nameof(ShowsFolderFallback))]
    [NotifyPropertyChangedFor(nameof(ShowsGlobeIcon))]
    private Bitmap? _icon;

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _editAlias = string.Empty;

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
        bool isRail = false,
        IReadOnlyList<PinnedItem>? userPinnedItems = null,
        Func<string, bool>? directoryExists = null)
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

            var first = items.Count;
            var isCollapsed = collapsed.Contains(sectionId);
            switch (sectionId)
            {
                case SidebarSectionIds.Pinned:
                    if (!isRail)
                        items.Add(new SidebarItemViewModel("Favourites", null, SidebarItemKind.Section, isSectionHeader: true, sectionId: sectionId, isCollapsed: isCollapsed));
                    if (isCollapsed)
                        break;

                    var defaults = quickAccess.GetPinnedDefaults()
                        .Where(t => !string.IsNullOrEmpty(t.Path))
                        .ToList();

                    var defaultPairs = defaults
                        .Select(t => (t.Path, t.DisplayName))
                        .ToList();

                    var resolvedPins = PinnedPathHelper.ResolvePins(
                        userPinnedItems,
                        userPinnedPaths,
                        unpinnedPaths,
                        defaultPairs,
                        directoryExists);

                    var knownByPath = defaults
                        .ToDictionary(t => NormalizePath(t.Path), t => t, StringComparer.OrdinalIgnoreCase);

                    foreach (var pin in resolvedPins)
                    {
                        var isKnown = knownByPath.TryGetValue(NormalizePath(pin.Path), out var known);
                        string? toolTip;
                        if (pin.IsMissing)
                        {
                            toolTip = $"{UiStrings.MissingFavouriteTarget}\n{pin.Path}";
                        }
                        else if (isKnown
                                 && known.Kind == KnownFolderKind.RecycleBin
                                 && !pin.HasCustomAlias)
                        {
                            toolTip = "Opens Recycle Bin in Helix Explorer";
                        }
                        else if (pin.HasCustomAlias)
                        {
                            toolTip = $"{pin.DisplayLabel} ({pin.DefaultLabel})\n{pin.Path}";
                        }
                        else
                        {
                            toolTip = pin.Path;
                        }

                        items.Add(new SidebarItemViewModel(
                            pin.DisplayLabel,
                            pin.Path,
                            SidebarItemKind.Pinned,
                            isSelected: PathsEqual(pin.Path, selectedPath),
                            toolTip: toolTip,
                            isRail: isRail,
                            defaultTitle: pin.DefaultLabel,
                            hasCustomAlias: pin.HasCustomAlias,
                            isMissing: pin.IsMissing)
                        {
                            KnownFolder = isKnown ? known.Kind : null
                        });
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
                            isRail: isRail) { VolumeType = volume.DriveType });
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
            if (isRail && items.Count > first)
                items[first].StartsRailGroup = true;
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
        => PathUtilities.NormalizePath(path);
}
