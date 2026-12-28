using HelixExplorer.Localization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Controls;
using HelixExplorer.Converters;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Sorting;
using HelixExplorer.Input;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using HelixExplorer.ViewModels.Pane;

namespace HelixExplorer.Views;

public sealed partial class PaneView : UserControl
{
    private void OnAddToShelf(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PaneViewModel pane && TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel window)
            window.AddPaneSelectionToShelf(pane);
    }

    private void OnCreateArchive(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PaneViewModel pane && TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel window)
        {
            // The dialogue returns focus to whatever had it before, which must not be the closing menu.
            FocusActiveListing();
            window.OpenArchiveCreationCommand.Execute(pane);
        }
    }

    private void OnCheckArchive(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PaneViewModel pane && TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel window)
        {
            // The dialogue returns focus to whatever had it before, which must not be the closing menu.
            FocusActiveListing();
            window.OpenArchiveCheckCommand.Execute(pane);
        }
    }

    private const double WheelThumbnailStep = 16;
    private const double DragThreshold = 4;

    /// <summary>
    /// Delay after a second click on an already-selected item before entering rename (Explorer-like).
    /// Longer than a typical double-click so open still wins on DoubleTapped.
    /// </summary>
    private static readonly TimeSpan RenameClickDelay = TimeSpan.FromMilliseconds(750);

    /// <summary>
    /// Miller opens the next column only after the selection rests, so holding Down does not
    /// enumerate every folder the highlight passes through.
    /// </summary>
    private static readonly TimeSpan MillerActivateDelay = TimeSpan.FromMilliseconds(250);

    private enum PointerInteractionMode
    {
        None,
        MarqueePending,
        DragOutPending
    }

    private PaneViewModel? _pane;
    private Point? _pressPoint;
    private PointerPressedEventArgs? _pressArgs;
    private Control? _pressHost;
    private bool _dragStarted;
    // Full selection captured at press time, before the native control collapses a multi-selection
    // to the pressed row. Used so a drag that starts on a member of a group carries the whole group.
    private List<EntryItemViewModel>? _dragSelectionSnapshot;
    private EntryItemViewModel? _deferredCollapseEntry;
    private bool _syncingSelectionToView;
    private bool _applyingNativeSelection;
    private bool _selectionSyncPending;
    private PointerInteractionMode _interactionMode;
    private EntryItemViewModel? _dropTargetEntry;
    private DispatcherTimer? _renameClickTimer;
    private EntryItemViewModel? _renameClickTarget;
    // Set when Details activates on ClickCount so a later DoubleTapped does not open the item twice.
    private EntryItemViewModel? _detailsActivatedOnClick;
    private readonly List<Control> _millerColumns = new();
    private readonly Dictionary<Control, List<Control>> _headerAndScrollbarCache = new();
    private int _millerRequestVersion;
    private DispatcherTimer? _millerActivateTimer;
    private ListBox? _millerActivateList;
    private EntryItemViewModel? _millerActivateEntry;
    private bool _millerSuppressColumnOpen;
    private bool _millerFocusNewColumn;
    private readonly FuncDataTemplate<EntryItemViewModel> _millerItemTemplate = new(CreateMillerItem);

    private static Control CreateMillerItem(EntryItemViewModel? item, INameScope _)
    {
        var icon = new EntryVisualView
        {
            Width = 20,
            Height = 20,
            DataContext = item,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var letter = new TextBlock
        {
            DataContext = item,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 6, 0),
            [!TextBlock.TextProperty] = new Binding(nameof(EntryItemViewModel.GitStatus))
            {
                Converter = GitStatusLetterConverter.Instance
            },
            [!TextBlock.IsVisibleProperty] = new Binding(nameof(EntryItemViewModel.GitStatus))
            {
                Converter = GitStatusBadgeVisibleConverter.Instance
            },
            [!ToolTip.TipProperty] = new Binding(nameof(EntryItemViewModel.GitStatus))
            {
                Converter = GitStatusTooltipConverter.Instance
            },
            [!TextBlock.ForegroundProperty] = CreateNameForegroundBinding(),
        };
        var name = new TextBlock
        {
            DataContext = item,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            [!TextBlock.TextProperty] = new Binding(nameof(EntryItemViewModel.DisplayName)),
            [!TextBlock.ForegroundProperty] = CreateNameForegroundBinding(),
        };
        Grid.SetColumn(letter, 1);
        Grid.SetColumn(name, 2);

        var row = new Grid
        {
            DataContext = item,
            ColumnDefinitions = new ColumnDefinitions("28,Auto,*"),
            [!ToolTip.TipProperty] = new Binding(nameof(EntryItemViewModel.HoverText))
        };
        row.Children.Add(icon);
        row.Children.Add(letter);
        row.Children.Add(name);
        return row;
    }

    private static MultiBinding CreateNameForegroundBinding() => new()
    {
        Converter = GitFileStatusBrushConverter.Instance,
        Bindings =
        {
            new Binding(nameof(EntryItemViewModel.GitStatus)),
            // Same revision the other name bindings watch. ActualThemeVariant does not change
            // when System mode is re-applied after an OS light/dark switch.
            new DynamicResourceExtension(AvaloniaThemeService.ThemeRevisionResourceKey),
        },
    };

    public PaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        DetailsGrid.ContextRequested += OnDetailsContextRequested;
        DetailsGrid.LoadingRow += OnDetailsLoadingRow;
        ListView.ContainerPrepared += OnListContainerPrepared;

        // The DataGrid and ListBox mark PointerPressed/PointerMoved handled for their own selection
        // before the event bubbles to the normally-attached handlers, so the drag-out gesture never
        // started on an item press. Register these with handledEventsToo:true so drag detection
        // still runs after the control has handled selection.
        AttachDragGestureHandlers(DetailsGrid);
        AttachDragGestureHandlers(ListView);
        AttachDragGestureHandlers(GridView);
        // Grid's inner ListBox marks presses handled; XAML PointerPressed on GridView never sees blank
        // clicks without handledEventsToo — arm marquee/clear here instead.
        GridView.AddHandler(PointerPressedEvent, OnGridBlankPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnBlankAreaPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);

        // TextInput is a bubble-only routed event, so this cannot be a tunnel handler. handledEventsToo
        // makes it run even when a list control already applied its own built-in text search, and the
        // pane search then has the last word — one behaviour (cycling, narrowing, idle timeout) across
        // Details, List and Grid.
        AddHandler(TextInputEvent, OnPaneTextInput, RoutingStrategies.Bubble, handledEventsToo: true);

        // The dual-pane host toggles IsVisible on an ancestor, which raises no event here, so flush a
        // selection sync that was skipped while hidden on the next layout pass instead.
        LayoutUpdated += OnPaneLayoutUpdated;
    }

    private void AttachDragGestureHandlers(Control control)
    {
        // Tunnel runs before DataGrid/ListBox selection, so we can detect Explorer's
        // "second click on already-selected item" for rename. Grid uses OnGridItemPointerPressed.
        if (!ReferenceEquals(control, GridView))
            control.AddHandler(PointerPressedEvent, OnDetailsOrListRenamePointerPressed, RoutingStrategies.Tunnel);

        control.AddHandler(PointerPressedEvent, OnItemDragArmPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(PointerPressedEvent, OnBlankAreaPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        control.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private PaneViewModel? Pane => DataContext as PaneViewModel;

    private IReadOnlyList<EntryItemViewModel> _lastVisibleViewport = [];

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        CancelPendingRenameClick();
        _lastVisibleViewport = [];
        if (_pane is not null)
        {
            _pane.UpdateVisibleViewport([]);
            _pane.PropertyChanged -= OnPanePropertyChanged;
            _pane.Navigated -= OnPaneNavigated;
            _pane.SortChanged -= OnPaneSortChanged;
            _pane.BringEntryIntoViewRequested -= OnBringEntryIntoViewRequested;
            _pane.ScrollRestoreRequested -= OnScrollRestoreRequested;
            if (GetActiveScrollViewer() is { } prevScroll)
                _pane.SavedScrollOffset = prevScroll.Offset.Y;
        }

        _pane = DataContext as PaneViewModel;
        if (_pane is null)
        {
            Classes.Set("inactive", false);
            return;
        }

        _pane.PropertyChanged += OnPanePropertyChanged;
        _pane.Navigated += OnPaneNavigated;
        _pane.SortChanged += OnPaneSortChanged;
        _pane.BringEntryIntoViewRequested += OnBringEntryIntoViewRequested;
        _pane.ScrollRestoreRequested += OnScrollRestoreRequested;
        UpdateInactiveClass();
        PrefillContextMenus(_pane);
        if (_pane.IsMillerView)
            RebuildMiller();
    }

    /// <summary>
    /// Opening refills these on every show, but a submenu that is still empty when its parent first opens does
    /// not render as a submenu, so the generated Sort by / Group by / Layout / colour items are seeded up front.
    /// </summary>
    private void PrefillContextMenus(PaneViewModel pane)
    {
        var window = TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;
        if (this.TryFindResource("EntryContextMenu", out var entryMenu) && entryMenu is ContextMenu entry)
        {
            CommandMenuBuilder.FillTaggedSubmenus(entry.Items, pane);
            CommandMenuBuilder.ApplyCommandShortcuts(entry.Items, window);
        }

        if (this.TryFindResource("EmptyAreaContextMenu", out var emptyMenu) && emptyMenu is ContextMenu empty)
        {
            CommandMenuBuilder.FillTaggedSubmenus(empty.Items, pane);
            CommandMenuBuilder.ApplyCommandShortcuts(empty.Items, window);
        }
    }

    private void OnPaneNavigated(object? sender, EventArgs e)
    {
        // Miller columns snapshot Entries; ItemCount alone misses same-count navigations.
        if (_pane?.IsMillerView == true)
            RebuildMiller();
    }

    private void OnPaneSortChanged(object? sender, EventArgs e)
    {
        // Miller columns snapshot Entries, so a re-sort (same items, same count) is otherwise invisible.
        if (_pane?.IsMillerView == true)
            RebuildMiller();
    }

    private void OnScrollRestoreRequested(object? sender, double offsetY)
    {
        var pane = _pane;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_pane, pane))
                return;

            if (GetActiveScrollViewer() is { } scroll)
                scroll.Offset = new Vector(scroll.Offset.X, offsetY);
        }, DispatcherPriority.Loaded);
    }

    private ScrollViewer? GetActiveScrollViewer()
        => GetVisibleControl()?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_pane is null)
            return;

        if (e.PropertyName == nameof(PaneViewModel.IsRenaming) && _pane.IsRenaming)
        {
            Dispatcher.UIThread.Post(FocusRenameEditor, DispatcherPriority.Loaded);
        }
        else if (_pane.IsMillerView
                 && e.PropertyName is nameof(PaneViewModel.ViewMode)
                     or nameof(PaneViewModel.CurrentPath)
                     or nameof(PaneViewModel.ItemCount)
                     or nameof(PaneViewModel.ShowFileExtensions))
        {
            RebuildMiller();
        }
        else if (e.PropertyName is nameof(PaneViewModel.IsSelectionActive) or nameof(PaneViewModel.IsActive))
        {
            UpdateInactiveClass();
        }
        else if (e.PropertyName == nameof(PaneViewModel.SelectedCount))
        {
            // Keep DataGrid/ListBox chrome in sync when selection changes programmatically
            // (blank clear, Clear/Invert commands, Select All from the window VM). Changes the control
            // itself originated are already reflected there — syncing back would re-drive its
            // selection (and current cell) for every keystroke of a Shift+Down run.
            if (!_applyingNativeSelection)
                SyncSelectionToView();
        }
    }

    private void OnPaneLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsEffectivelyVisible)
        {
            _lastVisibleViewport = [];
            return;
        }

        if (_selectionSyncPending)
            SyncSelectionToView();

        if (_pane is null)
            return;

        var visible = new List<EntryItemViewModel>();
        CollectVisibleEntries(visible);
        if (!_lastVisibleViewport.SequenceEqual(visible))
        {
            _lastVisibleViewport = visible;
            _pane.UpdateVisibleViewport(visible);
        }
    }

    private void CollectVisibleEntries(List<EntryItemViewModel> visible)
    {
        if (_pane is null)
            return;

        if (_pane.IsGridView)
        {
            GridView.CollectEntriesInRect(new Rect(GridView.Bounds.Size), visible);
            return;
        }

        if (_pane.IsDetailsView)
        {
            CollectVisibleItems(DetailsGrid, visible);
            return;
        }

        if (_pane.IsListView)
        {
            CollectVisibleItems(ListView, visible);
            return;
        }

        if (_pane.IsMillerView)
        {
            foreach (var column in _millerColumns)
                CollectVisibleItems(column, visible);
        }
    }

    private static void CollectVisibleItems(Control items, List<EntryItemViewModel> visible)
    {
        foreach (var descendant in items.GetVisualDescendants())
        {
            if (descendant is not Control { DataContext: EntryItemViewModel entry, IsEffectivelyVisible: true } container)
                continue;
            if (container is not (DataGridRow or ListBoxItem))
                continue;
            if (container.Bounds.Width < 1 || container.Bounds.Height < 1)
                continue;

            visible.Add(entry);
        }
    }

    private void OnBringEntryIntoViewRequested(object? sender, EntryItemViewModel entry)
    {
        // Posted so the target container exists: the request can arrive during a listing publish or a
        // view-mode switch, before the list has been laid out.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (Pane is null || !IsEffectivelyVisible)
                    return;

                switch (GetVisibleControl())
                {
                    case DataGrid grid:
                        grid.ScrollIntoView(entry, null);
                        break;
                    case ListBox list:
                        list.ScrollIntoView(entry);
                        break;
                    case VirtualizingFileGrid gridView:
                        gridView.ScrollIntoView(entry);
                        break;
                }
            },
            DispatcherPriority.Loaded);
    }

    private async void OnEntryContextMenuOpening(object? sender, CancelEventArgs e)
    {
        // Avalonia raises Opening before it positions the menu and only ever sets the placement target on the
        // menu's inner popup, so ContextMenu.PlacementTarget is null here for a right-click. The menu is a
        // resource of this view, so the pane it acts on is this view's pane.
        if (sender is not ContextMenu menu || Pane is not { } pane)
            return;

        // Window-level commands (shortcut, palette) follow the active pane, so they must agree with the pane
        // whose menu is showing even when it was opened from the keyboard.
        pane.RequestActivation();
        menu.DataContext = pane;
        CommandMenuBuilder.FillTaggedSubmenus(menu.Items, pane);
        CommandMenuBuilder.ApplyCommandShortcuts(menu.Items, TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel);
        pane.NotifyCommandsCanExecuteChanged();
        OrganiseContextMenuItems(menu.Items, pane);
        // Resolve clipboard validity before command state is applied so Paste enablement matches
        // the current internal/OS payload (including external Explorer copies).
        await pane.RefreshPasteAvailabilityAsync().ConfigureAwait(true);
        pane.NotifyCommandsCanExecuteChanged();
        OrganiseContextMenuItems(menu.Items, pane);
    }

    // The scan belongs to the window, so this runs the same command as the palette and the More menu.
    private void OnFindDuplicatesClick(object? sender, RoutedEventArgs e)
        => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.ShowDuplicateFilesCommand.Execute(null);

    private void OnEntryContextMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu && Pane is { } pane)
            OrganiseContextMenuItems(menu.Items, pane);
    }

    private void OnEntryContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        FocusActiveListing();
    }

    private void FocusActiveListing()
    {
        Control target = Pane?.ViewMode switch
        {
            LayoutMode.List => ListView,
            LayoutMode.Grid => GridView,
            LayoutMode.Miller => MillerPanel,
            _ => DetailsGrid
        };
        if (target.IsEffectivelyVisible)
            target.Focus();
    }

    internal static void OrganiseContextMenuItems(ItemCollection items, PaneViewModel pane)
    {
        var count = pane.SelectedEntries.Count;
        var canCustomiseFolder = pane.SetFolderIconCommand.CanExecute(null);

        foreach (var raw in items)
        {
            if (raw is not MenuItem item)
                continue;

            if (CommandShortcut.GetCommandId(item) == "file.showMoreOptions" && pane.SupportsFinderActions)
            {
                item.Command = null;
                item.Header = UiStrings.FinderMoreOptions;
                item.Items.Clear();
                item.Items.Add(new MenuItem { Header = UiStrings.RevealInFinder, Command = pane.ShowMoreOptionsCommand });
                if (count == 1)
                {
                    item.Items.Add(new MenuItem { Header = UiStrings.QuickLook, Command = pane.QuickLookCommand });
                    item.Items.Add(new MenuItem { Header = UiStrings.OpenWith, Command = pane.OpenWithCommand });
                    item.Items.Add(new MenuItem { Header = UiStrings.GetInfo, Command = pane.ShowPropertiesCommand });
                }
                item.IsVisible = pane.ShowMoreOptionsCommand.CanExecute(null);
                continue;
            }

            if (item.Tag is "SelectionCount")
            {
                item.Header = UiStrings.Format("Selected", count);
                item.IsVisible = count > 1;
                continue;
            }

            if (ReferenceEquals(item.Tag, CommandRegistry.SortMenu) ||
                ReferenceEquals(item.Tag, CommandRegistry.GroupByMenu) ||
                ReferenceEquals(item.Tag, CommandRegistry.LayoutMenu))
            {
                item.IsVisible = count == 0;
                continue;
            }

            if (ReferenceEquals(item.Tag, HelixExplorer.Core.Settings.FolderColorPalette.All))
            {
                item.IsVisible = canCustomiseFolder;
                continue;
            }

            if (item.Command is not null)
                item.IsVisible = item.Command.CanExecute(item.CommandParameter);
        }

        // Collapse leading, trailing and consecutive separators so hidden actions leave clean groups.
        Separator? pendingSeparator = null;
        var sawVisibleItem = false;
        foreach (var raw in items)
        {
            if (raw is Separator separator)
            {
                separator.IsVisible = false;
                if (sawVisibleItem)
                    pendingSeparator = separator;
                continue;
            }

            if (raw is Control { IsVisible: true })
            {
                if (pendingSeparator is not null)
                {
                    pendingSeparator.IsVisible = true;
                    pendingSeparator = null;
                }
                sawVisibleItem = true;
            }
        }
    }

    private void OnDetailsContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Pane is null)
            return;

        if (TryGetEntryFromSource(e.Source) is { } entry && !Pane.SelectedEntries.Contains(entry))
            Pane.UpdateSelection([entry]);
    }

    private void UpdateInactiveClass()
    {
        Classes.Set("inactive", _pane is { IsSelectionActive: false } or { IsActive: false });
    }

    private static EntryItemViewModel? ExtractSelected(object? sender) => sender switch
    {
        DataGrid grid => grid.SelectedItem as EntryItemViewModel,
        ListBox list => list.SelectedItem as EntryItemViewModel,
        _ => null
    };

    private static IList<EntryItemViewModel> ExtractSelectedItems(object? sender)
    {
        var result = new List<EntryItemViewModel>();
        switch (sender)
        {
            case DataGrid { SelectedItems: { } items }:
                foreach (EntryItemViewModel entry in items)
                    result.Add(entry);
                break;
            case ListBox { SelectedItems: { } listBoxItems }:
                foreach (EntryItemViewModel entry in listBoxItems)
                    result.Add(entry);
                break;
        }
        return result;
    }

    private void OnItemActivated(object? sender, TappedEventArgs e)
    {
        // A double-click inside the inline rename editor is a word-selection gesture. The TextBox does
        // not mark DoubleTapped handled, so without this the same gesture also opens/navigates the row.
        if (ShouldSuppressActivation(e.Source))
        {
            e.Handled = true;
            return;
        }

        CancelPendingRenameClick();
        if (ExtractSelected(sender) is not { } entry)
            return;

        // Details already opened the item on the second press when ClickCount ran. Activating again
        // would launch a file twice if DoubleTapped still arrives after pointer capture is released.
        if (ReferenceEquals(_detailsActivatedOnClick, entry))
        {
            _detailsActivatedOnClick = null;
            return;
        }

        Pane?.ActivateEntry(entry);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelectionToView || Pane is null || sender is not Control { IsVisible: true })
            return;

        var added = CollectEntries(e.AddedItems);
        var removed = CollectEntries(e.RemovedItems);

        _applyingNativeSelection = true;
        try
        {
            if (added.Count == 0 && removed.Count == 0)
            {
                // Reset-style change with no delta reported: reconcile against the control's set. The
                // model applies this as a difference, so it is not a clear-and-re-add either.
                Pane.UpdateSelection(ExtractSelectedItems(sender));
                return;
            }

            Pane.ApplyNativeSelectionDelta(added, removed);

            // Cheap safety net: if the reported delta did not describe the whole change, fall back to a
            // diffed reconciliation rather than trusting a selection that drifted from the control.
            var controlCount = GetControlSelectionCount(sender);
            if (controlCount >= 0 && controlCount != Pane.SelectedCount)
                Pane.UpdateSelection(ExtractSelectedItems(sender));
        }
        finally
        {
            _applyingNativeSelection = false;
        }
    }

    private static List<EntryItemViewModel> CollectEntries(System.Collections.IEnumerable? items)
    {
        var result = new List<EntryItemViewModel>();
        if (items is null)
            return result;

        foreach (var item in items)
        {
            if (item is EntryItemViewModel entry)
                result.Add(entry);
        }

        return result;
    }

    /// <summary>Selected-item count as the control sees it, or -1 when it cannot be determined.</summary>
    private static int GetControlSelectionCount(object? sender) => sender switch
    {
        DataGrid grid => grid.SelectedItems?.Count ?? 0,
        ListBox list => list.SelectedItems?.Count ?? 0,
        _ => -1
    };

    private void OnDetailsSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (Pane is null || e.Column.Tag is not string tag)
            return;

        var column = tag switch
        {
            "Size" => SortColumn.Size,
            "Modified" => SortColumn.Modified,
            "Type" => SortColumn.Type,
            _ => SortColumn.Name
        };

        var (nextColumn, nextDescending) = SortSelection.Toggle(Pane.SortColumn, Pane.SortDescending, column);
        Pane.SortColumn = nextColumn;
        Pane.SortDescending = nextDescending;

        e.Handled = true;
    }

    private void OnGridPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Pane is null || (e.KeyModifiers & PlatformGestures.PrimaryModifier) == 0)
            return;

        Pane.AdjustThumbnailSize(e.Delta.Y > 0 ? WheelThumbnailStep : -WheelThumbnailStep);
        e.Handled = true;
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (Pane is null)
            return;

        // Ctrl+A must select the name inside the editor, never the files behind it.
        if (sender is TextBox textBox
            && e.Key == Key.A
            && e.KeyModifiers == PlatformGestures.PrimaryModifier)
        {
            textBox.SelectAll();
            e.Handled = true;
            return;
        }

        switch (RenameKeyGesture.Resolve(e.Key, e.KeyModifiers))
        {
            case RenameKeyAction.Commit:
                Pane.CommitRenameCommand.Execute(null);
                e.Handled = true;
                break;
            case RenameKeyAction.Cancel:
                Pane.CancelRenameCommand.Execute(null);
                e.Handled = true;
                break;
            case RenameKeyAction.Contain:
                // The TextBox has already moved the caret via its own class handler; mark the event
                // handled so it does not bubble to the list and change the item selection.
                e.Handled = true;
                break;
        }
    }

    private void OnRenameTextBoxLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (textBox.DataContext is EntryItemViewModel { IsRenaming: true })
                FocusRenameEditor(textBox);
            else if (textBox.DataContext is PaneViewModel { MoveFolderEditor: not null } && textBox.IsEffectivelyVisible)
            {
                textBox.Focus();
                textBox.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnRenameTextBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_pane?.IsRenaming != true)
            return;

        var entry = _pane.Entries.FirstOrDefault(x => x.IsRenaming);
        if (entry is not null && string.IsNullOrWhiteSpace(entry.RenameText))
            _pane.CancelRenameCommand.Execute(null);
        else
            _pane.CommitRenameCommand.Execute(null);
    }

    private void OnPaneKeyDown(object? sender, KeyEventArgs e)
    {
        // While inline rename is active the file-shortcut handling here must stand aside so keys like
        // Ctrl+A stay inside the editor instead of reselecting the listing.
        if (Pane is null || TextInputFocus.IsActive() || Pane.IsRenaming)
            return;

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            Pane.ActivateSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            if (Pane.GoUpCommand.CanExecute(null))
                Pane.GoUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Pane.CanStopLoading)
        {
            Pane.StopLoadingCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && (Pane.IsFilterMode || Pane.IsSearchMode))
        {
            Pane.ClearFilter();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Pane.IsRenaming)
        {
            Pane.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (Pane is null || IsTextEditorFocused() || !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            return;

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return;

        var current = Pane.SelectedEntry ?? Pane.SelectedEntries.LastOrDefault();
        if (current is null)
            return;

        var target = Pane.IsGridView
            ? FindGridNavigationTarget(current, e.Key)
            : FindListNavigationTarget(current, e.Key);

        // Leave the keystroke alone when there is nowhere to move: marking it handled regardless made
        // Shift+Arrow a no-op in List view, where GridItems is intentionally empty.
        if (target is null)
            return;

        Pane.SelectGridNavigationTarget(target, e.KeyModifiers);
        SyncSelectionToView();
        BringEntryIntoView(target);
        e.Handled = true;
    }

    /// <summary>
    /// Grid navigates the presentation list: with Group By on it carries the header bands and hides
    /// collapsed entries, so it is the only accurate index space for the packed tile geometry.
    /// </summary>
    private EntryItemViewModel? FindGridNavigationTarget(EntryItemViewModel current, Key direction)
    {
        if (Pane is null)
            return null;

        var items = Pane.GridItems;
        var currentIndex = IndexOfReference(items, current);
        if (currentIndex < 0)
            return null;

        return GridView.TryGetAdjacentIndex(currentIndex, items.Count, direction, out var targetIndex)
            ? items[targetIndex] as EntryItemViewModel
            : null;
    }

    /// <summary>
    /// List view is a single column over the flat listing, so vertical moves are ±1 and horizontal
    /// moves do not apply. The grid's packed row geometry must not be used here.
    /// </summary>
    private EntryItemViewModel? FindListNavigationTarget(EntryItemViewModel current, Key direction)
    {
        if (Pane is null || direction is Key.Left or Key.Right)
            return null;

        var entries = Pane.Entries;
        var currentIndex = IndexOfReference(entries, current);
        if (currentIndex < 0)
            return null;

        var targetIndex = direction == Key.Up ? currentIndex - 1 : currentIndex + 1;
        return (uint)targetIndex < (uint)entries.Count ? entries[targetIndex] : null;
    }

    private static int IndexOfReference<T>(IReadOnlyList<T> items, object target) where T : class
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], target))
                return i;
        }

        return -1;
    }

    private void OnPaneTextInput(object? sender, TextInputEventArgs e)
    {
        if (Pane is null
            || Pane.IsHome
            || Pane.IsRenaming
            || IsTextBoxSource(e.Source)
            || IsTextEditorFocused())
            return;

        if (Pane.TypeAheadSelect(e.Text) is null)
            return;

        SyncSelectionToView();
        e.Handled = true;
    }

    /// <summary>
    /// Focus probe scoped to this pane's window. <see cref="TextInputFocus.IsActive"/> only inspects
    /// the application main window, which is the wrong window for secondary Helix windows.
    /// </summary>
    private bool IsTextEditorFocused()
        => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

    private void BringEntryIntoView(EntryItemViewModel entry)
        => OnBringEntryIntoViewRequested(this, entry);

    private void SyncSelectionToView()
    {
        if (Pane is null)
            return;

        // Both the single-pane and dual-pane hosts keep a PaneView bound to the same pane, so the
        // hidden one would otherwise duplicate every selection sync.
        if (!IsEffectivelyVisible)
        {
            _selectionSyncPending = true;
            return;
        }

        var visibleControl = GetVisibleControl();
        if (visibleControl is null)
            return;

        _selectionSyncPending = false;
        var selected = Pane.SelectedEntries;

        _syncingSelectionToView = true;
        try
        {
            switch (visibleControl)
            {
                case DataGrid grid:
                    SyncDataGridSelection(grid, selected);
                    break;
                case ListBox list:
                    SyncListBoxSelection(list, selected);
                    break;
            }
        }
        finally
        {
            _syncingSelectionToView = false;
        }
    }

    private static void SyncDataGridSelection(DataGrid grid, IReadOnlyList<EntryItemViewModel> selected)
    {
        if (selected.Count == 0)
        {
            // Avalonia DataGrid often leaves :selected row chrome after SelectedItems.Clear() alone.
            if (grid.SelectedItems is { } stale)
            {
                while (stale.Count > 0)
                    stale.RemoveAt(stale.Count - 1);
            }

            grid.SelectedItem = null;
            grid.SelectedIndex = -1;
            return;
        }

        if (grid.SelectedItems is not { } items)
        {
            grid.SelectedItem = selected[0];
            return;
        }

        // Only touch rows whose state actually differs: re-adding the whole set moved the current cell
        // (and scrolled) once per already-selected row.
        ApplySelectionDelta(items, selected);

        if (selected.Count == 1 && !ReferenceEquals(grid.SelectedItem, selected[0]))
            grid.SelectedItem = selected[0];
    }

    private static void SyncListBoxSelection(ListBox list, IReadOnlyList<EntryItemViewModel> selected)
    {
        if (selected.Count == 0)
        {
            list.SelectedItems?.Clear();
            list.SelectedItem = null;
            return;
        }

        if (list.SelectedItems is { } items)
            ApplySelectionDelta(items, selected);
        else
            list.SelectedItem = selected[0];
    }

    private static void ApplySelectionDelta(
        System.Collections.IList items,
        IReadOnlyList<EntryItemViewModel> selected)
    {
        var desired = new HashSet<EntryItemViewModel>(selected);
        var present = new HashSet<EntryItemViewModel>();

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is EntryItemViewModel entry && desired.Contains(entry))
            {
                present.Add(entry);
                continue;
            }

            items.RemoveAt(i);
        }

        // Indexed so a live selection collection cannot invalidate an enumerator mid-sync.
        for (var i = 0; i < selected.Count; i++)
        {
            var entry = selected[i];
            if (!present.Contains(entry))
                items.Add(entry);
        }
    }

    private Control? GetVisibleControl()
    {
        if (Pane is null)
            return null;

        if (Pane.IsDetailsView) return DetailsGrid;
        if (Pane.IsListView) return ListView;
        if (Pane.IsGridView) return GridView;
        return null;
    }

    /// <summary>
    /// Details/List: native selection marks PointerPressed handled, so the bubble
    /// <see cref="OnListPointerPressed"/> path never sees item presses. Tunnel captures
    /// the pre-selection "already selected alone" state for Explorer-style rename.
    /// </summary>
    private void OnDetailsOrListRenamePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsTextBoxSource(e.Source)
            || Pane is null
            || Pane.IsHome
            || Pane.IsGridView
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.KeyModifiers != KeyModifiers.None
            || TryGetEntryFromSource(e.Source) is not { } entry)
        {
            _dragSelectionSnapshot = null;
            _deferredCollapseEntry = null;
            CancelPendingRenameClick();
            return;
        }

        var preserve = FileListPressPolicy.ShouldPreserveGroupOnPress(
            Pane.SelectedCount,
            Pane.SelectedEntries.Contains(entry),
            modifiersDown: false);

        // Snapshot before any native collapse. When preserve is true, mark handled so DataGrid/ListBox
        // do not reduce the group to the pressed row (Explorer defers that to mouse-up if there is no drag).
        _dragSelectionSnapshot = preserve ? Pane.SelectedEntries.ToList() : null;
        _deferredCollapseEntry = preserve ? entry : null;
        if (preserve)
            e.Handled = true;

        _detailsActivatedOnClick = null;

        // Drag-out captures the pointer, which can suppress DoubleTapped. Detect the second press
        // here so a double-click still opens the item instead of falling through to rename.
        if (Pane.IsDetailsView && e.ClickCount >= 2)
        {
            CancelPendingRenameClick();
            if (!Pane.SelectedEntries.Contains(entry))
                SelectGridEntry(entry, KeyModifiers.None);
            Pane.ActivateEntry(entry);
            _detailsActivatedOnClick = entry;
            return;
        }

        var alreadySelectedAlone = Pane.SelectedCount == 1
                                   && ReferenceEquals(Pane.SelectedEntry, entry);
        // Click-to-edit is a name gesture. A later click on Date modified, Type or Size must not
        // start rename, even when that row is already selected.
        if (alreadySelectedAlone
            && (!Pane.IsDetailsView || DetailsRenameHit.IsFileNameHit(e.Source)))
            ScheduleRenameClick(entry);
        else
            CancelPendingRenameClick();
    }

    /// <summary>
    /// Toggling a group must not disturb the selection — collapsing a band the user has items
    /// selected in should leave those items selected for the next file operation.
    /// </summary>
    private void OnGroupHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Pane is null || sender is not Control { DataContext: GroupHeaderViewModel header })
            return;

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            return;

        CancelPendingRenameClick();
        // Drop any armed drag/marquee so the collapse gesture cannot bleed into one.
        ResetPointerInteraction(null);
        Pane.ToggleGroupCollapsedCommand.Execute(header.Key);
        e.Handled = true;
    }

    private void OnGridItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsTextBoxSource(e.Source))
            return;

        if (Pane is null || TryGetEntryFromSource(sender) is not { } entry)
            return;

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            CancelPendingRenameClick();
            if (!Pane.SelectedEntries.Contains(entry))
                SelectGridEntry(entry, KeyModifiers.None);
            return;
        }

        // Double-click activates (navigate into a folder / open a file). We must detect it here via
        // ClickCount rather than the tile's DoubleTapped event: arming a drag below captures the
        // pointer, and pointer capture suppresses DoubleTapped on the tile, which would otherwise let
        // the pending single-click rename timer fire and open inline edit instead of navigating.
        if (e.ClickCount >= 2)
        {
            CancelPendingRenameClick();
            if (!Pane.SelectedEntries.Contains(entry))
                SelectGridEntry(entry, KeyModifiers.None);
            Pane.ActivateEntry(entry);
            e.Handled = true;
            return;
        }

        var alreadySelectedAlone = Pane.SelectedCount == 1
                                   && ReferenceEquals(Pane.SelectedEntry, entry)
                                   && e.KeyModifiers == KeyModifiers.None;

        var preserve = FileListPressPolicy.ShouldPreserveGroupOnPress(
            Pane.SelectedCount,
            Pane.SelectedEntries.Contains(entry),
            e.KeyModifiers != KeyModifiers.None);

        _dragSelectionSnapshot = preserve ? Pane.SelectedEntries.ToList() : null;
        _deferredCollapseEntry = preserve ? entry : null;

        // Skip SelectGridEntry when preserving: it would collapse the group before a drag can start.
        if (!preserve)
            SelectGridEntry(entry, e.KeyModifiers);
        GridView.Focus();

        if (alreadySelectedAlone)
            ScheduleRenameClick(entry);
        else
            CancelPendingRenameClick();

        // Arm a potential drag-out. The grid tile marks the event handled (to stop the underlying
        // ListBox from selecting the row), so the container-level OnListPointerPressed never sees
        // it — record the press state here instead so OnListPointerMoved can start the drag.
        _pressHost = GridView;
        _pressPoint = e.GetPosition(GridView);
        _pressArgs = e;
        _dragStarted = false;
        _interactionMode = Pane.SelectedEntries.Contains(entry)
            ? PointerInteractionMode.DragOutPending
            : PointerInteractionMode.None;

        // Because we mark the event handled, neither the tile nor the inner ListBox captures the
        // pointer, so without an explicit capture the subsequent PointerMoved stream is not retained
        // as a drag and the drag-out never starts. Capture here to mirror the marquee/blank paths.
        if (_interactionMode == PointerInteractionMode.DragOutPending)
            e.Pointer.Capture(GridView);

        e.Handled = true;
    }

    private void SelectGridEntry(EntryItemViewModel entry, KeyModifiers modifiers)
    {
        Pane?.SelectEntry(entry, modifiers);
    }

    private static GroupHeaderViewModel? TryGetGroupHeaderFromSource(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control.DataContext is GroupHeaderViewModel header)
                return header;
        }

        return null;
    }

    private static EntryItemViewModel? TryGetEntryFromSource(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control.DataContext is EntryItemViewModel entry)
                return entry;
        }

        return null;
    }

    private static bool IsTextBoxSource(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control is TextBox)
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when a tap originated inside a text editor (the inline rename box), where double/triple
    /// clicks are caret gestures. Mirrors the <see cref="IsTextBoxSource"/> guard the pointer-pressed
    /// handlers already apply; without it the gesture also activates the underlying item.
    /// </summary>
    internal static bool ShouldSuppressActivation(object? source) => IsTextBoxSource(source);

    private void OnGridItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Grid activation is handled synchronously in OnGridItemPointerPressed via ClickCount, because
        // capturing the pointer for drag-out suppresses this DoubleTapped event. This handler only
        // guards against the gesture reaching an underlying item when it starts inside a rename editor,
        // and otherwise defers to the ClickCount path to avoid activating the entry twice.
        if (ShouldSuppressActivation(e.Source))
        {
            e.Handled = true;
            return;
        }

        // Fallback: if the pointer was not captured (e.g. drag not armed) DoubleTapped may still fire.
        // Cancel any pending rename; navigation has already occurred on the ClickCount press.
        CancelPendingRenameClick();
    }

    private void ScheduleRenameClick(EntryItemViewModel entry)
    {
        CancelPendingRenameClick();
        _renameClickTarget = entry;
        _renameClickTimer = new DispatcherTimer { Interval = RenameClickDelay };
        _renameClickTimer.Tick += OnRenameClickTimerTick;
        _renameClickTimer.Start();
    }

    private void CancelPendingRenameClick()
    {
        if (_renameClickTimer is not null)
        {
            _renameClickTimer.Stop();
            _renameClickTimer.Tick -= OnRenameClickTimerTick;
            _renameClickTimer = null;
        }

        _renameClickTarget = null;
    }

    private void OnRenameClickTimerTick(object? sender, EventArgs e)
    {
        var target = _renameClickTarget;
        CancelPendingRenameClick();

        if (Pane is null || target is null || Pane.IsRenaming)
            return;
        if (Pane.SelectedCount != 1 || !ReferenceEquals(Pane.SelectedEntry, target))
            return;
        if (!Pane.BeginRenameCommand.CanExecute(null))
            return;

        Pane.BeginRenameCommand.Execute(null);
    }

    private void RebuildMiller()
    {
        if (Pane is null)
            return;

        CancelMillerActivation();
        MillerPanel.Children.Clear();
        _millerColumns.Clear();
        _millerRequestVersion++;

        var entries = new ObservableCollection<EntryItemViewModel>(Pane.Entries);
        var column = BuildMillerColumn(entries, columnIndex: 0);
        MillerPanel.Children.Add(column);
        _millerColumns.Add(column);
        RefreshMillerSelectionModes();
    }

    private const int MaxMillerColumns = 8;

    private ListBox BuildMillerColumn(IEnumerable<EntryItemViewModel> entries, int columnIndex)
    {
        var list = new ListBox
        {
            Width = 250,
            ItemsSource = entries,
            ItemTemplate = _millerItemTemplate,
            SelectionMode = SelectionMode.Single,
            // PaneView owns type-ahead; the column list must not apply its own TextSearch.
            IsTextSearchEnabled = false
        };
        list.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        MillerColumnPanel.SetColumnIndex(list, columnIndex);
        list.SelectionChanged += OnMillerSelectionChanged;
        list.DoubleTapped += OnMillerDoubleTapped;
        list.ContextRequested += OnMillerContextRequested;
        list.AddHandler(PointerPressedEvent, OnMillerPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(KeyDownEvent, OnMillerKeyDown, RoutingStrategies.Tunnel);
        return list;
    }

    private void OnMillerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || Pane is null || _syncingSelectionToView)
            return;

        var selected = ExtractSelectedItems(list);
        if (selected.Count == 0)
            return;

        if (IsLastMillerColumn(list))
            Pane.UpdateSelection(selected);
        else if (list.SelectedItem is EntryItemViewModel single)
            Pane.SelectEntry(single, KeyModifiers.None);

        if (_millerSuppressColumnOpen)
            return;

        if (list.SelectedItem is EntryItemViewModel active)
            ScheduleMillerActivation(list, active);
    }

    private void OnMillerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not ListBox list)
            return;

        if (ShouldSuppressActivation(e.Source))
        {
            e.Handled = true;
            return;
        }

        CancelMillerActivation();
        if (list.SelectedItem is not EntryItemViewModel entry)
            return;

        if (IsMillerContainer(entry))
            OpenMillerColumn(list, entry);
        else
            Pane?.ActivateEntry(entry);
    }

    private void OnMillerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list || Pane is null)
            return;
        if (!e.GetCurrentPoint(list).Properties.IsRightButtonPressed)
            return;
        if (TryGetEntryFromSource(e.Source) is not { } entry)
            return;

        // Extended selection on the last column keeps a right-click inside the selection.
        if (IsLastMillerColumn(list) && list.SelectedItems?.Contains(entry) == true)
            return;

        _millerSuppressColumnOpen = true;
        try
        {
            list.SelectedItem = entry;
        }
        finally
        {
            _millerSuppressColumnOpen = false;
        }
    }

    private void OnMillerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox list || Pane is null)
            return;

        if (TryGetEntryFromSource(e.Source) is { } entry
            && !(IsLastMillerColumn(list) && list.SelectedItems?.Contains(entry) == true))
        {
            _millerSuppressColumnOpen = true;
            try
            {
                list.SelectedItem = entry;
            }
            finally
            {
                _millerSuppressColumnOpen = false;
            }
        }

        if (this.FindResource("EntryContextMenu") is not ContextMenu menu)
            return;

        menu.DataContext = Pane;
        menu.PlacementTarget = list;
        list.ContextMenu = menu;
    }

    private void OnMillerKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox list || Pane is null || Pane.IsRenaming || IsTextEditorFocused())
            return;

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            ActivateMillerNow(list);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right))
            return;

        var index = _millerColumns.IndexOf(list);
        if (index < 0)
            return;

        var nextIndex = e.Key == Key.Right ? index + 1 : index - 1;
        if ((uint)nextIndex < (uint)_millerColumns.Count && _millerColumns[nextIndex] is ListBox next)
        {
            next.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Right
            && list.SelectedItem is EntryItemViewModel entry
            && IsMillerContainer(entry))
        {
            _millerFocusNewColumn = true;
            OpenMillerColumn(list, entry);
            e.Handled = true;
        }
    }

    private void ActivateMillerNow(ListBox list)
    {
        CancelMillerActivation();
        if (list.SelectedItem is not EntryItemViewModel entry)
            return;

        if (IsMillerContainer(entry))
            OpenMillerColumn(list, entry);
        else
            Pane?.ActivateEntry(entry);
    }

    private void ScheduleMillerActivation(ListBox list, EntryItemViewModel entry)
    {
        if (!IsMillerContainer(entry))
        {
            CancelMillerActivation();
            return;
        }

        _millerActivateList = list;
        _millerActivateEntry = entry;
        _millerActivateTimer ??= new DispatcherTimer { Interval = MillerActivateDelay };
        _millerActivateTimer.Tick -= OnMillerActivateTick;
        _millerActivateTimer.Tick += OnMillerActivateTick;
        _millerActivateTimer.Stop();
        _millerActivateTimer.Start();
    }

    private void OnMillerActivateTick(object? sender, EventArgs e)
    {
        var list = _millerActivateList;
        var entry = _millerActivateEntry;
        CancelMillerActivation();
        if (list is null || entry is null || !ReferenceEquals(list.SelectedItem, entry))
            return;
        if (!_millerColumns.Contains(list))
            return;

        OpenMillerColumn(list, entry);
    }

    private void CancelMillerActivation()
    {
        if (_millerActivateTimer is not null)
        {
            _millerActivateTimer.Stop();
            _millerActivateTimer.Tick -= OnMillerActivateTick;
        }

        _millerActivateList = null;
        _millerActivateEntry = null;
    }

    private void OpenMillerColumn(ListBox list, EntryItemViewModel entry)
    {
        var columnIndex = list.GetValue(MillerColumnPanel.ColumnIndexProperty);
        MillerPanel.RaiseActivated(columnIndex, entry);
    }

    private static bool IsMillerContainer(EntryItemViewModel entry)
        => entry.IsDirectory || ArchivePath.IsArchiveFile(entry.FullPath);

    private bool IsLastMillerColumn(Control list)
        => _millerColumns.Count > 0 && ReferenceEquals(_millerColumns[^1], list);

    private void RefreshMillerSelectionModes()
    {
        _millerSuppressColumnOpen = true;
        try
        {
            for (var i = 0; i < _millerColumns.Count; i++)
            {
                if (_millerColumns[i] is not ListBox list)
                    continue;

                var mode = i == _millerColumns.Count - 1 ? SelectionMode.Multiple : SelectionMode.Single;
                if (list.SelectionMode != mode)
                    list.SelectionMode = mode;
            }
        }
        finally
        {
            _millerSuppressColumnOpen = false;
        }
    }

    private async void OnMillerColumnActivated(object? sender, MillerColumnActivatedEventArgs e)
    {
        if (Pane is null || e.Item is not EntryItemViewModel entry)
            return;

        if (!entry.IsDirectory && !ArchivePath.IsArchiveFile(entry.FullPath))
            return;

        var requestVersion = ++_millerRequestVersion;

        var keep = e.ColumnIndex + 1;
        while (_millerColumns.Count > keep)
        {
            var last = _millerColumns[^1];
            MillerPanel.Children.Remove(last);
            _millerColumns.RemoveAt(_millerColumns.Count - 1);
        }

        while (_millerColumns.Count >= MaxMillerColumns)
        {
            var first = _millerColumns[0];
            MillerPanel.Children.Remove(first);
            _millerColumns.RemoveAt(0);
            for (var i = 0; i < _millerColumns.Count; i++)
                MillerColumnPanel.SetColumnIndex(_millerColumns[i], i);
        }

        RefreshMillerSelectionModes();

        var children = await Pane.EnumerateMillerChildrenAsync(entry.FullPath).ConfigureAwait(true);
        if (requestVersion != _millerRequestVersion || Pane is null)
        {
            _millerFocusNewColumn = false;
            return;
        }
        var column = BuildMillerColumn(children, keep);
        MillerPanel.Children.Add(column);
        _millerColumns.Add(column);
        RefreshMillerSelectionModes();
        if (_millerFocusNewColumn)
        {
            _millerFocusNewColumn = false;
            column.Focus();
        }

        Dispatcher.UIThread.Post(() =>
        {
            var width = MillerPanel.Bounds.Width;
            var viewport = MillerScroll.Viewport.Width;
            if (width > viewport)
                MillerScroll.Offset = new Vector(width - viewport, 0);
        });
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsTextBoxSource(e.Source))
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed
                && Pane is not null
                && TryGetEntryFromSource(e.Source) is { } rightClicked
                && !Pane.SelectedEntries.Contains(rightClicked))
            {
                SelectGridEntry(rightClicked, KeyModifiers.None);
            }

            return;
        }

        if (Pane is null || Pane.IsHome)
            return;

        var pane = Pane;

        if (pane.IsGridView
            && ReferenceEquals(sender, GridView)
            && TryGetEntryFromSource(e.Source) is { } gridEntry)
        {
            SelectGridEntry(gridEntry, e.KeyModifiers);
            _interactionMode = pane.SelectedEntries.Contains(gridEntry)
                ? PointerInteractionMode.DragOutPending
                : PointerInteractionMode.None;
        }
        else if (TryGetEntryFromSource(e.Source) is { } entry)
        {
            // Rename for Details/List is armed in OnDetailsOrListRenamePointerPressed (tunnel).
            SelectGridEntry(entry, e.KeyModifiers);
            _interactionMode = pane.SelectedEntries.Contains(entry)
                ? PointerInteractionMode.DragOutPending
                : PointerInteractionMode.None;
        }
        else
        {
            CancelPendingRenameClick();
            if (!e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
                ClearSelectionAndSync();

            _interactionMode = PointerInteractionMode.MarqueePending;
        }

        _pressHost = GetVisibleControl();
        _pressPoint = _pressHost is null ? e.GetPosition(this) : e.GetPosition(_pressHost);
        _pressArgs = e;
        _dragStarted = false;

        if (_pressHost is not null
            && _interactionMode is PointerInteractionMode.MarqueePending
                or PointerInteractionMode.DragOutPending)
            e.Pointer.Capture(_pressHost);
    }

    /// <summary>
    /// Grid-only blank press with handledEventsToo. The inner ListBox swallows presses, so the
    /// XAML OnListPointerPressed on VirtualizingFileGrid often never runs for empty-area drags.
    /// </summary>
    private void OnGridBlankPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Pane is null
            || !Pane.IsGridView
            || Pane.IsHome
            || IsTextBoxSource(e.Source)
            || !e.GetCurrentPoint(GridView).Properties.IsLeftButtonPressed
            || TryGetEntryFromSource(e.Source) is not null
            // Registered with handledEventsToo, so the header's own handler cannot suppress this:
            // a band press must not clear the selection or arm a marquee.
            || TryGetGroupHeaderFromSource(e.Source) is not null)
            return;

        if (e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
            return;

        var positionInControl = e.GetPosition(GridView);
        if (IsPointOnHeaderOrScrollbar(GridView, positionInControl))
            return;

        if (!e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
            ClearSelectionAndSync();

        _pressHost = GridView;
        _pressPoint = positionInControl;
        _pressArgs = e;
        _dragStarted = false;
        _interactionMode = PointerInteractionMode.MarqueePending;
        e.Pointer.Capture(GridView);
    }

    // Fires even when the DataGrid/ListBox mark the press handled for their own selection (which is
    // why OnListPointerPressed, attached via normal routing, never sees an item press on those
    // controls). This arms a drag-out for the pressed item without duplicating selection — the
    // native control has already updated the selection by the time this runs. Empty-area, header
    // and scrollbar presses (no item under the pointer) are intentionally ignored here so the
    // marquee/selection behaviour in OnListPointerPressed is left untouched.
    private void OnItemDragArmPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsTextBoxSource(e.Source)
            || Pane is null
            || Pane.IsHome
            || ReferenceEquals(sender, GridView)
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || TryGetEntryFromSource(e.Source) is not { } entry)
            return;

        _pressHost = sender as Control ?? GetVisibleControl();
        _pressPoint = _pressHost is null ? e.GetPosition(this) : e.GetPosition(_pressHost);
        _pressArgs = e;
        _dragStarted = false;
        _interactionMode = Pane.SelectedEntries.Contains(entry)
            ? PointerInteractionMode.DragOutPending
            : PointerInteractionMode.None;

        if (_interactionMode == PointerInteractionMode.DragOutPending && _pressHost is not null)
            e.Pointer.Capture(_pressHost);
    }

    /// <summary>
    /// Attached with handledEventsToo:true because DataGrid/ListBox/VirtualizingFileGrid mark the press
    /// handled for their own selection — without that, blank-area clicks never clear the previous selection.
    /// </summary>
    private void OnBlankAreaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Grid blank presses are owned by OnGridBlankPointerPressed (ListBox swallows the XAML path).
        if (ReferenceEquals(sender, GridView) || Pane?.IsGridView == true)
            return;

        if (Pane is null
            || Pane.IsHome
            || IsTextBoxSource(e.Source)
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || TryGetEntryFromSource(e.Source) is not null)
            return;

        // Ctrl-click on blank space extends the existing selection rather than clearing it,
        // matching Explorer's behaviour.
        if (e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
            return;

        // The grid's tile container handles its own press for selection; we still want blank-area
        // clicks (between tiles, after the last row) to clear. The grid ListBox class handler
        // fires before this handler and marks the event handled, but handledEventsToo:true lets
        // us run afterwards.
        var grid = GetVisibleControl();
        if (grid is null)
            return;

        var positionInControl = e.GetPosition(grid);
        if (IsPointOnHeaderOrScrollbar(grid, positionInControl))
            return;

        // Always sync even when the model is already empty — OnListPointerPressed may have cleared
        // the VM first, leaving DataGrid/ListBox :selected chrome stale.
        CancelPendingRenameClick();
        ClearSelectionAndSync();
        // Clear first so marquee doesn't union with stale selection.
        _pressHost = grid;
        _pressPoint = e.GetPosition(grid);
        _pressArgs = e;
        _dragStarted = false;
        _interactionMode = PointerInteractionMode.MarqueePending;
        e.Pointer.Capture(grid);
    }

    private void ClearSelectionAndSync()
    {
        if (Pane is null)
            return;

        if (Pane.SelectedEntries.Count > 0)
            Pane.UpdateSelection(Array.Empty<EntryItemViewModel>());

        SyncSelectionToView();
    }

    private bool IsPointOnHeaderOrScrollbar(Control host, Point position)
    {
        if (!_headerAndScrollbarCache.TryGetValue(host, out var controls))
        {
            controls = [];
            foreach (var descendant in host.GetVisualDescendants())
            {
                if (descendant is Control c && (c is ScrollBar or DataGridColumnHeader))
                    controls.Add(c);
            }
            _headerAndScrollbarCache.Add(host, controls);
        }

        foreach (var c in controls)
        {
            if (!c.IsVisible)
                continue;

            if (c is ScrollBar or DataGridColumnHeader)
            {
                var topLeft = c.TranslatePoint(new Point(0, 0), host);
                if (topLeft is { } origin && new Rect(origin, c.Bounds.Size).Contains(position))
                    return true;
            }
        }

        return false;
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressPoint is null || Pane is null)
            return;

        var host = _pressHost ?? GetVisibleControl() ?? this;
        if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed)
        {
            ResetPointerInteraction(e);
            return;
        }

        var current = e.GetPosition(host);
        var delta = current - _pressPoint.Value;
        if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold)
            return;

        if (_interactionMode == PointerInteractionMode.MarqueePending)
        {
            UpdateMarquee(host, _pressPoint.Value, current, e.KeyModifiers);
            return;
        }

        if (_dragStarted || _interactionMode != PointerInteractionMode.DragOutPending
            || Pane.SelectedEntries.Count == 0 || _pressArgs is null)
            return;

        _dragStarted = true;
        CancelPendingRenameClick();
        var pressArgs = _pressArgs;
        // Grab the snapshot before ResetPointerInteraction clears it.
        var dragEntries = _dragSelectionSnapshot;
        ResetPointerInteraction(e);

        _ = StartDragOutAsync(pressArgs, dragEntries);
    }

    private void UpdateMarquee(Control host, Point start, Point current, KeyModifiers modifiers)
    {
        if (Pane is null)
            return;

        var rectInHost = new Rect(
            Math.Min(start.X, current.X),
            Math.Min(start.Y, current.Y),
            Math.Abs(current.X - start.X),
            Math.Abs(current.Y - start.Y));

        SelectionMarquee.IsActive = true;
        SelectionMarquee.SelectionRect = MapRectToMarquee(host, rectInHost);

        var hits = CollectEntriesInRect(host, rectInHost);
        Pane.SelectByBounds(hits, modifiers.HasFlag(PlatformGestures.PrimaryModifier));
        SyncSelectionToView();
    }

    private Rect MapRectToMarquee(Control host, Rect rectInHost)
    {
        var topLeft = host.TranslatePoint(new Point(rectInHost.X, rectInHost.Y), SelectionMarquee);
        var bottomRight = host.TranslatePoint(
            new Point(rectInHost.Right, rectInHost.Bottom),
            SelectionMarquee);
        if (topLeft is null || bottomRight is null)
            return rectInHost;

        return new Rect(
            Math.Min(topLeft.Value.X, bottomRight.Value.X),
            Math.Min(topLeft.Value.Y, bottomRight.Value.Y),
            Math.Abs(bottomRight.Value.X - topLeft.Value.X),
            Math.Abs(bottomRight.Value.Y - topLeft.Value.Y));
    }

    private List<EntryItemViewModel> CollectEntriesInRect(Control host, Rect rectInHost)
    {
        var hits = new List<EntryItemViewModel>();
        if (Pane is null)
            return hits;

        if (host is VirtualizingFileGrid grid)
        {
            grid.CollectEntriesInRect(rectInHost, hits);
            return hits;
        }

        CollectFromItemsControl(host, rectInHost, hits);
        return hits;
    }

    private void CollectFromItemsControl(Control host, Rect rectInHost, List<EntryItemViewModel> hits)
    {
        var hostBounds = new Rect(host.Bounds.Size);
        var clip = rectInHost.Intersect(hostBounds);
        if (clip.Width < 1 || clip.Height < 1)
            return;

        foreach (var child in host.GetVisualDescendants())
        {
            if (child is not Control control
                || !control.IsVisible
                || control.DataContext is not EntryItemViewModel entry
                || !IsMarqueeHitTarget(control, host)
                || !TryGetBoundsInSpace(control, host, out var bounds))
                continue;

            bounds = bounds.Intersect(hostBounds);
            if (bounds.Width < 1 || bounds.Height < 1)
                continue;

            if (clip.Intersects(bounds) && !hits.Contains(entry))
                hits.Add(entry);
        }
    }

    /// <summary>
    /// Details/List hit row containers. Grid uses <see cref="VirtualizingFileGrid.CollectEntriesInRect"/>.
    /// </summary>
    private static bool IsMarqueeHitTarget(Control control, Control host)
    {
        if (host is VirtualizingFileGrid)
            return false;

        return control is DataGridRow or ListBoxItem;
    }

    private static bool TryGetBoundsInSpace(Control control, Visual space, out Rect bounds)
    {
        bounds = default;
        var width = control.Bounds.Width;
        var height = control.Bounds.Height;
        if (width < 1 || height < 1 || double.IsNaN(width) || double.IsNaN(height))
            return false;

        var matrix = control.TransformToVisual(space);
        if (matrix is null)
            return false;

        var m = matrix.Value;
        var p0 = m.Transform(new Point(0, 0));
        var p1 = m.Transform(new Point(width, 0));
        var p2 = m.Transform(new Point(0, height));
        var p3 = m.Transform(new Point(width, height));

        var minX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
        var minY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
        var maxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
        var maxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
        var w = maxX - minX;
        var h = maxY - minY;
        if (w < 1 || h < 1)
            return false;

        bounds = new Rect(minX, minY, w, h);
        return true;
    }

    private async Task StartDragOutAsync(
        PointerPressedEventArgs pressArgs,
        IReadOnlyList<EntryItemViewModel>? selectionSnapshot = null)
    {
        if (Pane is null)
            return;

        var source = ResolveDragOutSelection(Pane.SelectedEntries, selectionSnapshot);

        // Resolve and materialize the payload BEFORE starting the OS drag. Building the transfer while
        // the drag is already in flight risks the user releasing over the target (e.g. a browser upload
        // field) before DoDragDropAsync has actually begun, which drops the operation silently.
        var virtualPaths = source.Select(x => x.FullPath).ToList();
        if (virtualPaths.Count == 0)
            return;

        var physicalPaths = await Pane.ResolvePhysicalPathsAsync(virtualPaths).ConfigureAwait(true);
        if (physicalPaths.Count == 0)
            return;

        await StartResolvedDragOutAsync(pressArgs, physicalPaths).ConfigureAwait(true);
    }

    private static IReadOnlyList<EntryItemViewModel> ResolveDragOutSelection(
        IReadOnlyList<EntryItemViewModel> live,
        IReadOnlyList<EntryItemViewModel>? selectionSnapshot)
    {
        // Prefer the pre-collapse snapshot when the drag began on a member of a group: the native
        // control (and grid selection) reduce SelectedEntries to the pressed row on press, so reading
        // the live selection here would drag only one item. The snapshot is only honoured when the
        // current (collapsed) selection is contained in it, i.e. the collapse happened on a member.
        if (selectionSnapshot is { Count: > 1 }
            && (live.Count == 0 || (live.Count == 1 && selectionSnapshot.Contains(live[0]))))
        {
            return selectionSnapshot;
        }

        return live;
    }

    private async Task StartResolvedDragOutAsync(
        PointerPressedEventArgs pressArgs,
        IReadOnlyList<string> physicalPaths)
    {
        if (Pane is null)
            return;

        if (OperatingSystem.IsWindows() && Pane.ExternalFileDragService is { } nativeDrag)
        {
            var nativeResult = nativeDrag.DoDragDrop(
                physicalPaths,
                HelixExplorer.Core.Infrastructure.DragDropEffects.Copy
                | HelixExplorer.Core.Infrastructure.DragDropEffects.Move);
            if (nativeResult == HelixExplorer.Core.Infrastructure.DragDropEffects.None)
                FindSpringLoadedDrag()?.Cancel();
            return;
        }

        var transfer = await BuildFileTransferAsync(physicalPaths).ConfigureAwait(true);
        if (transfer is null)
            return;

        // Copy is the default/preferred effect so browser upload fields treat the drop as an upload;
        // Move stays available for internal Explorer targets that request it via modifier keys.
        var effects = DragDropEffects.Copy | DragDropEffects.Move;
        var dropResult = await DragDrop.DoDragDropAsync(pressArgs, transfer, effects).ConfigureAwait(true);
        if (dropResult == DragDropEffects.None)
            FindSpringLoadedDrag()?.Cancel();
    }

    private void ResetPointerInteraction(PointerEventArgs? e = null)
    {
        if (e is not null)
            e.Pointer.Capture(null);
        else if (_pressHost is not null)
        {
            // Best-effort release when we don't have the event (e.g. cancelled mid-gesture).
        }

        _pressPoint = null;
        _pressArgs = null;
        _pressHost = null;
        _dragStarted = false;
        _dragSelectionSnapshot = null;
        _deferredCollapseEntry = null;
        _interactionMode = PointerInteractionMode.None;
        SelectionMarquee.IsActive = false;
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var collapseTo = !_dragStarted ? _deferredCollapseEntry : null;
        ResetPointerInteraction(e);
        if (collapseTo is not null)
            SelectGridEntry(collapseTo, KeyModifiers.None);
    }

    private void FocusRenameEditor()
    {
        // Inactive layouts can still have realised editors bound to the same entry.
        var editor = GetVisibleControl()?.GetVisualDescendants()
            .OfType<TextBox>()
            .FirstOrDefault(x => x.IsEffectivelyVisible
                                 && x.DataContext is EntryItemViewModel { IsRenaming: true });

        if (editor is not null)
            FocusRenameEditor(editor);
    }

    private void FocusRenameEditor(TextBox editor)
    {
        if (Pane is not { IsRenaming: true } pane
            || editor.DataContext is not EntryItemViewModel { IsRenaming: true } entry
            || !ReferenceEquals(pane.SelectedEntry, entry)
            || !editor.IsEffectivelyVisible
            || editor.IsKeyboardFocusWithin
            || !editor.Focus())
            return;

        var length = PaneViewModel.GetRenameBaseNameLength(entry.Name, entry.IsDirectory);
        editor.SelectionStart = 0;
        editor.SelectionEnd = length;
        editor.BringIntoView();
    }

    private async Task<DataTransfer?> BuildFileTransferAsync(IReadOnlyList<string> paths)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || paths.Count == 0)
            return null;

        if (Pane?.DragPayloadBuilder is not { } builder)
            return null;

        return await builder.BuildAsync(storage, paths).ConfigureAwait(true);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (Pane is null)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        var targetEntry = FindEntryUnderDrag(e);
        var destinationPath = Pane.ResolveDropDestination(targetEntry);
        if (string.IsNullOrEmpty(destinationPath))
        {
            ClearDropTarget();
            FindSpringLoadedDrag()?.LeaveTarget();
            return;
        }

        UpdateDropTarget(targetEntry);

        if (targetEntry is { IsDirectory: true })
            FindSpringLoadedDrag()?.HoverFolder(Pane, targetEntry, ExtractDraggedPaths(e));
        else
            FindSpringLoadedDrag()?.LeaveTarget();

        e.DragEffects = ResolvePaneDropEffect(e, destinationPath);
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        ClearDropTarget();
        FindSpringLoadedDrag()?.LeaveTarget();
    }

    private void UpdateDropTarget(EntryItemViewModel? entry)
    {
        if (ReferenceEquals(_dropTargetEntry, entry))
            return;

        if (_dropTargetEntry is not null)
            _dropTargetEntry.IsDropTarget = false;

        _dropTargetEntry = entry;

        if (_dropTargetEntry is { IsDirectory: true })
            _dropTargetEntry.IsDropTarget = true;
    }

    private void ClearDropTarget()
    {
        if (_dropTargetEntry is not null)
        {
            _dropTargetEntry.IsDropTarget = false;
            _dropTargetEntry = null;
        }
    }

    private EntryItemViewModel? FindEntryUnderDrag(DragEventArgs e)
    {
        // Use the active view mode, NOT the controls' own IsVisible: a child control's IsVisible stays
        // true when its parent wrapper is collapsed, so DetailsGrid.IsVisible is true even in grid mode.
        // Relying on it made grid drops hit-test the hidden DataGrid, find nothing, and fall back to the
        // current folder (a no-op) instead of the folder tile under the pointer.
        if (Pane is null)
            return null;
        if (Pane.IsDetailsView)
            return HitTestEntry(DetailsGrid, e.GetPosition(DetailsGrid));
        if (Pane.IsListView)
            return HitTestEntry(ListView, e.GetPosition(ListView));
        if (Pane.IsGridView)
            return HitTestEntry(GridView, e.GetPosition(GridView));
        if (Pane.IsMillerView)
        {
            foreach (var column in _millerColumns)
            {
                var hit = HitTestEntry(column, e.GetPosition(column));
                if (hit is not null)
                    return hit;
            }
        }

        return null;
    }

    private static EntryItemViewModel? HitTestEntry(Control host, Point position)
    {
        EntryItemViewModel? fallback = null;
        foreach (var child in host.GetVisualDescendants())
        {
            if (child is not Control { DataContext: EntryItemViewModel entry, IsVisible: true } control)
                continue;

            var topLeft = control.TranslatePoint(new Point(0, 0), host);
            var bottomRight = control.TranslatePoint(
                new Point(control.Bounds.Width, control.Bounds.Height),
                host);
            if (topLeft is null || bottomRight is null)
                continue;

            var bounds = new Rect(
                Math.Min(topLeft.Value.X, bottomRight.Value.X),
                Math.Min(topLeft.Value.Y, bottomRight.Value.Y),
                Math.Abs(bottomRight.Value.X - topLeft.Value.X),
                Math.Abs(bottomRight.Value.Y - topLeft.Value.Y));
            if (!bounds.Contains(position))
                continue;

            // Prefer tagged grid tiles over nested EntryVisualView descendants.
            if (control.Classes.Contains("fileTile")
                || control is DataGridRow or ListBoxItem)
                return entry;

            fallback ??= entry;
        }

        return fallback;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Pane is null)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        var targetEntry = FindEntryUnderDrag(e);
        var destinationPath = Pane.ResolveDropDestination(targetEntry);
        if (string.IsNullOrEmpty(destinationPath))
            return;

        ClearDropTarget();

        var files = e.DataTransfer.TryGetFiles();
        if (files is null || files.Length == 0)
            return;

        var paths = new List<string>(files.Length);
        foreach (var file in files)
        {
            var local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local))
                paths.Add(local);
        }

        if (paths.Count == 0)
            return;

        var effect = ResolvePaneDropEffect(e, destinationPath);
        e.Handled = true;
        if (effect is DragDropEffects.None or DragDropEffects.Link)
            return;

        FindSpringLoadedDrag()?.CommitDrop();
        await Pane.HandleDropAsync(paths, destinationPath, effect == DragDropEffects.Copy);
    }

    private SpringLoadedDragCoordinator? FindSpringLoadedDrag()
        => (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.SpringLoadedDrag;

    private static List<string> ExtractDraggedPaths(DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        var paths = new List<string>(files?.Length ?? 0);
        if (files is null)
            return paths;

        foreach (var file in files)
        {
            var local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local))
                paths.Add(local);
        }

        return paths;
    }

    private static DragDropEffects ResolvePaneDropEffect(DragEventArgs e, string destination)
    {
        var effect = DropEffectPolicy.Resolve(
            FirstLocalDropPath(e),
            destination,
            e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier),
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(KeyModifiers.Alt));

        return effect switch
        {
            HelixExplorer.Core.Infrastructure.DragDropEffects.Move => DragDropEffects.Move,
            HelixExplorer.Core.Infrastructure.DragDropEffects.Link => DragDropEffects.Link,
            HelixExplorer.Core.Infrastructure.DragDropEffects.Copy => DragDropEffects.Copy,
            _ => DragDropEffects.None
        };
    }

    private static string? FirstLocalDropPath(DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return null;

        foreach (var file in files)
        {
            var local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local))
                return local;
        }

        return null;
    }

    private void OnDetailsLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.DataContextChanged -= OnAutomationContainerDataContextChanged;
        e.Row.DataContextChanged += OnAutomationContainerDataContextChanged;
        ApplyEntryAutomationName(e.Row);
    }

    private void OnListContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not Control container)
            return;

        container.DataContextChanged -= OnAutomationContainerDataContextChanged;
        container.DataContextChanged += OnAutomationContainerDataContextChanged;
        ApplyEntryAutomationName(container);
    }

    private static void OnAutomationContainerDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is Control container)
            ApplyEntryAutomationName(container);
    }

    private static void ApplyEntryAutomationName(Control container)
    {
        if (container.DataContext is EntryItemViewModel entry)
        {
            AutomationProperties.SetName(
                container,
                PanePresentation.FormatAutomationName(entry.DisplayName, entry.TypeLabel));
            return;
        }

        AutomationProperties.SetName(container, string.Empty);
    }

}
