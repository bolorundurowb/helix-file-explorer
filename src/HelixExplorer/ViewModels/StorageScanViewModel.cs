using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Storage;
using HelixExplorer.Localization;

namespace HelixExplorer.ViewModels;

public enum StorageScanState
{
    Idle,
    Scanning,
    Stopping,
    Cancelled,
    Finished,
    Failed,
}

/// <summary>
/// Runs one folder's size calculation when the user asks for it. The preview pane and storage analysis share
/// this class so that totals, cancellation and incomplete results read the same in both places.
/// </summary>
public sealed partial class StorageScanViewModel : ObservableObject, IDisposable
{
    private readonly IStorageEntrySource _source;
    private readonly Func<StorageScan, Task>? _stopped;
    private readonly CancellationTokenScope _scope = new();
    private StorageScan? _scan;
    private bool _disposed;

    /// <param name="stopped">Runs after the scan finishes or is cancelled, once its results are safe to read.</param>
    public StorageScanViewModel(
        IStorageEntrySource source,
        string path,
        SizeDisplayMode sizeDisplay,
        Func<StorageScan, Task>? stopped = null)
    {
        _source = source;
        _stopped = stopped;
        _sizeDisplay = sizeDisplay;
        Path = path;
    }

    public string Path { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalText))]
    private SizeDisplayMode _sizeDisplay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(HasStarted))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(StartLabel))]
    [NotifyPropertyChangedFor(nameof(TotalText))]
    [NotifyPropertyChangedFor(nameof(NoticeText))]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private StorageScanState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalText))]
    [NotifyPropertyChangedFor(nameof(CountsText))]
    private StorageScanProgress _progress;

    public bool IsBusy => State is StorageScanState.Scanning or StorageScanState.Stopping;

    public bool HasStarted => State != StorageScanState.Idle;

    public bool CanStart => !IsBusy;

    public bool CanResume => State == StorageScanState.Cancelled;

    private bool CanCancel => State == StorageScanState.Scanning;

    public string StartLabel => HasStarted ? UiStrings.StorageScanAgain : UiStrings.StorageCalculateSize;

    public string TotalText
    {
        get
        {
            var size = FileSizeFormatter.Format(Progress.TotalBytes, SizeDisplay, isDirectory: false);
            return State switch
            {
                StorageScanState.Idle => UiStrings.StorageNotCalculated,
                StorageScanState.Failed => UiStrings.StorageSizeUnavailable,
                StorageScanState.Finished when _scan is { Root.IsIncomplete: false } => size,
                StorageScanState.Finished or StorageScanState.Cancelled => UiStrings.StorageAtLeast(size),
                _ => UiStrings.StorageSoFar(size),
            };
        }
    }

    public string CountsText => UiStrings.StorageCounts(Progress.FileCount, Progress.FolderCount);

    /// <summary>Explains why a total is missing or lower than the real one. Empty when it is complete.</summary>
    public string NoticeText => State switch
    {
        StorageScanState.Stopping => UiStrings.StorageStopping,
        StorageScanState.Cancelled => UiStrings.StorageCancelledNotice,
        StorageScanState.Failed => UiStrings.StorageFailedNotice,
        StorageScanState.Finished when _scan is { Root.UnreadableFolders: > 0 and var count }
            => UiStrings.StorageUnreadableNotice(count),
        _ => string.Empty,
    };

    public bool HasNotice => NoticeText.Length > 0;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync()
    {
        _scan = new StorageScan(_source, Path);
        Progress = default;
        return RunAsync(_scan);
    }

    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task ResumeAsync() => _scan is { } scan ? RunAsync(scan) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        State = StorageScanState.Stopping;
        _scope.Cancel();
    }

    private async Task RunAsync(StorageScan scan)
    {
        var token = _scope.Renew();
        State = StorageScanState.Scanning;
        var progress = new Progress<StorageScanProgress>(value =>
        {
            // Reports are posted, so one can arrive after the scan has already stopped.
            if (IsBusy)
                Progress = value;
        });

        await Task.Run(() => scan.Run(progress, token), CancellationToken.None).ConfigureAwait(true);
        if (_disposed)
            return;

        Progress = scan.Progress;
        // Stay busy until the results have been read, because resuming would change them at the same time.
        if (_stopped is not null)
            await _stopped(scan).ConfigureAwait(true);

        if (!_disposed)
            State = GetStoppedState(scan);
    }

    private static StorageScanState GetStoppedState(StorageScan scan)
    {
        if (!scan.IsFinished)
            return StorageScanState.Cancelled;

        var root = scan.Root;
        var foundNothing = root.FileCount == 0 && root.Children.Count == 0 && root.ExcludedItems == 0;
        return foundNothing && root.UnreadableFolders > 0 ? StorageScanState.Failed : StorageScanState.Finished;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _scope.Dispose();
    }
}
