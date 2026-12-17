using System.Text;
using Avalonia.Media.Imaging;
using HelixExplorer.Core.FileSystem;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace HelixExplorer.Services;

public sealed class AvaloniaFilePreviewProvider(IFilePreviewSource source, ILogger<AvaloniaFilePreviewProvider> logger)
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".gif", ".jpeg", ".jpg", ".png", ".webp"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csv", ".ini", ".json", ".log", ".md", ".txt", ".xml", ".yaml", ".yml"
    };

    internal void Run(Task task) => HelixExplorer.Core.Infrastructure.FireAndForgetSafe.Run(task, logger);

    internal Task<FilePreview?> LoadAsync(string path, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            try
            {
                var extension = Path.GetExtension(path);
                if (ImageExtensions.Contains(extension))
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
                    return new FilePreview(
                        null,
                        new Bitmap(imageStream),
                        codec.Info.Width,
                        codec.Info.Height,
                        codec.EncodedFormat.ToString().ToUpperInvariant());
                }

                if (!TextExtensions.Contains(extension))
                    return null;

                var textBytes = await source.ReadAsync(path, 64 * 1024, cancellationToken).ConfigureAwait(false);
                if (textBytes is null)
                    return null;

                using var textStream = new MemoryStream(textBytes, writable: false);
                using var reader = new StreamReader(textStream, new UTF8Encoding(false, true));
                var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                return text.Contains('\0') ? null : new FilePreview(text, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Preview could not be loaded");
                return null;
            }
        }, cancellationToken);
}

internal sealed record FilePreview(
    string? Text,
    Bitmap? Image,
    int? ImageWidth = null,
    int? ImageHeight = null,
    string? ImageFormat = null) : IDisposable
{
    public void Dispose() => Image?.Dispose();
}
