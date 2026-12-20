using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace HelixExplorer.Services;

public interface IWindowOwnerContext
{
    Window? OwnerWindow { get; }
    PixelPoint? PointerScreenPosition { get; }

    void SetOwner(Window window);
}

public sealed class WindowOwnerContext : IWindowOwnerContext, IDisposable
{
    public Window? OwnerWindow { get; private set; }
    private Point? _pointerPosition;

    public PixelPoint? PointerScreenPosition =>
        OwnerWindow is { } window && _pointerPosition is { } point
            ? window.PointToScreen(point) : null;

    public void SetOwner(Window window)
    {
        Dispose();
        OwnerWindow = window;
        window.AddHandler(InputElement.PointerMovedEvent, OnPointer, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerPressedEvent, OnPointer, RoutingStrategies.Tunnel);
    }

    private void OnPointer(object? sender, PointerEventArgs e)
    {
        if (OwnerWindow is { } window)
            _pointerPosition = e.GetPosition(window);
    }

    public void Dispose()
    {
        if (OwnerWindow is { } window)
        {
            window.RemoveHandler(InputElement.PointerMovedEvent, OnPointer);
            window.RemoveHandler(InputElement.PointerPressedEvent, OnPointer);
        }

        OwnerWindow = null;
        _pointerPosition = null;
    }
}
