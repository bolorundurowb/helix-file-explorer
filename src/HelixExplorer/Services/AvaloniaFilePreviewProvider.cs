using Avalonia.Media.Imaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Archives;
using HelixExplorer.ViewModels;
using HelixExplorer.Core.Preview;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace HelixExplorer.Services;

public sealed class AvaloniaFilePreviewProvider(
    IFilePreviewSource source,
    IArchiveProvider archives,
    IUiThreadDispatcher dispatcher,
    ILogger<AvaloniaFilePreviewProvider> logger)
{
    private const int MaxFontBytes = 8 * 1024 * 1024;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".gif", ".jpeg", ".jpg", ".png", ".webp"
    };

    internal void Run(Task task) => HelixExplorer.Core.Infrastructure.FireAndForgetSafe.Run(task, logger);

    internal Task<FilePreview?> LoadAsync(string path, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            try
            {
                var extension = Path.GetExtension(path);
                if (ArchivePath.HasArchiveExtension(path))
                {
                    var archiveBytes = await source.ReadAsync(path, ArchivePreviewListing.MaximumArchiveBytes, cancellationToken).ConfigureAwait(false);
                    if (archiveBytes is null)
                        return new FilePreview(null, null, UnavailableReason: "Archive preview is unavailable or exceeds the safe preview size. Open the archive to inspect it.");

                    var listing = archives.InspectPreview(archiveBytes, path, cancellationToken);
                    if (listing.Notice is not null)
                        return new FilePreview(null, null, UnavailableReason: listing.Notice);

                    return new FilePreview(null, null, Archive: new ArchivePreviewViewModel(this, dispatcher, listing, archiveBytes, path));
                }

                if (ImageExtensions.Contains(extension))
                {
                    var bytes = await source.ReadAsync(path, 16 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
                    return bytes is null ? null : RenderImage(bytes, cancellationToken);
                }

                if (StructuredPreviewParser.IsFontExtension(extension))
                {
                    var fontBytes = await source.ReadAsync(path, MaxFontBytes, cancellationToken).ConfigureAwait(false);
                    if (fontBytes is null || fontBytes.Length == 0)
                        return null;

                    cancellationToken.ThrowIfCancellationRequested();
                    return RenderFontSample(fontBytes);
                }

                var rawBytes = await source.ReadAsync(path, StructuredPreviewParser.MaxTextBytes, cancellationToken).ConfigureAwait(false);
                if (rawBytes is null)
                    return null;

                cancellationToken.ThrowIfCancellationRequested();
                var document = StructuredPreviewParser.Parse(path, rawBytes);
                return new FilePreview(document.RawText, null, Document: document);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Preview could not be loaded");
                return null;
            }
        }, cancellationToken);

    internal Task<(FilePreview? Content, string? Notice)> LoadArchiveMemberAsync(
        byte[] archiveBytes, string archivePath, ArchivePreviewNode member, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            try
            {
                var image = ImageExtensions.Contains(Path.GetExtension(member.Name));
                if (ArchivePath.HasArchiveExtension(member.Name))
                    return ((FilePreview?)null, "Nested archives need to be opened separately.");

                var limit = image ? 2 * 1024 * 1024 : StructuredPreviewParser.MaxTextBytes;
                var result = archives.ReadPreviewMember(archiveBytes, archivePath, member.EntryIndex, limit, cancellationToken);
                if (result.Bytes is not { } bytes)
                    return ((FilePreview?)null, result.Notice);

                cancellationToken.ThrowIfCancellationRequested();
                if (image)
                    return (RenderImage(bytes, cancellationToken), "This image cannot be decoded.");

                var document = StructuredPreviewParser.Parse(member.Name, bytes);
                return (new FilePreview(document.RawText, null, Document: document), (string?)null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                logger.LogDebug(ex, "Archive member preview failed");
                return ((FilePreview?)null, "This member cannot be previewed. Open the archive to inspect it.");
            }
        }, cancellationToken);

    private static FilePreview? RenderImage(byte[] bytes, CancellationToken cancellationToken)
    {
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
    ArchivePreviewViewModel? Archive = null,
    string? UnavailableReason = null) : IDisposable
{
    public void Dispose()
    {
        Image?.Dispose();
        Archive?.Dispose();
    }
}
