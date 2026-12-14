using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Services;

/// <summary>
/// Only the exact transfer published by Helix can request a move. External lists always copy.
/// </summary>
public sealed class AvaloniaOsFileClipboard : IOsFileClipboard
{
    private WeakReference<DataTransfer>? _publishedFiles;
    private ClipboardOperation _lastPublishedOperation;

    public async Task SetFilesAsync(IReadOnlyList<string> paths, ClipboardOperation operation, CancellationToken ct = default)
    {
        var topLevel = GetTopLevel();
        var clipboard = topLevel?.Clipboard;
        var storage = topLevel?.StorageProvider;
        if (clipboard is null || storage is null || paths.Count == 0)
            return;

        var transfer = new DataTransfer();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var item = await TryCreateStorageItemAsync(storage, path).ConfigureAwait(true);
            if (item is not null)
                transfer.Add(DataTransferItem.CreateFile(item));
        }

        await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
        _publishedFiles = new(transfer);
        _lastPublishedOperation = operation;
    }

    public async Task<ClipboardContent?> ReadAsync(bool formatsOnly, CancellationToken ct = default)
    {
        var clipboard = GetTopLevel()?.Clipboard;
        if (clipboard is null)
            return null;

        using var data = await clipboard.TryGetDataAsync().ConfigureAwait(true);
        if (data is null)
            return null;

        if (!data.Contains(DataFormat.File))
        {
            if (data.Contains(DataFormat.Bitmap))
            {
                if (formatsOnly)
                    return new ClipboardContent.Png([]);
                using var bitmap = await data.TryGetBitmapAsync() ?? throw new InvalidDataException();
                return await Task.Run(() =>
                {
                    using var stream = new MemoryStream();
                    bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    return new ClipboardContent.Png(stream.ToArray());
                }, ct);
            }

            if (data.Contains(DataFormat.Text))
                return new ClipboardContent.Text(formatsOnly ? "" : await data.TryGetTextAsync() ?? throw new InvalidDataException());

            return null;
        }

        return await ReadFilesAsync(data, clipboard, ct);
    }

    private async Task<ClipboardContent.Files> ReadFilesAsync(IAsyncDataTransfer data,
        Avalonia.Input.Platform.IClipboard clipboard, CancellationToken ct)
    {
        var files = await data.TryGetFilesAsync().ConfigureAwait(true);
        if (files is null || files.Length == 0)
            throw new InvalidDataException();

        var paths = new List<string>(files.Length);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var local = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(local))
                paths.Add(local);
        }

        if (paths.Count == 0)
            throw new InvalidDataException();

        var operation = _publishedFiles?.TryGetTarget(out var published) == true
            && ReferenceEquals(await clipboard.TryGetInProcessDataAsync(), published)
            ? _lastPublishedOperation : ClipboardOperation.Copy;
        return new ClipboardContent.Files(paths, operation);
    }

    private static async Task<IStorageItem?> TryCreateStorageItemAsync(IStorageProvider storage, string path)
    {
        if (Directory.Exists(path))
            return await storage.TryGetFolderFromPathAsync(path).ConfigureAwait(true);

        if (File.Exists(path))
            return await storage.TryGetFileFromPathAsync(path).ConfigureAwait(true);

        return null;
    }

    internal Avalonia.Controls.TopLevel? Owner { get; set; }

    private Avalonia.Controls.TopLevel? GetTopLevel()
    {
        if (Owner is not null)
            return Owner;

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;

        return null;
    }
}
