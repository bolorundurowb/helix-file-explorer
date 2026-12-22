using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HelixExplorer.MacOS;

internal sealed class MacFileVisualProvider(IUiThreadDispatcher dispatcher) : IFileVisualProvider, IDisposable
{
    private readonly SemaphoreSlim _thumbnailSlots = new(2);

    public async ValueTask<FileVisualData?> GetAsync(FileVisualRequest request, CancellationToken cancellationToken = default)
    {
        var result = await Task.Run(() => MacNative.LStat(request.Path, out var stat) == 0
            ? (MacNative.Stat?)stat : null, cancellationToken).ConfigureAwait(false);
        if (result is not { } stat || stat.IsDataless)
            return null;
        if (request.PreferThumbnail)
        {
            if (request.IsDirectory)
                return stat.IsDirectory
                    ? await GetFolderThumbnailAsync(request, cancellationToken).ConfigureAwait(false)
                    : null;
            return stat.IsRegular
                ? await GetThumbnailAsync(request, cancellationToken).ConfigureAwait(false)
                : null;
        }

        return await dispatcher.InvokeAsync(() => MacObjectiveC.WithPool(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MacObjectiveC.SharedApplicationIfMainThread() == 0)
                return null;
            var workspace = MacObjectiveC.Send(MacObjectiveC.GetClass("NSWorkspace"), "sharedWorkspace");
            var image = MacObjectiveC.Send(workspace, "iconForFile:", MacObjectiveC.String(request.Path));
            var tiff = MacObjectiveC.Send(image, "TIFFRepresentation");
            if (tiff == 0) return null;
            var bitmap = MacObjectiveC.Send(MacObjectiveC.GetClass("NSBitmapImageRep"), "imageRepWithData:", tiff);
            var png = MacObjectiveC.ToPng(bitmap);
            if (png == 0) return null;
            var length = MacObjectiveC.Send(png, "length");
            if (length <= 0 || length > 16_000_000) return null;
            var bytes = new byte[(int)length];
            Marshal.Copy(MacObjectiveC.Send(png, "bytes"), bytes, 0, bytes.Length);
            return new FileVisualData(bytes);
        })).ConfigureAwait(false);
    }

    private async Task<FileVisualData?> GetFolderThumbnailAsync(FileVisualRequest request, CancellationToken ct)
    {
        // Keep directory sampling independent of its total size and avoid descending into children.
        try
        {
            var candidates = await Task.Run(() => Directory.EnumerateFileSystemEntries(request.Path).Take(24)
                .Where(FileVisualRules.SupportsThumbnail).Take(2).ToArray(), ct).ConfigureAwait(false);
            foreach (var path in candidates)
            {
                var thumbnail = await GetAsync(new FileVisualRequest(path, false, request.Size, true), ct).ConfigureAwait(false);
                if (thumbnail is not null)
                    return thumbnail;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return null;
    }

    private async Task<FileVisualData?> GetThumbnailAsync(FileVisualRequest request, CancellationToken ct)
    {
        await _thumbnailSlots.WaitAsync(ct).ConfigureAwait(false);
        var scratch = Path.Combine(AppPaths.TempRoot, $"preview-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(scratch);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            var start = new ProcessStartInfo("/usr/bin/qlmanage")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[] { "-t", "-s", Math.Clamp(request.Size, 32, 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
                         "-o", scratch, Path.GetFullPath(request.Path) })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                if (ct.IsCancellationRequested) throw;
                return null;
            }
            if (process.ExitCode != 0) return null;
            var png = Directory.EnumerateFiles(scratch, "*.png").FirstOrDefault();
            if (png is null || new FileInfo(png).Length > 16_000_000) return null;
            return new FileVisualData(await File.ReadAllBytesAsync(png, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _thumbnailSlots.Release();
        }
    }

    public void Dispose() => _thumbnailSlots.Dispose();
}
