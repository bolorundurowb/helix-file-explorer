using Avalonia;

namespace HelixExplorer.Controls;

/// <summary>
/// Associates a menu item or control with a <see cref="ViewModels.CommandRegistry"/> command ID
/// so shortcut hints can be resolved from one shared source.
/// </summary>
public static class CommandShortcut
{
    public static readonly AttachedProperty<string?> CommandIdProperty =
        AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>("CommandId", typeof(CommandShortcut));

    public static string? GetCommandId(AvaloniaObject element) => element.GetValue(CommandIdProperty);

    public static void SetCommandId(AvaloniaObject element, string? value) => element.SetValue(CommandIdProperty, value);
}
