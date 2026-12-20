using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Core.FileSystem;

public sealed class FileChangeWatcherService(ILogger<FileChangeWatcherService> logger) : IFileChangeWatcher
{
    private readonly TimeSpan _debounce = TimeSpan.FromMilliseconds(150);
    private readonly CancellationTokenScope _debounceScope = new();
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private bool _disposed;

    public event EventHandler? Changed;

    public void Watch(string path)
    {
        FileSystemWatcher? previous;
        FileSystemWatcher? failed = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = DetachWatcher();

            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                try
                {
                    _watcher = new FileSystemWatcher(path)
                    {
                        NotifyFilter = NotifyFilters.FileName
                                     | NotifyFilters.DirectoryName
                                     | NotifyFilters.LastWrite
                                     | NotifyFilters.Size,
                        IncludeSubdirectories = false
                    };

                    _watcher.Created += OnFileSystemEvent;
                    _watcher.Deleted += OnFileSystemEvent;
                    _watcher.Renamed += OnFileSystemEvent;
                    _watcher.Changed += OnFileSystemEvent;
                    _watcher.Error += OnWatcherError;
                    _watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex)
                {
                    failed = DetachWatcher();
                    logger.LogWarning(ex, "Watch failed for '{Path}'", path);
                }
            }
        }

        ReleaseWatcher(previous);
        ReleaseWatcher(failed);
    }

    public void Stop()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
            watcher = DetachWatcher();

        ReleaseWatcher(watcher);
    }

    private FileSystemWatcher? DetachWatcher()
    {
        _debounceScope.Cancel();
        var watcher = _watcher;
        _watcher = null;
        return watcher;
    }

    // Native watcher disposal may wait for callbacks, which also acquire _gate.
    private void ReleaseWatcher(FileSystemWatcher? watcher)
    {
        if (watcher is null)
            return;

        watcher.Created -= OnFileSystemEvent;
        watcher.Deleted -= OnFileSystemEvent;
        watcher.Renamed -= OnFileSystemEvent;
        watcher.Changed -= OnFileSystemEvent;
        watcher.Error -= OnWatcherError;
        watcher.Dispose();
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _watcher))
                return;
        }

        var ex = e.GetException();
        if (ex is InternalBufferOverflowException)
            logger.LogWarning(ex, "FileChangeWatcher buffer overflow, requesting refresh");
        else
            logger.LogError(ex, "FileChangeWatcher error");

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception callbackEx)
        {
            logger.LogError(callbackEx, "Error handler callback error");
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _watcher))
                return;

            token = _debounceScope.Renew();
        }

        FireAndForgetSafe.Run(async () =>
        {
            await Task.Delay(_debounce, token).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed || token.IsCancellationRequested || !ReferenceEquals(sender, _watcher))
                    return;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }, logger);
    }

    public void Dispose()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            watcher = DetachWatcher();
            _debounceScope.Dispose();
        }

        ReleaseWatcher(watcher);
    }
}
