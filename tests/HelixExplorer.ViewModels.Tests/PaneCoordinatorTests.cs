using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels.Pane;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public class PaneSelectionModelTests
{
    private static IReadOnlyList<EntryItemViewModel> CreateEntries(int count)
    {
        var entries = new List<EntryItemViewModel>(count);
        for (var i = 0; i < count; i++)
        {
            var path = $@"C:\folder\file{i}.txt";
            entries.Add(new EntryItemViewModel(
                new FileSystemEntry(path, $"file{i}.txt", false, 10, DateTime.UtcNow, ".txt"),
                showFileExtensions: true));
        }

        return entries;
    }

    [Fact]
    public void SelectRange_SelectsInclusiveSpan()
    {
        var entries = CreateEntries(5);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[1], entries);
        model.SelectRange(entries[3], entries);

        model.SelectedCount.Must().Be(3);
        model.SelectedEntries[0].Must().Be(entries[1]);
        model.SelectedEntries[^1].Must().Be(entries[3]);
    }

    [Fact]
    public void SelectRange_RepeatedExtensionsPreserveOriginalAnchorAndActiveEndpoint()
    {
        var entries = CreateEntries(6);
        var model = new PaneSelectionModel();

        model.SelectSingle(entries[2], entries);
        model.SelectRange(entries[5], entries);
        model.SelectRange(entries[4], entries);
        model.SelectRange(entries[1], entries);

        model.SelectedCount.Must().Be(2);
        model.SelectedEntries[0].Must().Be(entries[1]);
        model.SelectedEntries[1].Must().Be(entries[2]);
        model.SelectedEntry.Must().Be(entries[1]);
    }

    [Fact]
    public void SelectByBounds_AdditiveKeepsExistingSelection()
    {
        var entries = CreateEntries(4);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[0], entries);
        model.SelectByBounds([entries[2], entries[3]], entries, additive: true);

        model.SelectedCount.Must().Be(3);
        model.SelectedEntries.Must().Contain(entries[0]);
        model.SelectedEntries.Must().Contain(entries[2]);
        model.SelectedEntries.Must().Contain(entries[3]);
    }

    [Fact]
    public void SelectByBounds_NonAdditiveReplacesSelectionAndAnchorsRangeAtFirstHit()
    {
        var entries = CreateEntries(5);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[0], entries);

        model.SelectByBounds([entries[1], entries[2]], entries, additive: false);
        model.SelectRange(entries[4], entries);

        model.SelectedCount.Must().Be(4);
        model.SelectedEntries.Must().NotContain(entries[0]);
        model.SelectedEntries[0].Must().Be(entries[1]);
        model.SelectedEntries[^1].Must().Be(entries[4]);
    }

    [Fact]
    public void SelectAll_SelectsEveryEntry()
    {
        var entries = CreateEntries(3);
        var model = new PaneSelectionModel();
        model.SelectAll(entries);

        model.SelectedCount.Must().Be(3);
    }

    [Fact]
    public void Clear_EmptiesSelectionAndResetsAnchor()
    {
        var entries = CreateEntries(4);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[1], entries);
        model.SelectRange(entries[3], entries);

        model.Clear();

        model.SelectedCount.Must().Be(0);
        model.SelectedEntry.Must().BeNull();

        model.SelectRange(entries[2], entries);
        model.SelectedCount.Must().Be(1);
        model.SelectedEntries.Must().Contain(entries[2]);
    }

    [Fact]
    public void Invert_SelectsUnselectedEntriesOnly()
    {
        var entries = CreateEntries(4);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[0], entries);
        model.Toggle(entries[2], entries);

        model.Invert(entries);

        model.SelectedCount.Must().Be(2);
        model.SelectedEntries.Must().Contain(entries[1]);
        model.SelectedEntries.Must().Contain(entries[3]);
        model.SelectedEntries.Must().NotContain(entries[0]);
        model.SelectedEntries.Must().NotContain(entries[2]);
    }

    [Fact]
    public void Toggle_Off_ReanchorsSoSubsequentShiftClickSelectsFromRemainingSelection()
    {
        var entries = CreateEntries(5);
        var model = new PaneSelectionModel();

        model.SelectSingle(entries[1], entries);
        model.Toggle(entries[2], entries);
        model.Toggle(entries[3], entries);
        model.SelectedCount.Must().Be(3);

        model.Toggle(entries[2], entries);
        model.SelectedCount.Must().Be(2);
        model.SelectedEntries.Must().NotContain(entries[2]);

        model.SelectRange(entries[4], entries);

        model.SelectedCount.Must().Be(4);
        model.SelectedEntries.Must().Contain(entries[1]);
        model.SelectedEntries.Must().Contain(entries[2]);
        model.SelectedEntries.Must().Contain(entries[3]);
        model.SelectedEntries.Must().Contain(entries[4]);
    }

    [Fact]
    public void SelectRange_ExtendingOneItemAtATime_KeepsCollectionChurnLinear()
    {
        const int steps = 200;
        var entries = CreateEntries(steps + 1);
        var model = new PaneSelectionModel();

        var mutations = 0;
        var selectionChanges = 0;
        model.SelectedEntries.CollectionChanged += (_, _) => mutations++;
        model.SelectionChanged += (_, _) => selectionChanges++;

        model.SelectSingle(entries[0], entries);
        var baselineMutations = mutations;
        var baselineChanges = selectionChanges;

        for (var i = 1; i <= steps; i++)
            model.SelectRange(entries[i], entries);

        model.SelectedCount.Must().Be(steps + 1);
        (selectionChanges - baselineChanges).Must().Be(steps);

        // Rebuilding the whole range per keystroke cost ~steps²/2 mutations; a delta costs ~1 each.
        ((mutations - baselineMutations) <= steps * 2).Must().BeTrue();
    }

    [Fact]
    public void SelectRange_ExtendContractReverse_KeepsIsSelectedFlagsExact()
    {
        var entries = CreateEntries(10);
        var model = new PaneSelectionModel();

        model.SelectSingle(entries[4], entries);
        AssertFlagsMatchSelection(model, entries);

        model.SelectRange(entries[8], entries);
        AssertFlagsMatchSelection(model, entries);

        model.SelectRange(entries[6], entries);
        model.SelectedCount.Must().Be(3);
        AssertFlagsMatchSelection(model, entries);

        // Reversing past the anchor keeps listing order in SelectedEntries.
        model.SelectRange(entries[1], entries);
        model.SelectedCount.Must().Be(4);
        model.SelectedEntries[0].Must().Be(entries[1]);
        model.SelectedEntries[^1].Must().Be(entries[4]);
        AssertFlagsMatchSelection(model, entries);

        model.Clear();
        AssertFlagsMatchSelection(model, entries);
    }

    [Fact]
    public void ApplyNativeDelta_AppliesOnlyReportedRowsAndTracksActiveItem()
    {
        var entries = CreateEntries(5);
        var model = new PaneSelectionModel();
        model.SelectSingle(entries[0], entries);

        var mutations = 0;
        model.SelectedEntries.CollectionChanged += (_, _) => mutations++;

        model.ApplyNativeDelta([entries[1]], [], entries);
        model.ApplyNativeDelta([entries[2]], [], entries);

        model.SelectedCount.Must().Be(3);
        model.SelectedEntry.Must().Be(entries[2]);
        mutations.Must().Be(2);
        AssertFlagsMatchSelection(model, entries);

        model.ApplyNativeDelta([], [entries[2]], entries);

        model.SelectedCount.Must().Be(2);
        entries[2].IsSelected.Must().BeFalse();
        AssertFlagsMatchSelection(model, entries);
    }

    [Fact]
    public void UpdateSelection_AppliesDifferenceAndLeavesSurvivingEntriesSelected()
    {
        var entries = CreateEntries(5);
        var model = new PaneSelectionModel();
        model.UpdateSelection([entries[0], entries[1], entries[2]], entries);

        var mutations = 0;
        model.SelectedEntries.CollectionChanged += (_, _) => mutations++;

        model.UpdateSelection([entries[1], entries[2], entries[3]], entries);

        model.SelectedCount.Must().Be(3);
        model.SelectedEntries.Must().NotContain(entries[0]);
        model.SelectedEntries.Must().Contain(entries[3]);
        AssertFlagsMatchSelection(model, entries);

        // One removal plus one addition — not a clear and re-add of the whole set.
        mutations.Must().Be(2);
    }

    private static void AssertFlagsMatchSelection(
        PaneSelectionModel model,
        IReadOnlyList<EntryItemViewModel> entries)
    {
        var selected = new HashSet<EntryItemViewModel>(model.SelectedEntries);
        foreach (var entry in entries)
        {
            if (selected.Contains(entry))
                entry.IsSelected.Must().BeTrue();
            else
                entry.IsSelected.Must().BeFalse();
        }
    }

    [Fact]
    public void Toggle_OffLastSelected_ClearsAnchor()
    {
        var entries = CreateEntries(4);
        var model = new PaneSelectionModel();

        model.SelectSingle(entries[2], entries);
        model.Toggle(entries[2], entries);

        model.SelectedCount.Must().Be(0);

        model.SelectRange(entries[1], entries);
        model.SelectedCount.Must().Be(1);
        model.SelectedEntries.Must().Contain(entries[1]);
    }
}

