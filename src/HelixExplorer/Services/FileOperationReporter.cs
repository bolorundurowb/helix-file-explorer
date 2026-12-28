using HelixExplorer.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

public sealed partial class FileOperationReporter : ObservableObject, IFileOperationReporter, IDisposable
{
    private readonly ManualResetEventSlim _pauseGate = new(initialState: true);
    private readonly Func<DateTimeOffset> _utcClock;
    private readonly IFileOperationQueueScheduler? _queueScheduler;
    private readonly IUiThreadDispatcher? _uiDispatcher;
    private readonly TransferRateCalculator _rateCalculator = new();
    private CancellationTokenSource? _activeCts;
    private long _activeTotalBytes = -1;
    private int _activeTotalItems;

    public FileOperationReporter(
        Func<DateTimeOffset>? utcClock = null,
        IFileOperationQueueScheduler? queueScheduler = null,
        IUiThreadDispatcher? uiDispatcher = null)
    {
        _utcClock = utcClock ?? (() => DateTimeOffset.UtcNow);
        _queueScheduler = queueScheduler;
        _uiDispatcher = uiDispatcher;

        if (_queueScheduler is not null)
        {
            _queueScheduler.QueueChanged += OnQueueSchedulerChanged;
            SyncFromQueueScheduler();
        }
    }

    public Guid WindowOwnerId { get; } = Guid.NewGuid();

    public bool IsQueuePaused => _queueScheduler?.IsAllPaused == true;

