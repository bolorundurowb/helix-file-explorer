using HelixExplorer.Localization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed partial class PdfPreviewViewModel : ObservableObject, IDisposable
{
    private readonly byte[] _bytes;
    private readonly ILogger _logger;
    private readonly CancellationTokenScope _loads = new();
    private bool _disposed;

    internal PdfPreviewViewModel(byte[] bytes, PdfRenderedPage firstPage, ILogger logger)
    {
        _bytes = bytes;
        _logger = logger;
        PageCount = firstPage.PageCount;
        _image = Decode(firstPage);
    }

    public int PageCount { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoForward))]
    private int _pageIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoForward))]
    private bool _isRendering;

    [ObservableProperty]
    private Bitmap? _image;

    [ObservableProperty]
    private string? _pageError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    [NotifyPropertyChangedFor(nameof(CanZoomOut))]
    [NotifyPropertyChangedFor(nameof(CanZoomIn))]
    private double _zoom = 1;

    public string PageLabel => UiStrings.Format("Page", PageIndex + 1, PageCount);
    public bool CanGoBack => !IsRendering && PageIndex > 0;
    public bool CanGoForward => !IsRendering && PageIndex + 1 < PageCount;
    public string ZoomLabel => Zoom == 1 ? UiStrings.Get("Fit") : $"{Zoom:P0}";
    public bool CanZoomOut => Zoom > 0.5;
    public bool CanZoomIn => Zoom < 4;

    [RelayCommand]
    private Task PreviousPage() => LoadPageAsync(PageIndex - 1);

    [RelayCommand]
    private Task NextPage() => LoadPageAsync(PageIndex + 1);

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Max(0.5, Zoom / 1.25);

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Min(4, Zoom * 1.25);

    [RelayCommand]
    private void Fit() => Zoom = 1;

    private async Task LoadPageAsync(int index)
    {
        if (_disposed || IsRendering || index < 0 || index >= PageCount)
            return;

        var token = _loads.Renew();
        IsRendering = true;
        PageError = null;
        try
        {
            var rendered = await Task.Run(() => PdfPageRenderer.Render(_bytes, index, 1600, token), token);
            if (_disposed || token.IsCancellationRequested) return;

            var previous = Image;
            Image = Decode(rendered);
            PageIndex = index;
            previous?.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "PDF page could not be previewed");
            if (!_disposed)
            {
                var previous = Image;
                Image = null;
                PageIndex = index;
                previous?.Dispose();
                PageError = UiStrings.Get("ThisPageCouldNotBeRenderedTryAnother");
            }
        }
        finally
        {
            if (!_disposed) IsRendering = false;
        }
    }

    private static Bitmap Decode(PdfRenderedPage rendered)
    {
        using var stream = new MemoryStream(rendered.Png, writable: false);
        return new Bitmap(stream);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loads.Dispose();
        var image = Image;
        Image = null;
        image?.Dispose();
    }
}