public class PaneNavigationControllerTests
{
    [Fact]
    public void BuildBreadcrumbs_UsesRecycleBinLabel()
    {
        var crumbs = PaneNavigationController.BuildBreadcrumbs(ShellPath.RecycleBin);

        crumbs.Must().HaveCount(1);
        crumbs[0].DisplayName.Must().Be("Recycle Bin");
        crumbs[0].IsLast.Must().BeTrue();
    }

    [Fact]
    public void ResolveDestination_shouldResolveAgainstTheCurrentFolder_whenThePathIsRelative()
    {
        var navigation = CreateController();

        navigation.ResolveDestination("docs", @"C:\Work\").Must().Be(@"C:\Work\docs\");
    }

    [Fact]
    public void ResolveDestination_shouldKeepAnAbsolutePath_whenThePathIsRooted()
    {
        var navigation = CreateController();

        navigation.ResolveDestination(@"D:\Other", @"C:\Work\").Must().Be(@"D:\Other\");
    }

    [Fact]
    public void ResolveDestination_shouldJoinARelativePath_whenTheCurrentFolderHasNoTrailingSeparator()
    {
        var navigation = CreateController();

        navigation.ResolveDestination("docs", @"C:\Work").Must().Be(@"C:\Work\docs\");
    }

    [Fact]
    public void ResolveDestination_shouldJoinAParentRelativeSegment_whenThePathLeavesTheCurrentFolder()
    {
        var navigation = CreateController();
        var joined = Path.Combine(@"C:\Work\docs\", @"..\sibling");

        navigation.ResolveDestination(@"..\sibling", @"C:\Work\docs\").Must().Be(joined + @"\");
    }

    [Fact]
    public void ResolveDestination_shouldMoveToTheParent_whenThePathIsDoubleDot()
    {
        var navigation = CreateController();

        navigation.ResolveDestination("..", @"C:\Work\docs\").Must().Be(@"C:\Work\");
    }

    [Theory]
    [InlineData("")]
    [InlineData(PaneConstants.HomeRoute)]
    [InlineData(ShellPath.RecycleBin)]
    public void ResolveDestination_shouldLeaveARelativePathUnjoined_whenTheCurrentLocationIsNotAFolder(string currentPath)
    {
        var navigation = CreateController();

        navigation.ResolveDestination("docs", currentPath).Must().Be(@"docs\");
    }

    [Fact]
    public void ResolveDestination_shouldLeaveARelativePathUnjoined_whenTheCurrentFolderIsAnArchive()
    {
        var navigation = CreateController();

        navigation.ResolveDestination("inner", ArchivePath.Mount(@"C:\backup.zip")).Must().Be(@"inner\");
    }

    [Fact]
    public void ResolveDestination_shouldMountARelativeArchive_whenTheCurrentFolderContainsIt()
    {
        var navigation = CreateController(treatZipAsArchive: true);

        navigation.ResolveDestination("notes.zip", @"C:\Work\")
            .Must().Be(ArchivePath.Mount(@"C:\Work\notes.zip"));
    }

    [Fact]
    public void RecordForward_EnablesBackNavigation()
    {
        var navigation = new PaneNavigationController(new FakeFileSystem(), new FakeArchive());
        var transition = navigation.RecordForward(@"C:\", @"C:\Users\");

        transition.Path.Must().Be(@"C:\Users\");
        transition.CanGoBack.Must().BeTrue();
        transition.CanGoForward.Must().BeFalse();
    }

    [Theory]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\Users", true)]
    [InlineData(@"\\", false)]
    [InlineData(@"\\server", false)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server\share\folder", true)]
    public void CanNavigateUp_MatchesFilesystemRoots(string path, bool expected)
    {
        PaneNavigationController.CanNavigateUp(path, isHome: false, isShellNamespace: false)
            .Must().Be(expected);
    }

    [Fact]
    public void CanNavigateUp_FalseAtHome_TrueForShellNamespace()
    {
        PaneNavigationController.CanNavigateUp(PaneConstants.HomeRoute, isHome: true, isShellNamespace: false)
            .Must().BeFalse();
        PaneNavigationController.CanNavigateUp(ShellPath.RecycleBin, isHome: false, isShellNamespace: true)
            .Must().BeTrue();
    }

    [Fact]
    public void ResolveFocusOnEnter_ForwardToParent_SelectsTheFolderJustLeft()
    {
        var navigation = CreateController();

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, @"C:\A\B\", @"C:\A\")
            .Must().Be(@"C:\A\B\");
    }

    [Fact]
    public void ResolveFocusOnEnter_ForwardToGrandparent_SelectsTheBranchOnThePath()
    {
        var navigation = CreateController();

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, @"C:\A\B\C\", @"C:\A\")
            .Must().Be(@"C:\A\B\");
    }

    [Fact]
    public void ResolveFocusOnEnter_HistoryPrefersRememberedEntryOverTheBranchOnThePath()
    {
        var navigation = CreateController();
        navigation.RememberFocus(@"C:\A", @"C:\A\notes.txt");

        navigation.ResolveFocusOnEnter(PaneNavigationKind.History, @"C:\A\B\", @"C:\A\")
            .Must().Be(@"C:\A\notes.txt");

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, @"C:\A\B\", @"C:\A\")
            .Must().Be(@"C:\A\B\");
    }

    [Fact]
    public void ResolveFocusOnEnter_UnrelatedDestinationWithoutMemory_ReturnsNull()
    {
        var navigation = CreateController();

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, @"C:\A\B\", @"D:\Work\")
            .Must().BeNull();
        navigation.ResolveFocusOnEnter(PaneNavigationKind.History, @"C:\A\B\", @"D:\Work\")
            .Must().BeNull();
    }

    [Fact]
    public void ResolveFocusOnEnter_ForwardIntoChild_UsesRememberedEntryNotTheOrigin()
    {
        var navigation = CreateController();
        navigation.RememberFocus(@"C:\A\B\", @"C:\A\B\report.txt");

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, @"C:\A\", @"C:\A\B\")
            .Must().Be(@"C:\A\B\report.txt");
    }

    [Fact]
    public void RememberFocus_KeyIgnoresTrailingSeparatorAndCase()
    {
        var navigation = CreateController();
        navigation.RememberFocus(@"C:\A\B", @"C:\A\B\item.txt");

        navigation.GetRememberedFocus(@"c:\a\b\").Must().Be(@"C:\A\B\item.txt");
    }

    [Fact]
    public void RememberFocus_WithoutEntry_ForgetsTheFolder()
    {
        var navigation = CreateController();
        navigation.RememberFocus(@"C:\A\", @"C:\A\item.txt");

        navigation.RememberFocus(@"C:\A\", null);

        navigation.GetRememberedFocus(@"C:\A\").Must().BeNull();
    }

    [Fact]
    public void RememberFocus_EvictsOldestFoldersBeyondTheCap()
    {
        var navigation = CreateController();
        for (var i = 0; i < 70; i++)
            navigation.RememberFocus($@"C:\folder{i}\", $@"C:\folder{i}\item.txt");

        navigation.GetRememberedFocus(@"C:\folder0\").Must().BeNull();
        navigation.GetRememberedFocus(@"C:\folder69\").Must().Be(@"C:\folder69\item.txt");
    }

    [Fact]
    public void TryGetChildOnPath_ReturnsNullForSameFolderOrUnrelatedPaths()
    {
        PaneNavigationController.TryGetChildOnPath(@"C:\A\", @"C:\A\").Must().BeNull();
        PaneNavigationController.TryGetChildOnPath(@"C:\A\B\", @"C:\A\").Must().BeNull();
        PaneNavigationController.TryGetChildOnPath(@"C:\A\", null).Must().BeNull();
        PaneNavigationController.TryGetChildOnPath(null, @"C:\A\B\").Must().BeNull();
    }

    [Fact]
    public void ResolveFocusOnEnter_ForwardUncParent_SelectsTheShareFolderJustLeft()
    {
        var navigation = CreateController();

        navigation.ResolveFocusOnEnter(
                PaneNavigationKind.Forward,
                @"\\server\share\folder\",
                @"\\server\share\")
            .Must().Be(@"\\server\share\folder\");
    }

    [Fact]
    public void ResolveFocusOnEnter_ForwardArchiveParent_SelectsTheInnerFolderJustLeft()
    {
        var navigation = CreateController();
        var docs = ArchivePath.Combine(@"C:\backup.zip", "docs/");
        var nested = ArchivePath.Combine(@"C:\backup.zip", "docs/sub/");

        navigation.ResolveFocusOnEnter(PaneNavigationKind.Forward, nested, docs)
            .Must().Be(nested);
    }

    [Fact]
    public void ResolveFocusOnEnter_HistoryUnc_UsesRememberedEntryNotTheBranch()
    {
        var navigation = CreateController();
        navigation.RememberFocus(@"\\server\share\", @"\\server\share\notes.txt");

        navigation.ResolveFocusOnEnter(
                PaneNavigationKind.History,
                @"\\server\share\folder\",
                @"\\server\share\")
            .Must().Be(@"\\server\share\notes.txt");
    }

    private static PaneNavigationController CreateController(bool treatZipAsArchive = false)
        => new(new FakeFileSystem(), new FakeArchive(treatZipAsArchive));

    private sealed class FakeFileSystem : IFileSystemProvider
    {
        public string ResolvePath(string path) => path;

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(DirectoryListing.Empty);

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public bool DirectoryExists(string path) => false;

        public bool FileExists(string path) => false;
    }

    private sealed class FakeArchive(bool treatZipAsArchive = false) : IArchiveProvider
    {
        public bool IsArchiveFile(string path)
            => treatZipAsArchive && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<IReadOnlyList<FileSystemEntry>>(Array.Empty<FileSystemEntry>());

        public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<string?>(null);

        public ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public void CleanupExtractedFiles()
        {
        }
    }
}

public class PaneFileOperationPasteAvailabilityTests
{
    [Fact]
    public async Task HasPastePayloadAsync_FalseWhenClipboardEmpty()
    {
        var clipboard = new InternalClipboardService();
        var coordinator = CreateCoordinator(clipboard, osPayload: null);

        (await coordinator.HasPastePayloadAsync()).Must().BeFalse();
    }

    [Fact]
    public async Task HasPastePayloadAsync_FalseWhenInternalPathsDoNotExist()
    {
        var clipboard = new InternalClipboardService();
        clipboard.SetCopy([$@"C:\helix-missing-{Guid.NewGuid():N}.txt"], @"C:\");
        var coordinator = CreateCoordinator(clipboard, osPayload: null);

        (await coordinator.HasPastePayloadAsync()).Must().BeFalse();
    }

    [Fact]
    public async Task HasPastePayloadAsync_TrueForValidInternalFilePayload()
    {
        using var temp = TempClipboardPaths.CreateFile();
        var clipboard = new InternalClipboardService();
        clipboard.SetCopy([temp.Path], temp.Directory);
        var coordinator = CreateCoordinator(clipboard, osPayload: null);

        (await coordinator.HasPastePayloadAsync()).Must().BeTrue();
    }

    [Fact]
    public async Task HasPastePayloadAsync_TrueForValidInternalFolderPayload()
    {
        using var temp = TempClipboardPaths.CreateDirectory();
        var clipboard = new InternalClipboardService();
        clipboard.SetCopy([temp.Path], Path.GetDirectoryName(temp.Path)!);
        var coordinator = CreateCoordinator(clipboard, osPayload: null);

        (await coordinator.HasPastePayloadAsync()).Must().BeTrue();
    }

    [Fact]
    public async Task HasPastePayloadAsync_TrueForValidOsFilePayloadWhenInternalEmpty()
    {
        using var temp = TempClipboardPaths.CreateFile();
        var clipboard = new InternalClipboardService();
        var coordinator = CreateCoordinator(
            clipboard,
            osPayload: ([temp.Path], ClipboardOperation.Copy));

        (await coordinator.HasPastePayloadAsync()).Must().BeTrue();
    }

    [Fact]
    public async Task HasPastePayloadAsync_FalseForOsPayloadWithMissingPaths()
    {
        var clipboard = new InternalClipboardService();
        var coordinator = CreateCoordinator(
            clipboard,
            osPayload: ([$@"C:\helix-missing-{Guid.NewGuid():N}.txt"], ClipboardOperation.Copy));

        (await coordinator.HasPastePayloadAsync()).Must().BeFalse();
    }

    [Fact]
    public async Task PasteAsync_shouldPreserveThePreviousCutSelection_whenTheClipboardReadFails()
    {
        using var temp = TempClipboardPaths.CreateFile();
        var clipboard = new InternalClipboardService();
        clipboard.SetCut([temp.Path], temp.Directory);
        var history = new FileOperationHistory();
        var coordinator = new PaneFileOperationCoordinator(
            new UnusedFileOps(), clipboard, new FakeOsClipboard(null, failRead: true),
            new RecordingDialogs(), new UnusedReporter(), history,
            NullLogger<PaneFileOperationCoordinator>.Instance);
        var status = string.Empty;

        await coordinator.PasteAsync(temp.Directory, () => Task.CompletedTask, message => status = message);

        status.Must().Be(HelixExplorer.Localization.UiStrings.PasteFailed);
        File.ReadAllText(temp.Path).Must().Be("x");
        clipboard.Current!.Paths.Single().Must().Be(temp.Path);
        history.CanUndo.Must().BeFalse();
    }

    private static PaneFileOperationCoordinator CreateCoordinator(
        IClipboardService clipboard,
        (IReadOnlyList<string> Paths, ClipboardOperation Operation)? osPayload)
    {
        return new PaneFileOperationCoordinator(
            new UnusedFileOps(),
            clipboard,
            new FakeOsClipboard(osPayload),
            new RecordingDialogs(),
            new UnusedReporter(),
            new FileOperationHistory(),
            NullLogger<PaneFileOperationCoordinator>.Instance);
    }

    private sealed class FakeOsClipboard(
        (IReadOnlyList<string> Paths, ClipboardOperation Operation)? payload, bool failRead = false) : IOsFileClipboard
    {
        public Task SetFilesAsync(IReadOnlyList<string> paths, ClipboardOperation operation, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<ClipboardContent?> ReadAsync(bool formatsOnly, CancellationToken ct = default)
            => failRead
                ? Task.FromException<ClipboardContent?>(new IOException())
                : Task.FromResult<ClipboardContent?>(payload is { } files
                    ? new ClipboardContent.Files(files.Paths, files.Operation) : null);
    }

    private sealed class UnusedFileOps : IFileOperationService
    {
        public ValueTask<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destination, IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null, CancellationToken ct = default, IFileOperationControl? control = null)
            => throw new NotSupportedException();

        public ValueTask<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destination, IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null, CancellationToken ct = default, IFileOperationControl? control = null)
            => throw new NotSupportedException();

        public ValueTask<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool permanently, IProgress<FileOperationProgress>? progress = null, CancellationToken ct = default, IFileOperationControl? control = null)
            => throw new NotSupportedException();

        public ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<string> CreateFileAsync(string parentPath, ClipboardContent content,
            Func<string, Task<bool?>> chooseFormat, CancellationToken ct = default) => throw new NotSupportedException();

        public ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();

        public ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class RecordingDialogs : IUserDialogService
    {
        public Task<bool?> ChoosePasteFormatAsync(string extension) => throw new NotSupportedException();

        public Task<bool> ConfirmAsync(
            string title,
            string message,
            string? confirmLabel = null,
            string? cancelLabel = null,
            bool destructive = false)
            => throw new NotSupportedException();
        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => throw new NotSupportedException();
        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll) => throw new NotSupportedException();

        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class UnusedReporter : IFileOperationReporter
    {
        public CancellationToken CancellationToken => CancellationToken.None;
        public bool IsBusy => false;
        public void WaitIfPaused(CancellationToken cancellationToken) { }
        public void Begin(FileOperationKind kind, int totalItems, string title) { }
        public void Report(FileOperationProgress progress) { }
        public void Complete(FileOperationKind kind, int itemCount, string message) { }
        public void Fail(string message) { }
        public void Cancelled(string message) { }
        public void Note(string message) { }
    }

    private sealed class TempClipboardPaths : IDisposable
    {
        private readonly string _root;

        private TempClipboardPaths(string root, string path)
        {
            _root = root;
            Path = path;
            Directory = System.IO.Directory.GetParent(path)!.FullName;
        }

        public string Path { get; }
        public string Directory { get; }

        public static TempClipboardPaths CreateFile()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "helix-paste-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(root);
            var file = System.IO.Path.Combine(root, "item.txt");
            System.IO.File.WriteAllText(file, "x");
            return new TempClipboardPaths(root, file);
        }

        public static TempClipboardPaths CreateDirectory()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "helix-paste-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(root);
            var folder = System.IO.Path.Combine(root, "folder");
            System.IO.Directory.CreateDirectory(folder);
            return new TempClipboardPaths(root, folder);
        }

        public void Dispose()
        {
            try
            {
                if (System.IO.Directory.Exists(_root))
                    System.IO.Directory.Delete(_root, recursive: true);
            }
            catch
            {
                // Best-effort cleanup for temp paths.
            }
        }
    }
}

public class PaneFileOperationCoordinatorDropTests
{
    [Fact]
    public void CanDropPath_AllowsMovingFileIntoSiblingFolder()
    {
        var allowed = PaneFileOperationCoordinator.CanDropPath(
            @"C:\workspace\target",
            @"C:\workspace\file.txt",
            isCopy: false);

        allowed.Must().BeTrue();
    }

    [Fact]
    public void CanDropPath_RejectsMovingItemIntoSameFolder()
    {
        var allowed = PaneFileOperationCoordinator.CanDropPath(
            @"C:\workspace",
            @"C:\workspace\file.txt",
            isCopy: false);

        allowed.Must().BeFalse();
    }

    [Fact]
    public void CanDropPath_AllowsCopyingItemIntoSameFolder()
    {
        var allowed = PaneFileOperationCoordinator.CanDropPath(
            @"C:\workspace",
            @"C:\workspace\file.txt",
            isCopy: true);

        allowed.Must().BeTrue();
    }

    [Theory]
    [InlineData(@"C:\workspace\folder", @"C:\workspace\folder")]
    [InlineData(@"C:\workspace\folder\child", @"C:\workspace\folder")]
    public void CanDropPath_RejectsDroppingFolderIntoItselfOrChild(string destination, string source)
    {
        var allowed = PaneFileOperationCoordinator.CanDropPath(
            destination,
            source,
            isCopy: false);

        allowed.Must().BeFalse();
    }
}

public class PaneRenameTests
{
    [Theory]
    [InlineData("document.txt", false, 8)]
    [InlineData("archive.tar.gz", false, 11)]
    [InlineData("README", false, 6)]
    [InlineData(".gitignore", false, 10)]
    [InlineData("Folder.Name", true, 11)]
    public void GetRenameBaseNameLength_SelectsNameWithoutFileExtension(
        string name,
        bool isDirectory,
        int expected)
    {
        PaneViewModel.GetRenameBaseNameLength(name, isDirectory).Must().Be(expected);
    }
}