    public bool CanManageQueue => _queueScheduler is not null && (HasQueued || HasActive || IsQueuePaused);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    [NotifyPropertyChangedFor(nameof(ShowDeterminateProgress))]
    [NotifyPropertyChangedFor(nameof(IndeterminateStatusLabel))]
    private bool _isIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveDisplayTitle))]
    private string _activeTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveDetail))]
    private string _activeDetail = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveEndpoints))]
    [NotifyPropertyChangedFor(nameof(ActiveEndpointsText))]
    private string? _activeSourceSummary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveEndpoints))]
    [NotifyPropertyChangedFor(nameof(ActiveEndpointsText))]
    private string? _activeDestinationPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMetrics))]
    [NotifyPropertyChangedFor(nameof(TransferMetricsLine))]
    private string _transferredBytesText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMetrics))]
    [NotifyPropertyChangedFor(nameof(TransferMetricsLine))]
    private string _remainingItemsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMetrics))]
    [NotifyPropertyChangedFor(nameof(TransferMetricsLine))]
    private string _transferSpeedText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMetrics))]
    [NotifyPropertyChangedFor(nameof(TransferMetricsLine))]
    private string _transferEtaText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanPauseOperation))]
    [NotifyPropertyChangedFor(nameof(CanResumeOperation))]
    [NotifyPropertyChangedFor(nameof(CanCancelOperation))]
    [NotifyPropertyChangedFor(nameof(ShowDeterminateProgress))]
    [NotifyPropertyChangedFor(nameof(ShowIdleEmpty))]
    [NotifyPropertyChangedFor(nameof(ProgressBarOpacity))]
    [NotifyPropertyChangedFor(nameof(IndeterminateStatusLabel))]
    private bool _hasActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPauseOperation))]
    [NotifyPropertyChangedFor(nameof(CanResumeOperation))]
    [NotifyPropertyChangedFor(nameof(ActiveDisplayTitle))]
    [NotifyPropertyChangedFor(nameof(ProgressBarOpacity))]
    private bool _isPaused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPauseOperation))]
    [NotifyPropertyChangedFor(nameof(CanCancelOperation))]
    private bool _isCancelling;

    public ObservableCollection<QueuedOperationInfo> Queued { get; } = new();

    public ObservableCollection<OperationEntry> Completed { get; } = new();

    public bool IsBusy => HasActive;

    public bool HasQueued => Queued.Count > 0;

    public string QueuedHeaderText => UiStrings.Format("Queued", Queued.Count);

    public bool HasActiveDetail => !string.IsNullOrEmpty(ActiveDetail);

    public bool HasActiveEndpoints => !string.IsNullOrWhiteSpace(ActiveSourceSummary) || !string.IsNullOrWhiteSpace(ActiveDestinationPath);

    public string ActiveEndpointsText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ActiveSourceSummary) && !string.IsNullOrWhiteSpace(ActiveDestinationPath))
                return $"{ActiveSourceSummary} → {ActiveDestinationPath}";
            if (!string.IsNullOrWhiteSpace(ActiveDestinationPath))
                return UiStrings.Format("Destination", ActiveDestinationPath);
            return ActiveSourceSummary ?? string.Empty;
        }
    }

    public bool HasTransferMetrics => !string.IsNullOrEmpty(TransferMetricsLine);

    public string TransferMetricsLine
    {
        get
        {
            var parts = new List<string>(4);
            if (!string.IsNullOrEmpty(TransferredBytesText))
                parts.Add(TransferredBytesText);
            if (!string.IsNullOrEmpty(RemainingItemsText))
                parts.Add(RemainingItemsText);
            if (!string.IsNullOrEmpty(TransferSpeedText))
                parts.Add(TransferSpeedText);
            if (!string.IsNullOrEmpty(TransferEtaText))
                parts.Add(TransferEtaText);
            return string.Join(" · ", parts);
        }
    }

    public string IndeterminateStatusLabel => HasActive && IsIndeterminate
        ? UiStrings.Get("ProgressUnknownEstimating")
        : string.Empty;

    public bool HasCompleted => Completed.Count > 0;

    public bool ShowIdleEmpty => !HasActive && !HasQueued && !HasCompleted;

    public bool ShowDeterminateProgress => HasActive && !IsIndeterminate;

    public double ProgressBarOpacity => HasActive && IsPaused ? 0.45 : 1;

    public string ActiveDisplayTitle =>
        IsPaused && !IsCancelling && !string.IsNullOrEmpty(ActiveTitle)
            ? UiStrings.Format("Paused2", ActiveTitle)
            : ActiveTitle;

    public string ProgressPercentText => ShowDeterminateProgress
        ? $"{Math.Clamp(Progress, 0, 1) * 100:0}%"
        : string.Empty;

    public bool CanPauseOperation => HasActive && !IsPaused && !IsCancelling;

    public bool CanResumeOperation => HasActive && IsPaused;

    public bool CanCancelOperation => HasActive && !IsCancelling;

    public CancellationToken CancellationToken => _activeCts?.Token ?? CancellationToken.None;

    public void Begin(FileOperationKind kind, int totalItems, string title)
        => Begin(kind, totalItems, title, sourceSummary: null, destinationPath: null, totalBytes: -1);

    public void Begin(
        FileOperationKind kind,
        int totalItems,
        string title,
        string? sourceSummary,
        string? destinationPath,
        long totalBytes = -1)
    {
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        _pauseGate.Set();
        _rateCalculator.Reset(_utcClock());
        _activeTotalBytes = totalBytes;
        _activeTotalItems = totalItems;

        IsPaused = false;
        IsCancelling = false;
        HasActive = true;
        ActiveTitle = title;
        ActiveDetail = string.Empty;
        ActiveSourceSummary = sourceSummary;
        ActiveDestinationPath = destinationPath;
        TransferredBytesText = totalBytes > 0 ? TransferRateCalculator.FormatBytesProgress(0, totalBytes) : string.Empty;
        RemainingItemsText = totalItems > 0 ? FormatRemainingItems(totalItems) : string.Empty;
        TransferSpeedText = string.Empty;
        TransferEtaText = string.Empty;
        IsIndeterminate = totalItems <= 0 && totalBytes <= 0;
        Progress = 0;
        NotifyOperationCommandStates();
    }

    public void Report(FileOperationProgress progress)
    {
        if (!HasActive)
            return;

        if (!string.IsNullOrWhiteSpace(progress.SourceSummary))
            ActiveSourceSummary = progress.SourceSummary;
        if (!string.IsNullOrWhiteSpace(progress.DestinationPath))
            ActiveDestinationPath = progress.DestinationPath;

        var totalBytes = progress.TotalBytes > 0 ? progress.TotalBytes : _activeTotalBytes;
        if (progress.TotalBytes > 0)
            _activeTotalBytes = progress.TotalBytes;

        var totalItems = progress.TotalItems > 0 ? progress.TotalItems : _activeTotalItems;
        if (progress.TotalItems > 0)
            _activeTotalItems = progress.TotalItems;

        if (totalBytes > 0 && progress.TransferredBytes >= 0)
        {
            IsIndeterminate = false;
            Progress = Math.Clamp((double)progress.TransferredBytes / totalBytes, 0, 1);
            TransferredBytesText = TransferRateCalculator.FormatBytesProgress(progress.TransferredBytes, totalBytes);
            var rate = _rateCalculator.Sample(_utcClock(), progress.TransferredBytes, totalBytes);
            TransferSpeedText = TransferRateCalculator.FormatSpeed(rate.BytesPerSecond);
            TransferEtaText = TransferRateCalculator.FormatEta(rate.EstimatedRemaining);
        }
        else if (totalItems > 0)
        {
            IsIndeterminate = false;
            Progress = Math.Clamp((double)progress.CompletedItems / totalItems, 0, 1);
            if (progress.TransferredBytes > 0)
                TransferredBytesText = TransferRateCalculator.FormatBytesProgress(progress.TransferredBytes, -1);
            TransferSpeedText = string.Empty;
            TransferEtaText = string.Empty;
        }
        else
        {
            // Keep unknown progress honest: never fabricate a percentage, speed, or ETA.
            IsIndeterminate = true;
            TransferredBytesText = progress.TransferredBytes > 0
                ? TransferRateCalculator.FormatBytesProgress(progress.TransferredBytes, -1)
                : string.Empty;
            TransferSpeedText = string.Empty;
            TransferEtaText = string.Empty;
        }

        if (totalItems > 0)
        {
            var remaining = Math.Max(0, totalItems - progress.CompletedItems);
            RemainingItemsText = FormatRemainingItems(remaining);
            ActiveTitle = progress.Kind switch
            {
                FileOperationKind.Copy => UiStrings.Format("CopyingOfItems", progress.CompletedItems, totalItems),
                FileOperationKind.Move => UiStrings.Format("MovingOfItems", progress.CompletedItems, totalItems),
                FileOperationKind.Delete => UiStrings.Format("DeletingOfItems", progress.CompletedItems, totalItems),
                _ => ActiveTitle
            };
        }
        else
        {
            RemainingItemsText = string.Empty;
        }

        if (!string.IsNullOrEmpty(progress.CurrentPath))
            ActiveDetail = Path.GetFileName(progress.CurrentPath);
    }

    public void SetQueuedOperations(IReadOnlyList<QueuedOperationInfo> queued)
    {
        Queued.Clear();
        foreach (var item in queued)
            Queued.Add(item);
        OnPropertyChanged(nameof(HasQueued));
        OnPropertyChanged(nameof(QueuedHeaderText));
        OnPropertyChanged(nameof(ShowIdleEmpty));
        OnPropertyChanged(nameof(CanManageQueue));
        OnPropertyChanged(nameof(IsQueuePaused));
    }

    private void OnQueueSchedulerChanged(object? sender, EventArgs e)
    {
        if (_uiDispatcher is not null && !_uiDispatcher.CheckAccess())
            _uiDispatcher.Post(SyncFromQueueScheduler);
        else
            SyncFromQueueScheduler();
    }

    private void SyncFromQueueScheduler()
    {
        if (_queueScheduler is null)
            return;

        var snapshots = _queueScheduler.GetSnapshot()
            .Where(s => s.State == QueuedOperationState.Queued)
            .Select(s => new QueuedOperationInfo(
                s.Id,
                s.Kind,
                s.Title,
                s.SourceSummary,
                s.DestinationPath,
                s.EstimatedBytes,
                s.StorageIds.Count > 0 ? string.Join(", ", s.StorageIds) : null,
                s.CanMoveUp,
                s.CanMoveDown))
            .ToList();

        SetQueuedOperations(snapshots);
    }

    [RelayCommand]
    private void PauseAllQueue()
    {
        _queueScheduler?.PauseAll();
        if (CanPauseOperation)
            PauseOperation();
        OnPropertyChanged(nameof(IsQueuePaused));
    }

    [RelayCommand]
    private void ResumeAllQueue()
    {
        _queueScheduler?.ResumeAll();
        if (CanResumeOperation)
            ResumeOperation();
        OnPropertyChanged(nameof(IsQueuePaused));
    }

    [RelayCommand]
    private void MoveQueuedUp(Guid operationId)
        => _queueScheduler?.MoveQueued(operationId, -1);

    [RelayCommand]
    private void MoveQueuedDown(Guid operationId)
        => _queueScheduler?.MoveQueued(operationId, +1);

    [RelayCommand]
    private void CancelQueued(Guid operationId)
        => _queueScheduler?.Cancel(operationId);

    public void Complete(FileOperationKind kind, int itemCount, string message)
        => Complete(kind, itemCount, message, destinationPath: ActiveDestinationPath, canUndo: false);

    public void Complete(
        FileOperationKind kind,
        int itemCount,
        string message,
        string? destinationPath,
        bool canUndo = false,
        FileOperationRetryRequest? retryRequest = null)
    {
        var dest = destinationPath ?? ActiveDestinationPath;
        Progress = 1;
        ActiveDetail = string.Empty;
        AddCompleted(new OperationEntry(
            message,
            Failed: false,
            Succeeded: true,
            Cancelled: false,
            Kind: kind,
            ItemCount: itemCount,
            CompletedAt: _utcClock().LocalDateTime,
            DestinationPath: dest,
            CanUndo: canUndo,
            RetryRequest: retryRequest));
        EndActiveOperation();
    }

    public void CompletePartial(
        FileOperationKind kind,
        int succeededCount,
        int failedCount,
        string message,
        IReadOnlyList<string> errorDetails,
        string? destinationPath = null,
        bool canUndo = false,
        FileOperationRetryRequest? retryRequest = null)
    {
        var dest = destinationPath ?? ActiveDestinationPath;
        ActiveDetail = string.Empty;
        AddCompleted(new OperationEntry(
            message,
            Failed: true,
            Succeeded: false,
            Cancelled: false,
            Kind: kind,
            ItemCount: succeededCount,
            CompletedAt: _utcClock().LocalDateTime,
            DestinationPath: dest,
            CanUndo: canUndo,
            IsPartial: succeededCount > 0 && failedCount > 0,
            FailedCount: failedCount,
            ErrorDetails: errorDetails,
            RetryRequest: retryRequest));
        EndActiveOperation();
    }

    public void Fail(string message)
        => Fail(message, errorDetails: null, destinationPath: ActiveDestinationPath, retryRequest: null);

    public void Fail(
        string message,
        IReadOnlyList<string>? errorDetails,
        string? destinationPath = null,
        FileOperationRetryRequest? retryRequest = null)
    {
        var dest = destinationPath ?? ActiveDestinationPath;
        ActiveDetail = string.Empty;
        AddCompleted(new OperationEntry(
            message,
            Failed: true,
            Succeeded: false,
            Cancelled: false,
            Kind: retryRequest?.Kind,
            ItemCount: 0,
            CompletedAt: _utcClock().LocalDateTime,
            DestinationPath: dest,
            FailedCount: retryRequest?.FailedCount ?? 0,
            ErrorDetails: errorDetails,
            RetryRequest: retryRequest));
        EndActiveOperation();
    }

    public void Cancelled(string message)
    {
        var dest = ActiveDestinationPath;
        ActiveDetail = string.Empty;
        AddCompleted(new OperationEntry(
            message,
            Failed: false,
            Succeeded: false,
            Cancelled: true,
            Kind: null,
            ItemCount: 0,
            CompletedAt: _utcClock().LocalDateTime,
            DestinationPath: dest));
        EndActiveOperation();
    }

    /// <summary>Raised by <see cref="Note"/>; the status centre owns how long the note stays.</summary>
    public event EventHandler<string>? NoteRaised;

    public void Note(string message) => NoteRaised?.Invoke(this, message);

    public void WaitIfPaused(CancellationToken cancellationToken)
    {
        while (IsPaused)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CancellationToken.ThrowIfCancellationRequested();
            _pauseGate.Wait(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    private void AddCompleted(OperationEntry entry)
    {
        Completed.Insert(0, entry);
        OnPropertyChanged(nameof(HasCompleted));
        OnPropertyChanged(nameof(ShowIdleEmpty));
        ClearCompletedCommand.NotifyCanExecuteChanged();
    }

    private bool CanClearCompleted() => Completed.Count > 0;

    [RelayCommand(CanExecute = nameof(CanClearCompleted))]
    private void ClearCompleted()
    {
        Completed.Clear();
        OnPropertyChanged(nameof(HasCompleted));
        OnPropertyChanged(nameof(ShowIdleEmpty));
        ClearCompletedCommand.NotifyCanExecuteChanged();
    }

    public bool RemoveCompleted(OperationEntry entry)
    {
        var removed = Completed.Remove(entry);
        if (removed)
        {
            OnPropertyChanged(nameof(HasCompleted));
            OnPropertyChanged(nameof(ShowIdleEmpty));
            ClearCompletedCommand.NotifyCanExecuteChanged();
        }

        return removed;
    }

    [RelayCommand(CanExecute = nameof(CanPauseOperation))]
    private void PauseOperation()
    {
        if (!HasActive || IsPaused || IsCancelling)
            return;

        IsPaused = true;
        _rateCalculator.Pause(_utcClock());
        TransferSpeedText = string.Empty;
        TransferEtaText = string.Empty;
        _pauseGate.Reset();
        NotifyOperationCommandStates();
    }

    [RelayCommand(CanExecute = nameof(CanResumeOperation))]
    private void ResumeOperation()
    {
        if (!HasActive || !IsPaused)
            return;

        IsPaused = false;
        _rateCalculator.Resume(_utcClock());
        _pauseGate.Set();
        NotifyOperationCommandStates();
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void CancelOperation()
    {
        if (!HasActive || IsCancelling)
            return;

        IsCancelling = true;
        ActiveTitle = UiStrings.Get("CancellingOperation");
        _pauseGate.Set();
        IsPaused = false;
        _activeCts?.Cancel();
        NotifyOperationCommandStates();
    }

    partial void OnHasActiveChanged(bool value) => NotifyOperationCommandStates();

    partial void OnIsPausedChanged(bool value) => NotifyOperationCommandStates();

    private void EndActiveOperation()
    {
        HasActive = false;
        IsPaused = false;
        IsCancelling = false;
        ActiveSourceSummary = null;
        ActiveDestinationPath = null;
        TransferredBytesText = string.Empty;
        RemainingItemsText = string.Empty;
        TransferSpeedText = string.Empty;
        TransferEtaText = string.Empty;
        _activeTotalBytes = -1;
        _activeTotalItems = 0;
        _pauseGate.Set();
        _activeCts?.Dispose();
        _activeCts = null;
        NotifyOperationCommandStates();
    }

    private void NotifyOperationCommandStates()
    {
        PauseOperationCommand.NotifyCanExecuteChanged();
        ResumeOperationCommand.NotifyCanExecuteChanged();
        CancelOperationCommand.NotifyCanExecuteChanged();
    }

    private static string FormatRemainingItems(int remaining) => remaining switch
    {
        0 => UiStrings.Get("0ItemsRemaining"),
        1 => UiStrings.Get("1ItemRemaining"),
        _ => UiStrings.Format("ItemsRemaining", remaining)
    };

    public void Dispose()
    {
        if (_queueScheduler is not null)
            _queueScheduler.QueueChanged -= OnQueueSchedulerChanged;
        _activeCts?.Dispose();
        _pauseGate.Dispose();
    }
}

/// <summary>
/// Completed, partial, failed or cancelled entry displayed in Status Centre's Recent list.
/// Lives in memory only so sensitive paths are never persisted to disk by default.
/// </summary>
public sealed partial class OperationEntry : ObservableObject
{
    public OperationEntry(
        string Message,
        bool Failed,
        bool Succeeded = true,
        bool Cancelled = false,
        FileOperationKind? Kind = null,
        int ItemCount = 0,
        DateTime CompletedAt = default,
        string? DestinationPath = null,
        bool CanUndo = false,
        bool IsPartial = false,
        int FailedCount = 0,
        IReadOnlyList<string>? ErrorDetails = null,
        FileOperationRetryRequest? RetryRequest = null)
    {
        this.Message = Message;
        this.Failed = Failed;
        this.Succeeded = Succeeded;
        this.Cancelled = Cancelled;
        this.Kind = Kind;
        this.ItemCount = ItemCount;
        this.CompletedAt = CompletedAt;
        this.DestinationPath = DestinationPath;
        this.CanUndo = CanUndo;
        this.IsPartial = IsPartial;
        this.FailedCount = FailedCount;
        this.ErrorDetails = ErrorDetails ?? [];
        this.RetryRequest = RetryRequest;
    }

    public string Message { get; }
    public bool Failed { get; }
    public bool Succeeded { get; }
    public bool Cancelled { get; }
    public FileOperationKind? Kind { get; }
    public int ItemCount { get; }
    public DateTime CompletedAt { get; }
    public string? DestinationPath { get; }
    public bool CanUndo { get; }
    public bool IsPartial { get; }
    public int FailedCount { get; }
    public IReadOnlyList<string> ErrorDetails { get; }
    public FileOperationRetryRequest? RetryRequest { get; }

    public bool IsFullFailure => Failed && !IsPartial;

    public bool HasDestination => !string.IsNullOrWhiteSpace(DestinationPath);

    public bool HasErrorDetails => ErrorDetails.Count > 0;

    public bool CanRetryFailed => RetryRequest is { HasRetryableFailures: true };

    public string RetryLabel => RetryRequest is { FailedCount: > 0 } req
        ? UiStrings.Format("RetryFailed3", req.FailedCount)
        : UiStrings.Get("RetryFailed2");

    public string OutcomeSummaryText => RetryRequest?.SummaryLine ?? string.Empty;

    public bool HasOutcomeSummary => !string.IsNullOrEmpty(OutcomeSummaryText);

    public bool HasActionRow => HasDestination || CanUndo || HasErrorDetails || CanRetryFailed;

    public string ErrorToggleLabel => IsErrorExpanded
        ? UiStrings.Format("HideDetails", ErrorDetails.Count)
        : UiStrings.Format("ErrorDetails", ErrorDetails.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorToggleLabel))]
    private bool _isErrorExpanded;

    [RelayCommand]
    private void ToggleErrorDetails() => IsErrorExpanded = !IsErrorExpanded;
}
