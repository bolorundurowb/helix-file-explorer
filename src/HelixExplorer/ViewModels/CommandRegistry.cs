using HelixExplorer.Localization;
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
        Window("window.commandPalette", UiStrings.Get("CommandPaletteTitle"), UiStrings.Get("View"), vm => vm.ToggleCommandPaletteCommand.Execute(null), "Ctrl+Shift+P"),
        Window("file.properties", UiStrings.Get("Properties"), UiStrings.Get("File"), vm => vm.ShowPropertiesCommand.Execute(null), "Alt+Enter", vm => vm.ShowPropertiesCommand.CanExecute(null)),
        Window("window.close", UiStrings.Get("CloseWindowTitle"), UiStrings.Get("File"), vm => vm.CloseWindowCommand.Execute(null), "Ctrl+Shift+W"),
        Window("file.newTab", UiStrings.Get("NewTab2"), UiStrings.Get("File"), vm => vm.NewTabCommand.Execute(null), "Ctrl+T"),
        Window("settings.resetToolbarLayout", UiStrings.Get("ResetToolbarLayout"), UiStrings.Get("Settings"), vm => vm.ResetToolbarLayoutCommand.Execute(null), ""),
        Window("file.closeTab", UiStrings.Get("CloseTab2"), UiStrings.Get("File"), vm => vm.CloseSelectedTabCommand.Execute(null), "Ctrl+W"),
        Window("appearance.toggleTheme", UiStrings.Get("ToggleTheme"), UiStrings.Get("Appearance"), vm => vm.ToggleThemeCommand.Execute(null)),
        Window("file.newWindow", UiStrings.Get("NewWindow2"), UiStrings.Get("File"), vm => vm.NewWindowCommand.Execute(null), "Ctrl+N"),
        Window("file.reopenClosedTab", UiStrings.Get("ReopenClosedTab2"), UiStrings.Get("File"), vm => vm.ReopenClosedTabCommand.Execute(null), "Ctrl+Shift+T", CanReopenClosedTab),
        Window("view.workspaces", UiStrings.Get("Workspaces"), UiStrings.Get("View"), vm => vm.ShowWorkspacesCommand.Execute(null)),
        Window("view.toggleSidebar", UiStrings.Get("ToggleSidebar"), UiStrings.Get("View"), vm => vm.ToggleSidebarCommand.Execute(null)),
        Window("view.toggleDualPane", UiStrings.Get("ToggleDualPane"), UiStrings.Get("View"), vm => vm.ToggleDualPaneCommand.Execute(null), "Ctrl+D"),
        Window("view.toggleLinkedNavigation", UiStrings.Get("LinkSplitPaneNavigation"), UiStrings.Get("View"), vm => vm.SelectedTab?.ToggleLinkedNavigationCommand.Execute(null), canExecute: vm => vm.IsDualPaneActive),
        Window("view.compareFolders", UiStrings.Get("CompareOpenFolders"), UiStrings.Get("View"), vm => _ = vm.SelectedTab?.CompareFoldersCommand.ExecuteAsync(null), canExecute: vm => vm.IsDualPaneActive),
        Window("view.compareFolderTrees", UiStrings.Get("CompareFolderTreesAndSync"), UiStrings.Get("View"), vm => _ = vm.OpenFolderSyncCommand.ExecuteAsync(null), canExecute: vm => vm.IsDualPaneActive),
        Window(AnalyzeStorageId, UiStrings.Get("AnalyseStorageCommand"), UiStrings.Get("View"), vm => vm.ActivePane?.AnalyzeStorageCommand.Execute(null), canExecute: vm => vm.ActivePane?.AnalyzeStorageCommand.CanExecute(null) == true),
        Window("file.findDuplicates", UiStrings.Get("FindDuplicateFilesCommand"), UiStrings.Get("File"), vm => vm.ShowDuplicateFilesCommand.Execute(null)),
        Window("view.togglePreviewPane", UiStrings.Get("TogglePreviewPane"), UiStrings.Get("View"), vm => vm.TogglePreviewPaneCommand.Execute(null), "Alt+P"),
        Window("view.previewPanePlacement", UiStrings.Get("SwitchPreviewPanePlacement"), UiStrings.Get("View"), vm => vm.TogglePreviewPanePlacementCommand.Execute(null)),
        Window("view.filter", UiStrings.Get("Filter"), UiStrings.Get("View"), vm => vm.FocusFilterCommand.Execute(null), "Ctrl+F"),
        Window("view.search", UiStrings.Get("Search"), UiStrings.Get("View"), vm => vm.FocusSearchCommand.Execute(null), "Ctrl+Shift+F"),
        Window("view.settings", UiStrings.Get("Settings"), UiStrings.Get("View"), vm => vm.OpenSettingsCommand.Execute(null)),
        Window("view.toggleStatusCentre", UiStrings.Get("ToggleStatusCentre"), UiStrings.Get("View"), vm => vm.ToggleStatusCentreCommand.Execute(null), "Ctrl+Shift+J"),
        Window("navigation.back", UiStrings.Get("GoBack2"), UiStrings.Get("Navigation"), vm => vm.ActivePane?.GoBackCommand.Execute(null), "Alt+Left", CanGoBack),
        Window("navigation.forward", UiStrings.Get("GoForward2"), UiStrings.Get("Navigation"), vm => vm.ActivePane?.GoForwardCommand.Execute(null), "Alt+Right", CanGoForward),
        Window("navigation.up", UiStrings.Get("GoUp2"), UiStrings.Get("Navigation"), vm => vm.ActivePane?.GoUpCommand.Execute(null), "Alt+Up", CanGoUp),
        Window("navigation.goToFolder", UiStrings.Get("GoToFolder"), UiStrings.Get("Navigation"), vm => vm.EditPathCommand.Execute(null), "Ctrl+L", CanEditPath),
        Window("navigation.refresh", UiStrings.Get("Refresh"), UiStrings.Get("Navigation"), vm => vm.ActivePane?.RefreshCommand.Execute(null), "F5"),
        Window("file.newFolder", UiStrings.Get("NewFolder2"), UiStrings.Get("File"), vm => vm.NewFolderCommand.Execute(null), "Ctrl+Shift+N", CanCreateFolder),
        Window("view.layout.details", UiStrings.Get("DetailsView"), UiStrings.Get("View"), vm => vm.SetViewModeCommand.Execute(LayoutMode.Details)),
        Window("view.layout.list", UiStrings.Get("ListView"), UiStrings.Get("View"), vm => vm.SetViewModeCommand.Execute(LayoutMode.List)),
        Window("view.layout.grid", UiStrings.Get("GridView"), UiStrings.Get("View"), vm => vm.SetViewModeCommand.Execute(LayoutMode.Grid)),
        Window("view.layout.miller", UiStrings.Get("ColumnsView"), UiStrings.Get("View"), vm => vm.SetViewModeCommand.Execute(LayoutMode.Miller)),
        Window("view.showHidden", UiStrings.Get("ShowHiddenItems"), UiStrings.Get("View"), vm => vm.ToggleShowHiddenFilesCommand.Execute(null)),
        Window("view.showExtensions", UiStrings.Get("ShowFileExtensions"), UiStrings.Get("View"), vm => vm.ToggleShowFileExtensionsCommand.Execute(null)),
        Window("selection.all", UiStrings.Get("SelectAll2"), UiStrings.Get("Selection"), vm => vm.SelectAllCommand.Execute(null), "Ctrl+A", CanSelectAll),
        Window("selection.clear", UiStrings.Get("ClearSelection2"), UiStrings.Get("Selection"), vm => vm.ClearSelectionCommand.Execute(null), "Escape", CanClearSelection),
        Window("selection.invert", UiStrings.Get("InvertSelection2"), UiStrings.Get("Selection"), vm => vm.InvertSelectionCommand.Execute(null), "Ctrl+Shift+A", CanInvertSelection),
        Window("file.copyPath", UiStrings.Get("CopyPath2"), UiStrings.Get("File"), vm => vm.CopyPathCommand.Execute(null), "Ctrl+Shift+C", CanCopyPath),
        Window("view.pinCurrentFolder", UiStrings.Get("AddCurrentFolderToFavourites"), UiStrings.Get("View"), vm => vm.PinCurrentFolderCommand.Execute(null), canExecute: CanPinCurrentFolder),
        Window("file.undo", UiStrings.Get("Undo"), UiStrings.Get("File"), vm => _ = vm.UndoCommand.ExecuteAsync(null), "Ctrl+Z", CanUndo),
        Window("file.redo", UiStrings.Get("Redo"), UiStrings.Get("File"), vm => _ = vm.RedoCommand.ExecuteAsync(null), "Ctrl+Y", CanRedo),
        Window("file.cut", UiStrings.Get("Cut"), UiStrings.Get("File"), vm => vm.CutCommand.Execute(null), "Ctrl+X", CanCut),
        Window("file.copy", UiStrings.Get("Copy"), UiStrings.Get("File"), vm => vm.CopyCommand.Execute(null), "Ctrl+C", CanCopy),
        Window("file.copyToOtherPane", UiStrings.Get("CopyToOtherPane"), UiStrings.Get("File"), vm => _ = vm.CopyToOtherPaneCommand.ExecuteAsync(null), "Alt+F5", CanCopyToOtherPane),
        Window("file.moveToOtherPane", UiStrings.Get("MoveToOtherPane"), UiStrings.Get("File"), vm => _ = vm.MoveToOtherPaneCommand.ExecuteAsync(null), "Alt+F6", CanMoveToOtherPane),
        Window("file.stageToShelf", UiStrings.Get("AddSelectionToFileShelf"), UiStrings.Get("File"), vm => vm.AddSelectionToShelfCommand.Execute(null), "Ctrl+Shift+S", vm => vm.ActivePane?.HasSelectionForOps == true),
        Window("file.createArchive", UiStrings.Get("CreateArchiveCommand"), UiStrings.Get("File"), vm => vm.OpenArchiveCreationCommand.Execute(vm.ActivePane), canExecute: vm => vm.ActivePane?.CanCreateArchive == true),
        Window("file.checkArchive", UiStrings.Get("CheckArchiveCommand"), UiStrings.Get("File"), vm => vm.OpenArchiveCheckCommand.Execute(vm.ActivePane), canExecute: vm => vm.ActivePane?.CanCheckArchive == true),
        Window("navigation.restorePreDragLocation", UiStrings.Get("ReturnToPreDragFolder"), UiStrings.Get("Navigation"), vm => vm.SpringLoadedDrag.RestoreOriginCommand.Execute(null), canExecute: vm => vm.SpringLoadedDrag.HasNavigated),
        Window("file.paste", UiStrings.Get("Paste"), UiStrings.Get("File"), vm => vm.PasteCommand.Execute(null), "Ctrl+V", CanPaste),
        Window("file.delete", UiStrings.Get("Delete"), UiStrings.Get("File"), vm => vm.DeleteCommand.Execute(null), "Delete", CanDelete),
        Window("file.deletePermanently", UiStrings.Get("DeletePermanently2"), UiStrings.Get("File"), vm => vm.DeletePermanentlyCommand.Execute(null), "Shift+Delete", CanDeletePermanently),
        Window("view.nextTab", UiStrings.Get("NextTab2"), UiStrings.Get("View"), vm => vm.SelectNextTabCommand.Execute(null), "Ctrl+Tab"),
        Window("view.previousTab", UiStrings.Get("PreviousTab2"), UiStrings.Get("View"), vm => vm.SelectPreviousTabCommand.Execute(null), "Ctrl+Shift+Tab"),
        Window("view.toggleTabOrientation", UiStrings.Get("SwitchTabOrientation"), UiStrings.Get("View"), vm => vm.ToggleTabOrientationCommand.Execute(null)),
        Window("view.previewTabSummary", UiStrings.Get("PreviewActiveTabSummary"), UiStrings.Get("View"), vm => vm.ToggleActiveTabPreviewCommand.Execute(null), "Alt+Shift+P"),
        Window("view.searchTabs", UiStrings.Get("SearchTabs"), UiStrings.Get("View"), vm => vm.OpenTabSearchCommand.Execute(null), "Ctrl+Shift+O"),
        Window("view.newTabGroup", UiStrings.Get("NewTabGroup"), UiStrings.Get("View"), vm => vm.CreateTabGroupForSelectedTabCommand.Execute(null)),
        Window("view.moveTabEarlier", UiStrings.Get("MoveTabEarlier"), UiStrings.Get("View"), vm => vm.MoveSelectedTabEarlierCommand.Execute(null), "Ctrl+Shift+PageUp"),
        Window("view.moveTabLater", UiStrings.Get("MoveTabLater"), UiStrings.Get("View"), vm => vm.MoveSelectedTabLaterCommand.Execute(null), "Ctrl+Shift+PageDown"),
        Window("file.rename", UiStrings.Get("Rename"), UiStrings.Get("File"), vm => vm.RenameCommand.Execute(null), "F2", CanRename),
        Window(
            OpenInTerminalId,
            UiStrings.Get("OpenInTerminal"),
            UiStrings.Get("File"),
            vm => vm.OpenInTerminalCommand.Execute(null),
            MainWindowViewModel.AppDefaultTerminalGesture,
            CanOpenInTerminal),
        Window("git.switchBranch", UiStrings.Get("GitSwitchBranch"), UiStrings.Get("Git"), vm => _ = vm.ActivePane?.OpenBranchFlyoutCommand.ExecuteAsync(null)),
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> SortMenu { get; } =
    [
        [
            Option("sort.column.name", UiStrings.Get("Name"), UiStrings.Get("Sort"), p => p.SortColumn = SortColumn.Name, p => p.SortColumn == SortColumn.Name),
            Option("sort.column.modified", UiStrings.Get("Date"), UiStrings.Get("Sort"), p => p.SortColumn = SortColumn.Modified, p => p.SortColumn == SortColumn.Modified),
            Option("sort.column.type", UiStrings.Get("Type"), UiStrings.Get("Sort"), p => p.SortColumn = SortColumn.Type, p => p.SortColumn == SortColumn.Type),
            Option("sort.column.size", UiStrings.Get("Size"), UiStrings.Get("Sort"), p => p.SortColumn = SortColumn.Size, p => p.SortColumn == SortColumn.Size),
        ],
        [
            Option("sort.ascending", UiStrings.Get("Ascending"), UiStrings.Get("Sort"), p => p.SortDescending = false, p => !p.SortDescending),
            Option("sort.descending", UiStrings.Get("Descending"), UiStrings.Get("Sort"), p => p.SortDescending = true, p => p.SortDescending),
        ],
        [
            DirectorySortOption("sort.foldersFirst", UiStrings.Get("SortFoldersFirst"), DirectorySortMode.FoldersFirst),
            DirectorySortOption("sort.filesFirst", UiStrings.Get("SortFilesFirst"), DirectorySortMode.FilesFirst),
            DirectorySortOption("sort.mixed", UiStrings.Get("SortFilesAndFoldersTogether"), DirectorySortMode.MixedWithFiles),
        ],
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> GroupByMenu { get; } =
    [
        [GroupOption("group.none", UiStrings.Get("None"), GroupByMode.None)],
        [
            GroupOption("group.name", UiStrings.Get("Name"), GroupByMode.Name),
            GroupOption("group.modified", UiStrings.Get("DateModified"), GroupByMode.Modified),
            GroupOption("group.type", UiStrings.Get("Type"), GroupByMode.Type),
            GroupOption("group.size", UiStrings.Get("Size"), GroupByMode.Size),
        ],
    ];

    public static IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> LayoutMenu { get; } =
    [
        [
            LayoutOption("layout.details", UiStrings.Get("Details"), LayoutMode.Details, "HelixIconTableGeometry"),
            LayoutOption("layout.list", UiStrings.Get("List"), LayoutMode.List, "HelixIconListGeometry"),
            LayoutOption("layout.grid", UiStrings.Get("Grid"), LayoutMode.Grid, "HelixIconGridGeometry"),
            LayoutOption("layout.miller", UiStrings.Get("Columns"), LayoutMode.Miller, "HelixIconLayoutColumnThreeGeometry"),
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
            (Key.Tab, KeyModifiers.Shift) => UiStrings.Get("ShortcutScopeFocusNavigation"),
            (Key.F10, KeyModifiers.Shift) => UiStrings.Get("ShortcutScopeContextMenu"),
            (Key.F4, KeyModifiers.Alt) => UiStrings.Get("ShortcutScopeSystem"),
            (Key.Tab, var modifiers) when modifiers.HasFlag(KeyModifiers.Meta) || modifiers.HasFlag(KeyModifiers.Alt) => UiStrings.Get("ShortcutScopeSystem"),
            _ => null
        };
    }

    private static string? ReservedUnmodifiedScope(Key key)
    {
        if (ReservedNavigationKeys.Contains(key))
            return UiStrings.Get("ShortcutScopeNavigationAndEditing");
        if (key is >= Key.F1 and <= Key.F24 || key == Key.Delete)
            return null;
        return UiStrings.Get("ShortcutScopeTextEditing");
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
        => Option(id, label, UiStrings.Get("Sort"), p => p.DirectorySort = mode, p => p.DirectorySort == mode);

    private static CommandDefinition<PaneViewModel> GroupOption(string id, string label, GroupByMode mode)
        => Option(id, label, UiStrings.Get("GroupBy"), p => p.GroupBy = mode, p => p.GroupBy == mode);

    private static CommandDefinition<PaneViewModel> LayoutOption(string id, string label, LayoutMode mode, string icon)
        => Option(id, label, UiStrings.Get("Layout"), p => p.SetViewMode(mode), p => p.ViewMode == mode, icon);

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
