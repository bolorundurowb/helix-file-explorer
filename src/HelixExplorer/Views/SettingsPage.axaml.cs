using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        // Tunnel so the chord is stored before a window KeyBinding runs the same keys.
        TerminalGestureCapture.AddHandler(
            InputElement.KeyDownEvent,
            OnTerminalGestureKeyDown,
            RoutingStrategies.Tunnel);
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

    private void OnResetTerminalGestureClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            vm.Main.OpenInTerminalGesture = MainWindowViewModel.AppDefaultTerminalGesture;
    }

    private void OnTerminalGestureKeyDown(object? sender, KeyEventArgs e)
    {
        // Plain Tab still moves focus. Ctrl+Tab is a real chord and must be captured here.
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            return;

        if (!TerminalGestureSyntax.TryFormat(e.Key, e.KeyModifiers, out var gesture))
            return;

        if (ViewModel is { } vm)
            vm.Main.OpenInTerminalGesture = gesture;

        e.Handled = true;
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
