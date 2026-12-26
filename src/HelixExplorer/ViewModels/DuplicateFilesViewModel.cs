using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public enum DuplicateFilesActivity
{
    Idle,
    Scanning,
    Checking,
    Deleting,
}

/// <summary>
/// Scans chosen folders for identical files and lets the user move extra copies to the Recycle Bin.
/// Nothing is selected by a scan, and one location in every group always stays unselected.
/// </summary>
public sealed partial class DuplicateFilesViewModel(
    DuplicateFileFinder finder,
    IFileOperationService fileOperations,
    PaneFileOperationCoordinator deletion,
    FileOperationReporter operationReporter,
    IUserDialogService dialogs,
    ILogger logger,
    Func<SizeDisplayMode> getSizeDisplay,
    Action<string> openLocation,
    Func<Task> refreshPanesAsync,
    Action closeRequested) : ObservableObject, IDisposable
{
    private readonly CancellationTokenScope _scope = new();
    private IReadOnlyList<DuplicateGroupRow> _groups = [];
    private IReadOnlyList<DuplicateIssueRow> _issues = [];
    private int _filesScanned;
    private bool _isUpdatingSelection;

    public ObservableCollection<string> Roots { get; } = [];

    public ResettableObservableCollection<DuplicateRow> Rows { get; } = [];

    [ObservableProperty]
    private string _exclusions = string.Empty;

    [ObservableProperty]
    private bool _includeHidden;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(ShowMessage))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddRootCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveRootCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectExtrasCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSelectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedCommand))]
    private DuplicateFilesActivity _activity;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    private string _summary = string.Empty;

    /// <summary>Explains an empty results area.</summary>
    [ObservableProperty]
    private string _message = "Choose folders, then scan. Files are only read, never changed, during a scan.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    private string _feedback = string.Empty;

    [ObservableProperty]
    private string _selectionText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IssuesToggleLabel))]
    private bool _isShowingIssues;

    public bool IsBusy => Activity != DuplicateFilesActivity.Idle;

    // Once files are being moved, cancellation belongs to the Status Centre like any other operation.
    public bool CanCancel => Activity is DuplicateFilesActivity.Scanning or DuplicateFilesActivity.Checking;

    public bool HasRoots => Roots.Count > 0;

    public bool HasGroups => _groups.Count > 0;

    public bool HasRows => Rows.Count > 0;

    public bool ShowMessage => !HasRows && Activity != DuplicateFilesActivity.Scanning;

    public bool HasSummary => Summary.Length > 0;

    public bool HasFeedback => Feedback.Length > 0;

    public bool HasIssues => _issues.Count > 0;

    public string IssuesToggleLabel => IsShowingIssues
        ? "Show duplicates"
        : $"Show {Count(_issues.Count, "skipped item")}";

    public string RemoveLabel => SelectedCount == 0
        ? $"Move to {UiStrings.RecycleBinName}"
        : $"Move {Count(SelectedCount, "file")} to {UiStrings.RecycleBinName}";

    private int SelectedCount => _groups.Sum(group => group.SelectedPaths.Count);

    /// <summary>Starts from the folder being browsed unless earlier results or work are still on show.</summary>
    public void Prepare(string? folder, bool includeHidden)
    {
        if (IsBusy || HasGroups || HasIssues)
            return;

        IncludeHidden = includeHidden;
        if (folder is not null)
        {
            Roots.Clear();
            Roots.Add(Path.TrimEndingDirectorySeparator(folder));
        }

        RootsChanged();
        UpdateSelection();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AddRootAsync()
    {
        var folder = await dialogs.PickFolderAsync("Choose a folder to scan", Roots.LastOrDefault())
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(folder))
            return;

        folder = Path.TrimEndingDirectorySeparator(folder);
        if (Roots.Contains(folder, PathUtilities.PathComparer))
            return;

        Roots.Add(folder);
        RootsChanged();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RemoveRoot(string root)
    {
        Roots.Remove(root);
        RootsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        var token = _scope.Renew();
        ClearResults();
        Activity = DuplicateFilesActivity.Scanning;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressText = "Looking for files…";

        var options = new DuplicateScanOptions(
            [.. Roots],
            Exclusions.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            IncludeHidden);
        var progress = new Progress<DuplicateScanProgress>(value =>
        {
            if (!token.IsCancellationRequested && Activity == DuplicateFilesActivity.Scanning)
                ShowProgress(value);
        });

        try
        {
            var result = await Task.Run(() => finder.FindAsync(options, progress, token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            _filesScanned = result.FilesScanned;
            _issues = [.. result.Issues.Select(issue => new DuplicateIssueRow(issue))];
            ShowGroups(result.Groups);
        }
        catch (OperationCanceledException)
        {
            Message = "Scan cancelled. No files were changed.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Duplicate file scan failed");
            Message = "The scan could not finish. No files were changed.";
        }
        finally
        {
            Activity = DuplicateFilesActivity.Idle;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (CanCancel)
            _scope.Cancel();
    }

    [RelayCommand]
    private void Close()
    {
        Cancel();
        closeRequested();
    }

    [RelayCommand]
    private void OpenLocation(DuplicateLocationRow row)
    {
        Close();
        openLocation(row.Location.FullPath);
    }

    [RelayCommand]
    private void ToggleIssues()
    {
        IsShowingIssues = !IsShowingIssues;
        ShowRows();
    }

    [RelayCommand(CanExecute = nameof(CanSelectExtras))]
    private void SelectExtras() => UpdateAllGroups(group => group.SelectExtras());

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ClearSelection() => UpdateAllGroups(group => group.ClearSelection());

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task RemoveSelectedAsync()
    {
        Feedback = string.Empty;
        if (operationReporter.HasActive)
        {
            Feedback = UiStrings.UndoBusy;
            return;
        }

        var requests = _groups
            .Where(group => group.SelectedPaths.Count > 0)
            .Select(group => new DuplicateRemovalRequest(group.Group, group.SelectedPaths))
            .ToList();
        var count = SelectedCount;
        var confirmed = await dialogs.ConfirmAsync(
            $"Move {Count(count, "file")} to the {UiStrings.RecycleBinName}?",
            $"At least one copy in every group is kept. Files are checked again first, and any that changed are left "
            + $"in place. Space is freed after you empty the {UiStrings.RecycleBinName}.",
            confirmLabel: RemoveLabel,
            cancelLabel: UiStrings.CancelButton,
            destructive: true).ConfigureAwait(true);
        if (!confirmed || IsBusy)
            return;

        var token = _scope.Renew();
        try
        {
            Activity = DuplicateFilesActivity.Checking;
            IsProgressIndeterminate = true;
            ProgressText = $"Checking {Count(count, "file")} again…";

            var check = await Task.Run(() => finder.CheckRemovalAsync(requests, token), token).ConfigureAwait(true);
            var recyclable = new List<string>();
            foreach (var path in check.Approved)
            {
                token.ThrowIfCancellationRequested();

                // Without this, the shell would delete the file permanently on drives that have no bin.
                if (await fileOperations.CanMoveToRecycleBinAsync(path, token).ConfigureAwait(true))
                    recyclable.Add(path);
            }

            token.ThrowIfCancellationRequested();
            if (operationReporter.HasActive)
            {
                Feedback = UiStrings.UndoBusy;
                return;
            }

            if (recyclable.Count > 0)
            {
                Activity = DuplicateFilesActivity.Deleting;
                ProgressText = UiStrings.DeletingItems;
                await deletion.DeleteAsync(recyclable, permanently: false, refreshPanesAsync, _ => { })
                    .ConfigureAwait(true);
            }

            var deleted = await Task.Run(() => recyclable.Where(path => !File.Exists(path)).ToHashSet(StringComparer.Ordinal))
                .ConfigureAwait(true);
            var unconfirmed = check.Rejected.ToHashSet(StringComparer.Ordinal);
            ShowGroups([.. _groups
                .Select(group => group.Group.Without(deleted, unconfirmed))
                .OfType<DuplicateGroup>()]);
            Feedback = DescribeOutcome(
                deleted.Count,
                changed: requests.Sum(request => request.Paths.Count(unconfirmed.Contains)),
                unsupported: check.Approved.Count - recyclable.Count,
                failed: recyclable.Count - deleted.Count);
        }
        catch (OperationCanceledException)
        {
            Feedback = "Cancelled. No files were moved.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Moving duplicate files failed");
            Feedback = "The files could not be checked. Scan again before moving them.";
        }
        finally
        {
            Activity = DuplicateFilesActivity.Idle;
        }
    }

    public void Dispose() => _scope.Dispose();

    private bool IsIdle() => !IsBusy;

    private bool CanScan() => !IsBusy && HasRoots;

    private bool CanSelectExtras() => !IsBusy && _groups.Any(group => group.Group.ReclaimableBytes > 0);

    private bool HasSelection() => !IsBusy && _groups.Any(group => group.SelectedPaths.Count > 0);

    private void RootsChanged()
    {
        OnPropertyChanged(nameof(HasRoots));
        ScanCommand.NotifyCanExecuteChanged();
    }

    private void ShowProgress(DuplicateScanProgress value)
    {
        IsProgressIndeterminate = value.FilesToVerify == 0;
        ProgressValue = value.VerifiedFraction;
        ProgressText = value.FilesToVerify == 0
            ? $"Looking for files… {value.FilesScanned:N0} found"
            : $"Comparing contents… {value.FilesVerified:N0} of {Count(value.FilesToVerify, "file")}";
    }

    private void ClearResults()
    {
        _groups = [];
        _issues = [];
        Summary = string.Empty;
        Feedback = string.Empty;
        ShowDuplicateRows();
    }

    private void ShowGroups(IReadOnlyList<DuplicateGroup> groups)
    {
        _groups = [.. groups.Select(group => new DuplicateGroupRow(group, FormatSize, OnGroupSelectionChanged))];

        var scanned = $"{Count(_filesScanned, "file")} scanned";
        Summary = _groups.Count == 0
            ? scanned
            : $"{Count(_groups.Count, "group")} of identical files · up to "
              + $"{FormatSize(groups.Sum(group => group.ReclaimableBytes))} reclaimable · {scanned}";
        Message = HasIssues
            ? "No duplicates were found in the files that could be checked."
            : "No duplicates found.";
        ShowDuplicateRows();
    }

    private void ShowDuplicateRows()
    {
        IsShowingIssues = false;
        ShowRows();
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IssuesToggleLabel));
        UpdateSelection();
    }

    private void ShowRows()
    {
        Rows.ResetTo(IsShowingIssues
            ? _issues
            : [.. _groups.SelectMany(group => group.Locations.Prepend<DuplicateRow>(group))]);
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ShowMessage));
    }

    private void UpdateAllGroups(Action<DuplicateGroupRow> update)
    {
        _isUpdatingSelection = true;
        foreach (var group in _groups)
            update(group);
        _isUpdatingSelection = false;
        UpdateSelection();
    }

    private void OnGroupSelectionChanged(DuplicateGroupRow group)
    {
        if (!_isUpdatingSelection)
            UpdateSelection();
    }

    private void UpdateSelection()
    {
        SelectionText = SelectedCount == 0
            ? "No files selected"
            : $"{Count(SelectedCount, "file")} selected · about "
              + $"{FormatSize(_groups.Sum(group => group.SelectedFreedBytes))} reclaimable";
        OnPropertyChanged(nameof(RemoveLabel));
        SelectExtrasCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    private string FormatSize(long bytes) => FileSizeFormatter.Format(bytes, getSizeDisplay(), isDirectory: false);

    private static string DescribeOutcome(int moved, int changed, int unsupported, int failed)
    {
        var parts = new List<string>
        {
            moved == 0
                ? "No files were moved."
                : $"Moved {Count(moved, "file")} to the {UiStrings.RecycleBinName}.",
        };
        if (changed > 0)
            parts.Add($"{Count(changed, "file")} left in place because the contents or remaining copies changed.");
        if (unsupported > 0)
            parts.Add($"{Count(unsupported, "file")} left in place because the {UiStrings.RecycleBinName} is not available there.");
        if (failed > 0)
            parts.Add($"{Count(failed, "file")} could not be moved.");
        return string.Join(" ", parts);
    }

    private static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? string.Empty : "s")}";
}
