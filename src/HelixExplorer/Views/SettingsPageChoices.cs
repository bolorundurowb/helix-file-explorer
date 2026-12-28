using HelixExplorer.Localization;
using HelixExplorer.Input;
using Avalonia.Input;
using HelixExplorer.Core.Theming;

namespace HelixExplorer.Views;

public static class AccentSwatchSelection
{
    public static bool Matches(object? accentValue, string? swatchKey)
    {
        var isDefaultSwatch = string.IsNullOrEmpty(swatchKey)
                              || string.Equals(swatchKey, "default", StringComparison.Ordinal);

        if (accentValue is not uint argb)
            return isDefaultSwatch && accentValue is null;

        if (isDefaultSwatch)
            return false;

        try
        {
            return argb == AccentColorDefaults.FromHex(swatchKey!);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}

/// <summary>
/// Writes Avalonia <see cref="KeyGesture"/> invariant syntax, the same string the terminal binding parses.
/// </summary>
public static class TerminalGestureSyntax
{
    public static bool TryFormat(Key key, KeyModifiers modifiers, out string gesture)
    {
        gesture = string.Empty;
        if (!IsChordKey(key))
            return false;

        gesture = new KeyGesture(key, modifiers).ToString();
        return true;
    }

    private static bool IsChordKey(Key key) => key is not (
        Key.None
        or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt
        or Key.LWin or Key.RWin
        or Key.DeadCharProcessed
        or Key.ImeProcessed
        or Key.System);
}

/// <summary>
/// The terminal command's own default is not a conflict. Every other built-in shortcut is,
/// including pane handlers that are not window <see cref="KeyBinding"/>s (Enter, Back, F5, Escape).
/// </summary>
public static class BuiltInGestureConflict
{
    private static readonly (string Gesture, string Command)[] Bindings =
    [
        ("Ctrl+Shift+P", UiStrings.Get("CommandPalette")),
        ("Ctrl+Shift+T", UiStrings.Get("ReopenClosedTab")),
        ("Ctrl+N", UiStrings.Get("NewWindow")),
        ("Ctrl+Shift+W", UiStrings.Get("CloseWindow")),
        ("Ctrl+T", UiStrings.Get("NewTab")),
        ("Ctrl+W", UiStrings.Get("CloseTab")),
        ("Alt+Left", UiStrings.Get("GoBack")),
        ("Alt+Right", UiStrings.Get("GoForward")),
        ("Alt+D", UiStrings.Get("EditPath")),
        ("Ctrl+L", UiStrings.Get("EditPath")),
        ("F4", UiStrings.Get("EditPath")),
        ("Alt+Enter", UiStrings.Get("Properties")),
        ("F6", UiStrings.Get("CycleFocus")),
        ("Ctrl+D", UiStrings.Get("DualPane")),
        ("Ctrl+F", UiStrings.Get("Filter")),
        ("Ctrl+Shift+F", UiStrings.Get("Search")),
        ("Ctrl+Z", UiStrings.Get("Undo")),
        ("Ctrl+Y", UiStrings.Get("Redo")),
        ("Ctrl+Shift+Z", UiStrings.Get("Redo")),
        ("Ctrl+X", UiStrings.Get("Cut")),
        ("Ctrl+C", UiStrings.Get("Copy")),
        ("Ctrl+V", UiStrings.Get("Paste")),
        ("Delete", UiStrings.Get("Delete")),
        ("Shift+Delete", UiStrings.Get("DeletePermanently")),
        ("Ctrl+Tab", UiStrings.Get("NextTab")),
        ("Ctrl+Shift+Tab", UiStrings.Get("PreviousTab")),
        ("F2", UiStrings.Get("Rename")),
        ("Alt+Up", UiStrings.Get("GoUp")),
        ("Ctrl+Shift+N", UiStrings.Get("NewFolder")),
        ("Ctrl+Shift+C", UiStrings.Get("CopyPath")),
        ("Ctrl+A", UiStrings.Get("SelectAll")),
        ("Ctrl+Shift+A", UiStrings.Get("InvertSelection")),
        ("Alt+F5", UiStrings.Get("CopyToTheOtherPane")),
        ("Alt+F6", UiStrings.Get("MoveToTheOtherPane")),
        ("Ctrl+Shift+J", UiStrings.Get("StatusCentre")),
        ("Enter", UiStrings.Get("OpenTheSelectedItem")),
        ("Back", UiStrings.Get("GoUp")),
        ("F5", UiStrings.Get("Refresh")),
        ("Escape", UiStrings.Get("ClearSelection")),
    ];

    public static string? Describe(string? gesture)
    {
        if (!TryParse(gesture, out var parsed) || parsed.Key == Key.None)
            return null;

        foreach (var (candidate, command) in Bindings)
        {
            if (TryParse(PlatformGestures.Default(candidate), out var other) && parsed == other)
                return UiStrings.Format("AlreadyUsedBy", command);
        }

        return null;
    }

    private static bool TryParse(string? gesture, out KeyGesture parsed)
    {
        parsed = null!;
        if (string.IsNullOrWhiteSpace(gesture))
            return false;

        try
        {
            parsed = KeyGesture.Parse(gesture);
            return true;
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
}
