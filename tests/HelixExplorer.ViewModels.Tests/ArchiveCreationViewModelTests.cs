using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ArchiveCreationViewModelTests : IDisposable
{
    private readonly ArchiveWorkspace _workspace = new();
    private readonly FileOperationReporter _reporter = new();
    private readonly FileOperationHistory _history = new();
    private readonly ArchiveCreationViewModel _creation;
    private int _closeCount;

    public ArchiveCreationViewModelTests()
        => _creation = new ArchiveCreationViewModel(_workspace.Archives, _workspace, new FolderPickerDialogs(), _reporter, _history,
            NullLogger.Instance, () => _closeCount++);

    public void Dispose()
    {
        _reporter.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public void Formats_shouldExplainTheFormatsThatCannotBeCreated()
    {
        var unavailable = _creation.Formats.Where(format => !format.IsAvailable).ToArray();

        unavailable.Select(format => format.Label).Must().BeEquivalentTo(["7z", "RAR"]);
        unavailable.All(format => !string.IsNullOrEmpty(format.Limitation)).Must().BeTrue();
    }

    [Fact]
    public async Task PrepareAsync_shouldSuggestAFreeName_whenTheArchiveAlreadyExists()
    {
        _workspace.Write("Coastal survey.zip", "existing");

        await PrepareAsync();

        _creation.FileName.Must().NotBe("Coastal survey.zip");
        _creation.FileName.Must().StartWith("Coastal survey");
        File.Exists(_workspace.PathTo(_creation.FileName)).Must().BeFalse();
    }

    [Fact]
    public async Task SelectedFormat_shouldExplainAndDisableOptions_whenTheFormatIsTar()
    {
        await PrepareAsync();

        Select("TAR");

        _creation.CanChooseLevel.Must().BeFalse();
        _creation.LevelLimitation.Must().NotBeNull();
        _creation.ShouldVerify.Must().BeFalse();
        _creation.VerificationLimitation.Must().NotBeNull();
        _creation.FileName.Must().EndWith(".tar");
    }

    [Fact]
    public async Task SelectedFormat_shouldRestoreTheChosenOptions_whenLeavingAFormatWithFixedOptions()
    {
        await PrepareAsync();
        _creation.SelectedLevel = _creation.Levels.Single(level => level.Level == ArchiveCompressionLevel.Smallest);
        Select("TAR");

        Select("ZIP");

        _creation.ShouldVerify.Must().BeTrue();
        _creation.SelectedLevel!.Level.Must().Be(ArchiveCompressionLevel.Smallest);
    }

    [Theory]
    [InlineData("ZIP", "Notes.zip", true)]
    [InlineData("TAR.GZ", "Notes.tar.gz", true)]
    [InlineData("TAR", "Notes.tar", false)]
    public async Task CreateCommand_shouldSaveTheArchiveAndRecordUndo(string format, string fileName, bool isVerified)
    {
        await PrepareAsync();
        Select(format);
        _creation.Name = "Notes";

        await CreateAsync();

        var members = await _workspace.Archives.ListMembersAsync(_workspace.PathTo(fileName));
        var entry = _reporter.Completed.Single();
        members.Count(member => !member.IsDirectory).Must().Be(4);
        entry.Succeeded.Must().BeTrue();
        entry.CanUndo.Must().BeTrue();
        entry.Message.EndsWith("verified its contents", StringComparison.Ordinal).Must().Be(isVerified);
        _history.CanUndo.Must().BeTrue();
        _closeCount.Must().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad/name")]
    public async Task CreateCommand_shouldKeepTheDialogueOpenWithAnError_whenTheNameIsInvalid(string name)
    {
        await PrepareAsync();
        _creation.Name = name;

        await CreateAsync();

        _creation.Error.Must().NotBeNullOrEmpty();
        _closeCount.Must().Be(0);
        _reporter.HasCompleted.Must().BeFalse();
    }

    [Fact]
    public async Task CreateCommand_shouldRefuse_whenTheArchiveWouldReplaceItsOwnSource()
    {
        var source = await _workspace.CreateArchiveAsync("Source.zip");
        await _creation.PrepareAsync([source], _workspace.Root, () => Task.CompletedTask);
        _creation.Name = "Source";

        await CreateAsync();

        _creation.Error.Must().Be(UiStrings.ArchiveNameIsSource);
        _creation.IsConfirmingReplacement.Must().BeFalse();
    }

    [Fact]
    public async Task CreateCommand_shouldAskBeforeReplacingAnExistingArchive()
    {
        _workspace.Write("Existing.zip", "existing");
        await PrepareAsync();
        _creation.Name = "Existing";

        await CreateAsync();

        _creation.IsConfirmingReplacement.Must().BeTrue();
        _closeCount.Must().Be(0);
        File.ReadAllText(_workspace.PathTo("Existing.zip")).Must().Be("existing");
    }

    [Fact]
    public async Task CreateCommand_shouldReplaceWithoutOfferingUndo_whenTheReplacementIsConfirmed()
    {
        _workspace.Write("Existing.zip", "existing");
        await PrepareAsync();
        _creation.Name = "Existing";
        await CreateAsync();

        await CreateAsync();

        var report = await _workspace.Archives.TestIntegrityAsync(_workspace.PathTo("Existing.zip"));
        report.Status.Must().Be(ArchiveIntegrityStatus.Verified);
        _reporter.Completed.Single().CanUndo.Must().BeFalse();
        _history.CanUndo.Must().BeFalse();
    }

    [Fact]
    public async Task CreateCommand_shouldKeepTheExistingArchive_whenCreationFails()
    {
        _workspace.Write("Existing.zip", "existing");
        await PrepareAsync();
        _creation.Name = "Existing";
        await CreateAsync();
        Directory.Delete(_workspace.PathTo("Coastal survey"), recursive: true);

        await CreateAsync();

        var entry = _reporter.Completed.Single();
        entry.Failed.Must().BeTrue();
        entry.ErrorDetails.Must().Contain(UiStrings.ExistingArchiveUnchanged);
        File.ReadAllText(_workspace.PathTo("Existing.zip")).Must().Be("existing");
        Directory.GetFiles(_workspace.Root).Length.Must().Be(2);
    }

    [Fact]
    public async Task CreateCommand_shouldLeaveNothingBehind_whenTheOperationIsCancelled()
    {
        await PrepareAsync();
        _creation.Name = "Cancelled";
        _reporter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileOperationReporter.ActiveDestinationPath))
                _reporter.CancelOperationCommand.Execute(null);
        };

        await CreateAsync();

        _reporter.Completed.Single().Cancelled.Must().BeTrue();
        _history.CanUndo.Must().BeFalse();
        Directory.GetFiles(_workspace.Root).Select(Path.GetFileName).Must().BeEquivalentTo(["Budget.csv"]);
    }

    [Fact]
    public async Task DismissCommand_shouldReturnToTheOptionsFirst_whenConfirmingReplacement()
    {
        _workspace.Write("Existing.zip", "existing");
        await PrepareAsync();
        _creation.Name = "Existing";
        await CreateAsync();

        _creation.DismissCommand.Execute(null);

        _creation.IsConfirmingReplacement.Must().BeFalse();
        _closeCount.Must().Be(0);
    }

    private Task PrepareAsync()
        => _creation.PrepareAsync([_workspace.PathTo("Coastal survey")], _workspace.Root, () => Task.CompletedTask);

    private void Select(string label) => _creation.SelectedFormat = _creation.Formats.Single(format => format.Label == label);

    private async Task CreateAsync()
    {
        await _creation.CreateCommand.ExecuteAsync(null);
        await _creation.PendingCreation;
    }
}