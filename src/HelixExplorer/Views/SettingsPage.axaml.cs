using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HelixExplorer.Localization;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        AddHandler(InputElement.KeyDownEvent, OnShortcutKeyDown, RoutingStrategies.Tunnel);
    }

    private (bool Sidebar, string Id)? _draggedLayoutItem;

    private SettingsPageViewModel? ViewModel => DataContext as SettingsPageViewModel;

    private void OnSettingsSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 680;
        SettingsGrid.ColumnDefinitions[0].Width = new GridLength(narrow ? 52 : 220);
        SettingsHeading.IsVisible = !narrow;
        var available = e.NewSize.Width - SettingsGrid.ColumnDefinitions[0].Width.Value;
        SectionContent.MaxWidth = Math.Clamp(available - SectionContent.Margin.Left - SectionContent.Margin.Right, SectionContent.MinWidth, 720);
    }

    private void OnSectionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SettingsSection section })
            ViewModel?.SelectSection(section);
    }

    private void OnAccentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string hex })
            ViewModel?.Main.SetAccentColorCommand.Execute(hex);
    }

    private Button? _captureButton;
    private ShortcutEditorItem? _captureItem;
    private string? _pendingGesture;

    private void OnShortcutCaptureClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ShortcutEditorItem item } button)
            return;
        CancelCapture();
        _captureButton = button;
        _captureItem = item;
        item.IsCapturing = true;
        button.Focus(NavigationMethod.Tab);
    }

    private void CancelCapture()
    {
        if (_captureButton is not null && _captureItem is not null)
        {
            _captureItem.IsCapturing = false;
            _captureItem.CaptureMessage = string.Empty;
            _captureItem.HasConflict = false;
        }
        _captureButton = null;
        _captureItem = null;
        _pendingGesture = null;
    }

    private void OnCancelShortcutClick(object? sender, RoutedEventArgs e) => CancelCapture();

    private void OnConfirmShortcutClick(object? sender, RoutedEventArgs e) => ConfirmShortcut();

    private void ConfirmShortcut()
    {
        if (_captureItem is not { } item || _pendingGesture is not { } pending)
            return;
        var displaced = item.FindConflicts(pending).Select(other => other.Id).ToArray();
        CancelCapture();
        item.Assign(pending, displaced);
    }

    private void OnShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (_captureItem is not { } item || _captureButton is not { IsFocused: true })
            return;
        if (IsCancelCaptureKey(e))
        {
            CancelCapture();
            e.Handled = e.Key != Key.Tab;
            return;
        }
        if (_pendingGesture is not null && e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmShortcut();
            return;
        }
        if (!TerminalGestureSyntax.TryFormat(e.Key, e.KeyModifiers, out var gesture))
            return;
        e.Handled = true;
        ApplyCapturedGesture(item, e, gesture);
    }

    private static bool IsCancelCaptureKey(KeyEventArgs e) =>
        e.Key == Key.Escape || (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift);

    private void ApplyCapturedGesture(ShortcutEditorItem item, KeyEventArgs e, string gesture)
    {
        if (CommandRegistry.ReservedScope(new KeyGesture(e.Key, e.KeyModifiers)) is { } scope)
        {
            _pendingGesture = null;
            item.HasConflict = false;
            item.CaptureMessage = UiStrings.Format("ShortcutReservedFor", scope.ToLowerInvariant());
            return;
        }

        var conflicts = item.FindConflicts(gesture);
        _pendingGesture = null;
        if (conflicts.Count > 0)
        {
            _pendingGesture = gesture;
            item.HasConflict = true;
            item.CaptureMessage = FormatConflictMessage(gesture, conflicts);
            return;
        }

        CancelCapture();
        item.Assign(gesture, []);
    }

    private static string FormatConflictMessage(string gesture, IReadOnlyList<CommandDefinition<MainWindowViewModel>> conflicts)
    {
        var names = string.Join(", ", conflicts.Select(other =>
            UiStrings.Format(CommandRegistry.IsPaneCommand(other.Id) ? "ShortcutFilePaneSuffix" : "ShortcutWindowSuffix", other.Label)));
        return UiStrings.Format("ShortcutAlreadyAssigned", HelixExplorer.Input.PlatformGestures.Display(gesture), names);
    }

    private void OnLayoutItemKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || sender is not Control row || GetLayoutItem(row) is not { } id)
            return;

        var command = (row.DataContext, e.Key) switch
        {
            (ToolbarCommandEditorItem item, Key.Up) => item.MoveUpCommand,
            (ToolbarCommandEditorItem item, Key.Down) => item.MoveDownCommand,
            (SidebarSectionEditorItem item, Key.Up) => item.MoveUpCommand,
            (SidebarSectionEditorItem item, Key.Down) => item.MoveDownCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true)
            return;

        command.Execute(null);
        e.Handled = true;

        UpdateLayout();
        var list = id.Sidebar ? SidebarSectionEditorList : ToolbarEditorList;
        var movedRow = list.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(candidate => candidate.Classes.Contains("settingsRow") && GetLayoutItem(candidate) == id);
        movedRow?.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault()?.Focus(NavigationMethod.Tab);
    }

    private void OnLayoutHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || GetLayoutItem(sender) is not { } source)
            return;

        _draggedLayoutItem = source;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnLayoutPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggedLayoutItem is not { } source || e.Pointer.Captured != this)
            return;

        _draggedLayoutItem = null;
        e.Pointer.Capture(null);
        e.Handled = true;

        // The pointer is captured by the page, so hit-test the visible row beneath it.
        var targetRow = (this.InputHitTest(e.GetPosition(this)) as Visual)?.GetSelfAndVisualAncestors()
            .OfType<Border>().FirstOrDefault(row => row.Classes.Contains("settingsRow"));
        if (GetLayoutItem(targetRow) is not { } target || source.Sidebar != target.Sidebar || source.Id == target.Id)
            return;

        if (source.Sidebar)
            ViewModel?.ReorderSidebarSection(source.Id, target.Id);
        else
            ViewModel?.ReorderToolbarCommand(source.Id, target.Id);
    }

    private static (bool Sidebar, string Id)? GetLayoutItem(object? sender) => (sender as Control)?.DataContext switch
    {
        ToolbarCommandEditorItem item => (false, item.CommandId),
        SidebarSectionEditorItem item => (true, item.SectionId),
        _ => null
    };
}
