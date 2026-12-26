using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed record ArchiveIssueRow(string Path, string Reason);

public sealed record ArchiveComparisonRow(string Path, string Status, string Detail, bool IsDifference);

/// <summary>
/// Tests an existing archive and compares its members with a folder. Neither check starts until it is
/// requested, and neither extracts or changes any file.
/// </summary>
public sealed partial class ArchiveCheckViewModel : ObservableObject, IDisposable
{
    private readonly IArchiveProvider _archives;
    private readonly ArchiveFolderComparer _comparer;
    private readonly IUserDialogService _dialogs;
    private readonly FileOperationReporter _reporter;
    private readonly ILogger _logger;
    private readonly Action _closeRequested;
    private readonly CancellationTokenScope _testScope = new();
    private readonly CancellationTokenScope _compareScope = new();

    private IReadOnlyList<ArchiveComparisonRow> _allRows = [];
    private int _session;

    public ArchiveCheckViewModel(
        IArchiveProvider archives,
        IUserDialogService dialogs,
        FileOperationReporter reporter,
        ILogger logger,
        Action closeRequested)
    {
        _archives = archives;
        _comparer = new ArchiveFolderComparer(archives);
        _dialogs = dialogs;
        _reporter = reporter;
        _logger = logger;
        _closeRequested = closeRequested;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArchiveName))]
    private string _archivePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompareFolder))]
    [NotifyCanExecuteChangedFor(nameof(TestIntegrityCommand))]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChooseFolderCommand))]
    private ArchiveInspectionSupport _support = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestIntegrityCommand))]
    private bool _isTesting;

    [ObservableProperty]
    private double _testProgress;

    [ObservableProperty]
    private string _testProgressText = string.Empty;

    [ObservableProperty]
    private ArchiveOutcome? _integrityOutcome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIssues))]
    private IReadOnlyList<ArchiveIssueRow> _issues = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private string _folderPath = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChooseFolderCommand))]
    private bool _isComparing;

    [ObservableProperty]
    private string _compareProgressText = string.Empty;

    [ObservableProperty]
    private ArchiveOutcome? _comparisonOutcome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    private IReadOnlyList<ArchiveComparisonRow> _rows = [];

    [ObservableProperty]
    private bool _showMatches;

    [ObservableProperty]
    private bool _hasMatches;

    public string ArchiveName => Path.GetFileName(ArchivePath);

    public bool HasIssues => Issues.Count > 0;

    public bool HasRows => Rows.Count > 0;

    public bool HasFolder => FolderPath.Length > 0;

    public bool CanCompareFolder => Support.CanCompare;

    partial void OnShowMatchesChanged(bool value) => ApplyRowFilter();

    /// <param name="suggestedFolder">Offered as the comparison folder when it exists.</param>
    public async Task PrepareAsync(string archivePath, string? suggestedFolder)
    {
        CancelChecks();
        var session = ++_session;
        ArchivePath = archivePath;
        Support = _archives.GetInspectionSupport(archivePath);
        IntegrityOutcome = null;
        Issues = [];
        FolderPath = string.Empty;
        ShowMatches = false;
        ClearComparison();

        if (suggestedFolder is null || !Support.CanCompare)
            return;

        var exists = await Task.Run(() => Directory.Exists(suggestedFolder)).ConfigureAwait(true);
        if (exists && session == _session && !HasFolder)
            FolderPath = suggestedFolder;
    }

    public void CancelChecks()
    {
        _testScope.Cancel();
        _compareScope.Cancel();
    }

    [RelayCommand]
    private void Close()
    {
        CancelChecks();
        _closeRequested();
    }

    private bool CanTestIntegrity() => Support.CanTestIntegrity && !IsTesting;

    [RelayCommand(CanExecute = nameof(CanTestIntegrity))]
    private async Task TestIntegrityAsync()
    {
        Issues = [];
        if (_reporter.HasActive)
        {
            IntegrityOutcome = new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveIncompleteTitle, UiStrings.ArchiveOperationBusy);
            return;
        }

        var session = _session;
        var path = ArchivePath;
        var name = ArchiveName;
        IntegrityOutcome = null;
        TestProgress = 0;
        TestProgressText = string.Empty;
        IsTesting = true;
        _reporter.Begin(FileOperationKind.Copy, totalItems: 0, UiStrings.VerifyingNamedArchive(name));
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_testScope.Renew(), _reporter.CancellationToken);
            var progress = new Progress<ArchiveOperationProgress>(ReportTestProgress);
            var report = await _archives.TestIntegrityAsync(path, progress, _reporter, linked.Token).ConfigureAwait(true);
            var issues = report.Issues.Select(issue => new ArchiveIssueRow(issue.MemberPath ?? UiStrings.WholeArchive, issue.Reason)).ToArray();
            ReportTestResult(name, report, issues);
            if (session != _session)
                return;

            IntegrityOutcome = DescribeIntegrity(report);
            Issues = issues;
        }
        catch (OperationCanceledException)
        {
            _reporter.Cancelled(UiStrings.ArchiveTestStopped(name));
            if (session == _session)
                IntegrityOutcome = new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveTestStoppedTitle, UiStrings.ArchiveTestStoppedDetail);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void StopTest() => _testScope.Cancel();

    private bool CanChooseFolder() => Support.CanCompare && !IsComparing;

    [RelayCommand(CanExecute = nameof(CanChooseFolder))]
    private async Task ChooseFolderAsync()
    {
        var session = _session;
        var initial = HasFolder ? FolderPath : Path.GetDirectoryName(ArchivePath);
        var folder = await _dialogs.PickFolderAsync(UiStrings.ArchiveChooseComparisonFolder, initial).ConfigureAwait(true);
        if (string.IsNullOrEmpty(folder) || session != _session)
            return;

        FolderPath = folder;
        await CompareAsync().ConfigureAwait(true);
    }

    private bool CanCompare() => Support.CanCompare && HasFolder && !IsComparing;

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        var session = _session;
        var token = _compareScope.Renew();
        ClearComparison();
        IsComparing = true;
        try
        {
            var progress = new Progress<FolderTreeCompareProgress>(value =>
            {
                if (session == _session)
                    CompareProgressText = value.CurrentRelativePath;
            });
            var archive = ArchivePath;
            var folder = FolderPath;
            var (comparison, rows) = await Task.Run(async () =>
            {
                var result = await _comparer.CompareAsync(archive, folder, progress, token).ConfigureAwait(false);
                return (result, result.Tree.Entries.Select(CreateRow).ToArray());
            }, token).ConfigureAwait(true);
            if (session != _session)
                return;

            _allRows = rows;
            HasMatches = comparison.Tree.MetadataEqualCount > 0;
            ComparisonOutcome = DescribeComparison(comparison);
            ApplyRowFilter();
        }
        catch (OperationCanceledException)
        {
            if (session == _session)
                ComparisonOutcome = new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveComparisonStoppedTitle, UiStrings.ArchiveComparisonStoppedDetail);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not compare the archive with a folder");
            if (session == _session)
            {
                var isAccessFailure = ex is UnauthorizedAccessException or (IOException and not EndOfStreamException);
                ComparisonOutcome = new(ArchiveOutcomeKind.Failed, UiStrings.ArchiveComparisonFailedTitle,
                    isAccessFailure ? FileSystemErrorMessages.DescribeFileOperation(ex) : UiStrings.ArchiveUnreadable);
            }
        }
        finally
        {
            IsComparing = false;
        }
    }

    [RelayCommand]
    private void StopComparison() => _compareScope.Cancel();

    public void Dispose()
    {
        _testScope.Dispose();
        _compareScope.Dispose();
    }

    private void ReportTestProgress(ArchiveOperationProgress value)
    {
        if (!IsTesting || _reporter.IsCancelling)
            return;

        TestProgress = value.TotalBytes > 0 ? Math.Clamp((double)value.ProcessedBytes / value.TotalBytes, 0, 1) : 0;
        TestProgressText = value.CurrentPath;
        _reporter.Report(new FileOperationProgress(0, 0, value.CurrentPath, FileOperationKind.Copy, value.ProcessedBytes, value.TotalBytes));
    }

    private void ReportTestResult(string name, ArchiveIntegrityReport report, ArchiveIssueRow[] issues)
    {
        if (report.Status == ArchiveIntegrityStatus.Verified)
        {
            _reporter.Complete(FileOperationKind.Copy, report.VerifiedFiles, UiStrings.ArchiveTestPassed(name));
            return;
        }

        var details = issues.Select(issue => $"{issue.Path}: {issue.Reason}").ToArray();
        _reporter.CompletePartial(
            FileOperationKind.Copy,
            report.VerifiedFiles,
            report.DamagedFiles + report.UncheckedFiles,
            report.Status == ArchiveIntegrityStatus.Damaged ? UiStrings.ArchiveTestDamaged(name) : UiStrings.ArchiveTestIncomplete(name),
            details);
    }

    private static ArchiveOutcome DescribeIntegrity(ArchiveIntegrityReport report) => report.Status switch
    {
        ArchiveIntegrityStatus.Verified => new(ArchiveOutcomeKind.Passed, UiStrings.ArchiveVerifiedTitle, UiStrings.ArchiveVerifiedDetail(report.VerifiedFiles)),
        ArchiveIntegrityStatus.Damaged => new(ArchiveOutcomeKind.Failed, UiStrings.ArchiveDamagedTitle,
            UiStrings.ArchiveCounts(report.VerifiedFiles, report.DamagedFiles, report.UncheckedFiles)),
        _ => new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveIncompleteTitle,
            UiStrings.ArchiveCounts(report.VerifiedFiles, report.DamagedFiles, report.UncheckedFiles)),
    };

    private static ArchiveOutcome DescribeComparison(ArchiveFolderComparison comparison)
    {
        var tree = comparison.Tree;
        var unread = tree.InaccessibleCount + tree.CycleSkippedCount + comparison.RepeatedPaths;
        var differences = tree.SizeMismatchCount + tree.LeftOnlyCount + tree.RightOnlyCount + tree.ConflictCount;
        if (tree.Entries.Count == 0)
            return new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveNothingToCompareTitle, UiStrings.ArchiveNothingToCompareDetail);

        var details = new List<string>(3);
        if (differences > 0 || unread > 0)
            details.Add(UiStrings.ArchiveComparisonCounts(tree.MetadataEqualCount, tree.SizeMismatchCount + tree.ConflictCount, tree.LeftOnlyCount, tree.RightOnlyCount));
        else
            details.Add(UiStrings.ArchiveMatchesDetail(tree.MetadataEqualCount));
        if (unread > 0)
            details.Add(UiStrings.ArchiveComparisonUnread(unread));
        if (comparison.ComparedInside is { } inside)
            details.Add(UiStrings.ArchiveComparedInside(inside));

        var detail = string.Join(Environment.NewLine, details);
        if (differences > 0)
            return new(ArchiveOutcomeKind.Failed, UiStrings.ArchiveDiffersTitle(differences), detail);
        return unread > 0
            ? new(ArchiveOutcomeKind.Unconfirmed, UiStrings.ArchiveComparisonIncompleteTitle, detail)
            : new(ArchiveOutcomeKind.Passed, UiStrings.ArchiveMatchesTitle, detail);
    }

    private static ArchiveComparisonRow CreateRow(FolderTreeEntryComparison entry)
    {
        var archiveSize = Size(entry.Left);
        var folderSize = Size(entry.Right);
        return entry.Status switch
        {
            FolderTreeEntryStatus.EqualMetadata => new(entry.RelativePath, UiStrings.ArchiveStatusSame, archiveSize, IsDifference: false),
            FolderTreeEntryStatus.LeftOnly => new(entry.RelativePath, UiStrings.ArchiveStatusArchiveOnly, archiveSize, IsDifference: true),
            FolderTreeEntryStatus.RightOnly => new(entry.RelativePath, UiStrings.ArchiveStatusFolderOnly, folderSize, IsDifference: true),
            FolderTreeEntryStatus.SizeMismatch => new(entry.RelativePath, UiStrings.ArchiveStatusDifferent, UiStrings.ArchiveSizes(archiveSize, folderSize), IsDifference: true),
            FolderTreeEntryStatus.Conflict => new(entry.RelativePath, UiStrings.ArchiveStatusConflict, string.Empty, IsDifference: true),
            _ => new(entry.RelativePath, UiStrings.ArchiveStatusUnread, string.Empty, IsDifference: true),
        };

        static string Size(FolderTreeEntrySide? side) => side is null ? string.Empty : FileSizeFormatter.FormatBinary(side.SizeBytes);
    }

    private void ApplyRowFilter() => Rows = ShowMatches ? _allRows : [.. _allRows.Where(row => row.IsDifference)];

    private void ClearComparison()
    {
        _allRows = [];
        Rows = [];
        HasMatches = false;
        ComparisonOutcome = null;
        CompareProgressText = string.Empty;
    }
}