using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

public sealed class AvaloniaUiHost(IWindowOwnerContext ownerContext, IPointerScreenPositionSource? pointerSource = null) : IUiHost
{
    public nint GetMainWindowHandle()
    {
        var window = GetOwnerWindow();
        if (window?.TryGetPlatformHandle() is { } handle)
            return handle.Handle;

        return 0;
    }

    public (int X, int Y) GetPointerScreenPosition()
    {
        // Native menus need the current screen-space cursor, even if the pointer has left the window.
        if (pointerSource?.TryGetPosition(out var pt) == true)
            return (pt.X, pt.Y);

        try
        {
            if (ownerContext.PointerScreenPosition is { } pointer)
                return (pointer.X, pointer.Y);

            if (GetOwnerWindow() is { } window)
            {
                var point = window.PointToScreen(new Point(0, 0));
                return (point.X, point.Y);
            }
        }
        catch
        {
        }

        return (0, 0);
    }

    public async Task SetClipboardTextAsync(string text)
    {
        var clipboard = GetOwnerWindow()?.Clipboard;
        if (clipboard is null)
            return;

        await clipboard.SetTextAsync(text).ConfigureAwait(true);
    }

    private Window? GetOwnerWindow()
        => ownerContext.OwnerWindow ?? GetFallbackMainWindow();

    private static Window? GetFallbackMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;

        return null;
    }
}
