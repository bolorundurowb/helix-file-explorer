using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.MacOS;

public sealed class MacShellFolderEnumerator(MacTrash trash, INetworkLocationProvider network, IFileOperationService operations,
    ILogger<MacShellFolderEnumerator> logger) : IShellFolderEnumerator, IDisposable
{
    private readonly object _gate = new();
    private Timer? _timer;
    private string? _snapshot;
    private int _watcherUsers;
    private bool _disposed;
    public event EventHandler? RecycleBinChanged;

    public async ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string shellPath, CancellationToken ct = default)
        => (await EnumerateListingAsync(shellPath, ct).ConfigureAwait(false)).Entries;

    public async ValueTask<DirectoryListing> EnumerateListingAsync(string shellPath, CancellationToken ct = default)
    {
        if (shellPath == ShellPath.Network)
        {
            var discovery = await network.GetNetworkLocationsAsync(ct).ConfigureAwait(false);
            var entries = discovery.Locations.Select(location => new FileSystemEntry(location.Path, location.DisplayName, true, 0, DateTime.MinValue, "")).ToArray();
            return new DirectoryListing(shellPath, entries, discovery.Status == NetworkDiscoveryStatus.DiscoveryFailed);
        }
        if (!ShellPath.IsRecycleBin(shellPath))
            return new DirectoryListing(shellPath, []);
        return await Task.Run(() => EnumerateTrash(shellPath, ct), ct).ConfigureAwait(false);
    }

    private DirectoryListing EnumerateTrash(string shellPath, CancellationToken ct)
    {
        var entries = new List<FileSystemEntry>();
        var coverageIncomplete = false;
        foreach (var root in trash.Roots())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var file in new DirectoryInfo(root).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (MacNative.LStat(file.FullName, out var stat) != 0)
                    {
                        coverageIncomplete = true;
                        continue;
                    }
                    var mapping = trash.FindMapping(file.FullName);
                    entries.Add(new FileSystemEntry(file.FullName, file.Name, stat.IsDirectory, stat.IsRegular ? stat.Size : 0,
                        file.LastWriteTimeUtc, stat.IsDirectory ? "" : file.Extension,
                        OriginalPath: mapping?.Original, DeletedAtUtc: mapping?.DeletedAt));
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                coverageIncomplete = true;
                logger.LogWarning(ex, "Could not enumerate Trash at '{Root}'", root);
            }
        }
        return new DirectoryListing(shellPath, entries, coverageIncomplete);
    }

    public async ValueTask<bool> RestoreAsync(string itemPath, string? destinationPath = null, CancellationToken ct = default)
    {
        var target = await Task.Run(() => trash.ResolveRestoreDestination(itemPath, destinationPath), ct).ConfigureAwait(false);
        if (target is null) return false;
        if (PathUtilities.IsSameVolume(itemPath, target))
            return await Task.Run(() => trash.Restore(itemPath, target), ct).ConfigureAwait(false);

        var mapping = await Task.Run(() => trash.FindMapping(itemPath), ct).ConfigureAwait(false);
        var result = await operations.MoveToPathAsync(itemPath, target, ct).ConfigureAwait(false);
        if (result.Succeeded != 1 || result.Failed != 0 || MacNative.Exists(itemPath) || !MacNative.Exists(target))
            return false;
        try { trash.RemoveMapping(mapping); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { logger.LogWarning(ex, "Could not remove the restored Trash mapping for '{Item}'", itemPath); }
        return true;
    }

    public async ValueTask EmptyRecycleBinAsync(CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            var errors = new List<Exception>();
            foreach (var root in trash.Roots())
            {
                try
                {
                    foreach (var item in Directory.EnumerateFileSystemEntries(root))
                    {
                        ct.ThrowIfCancellationRequested();
                        try { trash.EmptyItem(item); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex); }
                    }
                }
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex); }
            }
            if (errors.Count > 0)
                throw new IOException("Some Trash items could not be removed.", new AggregateException(errors));
        }, ct).ConfigureAwait(false);
    }

    public async ValueTask<(long ItemCount, long TotalSize)> QueryRecycleBinAsync(CancellationToken ct = default)
    {
        var entries = await EnumerateAsync(ShellPath.RecycleBin, ct).ConfigureAwait(false);
        return (entries.Count, entries.Sum(entry => entry.SizeBytes));
    }

    public bool HasRecycleBinItems()
    {
        foreach (var root in trash.Roots())
        {
            try
            {
                using var items = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
                if (items.MoveNext()) return true;
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not check Trash at '{Root}'", root);
            }
        }
        return false;
    }

    public void StartRecycleBinWatcher()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _watcherUsers++;
            _timer ??= new Timer(Poll, null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        }
    }

    private void Poll(object? _)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || _timer is null)
                    return;
            }
            var snapshot = string.Join('\n', trash.Roots().Select(root =>
                MacNative.LStat(root, out var stat) == 0
                    ? $"{root}:{stat.ModifiedSeconds}:{stat.ModifiedNanoseconds}" : root));
            lock (_gate)
            {
                if (_disposed || _timer is null || snapshot == _snapshot)
                    return;
                _snapshot = snapshot;
            }
            RecycleBinChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not refresh macOS Trash watcher");
        }
    }

    public void StopRecycleBinWatcher()
    {
        lock (_gate)
        {
            if (_watcherUsers > 0 && --_watcherUsers > 0)
                return;
            StopWatcher();
        }
    }

    private void StopWatcher()
    {
        _timer?.Dispose();
        _timer = null;
        _snapshot = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _watcherUsers = 0;
            StopWatcher();
        }
    }
}
