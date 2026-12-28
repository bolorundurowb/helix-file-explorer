using HelixExplorer.Localization;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.ViewModels;

public sealed record SyncDirectionChoice(string Label, SyncDirection Direction);

public sealed partial class FolderSyncRowViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    public FolderSyncRowViewModel(FolderSyncPlanItem item, Action onSelectionChanged)
    {
        Item = item;
        _onSelectionChanged = onSelectionChanged;
        _isIncluded = item.DefaultIncluded;
    }

    public FolderSyncPlanItem Item { get; }

    public string RelativePath => Item.RelativePath;

    public bool CanInclude => Item.Action != SyncAction.Skip && !string.IsNullOrEmpty(Item.SourcePath);

    public bool IsConflict => Item.IsConflict;

    public string Reason => Item.Reason;

    public string SizeLabel => Item.SourceSizeBytes > 0 ? FileSizeFormatter.Format(Item.SourceSizeBytes, SizeDisplayMode.Binary, isDirectory: false) : string.Empty;

    public string DirectionLabel => Item.Action switch
    {
        SyncAction.CopyLeftToRight => UiStrings.Get("LeftRight"),
        SyncAction.CopyRightToLeft => UiStrings.Get("RightLeft"),
        _ => UiStrings.Get("Skip"),
    };

    public string StatusBadge => Item.Status switch
    {
        FolderTreeEntryStatus.VerifiedEqual => UiStrings.Get("VerifiedMatch"),
        FolderTreeEntryStatus.EqualMetadata => UiStrings.Get("MetadataMatch"),
        FolderTreeEntryStatus.LeftOnly => UiStrings.Get("LeftOnly"),
        FolderTreeEntryStatus.RightOnly => UiStrings.Get("RightOnly"),
        FolderTreeEntryStatus.LeftNewer => UiStrings.Get("LeftNewer"),
        FolderTreeEntryStatus.RightNewer => UiStrings.Get("RightNewer"),
        FolderTreeEntryStatus.SizeMismatch => UiStrings.Get("SizeDiffers"),
        FolderTreeEntryStatus.ContentMismatch => UiStrings.Get("ContentDiffers"),
        FolderTreeEntryStatus.Conflict => UiStrings.Get("Conflict"),
        FolderTreeEntryStatus.Inaccessible => UiStrings.Get("Inaccessible"),
        FolderTreeEntryStatus.CycleSkipped => UiStrings.Get("CycleSkipped"),
        _ => string.Empty,
    };

    [ObservableProperty]
    private bool _isIncluded;

    partial void OnIsIncludedChanged(bool value) => _onSelectionChanged();
}

/// <summary>
/// Drives recursive folder-tree comparison, on-demand SHA-256 verification and selective copy-only
/// synchronisation planning with source revalidation before any write.
/// </summary>
public sealed partial class FolderSyncViewModel : ObservableObject, IDisposable
{
    private static readonly SyncDirectionChoice[] AllDirections =
    [
        new(UiStrings.Get("LeftRightCopyNewNewer"), SyncDirection.LeftToRight),
        new(UiStrings.Get("RightLeftCopyNewNewer"), SyncDirection.RightToLeft),
        new(UiStrings.Get("TwoWayNewerWinsNoDeletes"), SyncDirection.NewerWins),
    ];

    private readonly FolderTreeSyncEngine _engine;
    private readonly IFileOperationHistory _history;
    private readonly Action _closeRequested;
    private readonly Func<Task>? _refreshPanesAsync;
    private readonly CancellationTokenScope _compareScope = new();

    private FolderTreeCompareResult? _lastCompareResult;
    private FolderSyncPlan? _currentPlan;

    public FolderSyncViewModel(
        FolderTreeSyncEngine engine,
        IFileOperationHistory history,
        Action closeRequested,
        Func<Task>? refreshPanesAsync = null)
    {
        _engine = engine;
        _history = history;
        _closeRequested = closeRequested;
        _refreshPanesAsync = refreshPanesAsync;
    }

    public IReadOnlyList<SyncDirectionChoice> DirectionChoices => AllDirections;

