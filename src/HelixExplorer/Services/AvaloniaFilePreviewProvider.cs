using Avalonia.Media.Imaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.ViewModels;
using HelixExplorer.Core.Preview;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace HelixExplorer.Services;

public sealed class AvaloniaFilePreviewProvider(IFilePreviewSource source, ILogger<AvaloniaFilePreviewProvider> logger,
    IMediaPreviewProvider mediaProvider, FileVisualService visuals, IUiThreadDispatcher dispatcher)
{
    private const int MaxFontBytes = 8 * 1024 * 1024;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".gif", ".jpeg", ".jpg", ".png", ".webp"
    };

    internal void Run(Task task) => HelixExplorer.Core.Infrastructure.FireAndForgetSafe.Run(task, logger);

    internal Task<FilePreview?> LoadAsync(string path, CancellationToken cancellationToken, bool isDirectory = false)
        => Task.Run(async () =>
        {
            try
            {
                if (isDirectory || MediaPreviewRules.IsRaw(path))
                {
                    var thumbnail = await visuals.GetBitmapAsync(path, isDirectory, FileVisualRules.MediaThumbnailSize,
                        preferThumbnail: true, cancellationToken).ConfigureAwait(false);
                    return thumbnail is null ? null : new FilePreview(null, thumbnail, OwnsImage: false);
                }

                if (MediaPreviewRules.IsAudio(path) || MediaPreviewRules.IsVideo(path))
                    return await LoadMediaAsync(path, cancellationToken).ConfigureAwait(false);

                var extension = Path.GetExtension(path);
                if (ImageExtensions.Contains(extension))
                    return await LoadImageAsync(path, cancellationToken).ConfigureAwait(false);

                if (StructuredPreviewParser.IsFontExtension(extension))
                    return await LoadFontAsync(path, cancellationToken).ConfigureAwait(false);

                return await LoadDocumentAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Preview could not be loaded");
                return null;
            }
        }, cancellationToken);

    private async Task<FilePreview?> LoadImageAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await source.ReadAsync(path, 16 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
            return null;

        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width > 8192 || codec.Info.Height > 8192
            || (long)codec.Info.Width * codec.Info.Height > 16_000_000)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        using var imageStream = new MemoryStream(bytes, writable: false);
        return new FilePreview(null, new Bitmap(imageStream), codec.Info.Width, codec.Info.Height,
            codec.EncodedFormat.ToString().ToUpperInvariant());
    }

    private async Task<FilePreview?> LoadFontAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await source.ReadAsync(path, MaxFontBytes, cancellationToken).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        return RenderFontSample(bytes);
    }

    private async Task<FilePreview?> LoadDocumentAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await source.ReadAsync(path, StructuredPreviewParser.MaxTextBytes, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var document = StructuredPreviewParser.Parse(path, bytes);
        return new FilePreview(document.RawText, null, Document: document);
    }

    private async Task<FilePreview> LoadMediaAsync(string path, CancellationToken cancellationToken)
    {
        IMediaPreviewSession? session = null;
        try
        {
            var video = MediaPreviewRules.IsVideo(path);
            // Opening a player never starts playback, and a missing codec can still have a poster.
            try
            {
                session = await mediaProvider.OpenAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Media session could not be opened");
            }
            var poster = video
                ? await visuals.GetBitmapAsync(path, false, FileVisualRules.MediaThumbnailSize, true, cancellationToken).ConfigureAwait(false)
                : null;

            cancellationToken.ThrowIfCancellationRequested();
            var media = new MediaPreviewViewModel(session, poster, video, dispatcher, logger);
            session = null;
            return new FilePreview(null, null, Media: media);
        }
        finally
        {
            session?.Dispose();
        }
    }

    private static FilePreview? RenderFontSample(byte[] fontBytes)
    {
        using var data = SKData.CreateCopy(fontBytes);
        using var typeface = SKTypeface.FromData(data);
        if (typeface is null)
            return null;

        const int width = 560;
        const int height = 220;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0xF8, 0xFA, 0xFC));

        using var headingPaint = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A), IsAntialias = true };
        using var subtlePaint = new SKPaint { Color = new SKColor(0x47, 0x55, 0x69), IsAntialias = true };

        var family = string.IsNullOrWhiteSpace(typeface.FamilyName) ? "Font specimen" : typeface.FamilyName;
        using var titleFont = new SKFont(typeface, 28);
        using var bodyFont = new SKFont(typeface, 17);
        using var smallFont = new SKFont(typeface, 13);

        canvas.DrawText(family, 20, 44, SKTextAlign.Left, titleFont, headingPaint);
        canvas.DrawText("The quick brown fox jumps over the lazy dog.", 20, 92, SKTextAlign.Left, bodyFont, headingPaint);
        canvas.DrawText("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 20, 136, SKTextAlign.Left, bodyFont, subtlePaint);
        canvas.DrawText("abcdefghijklmnopqrstuvwxyz  0123456789", 20, 168, SKTextAlign.Left, smallFont, subtlePaint);
        canvas.DrawText("! @ # $ % & * ( ) - _ = + [ ] { } ; : , . / ?", 20, 198, SKTextAlign.Left, smallFont, subtlePaint);

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        using var bitmapStream = new MemoryStream(encoded.ToArray(), writable: false);

        var summary = $"{family} · {typeface.FontStyle.Weight} · {typeface.GlyphCount:N0} glyphs";
        var doc = new StructuredPreviewDocument(
            PreviewContentKind.Font,
            "Font",
            "TrueType/OpenType",
            summary,
            []);

        return new FilePreview(
            summary,
            new Bitmap(bitmapStream),
            FontSummary: summary,
            Document: doc);
    }
}

internal sealed record FilePreview(
    string? Text,
    Bitmap? Image,
    int? ImageWidth = null,
    int? ImageHeight = null,
    string? ImageFormat = null,
    string? FontSummary = null,
    StructuredPreviewDocument? Document = null,
    MediaPreviewViewModel? Media = null,
    bool OwnsImage = true) : IDisposable
{
    public void Dispose()
    {
        Media?.Dispose();
        if (OwnsImage)
            Image?.Dispose();
    }
}
