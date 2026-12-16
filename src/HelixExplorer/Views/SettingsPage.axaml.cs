using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

    private string? _draggingToolbarCommandId;

    private SettingsPageViewModel? ViewModel => DataContext as SettingsPageViewModel;

    private void OnSettingsSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 620;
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

    private void OnToolbarItemKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: ToolbarCommandEditorItem item })
            return;

        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up && item.MoveUpCommand.CanExecute(null))
        {
            item.MoveUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down && item.MoveDownCommand.CanExecute(null))
        {
            item.MoveDownCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnToolbarItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && sender is Control { DataContext: ToolbarCommandEditorItem item })
        {
            _draggingToolbarCommandId = item.CommandId;
        }
    }

    private void OnToolbarItemPointerEntered(object? sender, PointerEventArgs e)
    {
        if (_draggingToolbarCommandId is null
            || sender is not Control { DataContext: ToolbarCommandEditorItem target }
            || string.Equals(_draggingToolbarCommandId, target.CommandId, StringComparison.Ordinal))
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _draggingToolbarCommandId = null;
            return;
        }

        ViewModel?.ReorderToolbarCommand(_draggingToolbarCommandId, target.CommandId);
    }

    private void OnToolbarItemPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _draggingToolbarCommandId = null;
    }
}
