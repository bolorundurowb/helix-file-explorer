using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using HelixExplorer.Core.Settings;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Input;
using HelixExplorer.Localization;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public partial class MainWindow : Window
{
    private DispatcherTimer? _layoutSaveTimer;

    public MainWindow()
    {
        InitializeComponent();
        ApplyBuildIcon();
        if (OperatingSystem.IsMacOS())
        {
            ExtendClientAreaToDecorationsHint = false;
            TabStripChrome.Padding = new Thickness(4, 0);
        }
        Activated += OnActivated;
        Deactivated += (_, _) => SetWindowActive(false);
        Opened += OnOpened;
        Closing += OnClosing;
        PositionChanged += OnLayoutChanged;
        SizeChanged += OnLayoutChanged;
        PropertyChanged += OnWindowPropertyChanged;
        PreviewSplitter.AddHandler(KeyDownEvent, OnPreviewSplitterKeyDown, RoutingStrategies.Tunnel);
        SidebarSplitter.DragCompleted += OnSidebarDragCompleted;

        AttachTabOverflowHandlers();
        SidebarList.AddHandler(KeyDownEvent, OnSidebarKeyDown, RoutingStrategies.Tunnel);
        SidebarList.ContainerPrepared += OnSidebarContainerPrepared;
        DragDrop.SetAllowDrop(FileShelfButton, true);
        FileShelfButton.AddHandler(DragDrop.DragOverEvent, OnFileShelfDragOver);
        FileShelfButton.AddHandler(DragDrop.DropEvent, OnFileShelfDrop);
        BranchList.ItemsSource = _branchChoices;
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnChromeKeyDown, RoutingStrategies.Tunnel);
    }

    private static void OnFileShelfDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects &= DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnFileShelfDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || e.DataTransfer.TryGetFiles() is not { } files)
            return;

        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { Length: > 0 } path)
                vm.FileShelf.AddReference(path, file.Name, file is IStorageFolder);
        }

        e.Handled = true;
    }

    private void OnFileShelfOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.FileShelf.RefreshCommand.CanExecute(null))
            vm.FileShelf.RefreshCommand.Execute(null);
    }

    private void OnFileCommandsSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Reserve space for both split controls and the wider Recycle Bin actions.
        FileCommands.Classes.Set("compact", e.NewSize.Width < 660);
    }

    private void ApplyBuildIcon()
    {
#if DEBUG
        const bool useDevIcon = true;
#else
        // A Release build is still a preview install between stable releases (version carries
        // -preview.N), so it keeps the dev icon to stay visually distinct from a stable install.
        // AppData/logs are untouched by this - AppPaths.IsDevelopmentProfile stays tied to DEBUG only.
        var useDevIcon = HelixExplorer.Core.Infrastructure.AppVersion.IsPreview;
#endif

        var uri = new Uri(useDevIcon
            ? "avares://HelixExplorer/Assets/helix-explorer-icon-dev.png"
            : "avares://HelixExplorer/Assets/helix-explorer-icon.png");

        Icon = new WindowIcon(AssetLoader.Open(uri));
        AppLogoImage.Source = new Bitmap(AssetLoader.Open(uri));
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        SetWindowActive(true);
        // Fallback when WM_DEVICECHANGE is missed while the window was inactive.
        if (DataContext is MainWindowViewModel vm)
        {
            vm.RefreshDriveLists();
            vm.ActivePane?.RefreshPasteAvailability();
        }
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ApplyWindowLayout(this);
            ApplyKeyboardBindings(vm);
            ApplyToolbarLayout(vm);
            ApplyPreviewPaneLayout(vm);
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.PreviewPane.PropertyChanged += OnPreviewPanePropertyChanged;
            vm.ToolbarLayoutChanged += OnToolbarLayoutChanged;
            vm.EditPathRequested += OnEditPathRequested;
            vm.WindowCloseRequested += OnWindowCloseRequested;
        }

        Dispatcher.UIThread.Post(() =>
        {
            ScrollToSelectedTab();
            UpdateTabOverflow();
        }, DispatcherPriority.Loaded);
    }

    private void OnToolbarLayoutChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            ApplyToolbarLayout(vm);
    }

    private void ApplyToolbarLayout(MainWindowViewModel vm)
    {
        var order = vm.GetToolbarCommandOrder();
        var buttonsById = new Dictionary<string, Controls.ToolButton>(StringComparer.Ordinal);
        foreach (var child in CustomizableFileCommands.Children)
        {
            if (child is Controls.ToolButton button && !string.IsNullOrEmpty(button.CommandId))
                buttonsById[button.CommandId] = button;
        }

        CustomizableFileCommands.Children.Clear();
        foreach (var id in order)
        {
            if (!buttonsById.TryGetValue(id, out var button))
                continue;

            button.IsVisible = vm.IsToolbarCommandVisible(id);
            CustomizableFileCommands.Children.Add(button);
        }
    }

    private Control? _previousEditorFocus;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel window)
        {
            UpdateOverlayFocus(window, e.PropertyName);
            if (e.PropertyName == nameof(MainWindowViewModel.IsPreviewPaneVisible))
                ApplyPreviewPaneLayout(window);
            else if (e.PropertyName is nameof(MainWindowViewModel.SelectedTab)
                     or nameof(MainWindowViewModel.ShowVerticalTabsInSidebar)
                     or nameof(MainWindowViewModel.ShowVerticalTabsRail))
                DispatcherTimer.RunOnce(ScrollToSelectedVerticalTab, TimeSpan.Zero, DispatcherPriority.Loaded);
            else if (e.PropertyName == nameof(MainWindowViewModel.PreviewedTab) && window.PreviewedTab is { } previewTab)
                PositionTabPreviewForTab(window, previewTab);
        }

        if (e.PropertyName == nameof(MainWindowViewModel.KeyboardShortcuts)
            && DataContext is MainWindowViewModel vm)
        {
            ApplyKeyboardBindings(vm);
        }
    }

    private void UpdateOverlayFocus(MainWindowViewModel window, string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(MainWindowViewModel.IsUpdateDialogOpen):
                UpdateEditorFocus(window.IsUpdateDialogOpen, UpdateDialogPanel.InitialFocus);
                break;
            case nameof(MainWindowViewModel.IsWorkspaceManagerOpen):
                UpdateEditorFocus(window.IsWorkspaceManagerOpen, WorkspacePanel.InitialFocus);
                break;
            case nameof(MainWindowViewModel.WorkspaceEditor):
                WorkspacePanel.FocusEditor(window);
                break;
            case nameof(MainWindowViewModel.IsBatchRenameOpen):
                UpdateEditorFocus(window.IsBatchRenameOpen, BatchRuleField);
                break;
            case nameof(MainWindowViewModel.IsArchiveCreationOpen):
                UpdateEditorFocus(window.IsArchiveCreationOpen, ArchiveCreationPanel.InitialFocus);
                break;
            case nameof(MainWindowViewModel.IsArchiveCheckOpen):
                UpdateEditorFocus(window.IsArchiveCheckOpen, ArchiveCheckPanel.InitialFocus);
                break;
            case nameof(MainWindowViewModel.IsStorageAnalysisOpen):
                UpdateEditorFocus(
                    window.IsStorageAnalysisOpen,
                    StorageAnalysisPanel.InitialFocus,
                    () => BrowserPanes.FocusFileSurface(window.ActivePane));
                break;
            case nameof(MainWindowViewModel.IsDuplicateFilesOpen):
                UpdateEditorFocus(window.IsDuplicateFilesOpen, DuplicateFilesPanel.InitialFocus,
                    () => BrowserPanes.FocusFileSurface(window.ActivePane));
                break;
        }
    }

    /// <param name="focusFallback">
    /// Used when the control that opened the editor is gone, such as an item in a closed menu.
    /// </param>
    private void UpdateEditorFocus(bool open, Control editor, Action? focusFallback = null)
    {
        if (open)
        {
            _previousEditorFocus = FocusManager?.GetFocusedElement() as Control;

            // A menu item is gone by the time focus returns, so remember what opened its menu instead.
            if (_previousEditorFocus?.FindLogicalAncestorOfType<Popup>() is { PlacementTarget: { } menuOwner })
                _previousEditorFocus = menuOwner;
            DispatcherTimer.RunOnce(() => editor.Focus(), TimeSpan.Zero, DispatcherPriority.Loaded);
        }
        else
        {
            if (_previousEditorFocus is not { IsEffectivelyVisible: true } previous || !previous.Focus())
            {
                if (focusFallback is null)
                    TabStrip.Focus();
                else
                    focusFallback();
            }

            _previousEditorFocus = null;
        }
    }

    private void AttachTabOverflowHandlers()
    {
        if (TabStripHost is null || TabScrollViewer is null || TabStrip is null)
            return;

        TabScrollViewer.Transitions = new Transitions
        {
            new VectorTransition
            {
                Property = ScrollViewer.OffsetProperty,
                Duration = TimeSpan.FromMilliseconds(200),
                Easing = new CubicEaseOut()
            }
        };

        TabStripHost.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel, handledEventsToo: false);
        TabScrollViewer.ScrollChanged += OnTabScrollChanged;
        TabScrollViewer.SizeChanged += OnTabScrollSizeChanged;
        TabStripContainer.SizeChanged += OnTabScrollSizeChanged;
        TabStrip.SelectionChanged += OnTabStripSelectionChanged;
    }

    private void OnTabScrollChanged(object? sender, ScrollChangedEventArgs e)
        => UpdateTabOverflow();

    private void OnTabScrollSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateTabOverflow();

    private void OnTabStripSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            ScrollToSelectedTab();
            UpdateTabOverflow();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateTabOverflow()
    {
        if (TabScrollViewer is null || TabScrollLeftButton is null || TabScrollRightButton is null)
            return;

        var extent = TabScrollViewer.Extent;
        var viewport = TabScrollViewer.Viewport;
        var offset = TabScrollViewer.Offset;

        // Measure overflow against the full host width, not the current viewport. This prevents
        // a layout ping-pong where showing the arrows shrinks the viewport and toggles overflow.
        var availableWidth = TabStripHost?.Bounds.Width ?? viewport.Width;
        if (availableWidth <= 0)
            availableWidth = viewport.Width;

        if (availableWidth <= 0 || extent.Width <= 0)
            return;

        const double epsilon = 0.5;
        var hasOverflow = extent.Width > availableWidth + epsilon;
        var canScrollLeft = hasOverflow && offset.X > epsilon;
        var canScrollRight = hasOverflow && offset.X + viewport.Width < extent.Width - epsilon;

        TabScrollLeftButton.IsVisible = hasOverflow;
        TabScrollRightButton.IsVisible = hasOverflow;
        TabScrollLeftButton.IsEnabled = canScrollLeft;
        TabScrollRightButton.IsEnabled = canScrollRight;
    }

    private void ScrollToSelectedVerticalTab()
    {
        if (DataContext is not MainWindowViewModel { SelectedTab: { } selected } window)
            return;

        if (window.ShowVerticalTabsRail)
        {
            VerticalTabsRailList.ScrollIntoView(selected);
            return;
        }

        if (!window.ShowVerticalTabsInSidebar)
            return;

        var row = window.VerticalTabRows.FirstOrDefault(row => ReferenceEquals(row.Tab, selected));
        if (row is not null)
            VerticalTabsList.ContainerFromItem(row)?.BringIntoView();
    }

    private void ScrollToSelectedTab()
    {
        if (TabScrollViewer is null || TabStrip is null)
            return;

        var selectedIndex = TabStrip.SelectedIndex;
        if (selectedIndex < 0)
            return;

        var container = TabStrip.ContainerFromIndex(selectedIndex);
        if (container is null)
            return;

        var bounds = container.Bounds;
        if (bounds.Width <= 0)
            return;

        var itemLeft = bounds.X;
        var itemRight = bounds.X + bounds.Width;
        var viewportLeft = TabScrollViewer.Offset.X;
        var viewportRight = viewportLeft + TabScrollViewer.Viewport.Width;

        if (itemLeft < viewportLeft)
        {
            TabScrollViewer.Offset = new Vector(itemLeft, 0);
        }
        else if (itemRight > viewportRight)
        {
            TabScrollViewer.Offset = new Vector(itemRight - TabScrollViewer.Viewport.Width, 0);
        }
    }

    private void OnTabScrollLeftClick(object? sender, RoutedEventArgs e)
    {
        if (TabScrollViewer is null)
            return;

        var amount = Math.Max(200, TabScrollViewer.Viewport.Width * 0.5);
        var newOffset = Math.Max(0, TabScrollViewer.Offset.X - amount);
        TabScrollViewer.Offset = new Vector(newOffset, 0);
    }

    private void OnTabScrollRightClick(object? sender, RoutedEventArgs e)
    {
        if (TabScrollViewer is null)
            return;

        var amount = Math.Max(200, TabScrollViewer.Viewport.Width * 0.5);
        var maxOffset = Math.Max(0, TabScrollViewer.Extent.Width - TabScrollViewer.Viewport.Width);
        var newOffset = Math.Min(maxOffset, TabScrollViewer.Offset.X + amount);
        TabScrollViewer.Offset = new Vector(newOffset, 0);
    }

    private void ApplyKeyboardBindings(MainWindowViewModel vm)
    {
        KeyBindings.Clear();
        var statusGesture = CommandRegistry.ResolveGesture("view.toggleStatusCentre", vm);
        ToolTip.SetTip(StatusCentreChip, CommandRegistry.FormatTooltip(UiStrings.Get("StatusCentre"), statusGesture));
        Avalonia.Automation.AutomationProperties.SetAcceleratorKey(StatusCentreChip, PlatformGestures.Display(statusGesture));
        var assigned = new HashSet<KeyGesture>();
        foreach (var definition in CommandRegistry.Palette)
        foreach (var shortcut in CommandRegistry.ResolveGestures(definition, vm))
        {
            if (!CommandRegistry.TryParseGesture(shortcut, out var gesture)
                || gesture is null || !assigned.Add(gesture))
                continue;
            KeyBindings.Add(new KeyBinding
            {
                Gesture = gesture,
                Command = new CommunityToolkit.Mvvm.Input.RelayCommand(
                    () => definition.Execute(vm),
                    () => CanExecuteKeyboardBinding(definition, vm))
            });
        }
    }

    private bool CanExecuteKeyboardBinding(CommandDefinition<MainWindowViewModel> definition, MainWindowViewModel vm)
    {
        // Key bindings run before key events, so without this a shortcut such as Delete would act on the
        // files selected behind the dialogue.
        if (IsFileEditorOpen(vm))
            return false;

        var focused = FocusManager?.GetFocusedElement();
        if (focused is Button { DataContext: ShortcutEditorItem })
            return false;
        if (focused is TextBox && definition.Id != "window.commandPalette")
            return false;
        if (vm.ActivePane is { IsRenaming: true })
            return false;
        if (CommandRegistry.IsPaneCommand(definition.Id) && vm.IsSettingsTab)
            return false;
        if (definition.Id == "selection.clear" && vm.ActivePane is not { CanStopLoading: false, IsFilterMode: false, IsSearchMode: false })
            return false;
        return definition.CanExecute?.Invoke(vm) ?? true;
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsXButton1Pressed || properties.IsXButton2Pressed)
        {
            if (DataContext is MainWindowViewModel window && !window.IsUpdateDialogOpen)
            {
                var command = properties.IsXButton1Pressed ? window.GoBackCommand : window.GoForwardCommand;
                if (command.CanExecute(null))
                    command.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (DataContext is not MainWindowViewModel vm || !vm.IsStatusCentreOpen)
            return;

        if (IsWithin(StatusCentreOverlay, e.Source) || IsWithin(StatusCentreChip, e.Source))
            return;

        vm.CloseStatusCentreCommand.Execute(null);
    }

    private static bool IsWithin(Visual? ancestor, object? source)
        => ancestor is not null
           && source is Visual visual
           && (ReferenceEquals(ancestor, visual) || ancestor.IsVisualAncestorOf(visual));

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _layoutSaveTimer?.Stop();
        if (DataContext is MainWindowViewModel vm)
        {
            vm.PreviewPane.PropertyChanged -= OnPreviewPanePropertyChanged;
            vm.CaptureWindowLayout(this);
        }
    }

    private bool _capturingPreviewSize;

    private void OnPreviewPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_capturingPreviewSize || DataContext is not MainWindowViewModel vm)
            return;

        if (e.PropertyName is nameof(PreviewPaneViewModel.IsOpen)
            or nameof(PreviewPaneViewModel.Placement)
            or nameof(PreviewPaneViewModel.PaneWidth)
            or nameof(PreviewPaneViewModel.PaneHeight))
        {
            ApplyPreviewPaneLayout(vm);
        }
    }

    private void OnWorkspaceContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsPreviewPaneVisible: true } vm)
            ApplyPreviewPaneLayout(vm);
    }

    private void ApplyPreviewPaneLayout(MainWindowViewModel vm)
    {
        if (!vm.IsPreviewPaneVisible)
        {
            PreviewSplitter.IsVisible = false;
            PreviewPaneHost.IsVisible = false;
            Grid.SetColumn(BrowserPanes, 0);
            Grid.SetRow(BrowserPanes, 0);
            Grid.SetColumn(PreviewSplitter, 0);
            Grid.SetRow(PreviewSplitter, 0);
            Grid.SetColumn(PreviewPaneHost, 0);
            Grid.SetRow(PreviewPaneHost, 0);
            // Keep explicit definitions after changing the split direction; an empty definitions
            // collection can leave Avalonia measuring cells from the previous three-slot grid.
            WorkspaceContentGrid.ColumnDefinitions = new ColumnDefinitions("*");
            WorkspaceContentGrid.RowDefinitions = new RowDefinitions("*");
            return;
        }

        WorkspaceContentGrid.ColumnDefinitions.Clear();
        WorkspaceContentGrid.RowDefinitions.Clear();

        PreviewSplitter.IsVisible = true;
        PreviewPaneHost.IsVisible = true;

        var availableWidth = WorkspaceContentGrid.Bounds.Width;
        var availableHeight = WorkspaceContentGrid.Bounds.Height;

        if (vm.PreviewPane.Placement == PreviewPanePlacement.Right)
        {
            const double minBrowserWidth = 320;
            var maxPreviewWidth = availableWidth > minBrowserWidth + PreviewPaneViewModel.MinWidth
                ? Math.Min(PreviewPaneViewModel.MaxWidth, availableWidth - minBrowserWidth)
                : PreviewPaneViewModel.MinWidth;
            var targetWidth = Math.Clamp(vm.PreviewPane.PaneWidth, PreviewPaneViewModel.MinWidth, maxPreviewWidth);

            WorkspaceContentGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = availableWidth > 540 ? minBrowserWidth : 200 });
            WorkspaceContentGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            WorkspaceContentGrid.ColumnDefinitions.Add(new ColumnDefinition(targetWidth, GridUnitType.Pixel)
            {
                MinWidth = PreviewPaneViewModel.MinWidth,
                MaxWidth = maxPreviewWidth
            });

            Grid.SetColumn(BrowserPanes, 0);
            Grid.SetRow(BrowserPanes, 0);

            Grid.SetColumn(PreviewSplitter, 1);
            Grid.SetRow(PreviewSplitter, 0);
            PreviewSplitter.ResizeDirection = GridResizeDirection.Columns;
            PreviewSplitter.Width = 5;
            PreviewSplitter.Height = double.NaN;

            Grid.SetColumn(PreviewPaneHost, 2);
            Grid.SetRow(PreviewPaneHost, 0);
            PreviewPaneHost.BorderThickness = new Thickness(1, 0, 0, 0);
        }
        else
        {
            const double minBrowserHeight = 180;
            var maxPreviewHeight = availableHeight > minBrowserHeight + PreviewPaneViewModel.MinHeight
                ? Math.Min(PreviewPaneViewModel.MaxHeight, availableHeight - minBrowserHeight)
                : PreviewPaneViewModel.MinHeight;
            var targetHeight = Math.Clamp(vm.PreviewPane.PaneHeight, PreviewPaneViewModel.MinHeight, maxPreviewHeight);

            WorkspaceContentGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star) { MinHeight = availableHeight > 340 ? minBrowserHeight : 140 });
            WorkspaceContentGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            WorkspaceContentGrid.RowDefinitions.Add(new RowDefinition(targetHeight, GridUnitType.Pixel)
            {
                MinHeight = PreviewPaneViewModel.MinHeight,
                MaxHeight = maxPreviewHeight
            });

            Grid.SetColumn(BrowserPanes, 0);
            Grid.SetRow(BrowserPanes, 0);

            Grid.SetColumn(PreviewSplitter, 0);
            Grid.SetRow(PreviewSplitter, 1);
            PreviewSplitter.ResizeDirection = GridResizeDirection.Rows;
            PreviewSplitter.Height = 5;
            PreviewSplitter.Width = double.NaN;

            Grid.SetColumn(PreviewPaneHost, 0);
            Grid.SetRow(PreviewPaneHost, 2);
            PreviewPaneHost.BorderThickness = new Thickness(0, 1, 0, 0);
        }
    }

    private void OnPreviewSplitterDragCompleted(object? sender, VectorEventArgs e)
        => CapturePreviewPaneSize();

    private void OnPreviewSplitterKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { IsPreviewPaneVisible: true } vm)
            return;

        const double step = 16;
        if (vm.PreviewPane.Placement == PreviewPanePlacement.Right && WorkspaceContentGrid.ColumnDefinitions.Count == 3)
        {
            var delta = e.Key switch
            {
                Key.Left => step,
                Key.Right => -step,
                _ => 0,
            };
            if (delta == 0)
                return;

            var col = WorkspaceContentGrid.ColumnDefinitions[2];
            var next = Math.Clamp(vm.PreviewPane.PaneWidth + delta, col.MinWidth, col.MaxWidth);
            col.Width = new GridLength(next, GridUnitType.Pixel);
            _capturingPreviewSize = true;
            try
            {
                vm.PreviewPane.PaneWidth = next;
            }
            finally
            {
                _capturingPreviewSize = false;
            }

            e.Handled = true;
        }
        else if (vm.PreviewPane.Placement == PreviewPanePlacement.Bottom && WorkspaceContentGrid.RowDefinitions.Count == 3)
        {
            var delta = e.Key switch
            {
                Key.Up => step,
                Key.Down => -step,
                _ => 0,
            };
            if (delta == 0)
                return;

            var row = WorkspaceContentGrid.RowDefinitions[2];
            var next = Math.Clamp(vm.PreviewPane.PaneHeight + delta, row.MinHeight, row.MaxHeight);
            row.Height = new GridLength(next, GridUnitType.Pixel);
            _capturingPreviewSize = true;
            try
            {
                vm.PreviewPane.PaneHeight = next;
            }
            finally
            {
                _capturingPreviewSize = false;
            }

            e.Handled = true;
        }
    }

    private void CapturePreviewPaneSize()
    {
        if (DataContext is not MainWindowViewModel { IsPreviewPaneVisible: true } vm)
            return;

        _capturingPreviewSize = true;
        try
        {
            if (vm.PreviewPane.Placement == PreviewPanePlacement.Right && WorkspaceContentGrid.ColumnDefinitions.Count == 3)
            {
                var actual = WorkspaceContentGrid.ColumnDefinitions[2].ActualWidth;
                if (actual > 0)
                    vm.PreviewPane.PaneWidth = actual;
            }
            else if (vm.PreviewPane.Placement == PreviewPanePlacement.Bottom && WorkspaceContentGrid.RowDefinitions.Count == 3)
            {
                var actual = WorkspaceContentGrid.RowDefinitions[2].ActualHeight;
                if (actual > 0)
                    vm.PreviewPane.PaneHeight = actual;
            }
        }
        finally
        {
            _capturingPreviewSize = false;
        }
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.ShouldRestoreWindowLayout)
            return;

        if (WindowState != WindowState.Normal)
            return;

        ScheduleLayoutSave(vm);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || DataContext is not MainWindowViewModel vm || !vm.ShouldRestoreWindowLayout)
            return;

        ScheduleLayoutSave(vm);
    }

    private void ScheduleLayoutSave(MainWindowViewModel vm)
    {
        _layoutSaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _layoutSaveTimer.Stop();
        _layoutSaveTimer.Tick -= OnLayoutSaveTimerTick;
        _layoutSaveTimer.Tick += OnLayoutSaveTimerTick;
        _layoutSaveTimer.Tag = vm;
        _layoutSaveTimer.Start();
    }

    private void OnLayoutSaveTimerTick(object? sender, EventArgs e)
    {
        if (_layoutSaveTimer is null)
            return;

        _layoutSaveTimer.Stop();
        _layoutSaveTimer.Tick -= OnLayoutSaveTimerTick;

        if (_layoutSaveTimer.Tag is MainWindowViewModel vm)
            vm.CaptureWindowLayout(this);
    }

    private void OnSidebarDragCompleted(object? sender, VectorEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        vm.SyncSidebarWidth(SidebarBorder.Bounds.Width);
    }

    private void SetWindowActive(bool isActive)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.IsWindowActive = isActive;
    }

    private void OnSidebarItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (sender is not Border border)
            return;

        var item = border.DataContext as SidebarItemViewModel
                   ?? border.Tag as SidebarItemViewModel;
        if (item is null || !item.IsNavigable || item.IsRenaming)
            return;

        if (DataContext is MainWindowViewModel vm)
            vm.NavigateSidebarCommand.Execute(item);
    }

    private void OnSidebarDragOver(object? sender, DragEventArgs e)
    {
        if (SidebarItemFrom(sender) is not { IsNavigable: true } item)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        ClearSidebarDropTarget();
        item.IsDropTarget = true;
        _sidebarDropTarget = item;

        if (DataContext is MainWindowViewModel vm)
            vm.SpringLoadedDrag.HoverFavourite(item, ReadDroppedPaths(e));

        e.DragEffects = ToAvaloniaDropEffect(ResolveSidebarDropEffect(e, item.Path));
        e.Handled = true;
    }

    private void OnSidebarDragLeave(object? sender, DragEventArgs e)
    {
        ClearSidebarDropTarget();
        if (DataContext is MainWindowViewModel vm)
            vm.SpringLoadedDrag.LeaveTarget();
    }

    private void ClearSidebarDropTarget()
    {
        if (_sidebarDropTarget is not null)
        {
            _sidebarDropTarget.IsDropTarget = false;
            _sidebarDropTarget = null;
        }
    }

    private async void OnSidebarDrop(object? sender, DragEventArgs e)
    {
        if (SidebarItemFrom(sender) is not { IsNavigable: true, Path: { Length: > 0 } path })
            return;

        if (DataContext is not MainWindowViewModel vm)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        ClearSidebarDropTarget();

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

        var effect = ResolveSidebarDropEffect(e, path);
        e.Handled = true;

        // The drop pipeline copies or moves. A shortcut request must not fall through to a move.
        if (effect == HelixExplorer.Core.Infrastructure.DragDropEffects.Link)
            return;

        await vm.HandleSidebarDropAsync(paths, path, effect == HelixExplorer.Core.Infrastructure.DragDropEffects.Copy);
    }

    private static HelixExplorer.Core.Infrastructure.DragDropEffects ResolveSidebarDropEffect(DragEventArgs e, string? destination)
    {
        string? source = null;
        var files = e.DataTransfer.TryGetFiles();
        if (files is { Length: > 0 })
            source = files[0].TryGetLocalPath();

        return DropEffectPolicy.Resolve(
            source,
            destination,
            e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier),
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }

    private static DragDropEffects ToAvaloniaDropEffect(HelixExplorer.Core.Infrastructure.DragDropEffects effect)
        => effect switch
        {
            HelixExplorer.Core.Infrastructure.DragDropEffects.Copy => DragDropEffects.Copy,
            HelixExplorer.Core.Infrastructure.DragDropEffects.Move => DragDropEffects.Move,
            HelixExplorer.Core.Infrastructure.DragDropEffects.Link => DragDropEffects.Link,
            _ => DragDropEffects.None
        };

    private static SidebarItemViewModel? SidebarItemFrom(object? sender)
        => sender is Control { DataContext: SidebarItemViewModel item } ? item : null;

    private static TabViewModel? TabFromDropSender(object? sender) => sender switch
    {
        Control { DataContext: TabViewModel tab } => tab,
        Control { DataContext: VerticalTabRowViewModel { Tab: { } tab } } => tab,
        _ => null
    };

    private static List<string> ReadDroppedPaths(DragEventArgs e)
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

    private void AttachTabDropHandlers(Control control)
    {
        if (control.Classes.Contains("tabDropWired"))
            return;

        control.Classes.Add("tabDropWired");
        DragDrop.SetAllowDrop(control, true);
        control.AddHandler(DragDrop.DragOverEvent, OnTabDragOver);
        control.AddHandler(DragDrop.DragLeaveEvent, OnTabDragLeave);
        control.AddHandler(DragDrop.DropEvent, OnTabDrop);
    }

    private void OnTabDragOver(object? sender, DragEventArgs e)
    {
        if (TabFromDropSender(sender) is not { IsBrowserTab: true } tab || DataContext is not MainWindowViewModel vm)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        ClearTabDropTarget();
        tab.IsDropTarget = true;
        _tabDropTarget = tab;
        vm.SpringLoadedDrag.HoverTab(tab);

        var destination = tab.ActivePane.CurrentPath;
        e.DragEffects = string.IsNullOrEmpty(destination)
            ? DragDropEffects.Copy
            : ToAvaloniaDropEffect(ResolveSidebarDropEffect(e, destination));
        e.Handled = true;
    }

    private void OnTabDragLeave(object? sender, DragEventArgs e)
    {
        ClearTabDropTarget();
        if (DataContext is MainWindowViewModel vm)
            vm.SpringLoadedDrag.LeaveTarget();
    }

    private void ClearTabDropTarget()
    {
        if (_tabDropTarget is not null)
        {
            _tabDropTarget.IsDropTarget = false;
            _tabDropTarget = null;
        }
    }

    private async void OnTabDrop(object? sender, DragEventArgs e)
    {
        if (TabFromDropSender(sender) is not { IsBrowserTab: true } tab || DataContext is not MainWindowViewModel vm)
            return;

        if (!e.DataTransfer.Contains(DataFormat.File))
            return;

        ClearTabDropTarget();

        var destination = tab.ActivePane.CurrentPath;
        if (!tab.ActivePane.CanAcceptFileDrop || string.IsNullOrWhiteSpace(destination))
            return;

        var paths = ReadDroppedPaths(e);
        if (paths.Count == 0)
            return;

        var effect = ResolveSidebarDropEffect(e, destination);
        e.Handled = true;

        if (effect == HelixExplorer.Core.Infrastructure.DragDropEffects.Link)
            return;

        await vm.HandleTabDropAsync(tab, paths, effect == HelixExplorer.Core.Infrastructure.DragDropEffects.Copy);
    }

    private TabViewModel? _tabDropTarget;
    private SidebarItemViewModel? _sidebarDropTarget;
    private readonly ObservableCollection<BranchChoice> _branchChoices = new();
    private int _chromeFocusIndex = -1;

    private TabViewModel? _dragTab;
    private Control? _dragContainer;
    private Panel? _dragPanel;
    private int _dragSourceIndex = -1;
    private int _dragTargetIndex = -1;
    private Point _dragStartPosition;
    private double _dragOffset;
    private double _dragStep;
    private TabSlot[] _dragSlots = [];
    private bool _isDragging;
    private long _lastTabWheelTimestamp;

    private const double TabDragThreshold = 6;
    private static readonly TimeSpan TabShiftDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan TabWheelScrollInterval = TimeSpan.FromMilliseconds(360);

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
        {
            if (DataContext is not MainWindowViewModel vm)
                return;

            var timestamp = Stopwatch.GetTimestamp();
            if (_lastTabWheelTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastTabWheelTimestamp, timestamp) < TabWheelScrollInterval)
            {
                e.Handled = true;
                return;
            }

            _lastTabWheelTimestamp = timestamp;
            var delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
            vm.CycleSelectedTab(delta > 0 ? -1 : 1);
            e.Handled = true;
            return;
        }

        if (TabScrollViewer is null)
            return;

        var extent = TabScrollViewer.Extent.Width;
        var viewport = TabScrollViewer.Viewport.Width;
        if (extent <= viewport + 0.5)
            return;

        var notch = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        var maxOffset = Math.Max(0, extent - viewport);
        var next = Math.Clamp(TabScrollViewer.Offset.X - notch * 72, 0, maxOffset);
        TabScrollViewer.Offset = new Vector(next, 0);
        e.Handled = true;
    }

    private void OnTabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Middle)
        {
            if (sender is Control { DataContext: TabViewModel tab })
            {
                tab.CloseCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (e.InitialPressMouseButton != MouseButton.Left)
            return;

        if (_isDragging)
        {
            e.Handled = true;
            CommitTabDrag();
        }
        else
        {
            ResetTabDragState();
        }
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel previewVm)
            previewVm.HideTabPreview();

        if (!e.GetCurrentPoint(TabStrip).Properties.IsLeftButtonPressed)
            return;

        if (sender is not Control { DataContext: TabViewModel tab } || DataContext is not MainWindowViewModel vm)
            return;

        var index = vm.Tabs.IndexOf(tab);
        if (index < 0 || TabStrip.ContainerFromIndex(index) is not Control container
            || container.GetVisualParent() is not Panel panel)
            return;

        _dragTab = tab;
        _dragContainer = container;
        _dragPanel = panel;
        _dragSourceIndex = index;
        _dragTargetIndex = index;
        _dragStartPosition = e.GetPosition(panel);
        _dragOffset = 0;
        _isDragging = false;
    }

    private void OnTabPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTab is null || _dragPanel is null)
            return;

        if (!e.GetCurrentPoint(_dragPanel).Properties.IsLeftButtonPressed)
        {
            CancelTabDrag();
            return;
        }

        var position = e.GetPosition(_dragPanel);

        if (!_isDragging)
        {
            if (Math.Abs(position.X - _dragStartPosition.X) < TabDragThreshold
                && Math.Abs(position.Y - _dragStartPosition.Y) < TabDragThreshold)
                return;

            BeginTabDrag();
            if (sender is Control chip)
                e.Pointer.Capture(chip);
        }

        UpdateTabDrag(position.X - _dragStartPosition.X);
    }

    private void OnTabPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        => CancelTabDrag();

    private void OnTabPreviewPointerEntered(object? sender, PointerEventArgs e)
    {
        if (_isDragging || sender is not Control { DataContext: TabViewModel tab })
            return;

        ShowAnchoredTabPreview(sender as Control, tab, horizontalAnchor: !ReferenceEquals(sender, null) && (sender as Control)?.Name != "RailTabChip");
    }

    private void OnTabPreviewPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: TabViewModel tab } && DataContext is MainWindowViewModel vm)
            vm.HideTabPreview(tab);
    }

    private void OnTabPreviewGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control { DataContext: TabViewModel tab })
            ShowAnchoredTabPreview(sender as Control, tab, horizontalAnchor: true);
    }

    private void OnVerticalTabPreviewPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VerticalTabRowViewModel { Tab: { } tab } })
            ShowAnchoredTabPreview(sender as Control, tab, horizontalAnchor: false);
    }

    private void OnVerticalTabPreviewPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: VerticalTabRowViewModel { Tab: { } tab } }
            && DataContext is MainWindowViewModel vm)
        {
            vm.HideTabPreview(tab);
        }
    }

    private void OnVerticalTabPreviewGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is Control { DataContext: VerticalTabRowViewModel { Tab: { } tab } })
            ShowAnchoredTabPreview(sender as Control, tab, horizontalAnchor: false);
    }

    private void ShowAnchoredTabPreview(Control? anchor, TabViewModel tab, bool horizontalAnchor)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.ShowTabPreviews || vm.SpringLoadedDrag.IsActive)
            return;

        vm.ShowTabPreview(tab);
        PositionTabPreviewOverlay(anchor, horizontalAnchor);
    }

    private void PositionTabPreviewForTab(MainWindowViewModel vm, TabViewModel tab)
    {
        if (vm.ShowVerticalTabsInSidebar)
        {
            var verticalAnchor = VerticalTabsList.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(border => border.DataContext is VerticalTabRowViewModel row && ReferenceEquals(row.Tab, tab));
            if (verticalAnchor is not null)
            {
                PositionTabPreviewOverlay(verticalAnchor, horizontalAnchor: false);
                return;
            }
        }

        var idx = vm.Tabs.IndexOf(tab);
        if (idx >= 0 && TabStrip.ContainerFromIndex(idx) is Control container)
            PositionTabPreviewOverlay(container, horizontalAnchor: true);
    }

    private void PositionTabPreviewOverlay(Control? anchor, bool horizontalAnchor)
    {
        if (anchor is null || TabPreviewOverlay is null)
            return;

        var origin = anchor.TranslatePoint(new Point(0, 0), this);
        if (origin is null)
            return;

        const double cardWidth = 300;
        const double estimatedHeight = 200;
        var windowWidth = Math.Max(Bounds.Width, cardWidth + 24);
        var windowHeight = Math.Max(Bounds.Height, estimatedHeight + 24);

        double left;
        double top;
        if (horizontalAnchor)
        {
            left = Math.Clamp(origin.Value.X, 12, Math.Max(12, windowWidth - cardWidth - 12));
            top = Math.Clamp(origin.Value.Y + anchor.Bounds.Height + 6, 40, Math.Max(40, windowHeight - estimatedHeight - 12));
        }
        else
        {
            left = Math.Clamp(origin.Value.X + anchor.Bounds.Width + 8, 12, Math.Max(12, windowWidth - cardWidth - 12));
            top = Math.Clamp(origin.Value.Y, 40, Math.Max(40, windowHeight - estimatedHeight - 12));
        }

        TabPreviewOverlay.Margin = new Thickness(left, top, 0, 0);
    }

    // The collection is reordered once, on drop. Moving it while the pointer is down is what made dragging feel
    // broken: Avalonia treats ObservableCollection.Move as remove + insert, so the chip holding pointer capture
    // was torn down (ending the drag after one hop) and the ListBox dropped its selection, which cleared
    // SelectedTab and left the content host bound to nothing. Instead the dragged chip follows the pointer and
    // its neighbours slide aside, like a browser tab strip.
    private void BeginTabDrag()
    {
        if (_dragContainer is null)
            return;

        var count = TabStrip.ItemCount;
        var slots = new TabSlot[count];
        for (var i = 0; i < count; i++)
        {
            if (TabStrip.ContainerFromIndex(i) is not Control container)
                return;

            slots[i] = new TabSlot(container.Bounds.X, container.Bounds.Width);
        }

        _isDragging = true;
        _dragSlots = slots;
        _dragStep = TabReorderGeometry.Step(slots, _dragSourceIndex);

        for (var i = 0; i < count; i++)
        {
            var container = (Control)TabStrip.ContainerFromIndex(i)!;
            if (ReferenceEquals(container, _dragContainer))
            {
                container.Transitions = null;
                container.ZIndex = 1;
                continue;
            }

            // Identity rather than null so the first shift interpolates from a real transform.
            container.RenderTransform = TransformOperations.Identity;
            container.Transitions = CreateTabShiftTransitions();
        }
    }

    private void UpdateTabDrag(double delta)
    {
        if (_dragContainer is null || _dragSlots.Length != TabStrip.ItemCount)
            return;

        _dragOffset = TabReorderGeometry.ClampOffset(_dragSlots, _dragSourceIndex, delta);
        _dragContainer.RenderTransform = TranslateX(_dragOffset);

        var target = TabReorderGeometry.TargetIndex(_dragSlots, _dragSourceIndex, _dragOffset);
        if (target == _dragTargetIndex)
            return;

        _dragTargetIndex = target;
        for (var i = 0; i < _dragSlots.Length; i++)
        {
            if (i == _dragSourceIndex || TabStrip.ContainerFromIndex(i) is not Control container)
                continue;

            var shift = TabReorderGeometry.NeighbourShift(i, _dragSourceIndex, target, _dragStep);
            container.RenderTransform = shift == 0 ? TransformOperations.Identity : TranslateX(shift);
        }
    }

    private void CommitTabDrag()
    {
        var tab = _dragTab;
        var target = _dragTargetIndex;
        var settleOffset = _dragSlots.Length > 0 && target >= 0
            ? TabReorderGeometry.SettleOffset(_dragSlots, _dragSourceIndex, target, _dragOffset)
            : 0;

        // Neighbours already sit where the reorder will put them, so clearing the transforms and moving the item
        // in the same frame does not jump.
        ClearTabDragVisuals();
        ResetTabDragState();

        if (tab is null || DataContext is not MainWindowViewModel vm)
            return;

        var from = vm.Tabs.IndexOf(tab);
        if (from < 0 || target < 0 || target >= vm.Tabs.Count)
            return;

        vm.MoveTab(from, target);
        SettleDroppedTab(target, settleOffset);
    }

    private void SettleDroppedTab(int index, double offset)
    {
        if (Math.Abs(offset) < 0.5 || TabStrip.ContainerFromIndex(index) is not Control container)
            return;

        // Start the dropped chip where it was released and glide it into its slot.
        container.Transitions = null;
        container.RenderTransform = TranslateX(offset);
        Dispatcher.UIThread.Post(() =>
        {
            container.Transitions = CreateTabShiftTransitions();
            container.RenderTransform = TransformOperations.Identity;
        }, DispatcherPriority.Loaded);
    }

    private void CancelTabDrag()
    {
        if (_isDragging)
            ClearTabDragVisuals();

        ResetTabDragState();
    }

    private void ClearTabDragVisuals()
    {
        for (var i = 0; i < TabStrip.ItemCount; i++)
        {
            if (TabStrip.ContainerFromIndex(i) is not Control container)
                continue;

            container.Transitions = null;
            container.RenderTransform = null;
            container.ZIndex = 0;
        }
    }

    private void ResetTabDragState()
    {
        _dragTab = null;
        _dragContainer = null;
        _dragPanel = null;
        _dragSourceIndex = -1;
        _dragTargetIndex = -1;
        _dragOffset = 0;
        _dragStep = 0;
        _dragSlots = [];
        _isDragging = false;
    }

    private static Transitions CreateTabShiftTransitions() => new()
    {
        new TransformOperationsTransition
        {
            Property = RenderTransformProperty,
            Duration = TabShiftDuration,
            Easing = new CubicEaseOut()
        }
    };

    private static TransformOperations TranslateX(double x)
    {
        var builder = TransformOperations.CreateBuilder(1);
        builder.AppendTranslate(x, 0);
        return builder.Build();
    }

    private async void OnBranchButtonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { ActivePane: { } pane })
            return;

        await pane.OpenBranchFlyoutCommand.ExecuteAsync(null);
        if (BranchFilterBox is not null)
            BranchFilterBox.Text = string.Empty;
        RefreshBranchChoices();
        if (sender is Button button)
            FlyoutBase.ShowAttachedFlyout(button);
    }

    private void OnBranchFilterChanged(object? sender, TextChangedEventArgs e)
        => RefreshBranchChoices();

    private void OnBranchFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        BranchChoice? selected = BranchList.SelectedItem as BranchChoice
            ?? _branchChoices.FirstOrDefault(choice => choice.IsCurrent)
            ?? _branchChoices.FirstOrDefault();
        if (selected is null)
            return;

        e.Handled = true;
        _ = CheckoutBranchAsync(selected);
    }

    private void OnBranchListTapped(object? sender, TappedEventArgs e)
    {
        if (BranchChoiceFrom(e.Source) is not { } choice)
            return;

        e.Handled = true;
        _ = CheckoutBranchAsync(choice);
    }

    private void OnBranchListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || BranchList.SelectedItem is not BranchChoice choice)
            return;

        e.Handled = true;
        _ = CheckoutBranchAsync(choice);
    }

    private void RefreshBranchChoices()
    {
        var query = BranchFilterBox?.Text?.Trim() ?? string.Empty;
        var pane = (DataContext as MainWindowViewModel)?.ActivePane;
        var current = pane?.RepositoryStatus.Branch ?? string.Empty;
        _branchChoices.Clear();
        if (pane is null)
            return;

        foreach (var branch in pane.Branches)
        {
            if (query.Length > 0 && !branch.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            _branchChoices.Add(new BranchChoice
            {
                Name = branch,
                IsCurrent = string.Equals(branch, current, StringComparison.Ordinal)
            });
        }

        BranchList.SelectedItem = _branchChoices.FirstOrDefault(choice => choice.IsCurrent) ?? _branchChoices.FirstOrDefault();
    }

    private async Task CheckoutBranchAsync(BranchChoice choice)
    {
        if (DataContext is not MainWindowViewModel { ActivePane: { } pane })
            return;

        await pane.CheckoutBranchCommand.ExecuteAsync(choice.Name);
        if (BranchButton is not null)
            FlyoutBase.GetAttachedFlyout(BranchButton)?.Hide();
    }

    private static BranchChoice? BranchChoiceFrom(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control.DataContext is BranchChoice choice)
                return choice;
        }

        return null;
    }

    private void OnSidebarContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ListBoxItem container)
            return;

        var item = container.DataContext as SidebarItemViewModel;
        var navigable = item is { IsNavigable: true };
        container.Focusable = navigable;
        if (item is { IsSectionHeader: true })
            AutomationProperties.SetName(container, item.Title);

        if (container.Classes.Contains("sidebarWired"))
            return;

        container.Classes.Add("sidebarWired");
        DragDrop.SetAllowDrop(container, true);
        container.AddHandler(DragDrop.DragOverEvent, OnSidebarDragOver);
        container.AddHandler(DragDrop.DragLeaveEvent, OnSidebarDragLeave);
        container.AddHandler(DragDrop.DropEvent, OnSidebarDrop);
    }

    private void OnSidebarKeyDown(object? sender, KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox
            || SidebarList.SelectedItem is SidebarItemViewModel { IsRenaming: true })
        {
            return;
        }

        if (e.Key is Key.Up or Key.Down)
        {
            MoveSidebarItemOrSelection(e.Key == Key.Down ? 1 : -1, e.KeyModifiers);
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) || e.Key == Key.Apps)
        {
            OpenSidebarContextMenu();
            e.Handled = true;
            return;
        }

        if (DataContext is not MainWindowViewModel vm || SidebarList.SelectedItem is not SidebarItemViewModel item)
            return;

        switch (e.Key)
        {
            case Key.F2 when item.CanRename:
                vm.BeginSidebarRename(item);
                break;
            case Key.Delete when item is { Kind: SidebarItemKind.Pinned, Path: { } path }:
                vm.UnpinPath(path);
                break;
            case Key.Enter when item.IsNavigable:
                if (e.KeyModifiers.HasFlag(PlatformGestures.PrimaryModifier))
                    vm.OpenSidebarInNewTabCommand.Execute(item);
                else
                    vm.NavigateSidebarCommand.Execute(item);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MoveSidebarItemOrSelection(int delta, KeyModifiers modifiers)
    {
        if (modifiers == KeyModifiers.Alt && DataContext is MainWindowViewModel vm
            && SidebarList.SelectedItem is SidebarItemViewModel { Kind: SidebarItemKind.Pinned, Path: { } path })
        {
            vm.MovePinnedItem(path, delta);
            SelectSidebarItemByPath(path);
            return;
        }

        MoveSidebarSelection(delta);
    }

    private void SelectSidebarItemByPath(string path)
    {
        for (var i = 0; i < SidebarList.ItemCount; i++)
        {
            if (SidebarList.Items[i] is SidebarItemViewModel { Kind: SidebarItemKind.Pinned, Path: { } candidate }
                && HelixExplorer.Core.FileSystem.PathUtilities.PathsEqual(candidate, path))
            {
                SidebarList.SelectedIndex = i;
                SidebarList.ScrollIntoView(SidebarList.Items[i]!);
                if (SidebarList.ContainerFromIndex(i) is Control container)
                    container.Focus();
                return;
            }
        }
    }

    private void OnTabLabelKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TabViewModel tab } || e.Key is not (Key.Enter or Key.Escape))
            return;

        e.Handled = true;
        tab.FinishLabelEdit(e.Key == Key.Enter);
        TabStrip.ContainerFromItem(tab)?.Focus();
    }

    private void OnTabLabelLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: TabViewModel tab })
            tab.FinishLabelEdit(true);
    }

    private void OnRenameEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not TextBox box || !box.IsVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!box.IsVisible)
                return;

            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnSidebarRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: SidebarItemViewModel item } || DataContext is not MainWindowViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            var path = item.Path;
            vm.CommitSidebarRename(item);
            if (!string.IsNullOrEmpty(path))
                SelectSidebarItemByPath(path);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            var path = item.Path;
            vm.CancelSidebarRename(item);
            if (!string.IsNullOrEmpty(path))
                SelectSidebarItemByPath(path);
            e.Handled = true;
        }
    }

    private void OnSidebarRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: SidebarItemViewModel { IsRenaming: true } item }
            || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        vm.CommitSidebarRename(item);
    }

    private void MoveSidebarSelection(int delta)
    {
        var count = SidebarList.ItemCount;
        if (count == 0)
            return;

        var index = SidebarList.SelectedIndex;
        if (index < 0)
            index = delta > 0 ? -1 : count;

        for (var step = 0; step < count; step++)
        {
            index += delta;
            if (index < 0 || index >= count)
                return;

            if (SidebarList.Items[index] is not SidebarItemViewModel { IsNavigable: true })
                continue;

            SidebarList.SelectedIndex = index;
            if (SidebarList.SelectedItem is { } selected)
                SidebarList.ScrollIntoView(selected);
            if (SidebarList.ContainerFromIndex(index) is Control container)
                container.Focus();
            return;
        }
    }

    private void OpenSidebarContextMenu()
    {
        if (SidebarList.SelectedItem is not SidebarItemViewModel { IsNavigable: true })
            return;

        if (SidebarList.ContainerFromItem(SidebarList.SelectedItem) is not Control container)
            return;

        var host = container.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.ContextMenu is not null);
        host?.ContextMenu?.Open(host);
    }

    private void OnEditPathRequested(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(FocusAddress, DispatcherPriority.Loaded);

    private void OnWindowCloseRequested(object? sender, EventArgs e)
        => Close();

    private static bool IsFileEditorOpen(MainWindowViewModel vm)
        => vm.IsUpdateDialogOpen || vm.IsWorkspaceManagerOpen || vm.IsBatchRenameOpen || vm.IsFolderSyncOpen
           || vm.IsArchiveCreationOpen || vm.IsArchiveCheckOpen
           || vm.IsStorageAnalysisOpen || vm.IsDuplicateFilesOpen;

    private static void DismissFileEditor(MainWindowViewModel vm)
    {
        if (vm.IsUpdateDialogOpen)
            vm.UpdateSettings.CloseUpdateDialogCommand.Execute(null);
        else if (vm.IsArchiveCreationOpen)
            vm.ArchiveCreation.DismissCommand.Execute(null);
        else if (vm.IsArchiveCheckOpen)
            vm.ArchiveCheck.CloseCommand.Execute(null);
        else if (vm.IsStorageAnalysisOpen)
            vm.CloseStorageAnalysisCommand.Execute(null);
        else if (vm.IsFolderSyncOpen)
            vm.CloseFolderSyncCommand.Execute(null);
        else if (vm.IsDuplicateFilesOpen)
            vm.DuplicateFiles.CloseCommand.Execute(null);
        else if (vm.IsBatchRenameOpen)
            vm.CloseBatchRenameCommand.Execute(null);
        else
            vm.CloseWorkspacesCommand.Execute(null);
    }

    private bool RouteFileEditorInput(KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !IsFileEditorOpen(vm))
            return false;

        // This handler runs before the focused control sees the key. An open list is the innermost
        // surface, so it closes first.
        if (e.Key == Key.Escape && FocusManager?.GetFocusedElement() is Control focused
            && focused.FindLogicalAncestorOfType<ComboBox>(includeSelf: true) is { IsDropDownOpen: true })
            return true;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            DismissFileEditor(vm);
            e.Handled = true;
        }

        return true;
    }

    private void OnChromeKeyDown(object? sender, KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is Button { DataContext: ShortcutEditorItem { IsCapturing: true } })
            return;

        if (RouteFileEditorInput(e))
            return;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && DataContext is MainWindowViewModel dragVm && dragVm.SpringLoadedDrag.IsActive)
        {
            dragVm.SpringLoadedDrag.Cancel();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && DataContext is MainWindowViewModel previewVm && previewVm.IsTabPreviewOpen)
        {
            previewVm.HideTabPreview();
            e.Handled = true;
            return;
        }

        if (DataContext is MainWindowViewModel batchWindow
            && CommandRegistry.TryParseGesture(CommandRegistry.ResolveGesture("file.rename", batchWindow), out var renameGesture)
            && renameGesture?.Matches(e) == true && batchWindow.TryBeginBatchRename())
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && TryOpenFilePreview())
        {
            e.Handled = true;
            return;
        }

        if (e.Key != Key.F6 || e.KeyModifiers != KeyModifiers.None)
            return;

        if (DataContext is not MainWindowViewModel vm)
            return;

        var current = CurrentChromeSlot(vm);
        if (FocusManager?.GetFocusedElement() is TextBox && current != ChromeFocusCycle.Address)
            return;

        _chromeFocusIndex = ChromeFocusCycle.Next(current, vm.IsDualPaneActive);
        ApplyChromeFocus(vm, _chromeFocusIndex);
        e.Handled = true;
    }

    private FilePreviewWindow? _filePreviewWindow;

    private bool TryOpenFilePreview()
    {
        if (DataContext is not MainWindowViewModel vm
            || FocusManager?.GetFocusedElement() is not Control focused
            || FindPreviewPane(focused, vm) is not { SelectedEntry: { IsDirectory: false } selected } pane)
            return false;

        if (_filePreviewWindow is not null)
        {
            _filePreviewWindow.Activate();
            return true;
        }

        var paths = pane.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.FullPath).ToArray();
        var index = Array.IndexOf(paths, selected.FullPath);
        if (index < 0)
            return false;

        var preview = new FilePreviewWindow(vm.FilePreview, paths, index, vm.OpenPreviewedFile);
        preview.Closed += (_, _) =>
        {
            _filePreviewWindow = null;
            focused.Focus();
        };

        _filePreviewWindow = preview;
        preview.Show(this);
        return true;
    }

    private static PaneViewModel? FindPreviewPane(Control focused, MainWindowViewModel window)
    {
        if (focused is TextBox or Button)
            return null;

        var view = focused.GetVisualAncestors().OfType<PaneView>().FirstOrDefault();
        return view?.DataContext is PaneViewModel { IsRenaming: false, IsArchive: false, IsShellNamespace: false } pane
            && ReferenceEquals(pane, window.ActivePane)
            ? pane
            : null;
    }

    private int CurrentChromeSlot(MainWindowViewModel vm)
    {
        if (FocusManager?.GetFocusedElement() is not Visual focused)
            return _chromeFocusIndex;

        if (OmnibarFocus.IsWithin(SidebarList, focused))
            return ChromeFocusCycle.Sidebar;
        if (OmnibarFocus.IsWithin(AddressOmnibar, focused) || BrowserPanes.ContainsAddress(focused))
            return ChromeFocusCycle.Address;
        if (OmnibarFocus.IsWithin(StatusBar, focused))
            return ChromeFocusCycle.StatusBar;

        // Focus changes the command target. Use stable pane positions so F6 can leave the split.
        if (vm.SelectedTab?.RightPane is { } right && BrowserPanes.FileSurfaceContains(right, focused))
            return ChromeFocusCycle.RightPane;
        if (vm.SelectedTab?.LeftPane is { } left && BrowserPanes.FileSurfaceContains(left, focused))
            return ChromeFocusCycle.LeftPane;

        return _chromeFocusIndex;
    }

    private void ApplyChromeFocus(MainWindowViewModel vm, int slot)
    {
        switch (slot)
        {
            case ChromeFocusCycle.Sidebar:
                SidebarList.Focus();
                if (SidebarList.SelectedIndex < 0)
                    MoveSidebarSelection(1);
                break;
            case ChromeFocusCycle.Address:
                FocusAddress();
                break;
            case ChromeFocusCycle.LeftPane:
                BrowserPanes.FocusFileSurface(vm.SelectedTab?.LeftPane);
                break;
            case ChromeFocusCycle.RightPane:
                BrowserPanes.FocusFileSurface(vm.SelectedTab?.RightPane);
                break;
            case ChromeFocusCycle.StatusBar:
                if (BranchButton.IsVisible)
                    BranchButton.Focus();
                else
                    StatusCentreChip.Focus();
                break;
        }
    }

    private void FocusAddress()
    {
        if (DataContext is MainWindowViewModel { IsDualPaneActive: true, ActivePane: { } pane })
        {
            BrowserPanes.FocusAddress(pane);
            return;
        }

        OmnibarFocus.Focus(AddressOmnibar);
    }

    private void OnPaneCommandFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout { Target: Control { Tag: IReadOnlyList<IReadOnlyList<CommandDefinition<PaneViewModel>>> groups } } flyout)
            return;

        if (DataContext is MainWindowViewModel { ActivePane: { } pane })
            CommandMenuBuilder.Fill(flyout.Items, groups, pane);
    }

    private void OnWindowCommandFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is MenuFlyout flyout)
            CommandMenuBuilder.ApplyCommandShortcuts(flyout.Items, DataContext as MainWindowViewModel);
    }

    private void OnTabChipLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Control control)
            AttachTabDropHandlers(control);

        if (sender is not Control { ContextMenu: { } menu })
            return;

        // Filled up front because colours added during Opening do not turn the item into a submenu on the
        // first open. The tab is resolved at click time since the menu's DataContext follows the chip.
        CommandMenuBuilder.FillTintSwatches(
            menu.Items,
            new RelayCommand<string>(hex => (menu.DataContext as TabViewModel)?.SetTintCommand.Execute(hex)));
    }

    private void OnVerticalTabRowLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Control control)
            AttachTabDropHandlers(control);
    }

    private void OnSidebarRenameLabelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel item)
            return;

        vm.BeginSidebarRename(item);
    }

    private void OnSidebarRestoreLabelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel { Path: { } path })
            return;

        vm.RestorePinnedItemLabel(path);
    }

    private void OnSidebarMoveUpClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel { Path: { } path })
            return;

        vm.MovePinnedItem(path, -1);
    }

    private void OnSidebarMoveDownClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel { Path: { } path })
            return;

        vm.MovePinnedItem(path, 1);
    }

    private void OnSidebarPinClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel { Path: { } path })
            return;

        vm.PinPath(path);
    }

    private void OnSidebarUnpinClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (GetSidebarItemFromMenu(sender) is not SidebarItemViewModel { Path: { } path })
            return;

        vm.UnpinPath(path);
    }

    private void OnCommandContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu menu && DataContext is MainWindowViewModel vm)
            CommandMenuBuilder.ApplyCommandShortcuts(menu.Items, vm);
    }

    private void OnSidebarContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || DataContext is not MainWindowViewModel vm)
            return;

        var item = GetSidebarItemFromMenu(sender);
        var isPinned = item is { Kind: SidebarItemKind.Pinned };
        foreach (var entry in menu.Items)
        {
            if (entry is Separator { Tag: "PinnedActionsSeparator" } sep)
            {
                sep.IsVisible = isPinned;
                continue;
            }

            if (entry is not MenuItem menuItem)
                continue;

            switch (menuItem.Tag)
            {
                case "RenameLabel":
                    menuItem.IsVisible = item is { CanRename: true };
                    break;
                case "RestoreOriginalLabel":
                    menuItem.IsVisible = isPinned && item is { HasCustomAlias: true };
                    break;
                case "MoveUp":
                    menuItem.IsVisible = isPinned && vm.CanMovePinnedItem(item, -1);
                    break;
                case "MoveDown":
                    menuItem.IsVisible = isPinned && vm.CanMovePinnedItem(item, 1);
                    break;
                case "AddToFavourites":
                    menuItem.IsVisible = item is not null && vm.CanPinSidebarItem(item);
                    break;
                case "RemoveFromFavourites":
                    menuItem.IsVisible = item is not null && vm.CanUnpinSidebarItem(item);
                    break;
            }
        }
    }

    private static SidebarItemViewModel? GetSidebarItemFromMenu(object? sender)
    {
        // Menu item Click handlers pass the item, not the menu that knows which sidebar row was right-clicked.
        var menu = sender as ContextMenu ?? (sender as MenuItem)?.FindLogicalAncestorOfType<ContextMenu>();
        if (menu is null)
            return null;

        if (menu.Tag is SidebarItemViewModel tagItem)
            return tagItem;

        if (menu.DataContext is SidebarItemViewModel dcItem)
            return dcItem;

        if (menu.PlacementTarget is { } target)
        {
            for (var t = target as Control; t is not null; t = t.Parent as Control)
            {
                if (t is Control { DataContext: SidebarItemViewModel targetItem })
                    return targetItem;
            }
        }

        return null;
    }

    private void OnVerticalTabRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: VerticalTabRowViewModel { Tab: { } tab } })
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (DataContext is MainWindowViewModel vm)
            vm.ActivateTabCommand.Execute(tab);
    }

    private void OnVerticalTabSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.ActivateSelectedTabSearchResultCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.ClearTabSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnTabSearchOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        switch (e.Key)
        {
            case Key.Down:
                vm.MoveTabSearchSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveTabSearchSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.ActivateSelectedTabSearchResultCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CloseTabSearchCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnTabSearchResultPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: TabViewModel tab } && DataContext is MainWindowViewModel vm)
        {
            vm.ActivateTabCommand.Execute(tab);
            e.Handled = true;
        }
    }

    private void OnTabSearchBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.CloseTabSearchCommand.Execute(null);
    }

    private void OnTabSearchCardPressed(object? sender, PointerPressedEventArgs e)
    {
        // Keep clicks inside the search card from bubbling to the backdrop and dismissing the overlay.
        e.Handled = true;
    }
}

public sealed class BranchChoice
{
    public required string Name { get; init; }

    public bool IsCurrent { get; init; }
}
