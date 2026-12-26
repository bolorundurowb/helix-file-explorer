using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ArchiveCheckViewModelTests : IDisposable
{
    private readonly ArchiveWorkspace _workspace = new();
    private readonly FileOperationReporter _reporter = new();
    private readonly ArchiveCheckViewModel _check;

    public ArchiveCheckViewModelTests()
        => _check = new ArchiveCheckViewModel(_workspace.Archives, new FolderPickerDialogs(_workspace.PathTo("Coastal survey")), _reporter,
            NullLogger.Instance, () => { });

    public void Dispose()
    {
        _check.Dispose();
        _reporter.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public async Task PrepareAsync_shouldNotStartAnyCheck()
    {
        var archive = await _workspace.CreateArchiveAsync();

        await _check.PrepareAsync(archive, _workspace.PathTo("Coastal survey"));

        _check.FolderPath.Must().Be(_workspace.PathTo("Coastal survey"));
        _check.IntegrityOutcome.Must().BeNull();
        _check.ComparisonOutcome.Must().BeNull();
        _reporter.HasActive.Must().BeFalse();
    }

    [Fact]
    public async Task PrepareAsync_shouldDisableTheComparisonWithAReason_whenTheArchiveHoldsOneCompressedFile()
    {
        _workspace.Write("Notes.gz", "placeholder");

        await _check.PrepareAsync(_workspace.PathTo("Notes.gz"), _workspace.PathTo("Coastal survey"));

        _check.CanCompareFolder.Must().BeFalse();
        _check.Support.ComparisonLimitation.Must().NotBeNullOrEmpty();
        _check.ChooseFolderCommand.CanExecute(null).Must().BeFalse();
        _check.TestIntegrityCommand.CanExecute(null).Must().BeTrue();
    }

    [Fact]
    public async Task TestIntegrityCommand_shouldReportSuccess_whenEveryChecksumMatches()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), null);

        await _check.TestIntegrityCommand.ExecuteAsync(null);

        _check.IntegrityOutcome!.IsPassed.Must().BeTrue();
        _check.HasIssues.Must().BeFalse();
        _reporter.Completed.Single().Succeeded.Must().BeTrue();
    }

    [Fact]
    public async Task TestIntegrityCommand_shouldNameTheDamagedFile_whenTheArchiveIsCorrupt()
    {
        var archive = await _workspace.CreateArchiveAsync();
        ArchiveWorkspace.Corrupt(archive);
        await _check.PrepareAsync(archive, null);

        await _check.TestIntegrityCommand.ExecuteAsync(null);

        _check.IntegrityOutcome!.IsFailed.Must().BeTrue();
        _check.Issues.Single().Path.Must().EndWith("Measurements.csv");
        _reporter.Completed.Single().Failed.Must().BeTrue();
    }

    [Fact]
    public async Task TestIntegrityCommand_shouldNotClaimSuccess_whenTheFormatHasNoChecksums()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync("Coastal survey.tar", ArchiveFormat.Tar), null);

        await _check.TestIntegrityCommand.ExecuteAsync(null);

        _check.IntegrityOutcome!.IsUnconfirmed.Must().BeTrue();
        _reporter.Completed.Single().Succeeded.Must().BeFalse();
    }

    [Fact]
    public async Task TestIntegrityCommand_shouldReportAnUnknownCondition_whenTheTestIsStopped()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), null);
        _reporter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileOperationReporter.ActiveTitle))
                _reporter.CancelOperationCommand.Execute(null);
        };

        await _check.TestIntegrityCommand.ExecuteAsync(null);

        _check.IntegrityOutcome!.Title.Must().Be(UiStrings.ArchiveTestStoppedTitle);
        _check.IntegrityOutcome.IsUnconfirmed.Must().BeTrue();
        _reporter.Completed.Single().Cancelled.Must().BeTrue();
    }

    [Fact]
    public async Task TestIntegrityCommand_shouldLeaveTheRunningOperationAlone_whenStatusCentreIsBusy()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), null);
        _reporter.Begin(FileOperationKind.Copy, 1, "Copying");

        await _check.TestIntegrityCommand.ExecuteAsync(null);

        _check.IntegrityOutcome!.Detail.Must().Be(UiStrings.ArchiveOperationBusy);
        _reporter.HasActive.Must().BeTrue();
        _reporter.HasCompleted.Must().BeFalse();
    }

    [Fact]
    public async Task ChooseFolderCommand_shouldCompareWithTheChosenFolder()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), null);

        await _check.ChooseFolderCommand.ExecuteAsync(null);

        _check.ComparisonOutcome!.IsPassed.Must().BeTrue();
        _check.HasRows.Must().BeFalse();
        _check.HasMatches.Must().BeTrue();
    }

    [Fact]
    public async Task CompareCommand_shouldListEachDifference_whenTheFolderWasModified()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), _workspace.PathTo("Coastal survey"));
        _workspace.Write("Coastal survey/Read me.txt", "Shorter");
        _workspace.Write("Coastal survey/New.txt", "New");
        File.Delete(_workspace.PathTo("Coastal survey/Maps/Dunes.svg"));

        await _check.CompareCommand.ExecuteAsync(null);

        _check.ComparisonOutcome!.IsFailed.Must().BeTrue();
        _check.Rows.Select(row => $"{Path.GetFileName(row.Path)}: {row.Status}").Must().BeEquivalentTo(
        [
            $"Read me.txt: {UiStrings.ArchiveStatusDifferent}",
            $"New.txt: {UiStrings.ArchiveStatusFolderOnly}",
            $"Dunes.svg: {UiStrings.ArchiveStatusArchiveOnly}",
        ]);
    }

    [Fact]
    public async Task ShowMatches_shouldAddMatchingFilesToTheList()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), _workspace.PathTo("Coastal survey"));
        await _check.CompareCommand.ExecuteAsync(null);

        _check.ShowMatches = true;

        _check.Rows.Count.Must().Be(4);
    }

    [Fact]
    public async Task CompareCommand_shouldReportFailure_whenTheFolderNoLongerExists()
    {
        await _check.PrepareAsync(await _workspace.CreateArchiveAsync(), _workspace.PathTo("Coastal survey"));
        Directory.Delete(_workspace.PathTo("Coastal survey"), recursive: true);

        await _check.CompareCommand.ExecuteAsync(null);

        _check.ComparisonOutcome!.IsFailed.Must().BeTrue();
        _check.ComparisonOutcome.Title.Must().Be(UiStrings.ArchiveComparisonFailedTitle);
        _check.HasRows.Must().BeFalse();
    }
}