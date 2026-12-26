using HelixExplorer.Input;
using Avalonia.Input;
using HelixExplorer.Core.Models;

namespace HelixExplorer.ViewModels;

/// <summary>
/// The one list of commands the palette and the generated Sort, Group by, and Layout menus are built from.
/// Pane menus are groups of radio options; a separator goes between groups.
/// </summary>
public static class CommandRegistry
{
    public const string OpenInTerminalId = "file.openInTerminal";
    public const string AnalyzeStorageId = "view.analyseStorage";

    private static readonly Dictionary<string, string> ContextOnlyGestures = new(StringComparer.Ordinal)
    {
        ["file.open"] = "Enter",
        ["file.properties"] = "Alt+Enter",
        ["file.showMoreOptions"] = "Shift+F10",
    };

    public static IReadOnlyList<CommandDefinition<MainWindowViewModel>> Palette { get; } =
    [
        Window("window.commandPalette", "Command Palette", "View", vm => vm.ToggleCommandPaletteCommand.Execute(null), "Ctrl+Shift+P"),
        Window("file.properties", "Properties", "File", vm => vm.ShowPropertiesCommand.Execute(null), "Alt+Enter", vm => vm.ShowPropertiesCommand.CanExecute(null)),
        Window("window.close", "Close Window", "File", vm => vm.CloseWindowCommand.Execute(null), "Ctrl+Shift+W"),
        Window("file.newTab", "New Tab", "File", vm => vm.NewTabCommand.Execute(null), "Ctrl+T"),
        Window("settings.resetToolbarLayout", "Reset Toolbar Layout", "Settings", vm => vm.ResetToolbarLayoutCommand.Execute(null), ""),
        Window("file.closeTab", "Close Tab", "File", vm => vm.CloseSelectedTabCommand.Execute(null), "Ctrl+W"),
        Window("appearance.toggleTheme", "Toggle Theme", "Appearance", vm => vm.ToggleThemeCommand.Execute(null)),
        Window("file.newWindow", "New Window", "File", vm => vm.NewWindowCommand.Execute(null), "Ctrl+N"),
        Window("file.reopenClosedTab", "Reopen Closed Tab", "File", vm => vm.ReopenClosedTabCommand.Execute(null), "Ctrl+Shift+T", CanReopenClosedTab),
        Window("view.workspaces", "Workspaces", "View", vm => vm.ShowWorkspacesCommand.Execute(null)),
        Window("view.toggleSidebar", "Toggle Sidebar", "View", vm => vm.ToggleSidebarCommand.Execute(null)),
        Window("view.toggleDualPane", "Toggle Dual Pane", "View", vm => vm.ToggleDualPaneCommand.Execute(null), "Ctrl+D"),
        Window("view.toggleLinkedNavigation", "Link Split Pane Navigation", "View", vm => vm.SelectedTab?.ToggleLinkedNavigationCommand.Execute(null), canExecute: vm => vm.IsDualPaneActive),
        Window("view.compareFolders", "Compare Open Folders", "View", vm => _ = vm.SelectedTab?.CompareFoldersCommand.ExecuteAsync(null), canExecute: vm => vm.IsDualPaneActive),
        Window("view.compareFolderTrees", "Compare Folder Trees and Sync", "View", vm => _ = vm.OpenFolderSyncCommand.ExecuteAsync(null), canExecute: vm => vm.IsDualPaneActive),
        Window(AnalyzeStorageId, "Analyse Storage", "View", vm => vm.ActivePane?.AnalyzeStorageCommand.Execute(null), canExecute: vm => vm.ActivePane?.AnalyzeStorageCommand.CanExecute(null) == true),
        Window("file.findDuplicates", "Find Duplicate Files", "File", vm => vm.ShowDuplicateFilesCommand.Execute(null)),
        Window("view.togglePreviewPane", "Toggle Preview Pane", "View", vm => vm.TogglePreviewPaneCommand.Execute(null), "Alt+P"),
        Window("view.previewPanePlacement", "Switch Preview Pane Placement", "View", vm => vm.TogglePreviewPanePlacementCommand.Execute(null)),
        Window("view.filter", "Filter", "View", vm => vm.FocusFilterCommand.Execute(null), "Ctrl+F"),
        Window("view.search", "Search", "View", vm => vm.FocusSearchCommand.Execute(null), "Ctrl+Shift+F"),
        Window("view.settings", "Settings", "View", vm => vm.OpenSettingsCommand.Execute(null)),
        Window("view.toggleStatusCentre", "Toggle Status Centre", "View", vm => vm.ToggleStatusCentreCommand.Execute(null), "Ctrl+Shift+J"),
        Window("navigation.back", "Go Back", "Navigation", vm => vm.ActivePane?.GoBackCommand.Execute(null), "Alt+Left", CanGoBack),
        Window("navigation.forward", "Go Forward", "Navigation", vm => vm.ActivePane?.GoForwardCommand.Execute(null), "Alt+Right", CanGoForward),
        Window("navigation.up", "Go Up", "Navigation", vm => vm.ActivePane?.GoUpCommand.Execute(null), "Alt+Up", CanGoUp),
        Window("navigation.goToFolder", "Go to Folder", "Navigation", vm => vm.EditPathCommand.Execute(null), "Ctrl+L", CanEditPath),
        Window("navigation.refresh", "Refresh", "Navigation", vm => vm.ActivePane?.RefreshCommand.Execute(null), "F5"),
        Window("file.newFolder", "New Folder", "File", vm => vm.NewFolderCommand.Execute(null), "Ctrl+Shift+N", CanCreateFolder),
        Window("view.layout.details", "Details View", "View", vm => vm.SetViewModeCommand.Execute(LayoutMode.Details)),
        Window("view.layout.list", "List View", "View", vm => vm.SetViewModeCommand.Execute(LayoutMode.List)),
        Window("view.layout.grid", "Grid View", "View", vm => vm.SetViewModeCommand.Execute(LayoutMode.Grid)),
        Window("view.layout.miller", "Columns View", "View", vm => vm.SetViewModeCommand.Execute(LayoutMode.Miller)),
        Window("view.showHidden", "Show Hidden Items", "View", vm => vm.ToggleShowHiddenFilesCommand.Execute(null)),
        Window("view.showExtensions", "Show File Extensions", "View", vm => vm.ToggleShowFileExtensionsCommand.Execute(null)),
        Window("selection.all", "Select All", "Selection", vm => vm.SelectAllCommand.Execute(null), "Ctrl+A", CanSelectAll),
        Window("selection.clear", "Clear Selection", "Selection", vm => vm.ClearSelectionCommand.Execute(null), "Escape", CanClearSelection),
        Window("selection.invert", "Invert Selection", "Selection", vm => vm.InvertSelectionCommand.Execute(null), "Ctrl+Shift+A", CanInvertSelection),
        Window("file.copyPath", "Copy Path", "File", vm => vm.CopyPathCommand.Execute(null), "Ctrl+Shift+C", CanCopyPath),
        Window("view.pinCurrentFolder", "Add Current Folder to Favourites", "View", vm => vm.PinCurrentFolderCommand.Execute(null), canExecute: CanPinCurrentFolder),
        Window("file.undo", "Undo", "File", vm => _ = vm.UndoCommand.ExecuteAsync(null), "Ctrl+Z", CanUndo),
        Window("file.redo", "Redo", "File", vm => _ = vm.RedoCommand.ExecuteAsync(null), "Ctrl+Y", CanRedo),
        Window("file.cut", "Cut", "File", vm => vm.CutCommand.Execute(null), "Ctrl+X", CanCut),
        Window("file.copy", "Copy", "File", vm => vm.CopyCommand.Execute(null), "Ctrl+C", CanCopy),
        Window("file.copyToOtherPane", "Copy to Other Pane", "File", vm => _ = vm.CopyToOtherPaneCommand.ExecuteAsync(null), "Alt+F5", CanCopyToOtherPane),
        Window("file.moveToOtherPane", "Move to Other Pane", "File", vm => _ = vm.MoveToOtherPaneCommand.ExecuteAsync(null), "Alt+F6", CanMoveToOtherPane),
        Window("file.stageToShelf", "Add Selection to File Shelf", "File", vm => vm.AddSelectionToShelfCommand.Execute(null), "Ctrl+Shift+S", vm => vm.ActivePane?.HasSelectionForOps == true),
        Window("file.createArchive", "Create Archive", "File", vm => vm.OpenArchiveCreationCommand.Execute(vm.ActivePane), canExecute: vm => vm.ActivePane?.CanCreateArchive == true),
        Window("file.checkArchive", "Check Archive", "File", vm => vm.OpenArchiveCheckCommand.Execute(vm.ActivePane), canExecute: vm => vm.ActivePane?.CanCheckArchive == true),
        Window("navigation.restorePreDragLocation", "Return to Pre-Drag Folder", "Navigation", vm => vm.SpringLoadedDrag.RestoreOriginCommand.Execute(null), canExecute: vm => vm.SpringLoadedDrag.HasNavigated),
        Window("file.paste", "Paste", "File", vm => vm.PasteCommand.Execute(null), "Ctrl+V", CanPaste),
        Window("file.delete", "Delete", "File", vm => vm.DeleteCommand.Execute(null), "Delete", CanDelete),
        Window("file.deletePermanently", "Delete Permanently", "File", vm => vm.DeletePermanentlyCommand.Execute(null), "Shift+Delete", CanDeletePermanently),
        Window("view.nextTab", "Next Tab", "View", vm => vm.SelectNextTabCommand.Execute(null), "Ctrl+Tab"),
        Window("view.previousTab", "Previous Tab", "View", vm => vm.SelectPreviousTabCommand.Execute(null), "Ctrl+Shift+Tab"),
        Window("view.toggleTabOrientation", "Switch Tab Orientation", "View", vm => vm.ToggleTabOrientationCommand.Execute(null)),
        Window("view.previewTabSummary", "Preview Active Tab Summary", "View", vm => vm.ToggleActiveTabPreviewCommand.Execute(null), "Alt+Shift+P"),
        Window("view.searchTabs", "Search Tabs", "View", vm => vm.OpenTabSearchCommand.Execute(null), "Ctrl+Shift+O"),
        Window("view.newTabGroup", "New Tab Group", "View", vm => vm.CreateTabGroupForSelectedTabCommand.Execute(null)),
        Window("view.moveTabEarlier", "Move Tab Earlier", "View", vm => vm.MoveSelectedTabEarlierCommand.Execute(null), "Ctrl+Shift+PageUp"),
        Window("view.moveTabLater", "Move Tab Later", "View", vm => vm.MoveSelectedTabLaterCommand.Execute(null), "Ctrl+Shift+PageDown"),
        Window("file.rename", "Rename", "File", vm => vm.RenameCommand.Execute(null), "F2", CanRename),
        Window(
            OpenInTerminalId,
            "Open in Terminal",
            "File",
            vm => vm.OpenInTerminalCommand.Execute(null),
            MainWindowViewModel.AppDefaultTerminalGesture,
            CanOpenInTerminal),
        Window("git.switchBranch", "Git: Switch Branch", "Git", vm => _ = vm.ActivePane?.OpenBranchFlyoutCommand.ExecuteAsync(null)),
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> SortMenu { get; } =
    [
        [
            Option("sort.column.name", "Name", "Sort", p => p.SortColumn = SortColumn.Name, p => p.SortColumn == SortColumn.Name),
            Option("sort.column.modified", "Date", "Sort", p => p.SortColumn = SortColumn.Modified, p => p.SortColumn == SortColumn.Modified),
            Option("sort.column.type", "Type", "Sort", p => p.SortColumn = SortColumn.Type, p => p.SortColumn == SortColumn.Type),
            Option("sort.column.size", "Size", "Sort", p => p.SortColumn = SortColumn.Size, p => p.SortColumn == SortColumn.Size),
        ],
        [
            Option("sort.ascending", "Ascending", "Sort", p => p.SortDescending = false, p => !p.SortDescending),
            Option("sort.descending", "Descending", "Sort", p => p.SortDescending = true, p => p.SortDescending),
        ],
        [
            DirectorySortOption("sort.foldersFirst", "Sort folders first", DirectorySortMode.FoldersFirst),
            DirectorySortOption("sort.filesFirst", "Sort files first", DirectorySortMode.FilesFirst),
            DirectorySortOption("sort.mixed", "Sort files and folders together", DirectorySortMode.MixedWithFiles),
        ],
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> GroupByMenu { get; } =
    [
        [GroupOption("group.none", "None", GroupByMode.None)],
        [
            GroupOption("group.name", "Name", GroupByMode.Name),
            GroupOption("group.modified", "Date modified", GroupByMode.Modified),
            GroupOption("group.type", "Type", GroupByMode.Type),
            GroupOption("group.size", "Size", GroupByMode.Size),
        ],
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> LayoutMenu { get; } =
    [
        [
            LayoutOption("layout.details", "Details", LayoutMode.Details, "HelixIconTableGeometry"),
            LayoutOption("layout.list", "List", LayoutMode.List, "HelixIconListGeometry"),
            LayoutOption("layout.grid", "Grid", LayoutMode.Grid, "HelixIconGridGeometry"),
            LayoutOption("layout.miller", "Columns", LayoutMode.Miller, "HelixIconLayoutColumnThreeGeometry"),
        ],
    ];

    private static readonly Dictionary<string, string> DefaultGestures = BuildDefaultGestures();

    private static Dictionary<string, string> BuildDefaultGestures()
    {
        var gestures = new Dictionary<string, string>(ContextOnlyGestures, StringComparer.Ordinal);
        foreach (var definition in Palette)
            gestures[definition.Id] = definition.Gesture;
        return gestures;
    }

    /// <summary>
    /// Resolves the active shortcut string for <paramref name="commandId"/>, honouring the window's
    /// configured shortcuts. Returns an empty string when the command is unassigned.
    /// </summary>
    public static string ResolveGesture(string? commandId, MainWindowViewModel? window = null)
    {
        if (string.IsNullOrWhiteSpace(commandId))
            return string.Empty;

        return ResolveGesture(commandId, window?.KeyboardShortcuts);
    }

    /// <summary>
    /// Resolves the active shortcut string for <paramref name="commandId"/> with an optional override map
    /// (the seam for user-rebound shortcuts). Returns an empty string when the command is unassigned.
    /// </summary>
    public static string ResolveGesture(string? commandId, IReadOnlyDictionary<string, string>? overrides)
    {
        if (string.IsNullOrWhiteSpace(commandId))
            return string.Empty;

        if (overrides is not null && overrides.TryGetValue(commandId, out var overridden))
            return overridden?.Trim() ?? string.Empty;

        return DefaultGestures.TryGetValue(commandId, out var gesture) ? PlatformGestures.Default(gesture) : string.Empty;
    }

    public static bool IsPaneCommand(string id) => id.StartsWith("selection.", StringComparison.Ordinal)
        || id.StartsWith("navigation.", StringComparison.Ordinal)
        || id is "file.properties" or "file.newFolder" or "file.copyPath" or "file.undo" or "file.redo"
            or "file.cut" or "file.copy" or "file.paste" or "file.delete" or "file.deletePermanently"
            or "file.rename" or "file.openInTerminal" or "file.copyToOtherPane" or "file.moveToOtherPane"
            or "file.stageToShelf" or "file.createArchive" or "file.checkArchive";

    private static readonly HashSet<Key> ReservedNavigationKeys =
    [
        Key.Enter, Key.Back, Key.Space, Key.Tab, Key.Escape, Key.F6, Key.Apps
    ];

    public static string? ReservedScope(KeyGesture gesture)
    {
        if (gesture.KeyModifiers == KeyModifiers.None)
            return ReservedUnmodifiedScope(gesture.Key);

        return (gesture.Key, gesture.KeyModifiers) switch
        {
            (Key.Tab, KeyModifiers.Shift) => "Focus navigation",
            (Key.F10, KeyModifiers.Shift) => "Context menu",
            (Key.F4, KeyModifiers.Alt) => "System",
            (Key.Tab, var modifiers) when modifiers.HasFlag(KeyModifiers.Meta) || modifiers.HasFlag(KeyModifiers.Alt) => "System",
            _ => null
        };
    }

    private static string? ReservedUnmodifiedScope(Key key)
    {
        if (ReservedNavigationKeys.Contains(key))
            return "Navigation and editing";
        if (key is >= Key.F1 and <= Key.F24 || key == Key.Delete)
            return null;
        return "Text editing";
    }

    public static IEnumerable<string> ResolveGestures(CommandDefinition<MainWindowViewModel> definition, MainWindowViewModel window)
    {
        if (window.KeyboardShortcuts.TryGetValue(definition.Id, out var overridden))
        {
            yield return overridden;
            yield break;
        }
        foreach (var gesture in DefaultShortcuts(definition))
            yield return gesture;
    }

    public static IEnumerable<string> DefaultShortcuts(CommandDefinition<MainWindowViewModel> definition)
    {
        yield return definition.Gesture;
        if (definition.Id == "navigation.goToFolder")
        {
            yield return "Alt+D";
            yield return "F4";
        }
        if (definition.Id == "file.redo")
            yield return PlatformGestures.Default("Ctrl+Shift+Z");
    }

    public static IReadOnlyList<CommandDefinition<MainWindowViewModel>> FindConflicts(
        string id, IEnumerable<string> gestures, MainWindowViewModel window)
    {
        var proposed = new HashSet<KeyGesture>();
        foreach (var gesture in gestures)
            if (TryParseGesture(gesture, out var parsed) && parsed is not null)
                proposed.Add(parsed);
        return Palette.Where(other => other.Id != id && ResolveGestures(other, window).Any(candidate =>
            TryParseGesture(candidate, out var existing) && existing is not null && proposed.Contains(existing))).ToArray();
    }

    public static bool TryParseGesture(string? gesture, out KeyGesture? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(gesture))
            return false;

        try
        {
            parsed = KeyGesture.Parse(gesture);
            return parsed is not null;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static string FormatTooltip(string label, string? gesture)
        => string.IsNullOrWhiteSpace(gesture) ? label : $"{label} ({PlatformGestures.Display(gesture)})";

    private static CommandDefinition<MainWindowViewModel> Window(
        string id,
        string label,
        string category,
        Action<MainWindowViewModel> execute,
        string gesture = "",
        Func<MainWindowViewModel, bool>? canExecute = null)
        => new(id, label, category, null, PlatformGestures.Default(gesture), execute, canExecute);

    private static CommandDefinition<PaneViewModel> Option(
        string id,
        string label,
        string category,
        Action<PaneViewModel> execute,
        Func<PaneViewModel, bool> isChecked,
        string? icon = null)
        => new(id, label, category, icon, string.Empty, execute, IsChecked: isChecked);

    private static CommandDefinition<PaneViewModel> DirectorySortOption(string id, string label, DirectorySortMode mode)
        => Option(id, label, "Sort", p => p.DirectorySort = mode, p => p.DirectorySort == mode);

    private static CommandDefinition<PaneViewModel> GroupOption(string id, string label, GroupByMode mode)
        => Option(id, label, "Group by", p => p.GroupBy = mode, p => p.GroupBy == mode);

    private static CommandDefinition<PaneViewModel> LayoutOption(string id, string label, LayoutMode mode, string icon)
        => Option(id, label, "Layout", p => p.SetViewMode(mode), p => p.ViewMode == mode, icon);

    // Window file commands report CanExecute false while the palette query box is focused.
    // These predicates keep that text-focus gate out so a row is dimmed only when the operation itself cannot run.
    private static bool CanReopenClosedTab(MainWindowViewModel vm) => vm.HasClosedTab;

    private static bool CanGoBack(MainWindowViewModel vm)
        => vm.ActivePane?.GoBackCommand.CanExecute(null) == true;

    private static bool CanGoForward(MainWindowViewModel vm)
        => vm.ActivePane?.GoForwardCommand.CanExecute(null) == true;

    private static bool CanGoUp(MainWindowViewModel vm)
        => vm.ActivePane?.GoUpCommand.CanExecute(null) == true;

    private static bool CanEditPath(MainWindowViewModel vm)
        => vm.EditPathCommand.CanExecute(null);

    private static bool CanCreateFolder(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, CanCreateFolderHere: true };

    private static bool CanSelectAll(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, CanSelectAllHere: true };

    private static bool CanClearSelection(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, SelectedCount: > 0 };

    private static bool CanInvertSelection(MainWindowViewModel vm) => CanSelectAll(vm);

    private static bool CanCopyPath(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false } pane && pane.CanCopyPath();

    private static bool CanPinCurrentFolder(MainWindowViewModel vm)
        => vm.PinCurrentFolderCommand.CanExecute(null);

    private static bool CanUndo(MainWindowViewModel vm)
        => vm.ActivePane is not { IsRenaming: true }
           && !vm.OperationReporter.IsBusy
           && vm.UndoDescription is { Length: > 0 };

    private static bool CanRedo(MainWindowViewModel vm)
        => vm.ActivePane is not { IsRenaming: true }
           && !vm.OperationReporter.IsBusy
           && vm.RedoDescription is { Length: > 0 };

    private static bool CanCut(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, HasSelectionForOps: true };

    private static bool CanCopy(MainWindowViewModel vm) => CanCut(vm);

    private static bool CanCopyToOtherPane(MainWindowViewModel vm)
        => vm.ActivePane is not { IsRenaming: true }
           && vm.SelectedTab?.CanCopyToOtherPane == true;

    private static bool CanMoveToOtherPane(MainWindowViewModel vm)
        => vm.ActivePane is not { IsRenaming: true }
           && vm.SelectedTab?.CanMoveToOtherPane == true;

    private static bool CanPaste(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, CanCreateFolderHere: true };

    private static bool CanDelete(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, HasSelectionForDelete: true };

    private static bool CanDeletePermanently(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, HasSelectionForDeletePerm: true };

    private static bool CanRename(MainWindowViewModel vm)
        => vm.ActivePane is { IsRenaming: false, HasSingleSelectionForOps: true };

    // The window command refuses while the palette is open so its key binding does not fire.
    // The pane command is the availability the row should show.
    private static bool CanOpenInTerminal(MainWindowViewModel vm)
        => vm.ActivePane?.OpenInTerminalCommand.CanExecute(null) == true;
}
