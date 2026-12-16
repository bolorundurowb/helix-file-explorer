using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Services;

namespace HelixExplorer.Views;

public sealed partial class FilePreviewWindow : Window
{
    private readonly AvaloniaFilePreviewProvider _provider;
    private readonly string[] _paths;
    private readonly CancellationTokenScope _loads = new();
    private FilePreview? _preview;
    private int _index;
    private double _zoom = 1;

    public FilePreviewWindow() : this(null!, [], 0) { }

    internal FilePreviewWindow(AvaloniaFilePreviewProvider provider, string[] paths, int index)
    {
        _provider = provider;
        _paths = paths;
        _index = index;
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        if (_paths.Length > 0)
            Opened += (_, _) => RequestPreview();
        Closed += (_, _) =>
        {
            _loads.Dispose();
            ClearPreview();
        };
    }

    private void RequestPreview() => _provider.Run(LoadAsync());

    private async Task LoadAsync()
    {
        var token = _loads.Renew();
        ClearPreview();
        var path = _paths[_index];
        Title = Path.GetFileName(path);
        PreviewStatus.Text = "Loading preview…";
        var result = await _provider.LoadAsync(path, token);
        if (token.IsCancellationRequested)
        {
            result?.Dispose();
            return;
        }

        _preview = result;
        PreviewStatus.Text = result is null ? "Preview unavailable" : Title;
        PreviewText.Text = result?.Text;
        CopyText.IsEnabled = result?.Text is not null;
        PreviewImage.Source = result?.Image;
        ZoomIn.IsEnabled = ZoomOut.IsEnabled = result?.Image is not null;
        _zoom = 1;
        ApplyZoom();
    }

    private void ClearPreview()
    {
        PreviewImage.Source = null;
        PreviewText.Text = null;
        CopyText.IsEnabled = ZoomIn.IsEnabled = ZoomOut.IsEnabled = false;
        _preview?.Dispose();
        _preview = null;
    }

    private void Move(int offset)
    {
        var next = Math.Clamp(_index + offset, 0, _paths.Length - 1);
        if (next == _index)
            return;

        _index = next;
        RequestPreview();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;

        switch (e.Key)
        {
            case Key.Escape:
            case Key.Space:
                Close();
                break;
            case Key.Left:
            case Key.Up:
                Move(-1);
                break;
            case Key.Right:
            case Key.Down:
                Move(1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void ChangeZoom(double factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 0.1, 4);
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        if (_preview?.Image is not { } image)
            return;

        var width = Math.Min(image.Size.Width, Math.Max(1, ClientSize.Width - 48));
        PreviewImage.Width = width * _zoom;
    }

    private void OnNext(object? sender, RoutedEventArgs e) => Move(1);
    private void OnPrevious(object? sender, RoutedEventArgs e) => Move(-1);
    private void OnZoomOut(object? sender, RoutedEventArgs e) => ChangeZoom(0.8);
    private void OnZoomIn(object? sender, RoutedEventArgs e) => ChangeZoom(1.25);
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnCopyText(object? sender, RoutedEventArgs e)
    {
        if (_preview?.Text is { } text && Clipboard is { } clipboard)
            _provider.Run(clipboard.SetTextAsync(text));
    }
}
