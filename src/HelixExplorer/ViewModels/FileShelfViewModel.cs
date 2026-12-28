using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Settings;
using HelixExplorer.ViewModels.Pane;

namespace HelixExplorer.ViewModels;

public sealed partial class ShelfItem(string path, string name, bool isDirectory, long sizeBytes) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public bool IsDirectory { get; } = isDirectory;
    public long SizeBytes { get; } = sizeBytes;

    [ObservableProperty]
    private bool _isMissing;

    [ObservableProperty]
    private string? _transferStatus;
}

public sealed partial class FileShelfViewModel(
    IFileSystemProvider fileSystem,
    PaneFileOperationCoordinator operations,
    IArchiveProvider archives,
    IFileOperationHistory history,
    FileOperationReporter reporter,
    ILogger<FileShelfViewModel> logger) : ObservableObject
{
    private readonly ObservableCollection<ShelfItem> _items = [];
    private readonly HashSet<string> _paths = new(fileSystem.PathComparer);

    public IReadOnlyList<ShelfItem> Items => _items;
    public int Count => _items.Count;
    public bool HasItems => Count > 0;
    public bool HasCopyRetry => _copyRetry.Count > 0;
    public string Summary => UiStrings.Format(_items.Count == 1 ? "ItemsKnownOne" : "ItemsKnownOther", _items.Count, FileSizeFormatter.Format(_knownBytes, SizeDisplayMode.Binary, false));

    private long _knownBytes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedCommand))]
    private ShelfItem? _selectedItem;

    public void Add(IEnumerable<EntryItemViewModel> entries)
    {
        foreach (var entry in entries)
            AddCore(entry.FullPath, entry.Name, entry.IsDirectory, entry.IsDirectory ? 0 : Math.Max(0, entry.SizeBytes));

        NotifyShelfChanged();
    }

    public void AddReference(string path, string name, bool isDirectory)
    {
        AddCore(path, name, isDirectory, 0);
        NotifyShelfChanged();
    }

    private void AddCore(string path, string name, bool isDirectory, long size)
    {
        if (!_paths.Add(path))
            return;

        _items.Add(new ShelfItem(path, name, isDirectory, size));
        _knownBytes += size;
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var snapshot = _items.ToArray();
        var missing = await Task.Run(() =>
        {
            var result = new bool[snapshot.Length];
            for (var index = 0; index < snapshot.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = snapshot[index];
                result[index] = item.IsDirectory
                    ? !fileSystem.DirectoryExists(item.Path)
                    : !fileSystem.FileExists(item.Path);
            }

            return result;
        }, cancellationToken);

        for (var index = 0; index < snapshot.Length; index++)
            snapshot[index].IsMissing = missing[index];
    }

    private readonly HashSet<ShelfItem> _copyRetry = [];

    [RelayCommand]
    private Task CopyHereAsync(PaneViewModel? pane) => TransferAsync(pane, _items.ToArray(), copy: true);

    [RelayCommand]
    private Task RetryCopyHereAsync(PaneViewModel? pane)
        => TransferAsync(pane, _items.Where(_copyRetry.Contains).ToArray(), copy: true);

    [RelayCommand]
    private Task MoveHereAsync(PaneViewModel? pane) => TransferAsync(pane, _items.ToArray(), copy: false);

    [RelayCommand]
    private async Task CompressHereAsync(PaneViewModel? pane)
    {
        if (_isTransferring || reporter.HasActive || pane is not { CanCreateFolderHere: true } || _items.Count == 0)
            return;

        var directory = pane.CurrentPath;
        var sources = _items.Select(item => item.Path).ToArray();
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        _isTransferring = true;
        reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.CreatingArchive);
        try
        {
            var destination = await Task.Run(async () =>
            {
                var cancellationToken = reporter.CancellationToken;
                await archives.CreateZipAsync(sources, temporary, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var path = PaneFileOperationCoordinator.GetUniquePath(Path.Combine(directory, UiStrings.DefaultArchiveName));
                File.Move(temporary, path);
                return path;
            });
            history.Push(new FileOperationBatch(UndoableOperationKind.Compress,
                UiStrings.UndoCompressDescription(Path.GetFileName(destination)),
                [new FileOperationChange(directory, destination)])
            {
                Sources = sources
            });
            reporter.Complete(FileOperationKind.Copy, sources.Length, UiStrings.CreatedArchive(Path.GetFileName(destination)));
        }
        catch (OperationCanceledException)
        {
            reporter.Cancelled(UiStrings.OperationCancelled);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not compress the file shelf");
            reporter.Fail(UiStrings.CompressToZipFailed);
        }
        finally
        {
            try
            {
                await Task.Run(() => File.Delete(temporary));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not clean up the temporary archive");
            }

            _isTransferring = false;
        }

        await pane.RefreshAsync(showLoading: false);
    }

    private bool _isTransferring;

    private async Task TransferAsync(PaneViewModel? pane, IReadOnlyList<ShelfItem> snapshot, bool copy)
    {
        if (_isTransferring || reporter.HasActive || pane is not { CanCreateFolderHere: true } || snapshot.Count == 0)
            return;

        _isTransferring = true;
        try
        {
            var result = await operations.HandleDropAsync(pane.CurrentPath, snapshot.Select(item => item.Path).ToArray(),
                copy, () => Task.CompletedTask, text => pane.StatusText = text, reportPartialFailure: true);
            var completed = result.Changes.Select(change => change.SourcePath).ToHashSet(fileSystem.PathComparer);
            if (copy)
            {
                foreach (var item in snapshot)
                {
                    if (completed.Contains(item.Path))
                    {
                        _copyRetry.Remove(item);
                        item.TransferStatus = null;
                    }
                    else
                    {
                        _copyRetry.Add(item);
                        item.TransferStatus = UiStrings.Get("CopyUnfinished");
                    }
                }
                _copyRetry.IntersectWith(_items);
                OnPropertyChanged(nameof(HasCopyRetry));
            }
            else
            {
                foreach (var item in snapshot)
                {
                    if (completed.Contains(item.Path))
                        Remove(item);
                    else
                        item.TransferStatus = UiStrings.Get("MoveUnfinished");
                }
            }

            await pane.RefreshAsync(showLoading: false);
        }
        finally
        {
            _isTransferring = false;
        }
    }

    private bool CanRemoveSelected() => SelectedItem is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveSelected))]
    private void RemoveSelected()
    {
        if (SelectedItem is { } item)
            Remove(item);
    }

    private void Remove(ShelfItem item)
    {
        var index = _items.IndexOf(item);
        if (index < 0)
            return;

        _items.RemoveAt(index);
        _paths.Remove(item.Path);
        _copyRetry.Remove(item);
        _knownBytes -= item.SizeBytes;
        if (ReferenceEquals(SelectedItem, item))
            SelectedItem = _items.Count == 0 ? null : _items[Math.Min(index, _items.Count - 1)];

        NotifyShelfChanged();
    }

    [RelayCommand]
    private void Clear()
    {
        _items.Clear();
        _paths.Clear();
        _copyRetry.Clear();
        _knownBytes = 0;
        SelectedItem = null;
        NotifyShelfChanged();
    }

    private void NotifyShelfChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasCopyRetry));
    }
}