    public ObservableCollection<FolderSyncRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private string _leftRoot = string.Empty;

    [ObservableProperty]
    private string _rightRoot = string.Empty;

    [ObservableProperty]
    private bool _recursive = true;

    [ObservableProperty]
    private bool _verifyContent;

    [ObservableProperty]
    private string _nameFilter = string.Empty;

    [ObservableProperty]
    private bool _showUnchanged;

    [ObservableProperty]
    private SyncDirectionChoice _selectedDirection = AllDirections[0];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _summaryText = UiStrings.Get("RunAComparisonToPreviewProposedCopiesConflicts");

    [ObservableProperty]
    private string _selectionFooterText = UiStrings.Get("0FilesSelectedNoImplicitDeletes");

    [ObservableProperty]
    private string _executionFeedback = string.Empty;

    public bool HasExecutionFeedback => !string.IsNullOrEmpty(ExecutionFeedback);

    public bool HasRows => Rows.Count > 0;

    public string Subtitle => string.IsNullOrEmpty(LeftRoot) || string.IsNullOrEmpty(RightRoot)
        ? UiStrings.Get("CompareTwoOpenFoldersRecursivelyAndReviewEvery")
        : $"{LeftRoot}  ↔  {RightRoot}";

    partial void OnLeftRootChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnRightRootChanged(string value) => OnPropertyChanged(nameof(Subtitle));
    partial void OnExecutionFeedbackChanged(string value) => OnPropertyChanged(nameof(HasExecutionFeedback));

    partial void OnSelectedDirectionChanged(SyncDirectionChoice value)
    {
        if (_lastCompareResult is not null)
            RebuildPlan(_lastCompareResult);
    }

    partial void OnShowUnchangedChanged(bool value)
    {
        if (_lastCompareResult is not null)
            RebuildPlan(_lastCompareResult);
    }

    public Task OpenForRootsAsync(string leftRoot, string rightRoot)
    {
        LeftRoot = leftRoot;
        RightRoot = rightRoot;
        ExecutionFeedback = string.Empty;
        return CompareAsync();
    }

