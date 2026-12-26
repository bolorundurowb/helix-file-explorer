using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace HelixExplorer.Views;

/// <summary>
/// Keeps keyboard focus inside a group of buttons that replace one another, such as Cancel and Resume.
/// Without it, focus is lost as soon as the pressed button is hidden or disabled.
/// </summary>
internal sealed class ButtonFocusHandover
{
    private readonly Control _owner;
    private readonly Button[] _buttons;
    private NavigationMethod _method;
    private bool _isPending;

    private ButtonFocusHandover(Control owner, Button[] buttons)
    {
        _owner = owner;
        _buttons = buttons;
        foreach (var button in buttons)
        {
            // Remember how focus arrived, so the next button shows a focus outline only to keyboard users.
            button.GotFocus += (_, e) => _method = e.NavigationMethod;
            button.LostFocus += OnLostFocus;
            button.PropertyChanged += OnPropertyChanged;
        }
    }

    public static void Attach(Control owner, params Button[] buttons) => _ = new ButtonFocusHandover(owner, buttons);

    private void OnLostFocus(object? sender, EventArgs e)
        => _isPending = sender is Button button && !CanTakeFocus(button) && _owner.IsEffectivelyVisible;

    private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!_isPending || (e.Property != Visual.IsVisibleProperty && e.Property != InputElement.IsEffectivelyEnabledProperty))
            return;

        // The user has moved on, so taking focus back would interrupt them.
        if (TopLevel.GetTopLevel(_owner)?.FocusManager?.GetFocusedElement() is Control and not TopLevel)
        {
            _isPending = false;
            return;
        }

        if (Array.Find(_buttons, CanTakeFocus) is { } next)
        {
            _isPending = false;
            next.Focus(_method);
        }
    }

    private static bool CanTakeFocus(Button button) => button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true };
}
