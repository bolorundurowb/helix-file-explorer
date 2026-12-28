using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;

namespace HelixExplorer.Core.Settings;

public sealed class AppSettings
{
    public FilenameIndexConfiguration? FilenameIndex { get; set; }
    public string? UiLanguage { get; set; }
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public LayoutDensity Density { get; set; }
    public int InterfaceScale { get; set; } = 100;
    public UiFontFamily UiFont { get; set; } = UiFontFamily.System;
    public double SidebarWidth { get; set; } = 200;
    public SizeDisplayMode SizeDisplay { get; set; } = SizeDisplayMode.Binary;
    public bool ShowHiddenFiles { get; set; }
    public bool ShowFileExtensions { get; set; } = true;

    /// <summary>
    /// New installs default to <see cref="DirectorySortMode.FoldersFirst"/>.
    /// A value already stored in settings is left as written, including
    /// <see cref="DirectorySortMode.MixedWithFiles"/>.
    /// </summary>
    public DirectorySortMode DirectorySort { get; set; } = DirectorySortMode.FoldersFirst;
    public LayoutMode DefaultViewMode { get; set; } = LayoutMode.Details;
    public double DefaultThumbnailSize { get; set; } = 72;
    public bool DefaultDualPane { get; set; }
    public PaneSplitOrientation DefaultSplitOrientation { get; set; } = PaneSplitOrientation.Vertical;
    public bool IsPreviewPaneOpen { get; set; }
    public PreviewPanePlacement PreviewPanePlacement { get; set; } = PreviewPanePlacement.Right;
    public double PreviewPaneWidth { get; set; } = 300;
    public double PreviewPaneHeight { get; set; } = 220;
    public TabStripOrientation TabOrientation { get; set; } = TabStripOrientation.Horizontal;
    public bool ShowTabPreviews { get; set; } = true;
    public HelixExplorer.Core.Session.InactiveTabReclamationMode InactiveTabReclamation { get; set; } =
        HelixExplorer.Core.Session.InactiveTabReclamationMode.After15Minutes;

    /// <summary>
    /// Whether "Open in new tab" moves the user to the new tab. False opens it in the background and
    /// keeps them on the current tab. Explicit new tabs (Ctrl+T, Settings) always take focus.
    /// </summary>
    public bool SwitchToNewTabOnOpen { get; set; } = true;

    /// <summary>
    /// Whether a new window (app startup without an explicit <c>--path</c>) reopens the tabs and
    /// window layout from the previous session. Disabling it starts fresh every time.
    /// </summary>
    public bool RestoreSessionOnStartup { get; set; } = true;
    public List<HelixExplorer.Core.Session.SavedWorkspace> Workspaces { get; set; } = [];
    public Guid? StartupWorkspaceId { get; set; }
    public List<HelixExplorer.Core.FileSystem.BatchRenamePreset> BatchRenamePresets { get; set; } = [];

    public uint? AccentColorArgb { get; set; }
    public bool HomeListView { get; set; }
    public List<string> HomeSectionOrder { get; set; } = [];
    public List<string> HiddenHomeSections { get; set; } = [];
    public bool IsSidebarRail { get; set; }
    public List<string> SidebarSectionOrder { get; set; } = [];
    public List<string> CollapsedSidebarSections { get; set; } = [];
    public List<string> HiddenSidebarSections { get; set; } = [];
    public List<string> ToolbarCommandOrder { get; set; } = [];
    public List<string> HiddenToolbarCommands { get; set; } = [];
    public List<PinnedItem> PinnedItems { get; set; } = [];
    public List<string> PinnedPaths { get; set; } = [];
    public List<string> UnpinnedPaths { get; set; } = [];

    // Per-folder view preferences and folder colours have moved to the SQLite app database
    // (helix.db). A one-time migration in SqliteAppDatabase.Initialize() copies legacy JSON
    // entries before this class ever loads.

    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>
    /// Avalonia <see cref="Avalonia.Input.KeyGesture"/> syntax for "Open in Terminal".
    /// Empty or invalid values fall back to the default (<c>Ctrl+OemTilde</c>) at load time.
    /// </summary>
    public Dictionary<string, string> KeyboardShortcuts { get; set; } = new(StringComparer.Ordinal);

    public string OpenInTerminalGesture { get; set; } = "Ctrl+OemTilde";
    /// <summary>
    /// Whether executed search queries are recorded in recent search history.
    /// Saved searches remain available even when history recording is disabled.
    /// </summary>
    public bool SearchHistoryEnabled { get; set; } = true;

    public bool AutoCheckForUpdates { get; set; } = true;

    /// <summary>
    /// New installs default to <see cref="Settings.UpdateChannel.Stable"/> so update checks
    /// never surface a prerelease unless the user opts in.
    /// </summary>
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;
}

public enum SizeDisplayMode
{
    Binary,
    Decimal
}

public enum UpdateChannel
{
    Stable,
    Preview
}

public enum TabStripOrientation
{
    Horizontal,
    Vertical
}
