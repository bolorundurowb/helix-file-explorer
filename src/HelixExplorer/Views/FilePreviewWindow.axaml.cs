using HelixExplorer.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Archives;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class FilePreviewWindow : Window
{
    private readonly AvaloniaFilePreviewProvider _provider;
    private readonly string[] _paths;
    private readonly Action<string>? _openFile;
    private readonly CancellationTokenScope _loads = new();
    private FilePreview? _preview;
    private int _index;
    private double _zoom = 1;

    public FilePreviewWindow() : this(null!, [], 0) { }

    internal FilePreviewWindow(AvaloniaFilePreviewProvider provider, string[] paths, int index, Action<string>? openFile = null)
    {
        _provider = provider;
        _paths = paths;
        _index = index;
        _openFile = openFile;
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
        FileName.Text = Path.GetFileName(path);
        Title = UiStrings.Format("QuickPreview", FileName.Text);
        FileDetail.Text = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        FilePosition.Text = $"{_index + 1} / {_paths.Length}";
        PreviousFile.IsEnabled = _index > 0;
        NextFile.IsEnabled = _index + 1 < _paths.Length;
        OpenFileButton.Content = ArchivePath.HasArchiveExtension(path) ? UiStrings.Get("OpenArchive") : UiStrings.Get("OpenFile");
        SetNotice(UiStrings.Get("LoadingPreview"), loading: true);
        var result = await _provider.LoadAsync(path, token);
        if (token.IsCancellationRequested)
        {
            result?.Dispose();
            return;
        }

        _preview = result;
        if (result is null)
        {
            SetNotice(UiStrings.Get("PreviewUnavailable"), loading: false);
            return;
        }

        if (result.UnavailableReason is { } unavailable)
        {
            SetNotice(unavailable, loading: false);
            return;
        }

        ShowPreview(result);
    }

    private void SetNotice(string message, bool loading)
    {
        PreviewNotice.IsVisible = true;
        PreviewStatus.Text = message;
        PreviewProgress.IsVisible = loading;
        OpenFileButton.IsVisible = !loading && _openFile is not null;
        LoadingGlyph.IsVisible = loading;
        UnavailableGlyph.IsVisible = !loading;
        FileGlyph.IsVisible = true;
        ImageGlyph.IsVisible = AudioGlyph.IsVisible = VideoGlyph.IsVisible = false;
    }

    private void ShowPreview(FilePreview result)
    {
        PreviewNotice.IsVisible = false;
        PreviewStatus.Text = FileName.Text;
        PreviewText.Text = result.Text;
        CopyText.IsVisible = result.Text is not null && result.Caption is null;

        if (result.Pdf is { } pdf)
        {
            PdfPreview.DataContext = pdf;
            PdfPreview.IsVisible = true;
            FileDetail.Text = UiStrings.Format("PDFPages", pdf.PageCount);
            return;
        }

        if (result.Media is { } media)
        {
            ShowMedia(media);
            return;
        }

        if (result.Archive is { } archive)
        {
            var path = _paths[_index];
            archive.SetOpenArchiveAction(_openFile is null ? null : () =>
            {
                _openFile(path);
                Close();
            });
            ArchivePreview.DataContext = archive;
            ArchivePreview.IsVisible = true;
            FileDetail.Text = UiStrings.Format("Archive", Path.GetExtension(_paths[_index]).TrimStart('.').ToUpperInvariant());
            FileGlyph.IsVisible = false;
            ArchiveGlyph.IsVisible = true;
            return;
        }

        if (result.Image is { } image)
        {
            ShowImage(result, image);
            return;
        }

        if (result.Document is { } document)
        {
            PreviewScroll.IsVisible = false;
            PreviewImage.Source = null;
            PreviewImage.IsVisible = ZoomTools.IsVisible = false;
            PreviewText.IsVisible = false;
            RichPreview.Document = document;
            RichPreview.IsVisible = true;
            FileDetail.Text = $"{document.LanguageLabel} · {document.EncodingName}";
            return;
        }

        RichPreview.IsVisible = false;
        RichPreview.Document = null;
        PreviewScroll.IsVisible = true;
        PreviewScroll.Offset = default;
        PreviewText.IsVisible = result.Text is not null;
        PreviewImage.Source = null;
        PreviewImage.IsVisible = ZoomTools.IsVisible = false;
    }

    private void ShowMedia(MediaPreviewViewModel media)
    {
        if (_openFile is not null)
            media.SetOpenFile(() => { _openFile(_paths[_index]); Close(); });
        MediaPreview.DataContext = media;
        MediaPreview.IsVisible = true;
        FileGlyph.IsVisible = false;
        AudioGlyph.IsVisible = !media.IsVideo;
        VideoGlyph.IsVisible = media.IsVideo;
        FileDetail.Text = $"{media.MediaLabel} · {media.DurationText}";
    }

    private void ShowImage(FilePreview result, Avalonia.Media.Imaging.Bitmap image)
    {
        RichPreview.IsVisible = false;
        RichPreview.Document = null;
        PreviewScroll.IsVisible = true;
        PreviewScroll.Offset = default;
        PreviewText.IsVisible = false;
        PreviewImage.Source = image;
        PreviewImage.IsVisible = ZoomTools.IsVisible = true;
        _zoom = 1;
        FileGlyph.IsVisible = false;
        ImageGlyph.IsVisible = true;
        FileDetail.Text = result.Caption ?? (!string.IsNullOrWhiteSpace(result.FontSummary)
            ? result.FontSummary
            : UiStrings.Format("Px", image.PixelSize.Width, image.PixelSize.Height));
        ApplyZoom();
    }

    private void ClearPreview()
    {
        MediaPreview.IsVisible = false;
        MediaPreview.DataContext = null;
        PreviewScroll.IsVisible = false;
        ArchivePreview.IsVisible = false;
        ArchiveGlyph.IsVisible = false;
        ArchivePreview.DataContext = null;
        PdfPreview.IsVisible = false;
        PdfPreview.DataContext = null;
        RichPreview.IsVisible = false;
        RichPreview.Document = null;
        PreviewImage.Source = null;
        PreviewText.Text = null;
        CopyText.IsVisible = ZoomTools.IsVisible = false;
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
        if (ShouldKeepPreviewInput(e))
            return;

        switch (e.Key)
        {
            case Key.Escape:
            case Key.Space:
                Close();
                break;
            case Key.PageUp when _preview?.Pdf is { } previous:
                if (previous.CanGoBack)
                    previous.PreviousPageCommand.Execute(null);
                break;
            case Key.PageDown when _preview?.Pdf is { } next:
                if (next.CanGoForward)
                    next.NextPageCommand.Execute(null);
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

    private bool ShouldKeepPreviewInput(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return true;

        if (e.Key != Key.Escape && ArchivePreview.IsVisible
            && FocusManager?.GetFocusedElement() is Visual archiveFocus
            && archiveFocus.GetVisualAncestors().Contains(ArchivePreview))
            return true;

        if (e.Source is TextBox && e.Key != Key.Escape)
            return true;

        if (e.Key != Key.Escape && FocusManager?.GetFocusedElement() is Control focused
            && (focused is Slider || focused.GetVisualAncestors().Any(ancestor => ancestor is Slider)))
            return true;

        if (e.Key == Key.Space && FocusManager?.GetFocusedElement() is Button)
            return true;

        return false;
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

        const double inset = 34;
        var fitWidth = Math.Max(1, PreviewStage.Bounds.Width - inset) / image.Size.Width;
        var fitHeight = Math.Max(1, PreviewStage.Bounds.Height - inset) / image.Size.Height;
        var scale = Math.Min(1, Math.Min(fitWidth, fitHeight));
        PreviewImage.Width = image.Size.Width * scale * _zoom;
        PreviewImage.Height = image.Size.Height * scale * _zoom;
        ZoomLevel.Content = _zoom == 1 ? UiStrings.Get("Fit") : $"{scale * _zoom:P0}";
        ZoomOut.IsEnabled = _zoom > 0.1;
        ZoomIn.IsEnabled = _zoom < 4;
    }

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnStageSizeChanged(object? sender, SizeChangedEventArgs e) => ApplyZoom();

    private void OnFit(object? sender, RoutedEventArgs e)
    {
        _zoom = 1;
        ApplyZoom();
    }

    private void OnNext(object? sender, RoutedEventArgs e) => Move(1);
    private void OnPrevious(object? sender, RoutedEventArgs e) => Move(-1);
    private void OnZoomOut(object? sender, RoutedEventArgs e) => ChangeZoom(0.8);
    private void OnZoomIn(object? sender, RoutedEventArgs e) => ChangeZoom(1.25);
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        _openFile?.Invoke(_paths[_index]);
        Close();
    }

    private void OnCopyText(object? sender, RoutedEventArgs e)
    {
        if (_preview?.Text is { } text && Clipboard is { } clipboard)
            _provider.Run(clipboard.SetTextAsync(text));
    }
}
