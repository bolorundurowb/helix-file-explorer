using HelixExplorer.Localization;
using Avalonia.Media.Imaging;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Preview;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace HelixExplorer.Services;

public sealed class AvaloniaFilePreviewProvider(IFilePreviewSource source, ILogger<AvaloniaFilePreviewProvider> logger,
    IMediaPreviewProvider? mediaProvider = null, FileVisualService? visuals = null, IUiThreadDispatcher? dispatcher = null, IArchiveProvider? archives = null)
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
                if (visuals is not null && (isDirectory || MediaPreviewRules.IsRaw(path)))
                {
                    var thumbnail = await visuals.GetBitmapAsync(path, isDirectory, FileVisualRules.MediaThumbnailSize,
                        preferThumbnail: true, cancellationToken).ConfigureAwait(false);
                    return thumbnail is null ? null : new FilePreview(null, thumbnail, OwnsImage: false);
                }

                if (mediaProvider is not null && visuals is not null && dispatcher is not null && (MediaPreviewRules.IsAudio(path) || MediaPreviewRules.IsVideo(path)))
                    return await LoadMediaAsync(path, cancellationToken).ConfigureAwait(false);

                return await LoadOtherPreviewAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Preview could not be loaded");
                return null;
            }
        }, cancellationToken);

    private async Task<FilePreview> LoadArchiveAsync(string path, CancellationToken cancellationToken)
    {
        var archiveBytes = await source.ReadAsync(path, ArchivePreviewListing.MaximumArchiveBytes, cancellationToken).ConfigureAwait(false);
        if (archiveBytes is null)
            return new FilePreview(null, null, UnavailableReason: UiStrings.Get("ArchivePreviewIsUnavailableOrExceedsTheSafe"));

        var listing = archives!.InspectPreview(archiveBytes, path, cancellationToken);
        if (listing.Notice is not null)
            return new FilePreview(null, null, UnavailableReason: listing.Notice);

        return new FilePreview(null, null, Archive: new ArchivePreviewViewModel(this, dispatcher!, listing, archiveBytes, path));
    }

    internal Task<(FilePreview? Content, string? Notice)> LoadArchiveMemberAsync(
        byte[] archiveBytes, string archivePath, ArchivePreviewNode member, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            try
            {
                var image = ImageExtensions.Contains(Path.GetExtension(member.Name));
                if (ArchivePath.HasArchiveExtension(member.Name))
                    return ((FilePreview?)null, UiStrings.Get("NestedArchivesNeedToBeOpenedSeparately"));

                var limit = image ? 2 * 1024 * 1024 : StructuredPreviewParser.MaxTextBytes;
                var result = archives!.ReadPreviewMember(archiveBytes, archivePath, member.EntryIndex, limit, cancellationToken);
                if (result.Bytes is not { } bytes)
                    return ((FilePreview?)null, result.Notice);

                cancellationToken.ThrowIfCancellationRequested();
                if (image)
                    return (RenderImage(bytes, cancellationToken), UiStrings.Get("ThisImageCannotBeDecoded"));

                var document = StructuredPreviewParser.Parse(member.Name, bytes);
                return (new FilePreview(document.RawText, null, Document: document), (string?)null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                logger.LogDebug(ex, "Archive member preview failed");
                return ((FilePreview?)null, UiStrings.Get("ThisMemberCannotBePreviewedOpenTheArchive"));
            }
        }, cancellationToken);

    private async Task<FilePreview?> LoadOtherPreviewAsync(string path, CancellationToken cancellationToken)
    {
        if (archives is not null && dispatcher is not null && ArchivePath.HasArchiveExtension(path))
            return await LoadArchiveAsync(path, cancellationToken).ConfigureAwait(false);

        var extension = Path.GetExtension(path);
        if (IsDocumentExtension(extension))
            return await LoadDocumentAsync(path, extension, cancellationToken).ConfigureAwait(false);

        if (ImageExtensions.Contains(extension))
            return await LoadImageAsync(path, cancellationToken).ConfigureAwait(false);

        if (StructuredPreviewParser.IsFontExtension(extension))
            return await LoadFontAsync(path, cancellationToken).ConfigureAwait(false);

        return await LoadDocumentAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FilePreview?> LoadImageAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await source.ReadAsync(path, 16 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
        return bytes is null ? null : RenderImage(bytes, cancellationToken);
    }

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
                session = await mediaProvider!.OpenAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Media session could not be opened");
            }
            var poster = video
                ? await visuals!.GetBitmapAsync(path, false, FileVisualRules.MediaThumbnailSize, true, cancellationToken).ConfigureAwait(false)
                : null;

            cancellationToken.ThrowIfCancellationRequested();
            var media = new MediaPreviewViewModel(session, poster, video, dispatcher!, logger);
            session = null;
            return new FilePreview(null, null, Media: media);
        }
        finally
        {
            session?.Dispose();
        }
    }

    private static bool IsDocumentExtension(string extension)
        => extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
           || DocumentPackageReader.IsPackageExtension(extension)
           || DocumentPackageReader.IsLegacyExtension(extension);

    private async Task<FilePreview> LoadDocumentAsync(string path, string extension, CancellationToken token)
    {
        if (DocumentPackageReader.IsLegacyExtension(extension))
            return new FilePreview(null, null, UnavailableReason: UiStrings.Get("OpenThisOlderOfficeDocumentInItsUsual"));

        try
        {
            var bytes = await source.ReadAsync(path, DocumentPackageReader.MaxPackageBytes + 1, token).ConfigureAwait(false);
            if (bytes is null || bytes.Length > DocumentPackageReader.MaxPackageBytes)
                return new FilePreview(null, null, UnavailableReason: UiStrings.Get("ThisDocumentIsUnavailableLocallyOrTooLarge"));

            if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var firstPage = PdfPageRenderer.Render(bytes, 0, 1600, token);
                return new FilePreview(null, null, Pdf: new PdfPreviewViewModel(bytes, firstPage, logger));
            }

            return BuildPackagePreview(DocumentPackageReader.Read(extension, bytes, token));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Document preview could not be loaded");
            return new FilePreview(null, null, UnavailableReason: UiStrings.Get("ThisDocumentIsProtectedDamagedOrExceedsPreview"));
        }
    }

    private static FilePreview BuildPackagePreview(DocumentPackagePreview package)
    {
        if (package.Cover is { } cover && DecodeCover(cover) is { } image)
        {
            var caption = string.IsNullOrWhiteSpace(package.Text)
                ? package.Label
                : $"{package.Label} · {package.Text.Split('\n')[0]}";
            return new FilePreview(package.Text, image, Caption: caption);
        }

        if (string.IsNullOrWhiteSpace(package.Text))
            return new FilePreview(null, null, UnavailableReason: UiStrings.Get("TheDocumentHasNoSupportedPreviewContent"));

        var document = new StructuredPreviewDocument(
            PreviewContentKind.DocumentText,
            package.Label,
            UiStrings.Get("ExtractedText"),
            package.Text,
            [],
            FallbackNotice: package.IsTruncated ? UiStrings.Get("ShowingTheFirstPartOfThisDocument") : null,
            IsTruncated: package.IsTruncated);
        return new FilePreview(document.RawText, null, Document: document);
    }

    internal Task<byte[]?> LoadDocumentThumbnailAsync(string path, int size, CancellationToken cancellationToken)
        => LoadDocumentThumbnailAsync(source, logger, path, size, cancellationToken);

    internal static Task<byte[]?> LoadDocumentThumbnailAsync(IFilePreviewSource source, ILogger logger,
        string path, int size, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            try
            {
                var extension = Path.GetExtension(path);
                var bytes = await source.ReadAsync(path, DocumentPackageReader.MaxPackageBytes + 1, cancellationToken).ConfigureAwait(false);
                if (bytes is null || bytes.Length > DocumentPackageReader.MaxPackageBytes) return null;
                if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    return PdfPageRenderer.Render(bytes, 0, Math.Clamp(size, 32, 512), cancellationToken).Png;
                if (extension.Equals(".epub", StringComparison.OrdinalIgnoreCase)
                    && DocumentPackageReader.Read(extension, bytes, cancellationToken).Cover is { } cover)
                {
                    using var stream = new MemoryStream(cover, writable: false);
                    using var codec = SKCodec.Create(stream);
                    if (!IsSafeImage(codec)) return null;
                    using var original = SKBitmap.Decode(codec!);
                    if (original is null) return null;
                    var scale = Math.Min(1, (double)Math.Clamp(size, 32, 512) / Math.Max(original.Width, original.Height));
                    using var resized = original.Resize(new SKImageInfo(Math.Max(1, (int)(original.Width * scale)),
                        Math.Max(1, (int)(original.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear));
                    using var encoded = resized?.Encode(SKEncodedImageFormat.Png, 100);
                    return encoded?.ToArray();
                }
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Document thumbnail could not be loaded");
                return null;
            }
        }, cancellationToken);

    private static bool IsSafeImage(SKCodec? codec)
        => codec is not null && codec.Info.Width is > 0 and <= 8192 && codec.Info.Height is > 0 and <= 8192
           && (long)codec.Info.Width * codec.Info.Height <= 16_000_000;

    private static Bitmap? DecodeCover(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (!IsSafeImage(codec)) return null;
        using var imageStream = new MemoryStream(bytes, writable: false);
        return new Bitmap(imageStream);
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

        var family = string.IsNullOrWhiteSpace(typeface.FamilyName) ? UiStrings.Get("FontSpecimen") : typeface.FamilyName;
        using var titleFont = new SKFont(typeface, 28);
        using var bodyFont = new SKFont(typeface, 17);
        using var smallFont = new SKFont(typeface, 13);

        canvas.DrawText(family, 20, 44, SKTextAlign.Left, titleFont, headingPaint);
        canvas.DrawText(UiStrings.Get("TheQuickBrownFoxJumpsOverTheLazy"), 20, 92, SKTextAlign.Left, bodyFont, headingPaint);
        canvas.DrawText("ABCDEFGHIJKLMNOPQRSTUVWXYZ", 20, 136, SKTextAlign.Left, bodyFont, subtlePaint);
        canvas.DrawText("abcdefghijklmnopqrstuvwxyz  0123456789", 20, 168, SKTextAlign.Left, smallFont, subtlePaint);
        canvas.DrawText("! @ # $ % & * ( ) - _ = + [ ] { } ; : , . / ?", 20, 198, SKTextAlign.Left, smallFont, subtlePaint);

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        using var bitmapStream = new MemoryStream(encoded.ToArray(), writable: false);

        var summary = UiStrings.Format("Glyphs", family, typeface.FontStyle.Weight, typeface.GlyphCount);
        var doc = new StructuredPreviewDocument(
            PreviewContentKind.Font,
            UiStrings.Get("Font"),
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
    bool OwnsImage = true,
    PdfPreviewViewModel? Pdf = null,
    string? UnavailableReason = null,
    string? Caption = null,
    ArchivePreviewViewModel? Archive = null) : IDisposable
{
    public void Dispose()
    {
        Archive?.Dispose();
        Media?.Dispose();
        Pdf?.Dispose();
        if (OwnsImage)
            Image?.Dispose();
    }
}