    [RelayCommand(CanExecute = nameof(CanCompare))]
    public async Task CompareAsync()
    {
        if (string.IsNullOrWhiteSpace(LeftRoot) || string.IsNullOrWhiteSpace(RightRoot))
            return;

        var token = _compareScope.Renew();
        IsBusy = true;
        ExecutionFeedback = string.Empty;
        ProgressText = VerifyContent ? UiStrings.Get("ScanningFoldersAndVerifyingSHA256Hashes") : UiStrings.Get("ScanningFolders");

        var options = new FolderTreeCompareOptions(
            Recursive: Recursive,
            VerifyContent: VerifyContent,
            NameFilter: string.IsNullOrWhiteSpace(NameFilter) ? null : NameFilter.Trim());

        var progress = new Progress<FolderTreeCompareProgress>(p =>
        {
            ProgressText = p.Phase == "Verifying content"
                ? UiStrings.Format("VerifyingContentHashed", p.HashedFiles, p.CurrentRelativePath)
                : UiStrings.Format("ScanningItems", p.ScannedItems, p.CurrentRelativePath);
        });

        try
        {
            var result = await Task.Run(
                () => _engine.CompareAsync(LeftRoot, RightRoot, options, progress, token),
                token).ConfigureAwait(true);

            if (token.IsCancellationRequested)
                return;

            _lastCompareResult = result;
            SummaryText = result.SummaryText;
            RebuildPlan(result);
            ProgressText = string.Empty;
        }
        catch (OperationCanceledException)
        {
            ProgressText = UiStrings.Get("ComparisonCancelled");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCompare() => !IsBusy;

    [RelayCommand]
    public void CancelCompare()
    {
        _compareScope.Cancel();
        ProgressText = UiStrings.Get("ComparisonCancelled");
        IsBusy = false;
    }

    [RelayCommand]
    private void SelectAllActionable()
    {
        foreach (var row in Rows)
        {
            if (row.CanInclude && !row.IsConflict)
                row.IsIncluded = true;
        }
        UpdateSelectionFooter();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in Rows)
            row.IsIncluded = false;
        UpdateSelectionFooter();
    }

    [RelayCommand(CanExecute = nameof(CanApplyPlan))]
    public async Task<SyncExecutionResult> ApplyPlanAsync()
    {
        if (_currentPlan is null)
            return SyncExecutionResult.Empty;

        var approved = Rows
            .Where(r => r.IsIncluded && r.CanInclude)
            .Select(r => r.RelativePath)
            .ToHashSet(PathUtilities.GetComparison(_currentPlan.LeftRoot) == StringComparison.OrdinalIgnoreCase
                && PathUtilities.GetComparison(_currentPlan.RightRoot) == StringComparison.OrdinalIgnoreCase
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        if (approved.Count == 0)
            return SyncExecutionResult.Empty;

        var token = _compareScope.Renew();
        IsBusy = true;
        ProgressText = UiStrings.Format(approved.Count == 1 ? "CopyingFilesOne" : "CopyingFilesOther", approved.Count);

        try
        {
            var outcome = await Task.Run(
                () => _engine.ExecutePlanAsync(_currentPlan, approved, _history, token),
                token).ConfigureAwait(true);

            var parts = new List<string>(3);
            if (outcome.CopiedCount > 0)
                parts.Add(UiStrings.Format("Copied", outcome.CopiedCount));
            if (outcome.SourceChangedCount > 0)
                parts.Add(UiStrings.Format("SkippedSourceChangedReCompare", outcome.SourceChangedCount));
            if (outcome.FailedCount > 0)
                parts.Add(UiStrings.Format("Failed2", outcome.FailedCount));

            ExecutionFeedback = parts.Count == 0
                ? UiStrings.Get("NoFilesWereWritten")
                : UiStrings.Format("SyncComplete", string.Join(" · ", parts));

            if (_refreshPanesAsync is not null)
                await _refreshPanesAsync().ConfigureAwait(true);

            return outcome;
        }
        catch (OperationCanceledException)
        {
            ExecutionFeedback = UiStrings.Get("SyncCancelled");
            return SyncExecutionResult.Empty;
        }
        finally
        {
            ProgressText = string.Empty;
            IsBusy = false;
        }
    }

    private bool CanApplyPlan() => !IsBusy && Rows.Any(r => r.IsIncluded && r.CanInclude);

    [RelayCommand]
    private void CancelAndClose()
    {
        _compareScope.Cancel();
        _closeRequested();
    }

    private void RebuildPlan(FolderTreeCompareResult comparison)
    {
        _currentPlan = FolderTreeSyncEngine.BuildPlan(comparison, SelectedDirection.Direction);
        Rows.Clear();

        foreach (var item in _currentPlan.Items)
        {
            var isMatch = item.Status is FolderTreeEntryStatus.EqualMetadata or FolderTreeEntryStatus.VerifiedEqual;
            if (isMatch && !ShowUnchanged)
                continue;

            Rows.Add(new FolderSyncRowViewModel(item, UpdateSelectionFooter));
        }

        OnPropertyChanged(nameof(HasRows));
        UpdateSelectionFooter();
    }

    private void UpdateSelectionFooter()
    {
        var selected = Rows.Where(r => r.IsIncluded && r.CanInclude).ToList();
        var totalBytes = selected.Sum(r => r.Item.SourceSizeBytes);
        var conflicts = _currentPlan?.ConflictCount ?? 0;
        var skipped = _currentPlan?.SkippedCount ?? 0;

        var bytesPart = selected.Count > 0 ? $" ({FileSizeFormatter.Format(totalBytes, SizeDisplayMode.Binary, isDirectory: false)})" : string.Empty;
        var conflictText = conflicts == 1 ? UiStrings.Get("SingleConflict") : UiStrings.Format("ConflictCount", conflicts);
        SelectionFooterText = UiStrings.Format(selected.Count == 1 ? "SyncPlanOne" : "SyncPlanOther",
            selected.Count, bytesPart, conflictText, skipped);

        ApplyPlanCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _compareScope.Dispose();
}
