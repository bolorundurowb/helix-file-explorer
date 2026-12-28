using Avalonia.Input;
using Avalonia.Markup.Xaml;
using HelixExplorer.Localization;

namespace HelixExplorer.Input;

public static class PlatformGestures
{
    public static KeyModifiers PrimaryModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    // Ctrl+Tab remains a tab-switching chord on macOS; Command+Tab belongs to the OS.
    public static string Default(string gesture)
    {
        if (!OperatingSystem.IsMacOS())
            return gesture;
        return gesture switch
        {
            "Ctrl+Tab" or "Ctrl+Shift+Tab" => gesture,
            "Delete" => "Meta+Back",
            "Shift+Delete" => "Meta+Alt+Back",
            "Alt+Enter" => "Meta+I",
            _ when gesture.StartsWith("Ctrl+", StringComparison.Ordinal) => "Meta+" + gesture[5..],
            _ => gesture
        };
    }

    public static string Display(string text)
    {
        return OperatingSystem.IsMacOS()
            ? text.Replace("Meta+", "Cmd+", StringComparison.Ordinal)
            : text;
    }

    public static string DefaultText(string text)
    {
        if (!OperatingSystem.IsMacOS())
            return text;
        if (text is "Ctrl+Tab" or "Ctrl+Shift+Tab")
            return text;
        return text.Replace("Ctrl+", "Cmd+", StringComparison.Ordinal);
    }
}

public sealed class PlatformGestureExtension(string gesture) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider)
        => KeyGesture.Parse(PlatformGestures.Default(gesture));
}

public sealed class PlatformShortcutTextExtension : MarkupExtension
{
    public PlatformShortcutTextExtension()
    {
    }

    public PlatformShortcutTextExtension(string text) => Text = text;

    public string? Text { get; set; }

    public string? Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var text = Key is { Length: > 0 } key ? UiStrings.Get(key) : Text ?? string.Empty;
        return PlatformGestures.DefaultText(text);
    }
}
