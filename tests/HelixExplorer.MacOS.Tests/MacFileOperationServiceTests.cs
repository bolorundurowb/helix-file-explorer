using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.MacOS;
using Microsoft.Extensions.Logging.Abstractions;
using OmniAssert;
using Xunit;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacFileOperationServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"helix-mac-test-{Guid.NewGuid():N}");
    private readonly MacFileOperationService _service = new(
        new MacTrash(new MacVolumeProvider(), NullLogger<MacTrash>.Instance),
        NullLogger<MacFileOperationService>.Instance);

    public MacFileOperationServiceTests() => Directory.CreateDirectory(_root);

    [MacFact]
    public async Task CopyAsync_shouldPreserveDirectoryAndSymbolicLink()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        File.WriteAllText(Path.Combine(source, "data"), "contents");
        File.CreateSymbolicLink(Path.Combine(source, "link"), "data");

        var result = await _service.CopyAsync([source], destination);

        result.Succeeded.Must().Be(1);
        File.ReadAllText(Path.Combine(destination, "source", "data")).Must().Be("contents");
        new FileInfo(Path.Combine(destination, "source", "link")).LinkTarget.Must().Be("data");
        Directory.Exists(source).Must().BeTrue();
    }

    [MacFact]
    public async Task MoveToPathAsync_shouldRejectAnOccupiedDestination()
    {
        var source = Path.Combine(_root, "a");
        var destination = Path.Combine(_root, "b");
        File.WriteAllText(source, "source");
        File.WriteAllText(destination, "destination");

        var result = await _service.MoveToPathAsync(source, destination);

        result.Failed.Must().Be(1);
        File.ReadAllText(source).Must().Be("source");
        File.ReadAllText(destination).Must().Be("destination");
    }

    [MacFact]
    public async Task CreateExactFolderAsync_shouldReturnNullWhenTheNameIsOccupied()
    {
        Directory.CreateDirectory(Path.Combine(_root, "existing"));

        var result = await _service.CreateExactFolderAsync(_root, "existing");

        result.Must().BeNull();
    }

    [MacFact]
    public async Task MoveToPathAsync_shouldRenameAnItem()
    {
        var source = Path.Combine(_root, "a");
        var destination = Path.Combine(_root, "b");
        File.WriteAllText(source, "content");

        var result = await _service.MoveToPathAsync(source, destination);

        result.Succeeded.Must().Be(1);
        File.ReadAllText(destination).Must().Be("content");
        File.Exists(source).Must().BeFalse();
    }

    [MacFact]
    public async Task RenameAsync_shouldPreserveTheRequestedCase()
    {
        var source = Path.Combine(_root, "Report.txt");
        File.WriteAllText(source, "content");

        var result = await _service.RenameAsync(source, "report.txt");

        result.Succeeded.Must().Be(1);
        Directory.EnumerateFiles(_root).Select(Path.GetFileName).Single().Must().Be("report.txt");
        File.ReadAllText(Path.Combine(_root, "report.txt")).Must().Be("content");
    }

    [MacFact]
    public async Task CopyAsync_shouldRejectAResolvedDescendantDestination()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(source, "child")).FullName;
        var link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, child);

        var result = await _service.CopyAsync([source], link);

        result.Failed.Must().Be(1);
        Directory.Exists(Path.Combine(child, "source")).Must().BeFalse();
    }

    [MacFact]
    public async Task CopyAsync_shouldReportMonotonicCumulativeBytesAcrossRegularFiles()
    {
        var first = Path.Combine(_root, "first");
        var second = Path.Combine(_root, "second");
        File.WriteAllBytes(first, new byte[64 * 1024]);
        File.WriteAllBytes(second, new byte[128 * 1024]);
        var destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        var updates = new List<FileOperationProgress>();
        var progress = new InlineProgress(updates.Add);

        var result = await _service.CopyAsync([first, second], destination, progress);

        result.Succeeded.Must().Be(2);
        updates.Select(update => update.TotalBytes).Distinct().Must().BeSequenceEqual([192L * 1024]);
        var transferred = updates.Select(update => update.TransferredBytes).ToArray();
        transferred.Must().BeSequenceEqual(transferred.Order().ToArray());
        transferred.First().Must().Be(0L);
        transferred.Last().Must().Be(192L * 1024);
        updates.Last().CompletedItems.Must().Be(2);
    }

    [MacFact]
    public async Task MoveAsync_shouldLeaveByteTelemetryUnknownForAnAtomicRename()
    {
        var source = Path.Combine(_root, "source");
        File.WriteAllText(source, "contents");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        var updates = new List<FileOperationProgress>();

        var result = await _service.MoveAsync([source], destination, new InlineProgress(updates.Add));

        result.Succeeded.Must().Be(1);
        updates.Select(update => update.TransferredBytes).Distinct().Must().BeSequenceEqual([-1L]);
        updates.Select(update => update.TotalBytes).Distinct().Must().BeSequenceEqual([-1L]);
    }

    [MacFact]
    public async Task CopyAsync_shouldRetainCompletedItemsWhenASecondItemIsCancelled()
    {
        var first = Path.Combine(_root, "first");
        var second = Path.Combine(_root, "second");
        File.WriteAllText(first, "first");
        File.WriteAllText(second, "second");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(update =>
        {
            if (update.CompletedItems == 1)
                cancellation.Cancel();
        });

        var result = await _service.CopyAsync([first, second], destination, progress, ct: cancellation.Token);

        result.Succeeded.Must().Be(1);
        result.Skipped.Must().Be(1);
        result.Changes.Select(change => change.SourcePath).Must().BeSequenceEqual([first]);
        File.Exists(Path.Combine(destination, "first")).Must().BeTrue();
        File.Exists(Path.Combine(destination, "second")).Must().BeFalse();
        File.Exists(second).Must().BeTrue();
    }

    [MacFact]
    public async Task MoveAsync_shouldRetainSkippedSourceChildrenWhenMerging()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "existing"), "source");
        File.WriteAllText(Path.Combine(source, "new"), "new");
        var destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(destination, "source")).FullName;
        File.WriteAllText(Path.Combine(target, "existing"), "destination");

        var result = await _service.MoveAsync([source], destination, conflicts: new MergeAndSkip());

        result.UsedMerge.Must().BeTrue();
        result.Skipped.Must().Be(1);
        File.ReadAllText(Path.Combine(source, "existing")).Must().Be("source");
        File.ReadAllText(Path.Combine(target, "existing")).Must().Be("destination");
        File.ReadAllText(Path.Combine(target, "new")).Must().Be("new");
        File.Exists(Path.Combine(source, "new")).Must().BeFalse();
    }

    private sealed class InlineProgress(Action<FileOperationProgress> report) : IProgress<FileOperationProgress>
    {
        public void Report(FileOperationProgress value) => report(value);
    }

    private sealed class MergeAndSkip : IFileConflictResolver
    {
        public bool ApplyToAllChosen => false;
        public FileConflictChoice? ResolveSync(FileConflictInfo conflict)
            => conflict.IsDirectory ? FileConflictChoice.Merge : FileConflictChoice.Skip;
        public Task<FileConflictChoice?> ResolveAsync(FileConflictInfo conflict) => Task.FromResult(ResolveSync(conflict));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
