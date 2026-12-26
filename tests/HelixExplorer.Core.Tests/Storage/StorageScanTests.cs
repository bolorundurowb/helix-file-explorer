using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Tests.Storage;

public sealed class StorageScanTests
{
    [Fact]
    public void Run_shouldTotalEverySubfolder()
    {
        var source = new FakeStorageEntrySource()
            .File("readme.md", 10)
            .File("Media/clip.mp4", 500)
            .File("Media/Raw/take.mov", 1_000);

        var scan = source.Scan();

        scan.IsFinished.Must().BeTrue();
        scan.Progress.Must().Be(new StorageScanProgress(1_510, FileCount: 3, FolderCount: 2));
        scan.Root.IsIncomplete.Must().BeFalse();
        scan.Root.DirectBytes.Must().Be(10);
        scan.Root.Children.Single().TotalBytes.Must().Be(1_500);
    }

    [Fact]
    public void Run_shouldMarkEveryParentIncomplete_whenAFolderCannotBeRead()
    {
        var source = new FakeStorageEntrySource()
            .File("Open/a.txt", 5)
            .Unreadable("Team/Private");

        var scan = source.Scan();

        scan.IsFinished.Must().BeTrue();
        scan.Root.IsIncomplete.Must().BeTrue();
        scan.Root.Children.Single(child => child.Name == "Team").IsIncomplete.Must().BeTrue();
        scan.Root.Children.Single(child => child.Name == "Open").IsIncomplete.Must().BeFalse();
        scan.GetSkippedItems().Must().BeEquivalentTo(
            [new StorageSkippedItem(FakeStorageEntrySource.FullPath("Team/Private"), StorageSkipReason.Unreadable)]);
    }

    [Fact]
    public void Run_shouldKeepItemsReadBeforeTheFailure_whenAFolderFailsPartWay()
    {
        var source = new FakeStorageEntrySource()
            .Unreadable("Disk")
            .File("Disk/found.bin", 40);

        var scan = source.Scan();

        scan.Root.TotalBytes.Must().Be(40);
        scan.Root.IsIncomplete.Must().BeTrue();
    }

    [Fact]
    public void Run_shouldNotFollowLinks()
    {
        var source = new FakeStorageEntrySource()
            .File("Data/a.bin", 7)
            .Link("Data/loop");

        var scan = source.Scan();

        scan.Root.TotalBytes.Must().Be(7);
        scan.Root.IsIncomplete.Must().BeFalse();
        source.Reads.Must().NotContain(FakeStorageEntrySource.FullPath("Data/loop"));
        scan.GetSkippedCount(StorageSkipReason.Link).Must().Be(1);
    }

    [Fact]
    public void Run_shouldCountAnItemOnce_whenSeveralNamesShareItsIdentity()
    {
        var source = new FakeStorageEntrySource()
            .File("original.iso", 900, id: 42)
            .File("Copies/hard-link.iso", 900, id: 42)
            .Folder("Users", id: 7)
            .Folder("Mirror/Users", id: 7)
            .File("Users/me.txt", 1);

        var scan = source.Scan();

        scan.Root.TotalBytes.Must().Be(901);
        scan.GetSkippedCount(StorageSkipReason.AlreadyCounted).Must().Be(2);
    }

    [Fact]
    public void Run_shouldContinueWithoutReadingAFolderTwice_whenItWasCancelled()
    {
        var source = new FakeStorageEntrySource()
            .File("A/one.bin", 1)
            .File("B/two.bin", 2)
            .File("C/three.bin", 4);
        using var cancellation = new CancellationTokenSource();
        source.Reading = _ =>
        {
            if (source.Reads.Count == 2)
                cancellation.Cancel();
        };
        var scan = new StorageScan(source, FakeStorageEntrySource.Root);

        var finishedFirst = scan.Run(progress: null, cancellation.Token);
        var partial = scan.Root.IsIncomplete;
        source.Reading = null;
        var finishedSecond = scan.Run(progress: null, CancellationToken.None);

        finishedFirst.Must().BeFalse();
        partial.Must().BeTrue();
        finishedSecond.Must().BeTrue();
        scan.Root.TotalBytes.Must().Be(7);
        scan.Root.IsIncomplete.Must().BeFalse();
        source.Reads.Count.Must().Be(4);
        source.Reads.Distinct().Count().Must().Be(4);
    }

    [Fact]
    public void GetLargestFiles_shouldKeepOnlyTheLargest_whenThereAreMoreThanTheLimit()
    {
        var source = new FakeStorageEntrySource();
        for (var size = 1; size <= StorageScan.MaxLargestFiles + 5; size++)
            source.File($"file{size}.bin", size);

        var files = source.Scan().GetLargestFiles();

        files.Count.Must().Be(StorageScan.MaxLargestFiles);
        files[0].SizeBytes.Must().Be(StorageScan.MaxLargestFiles + 5);
        files[^1].SizeBytes.Must().Be(6);
    }

    [Fact]
    public void GetTypeTotals_shouldGroupExtensionsWithoutCase()
    {
        var source = new FakeStorageEntrySource()
            .File("a.JPG", 10)
            .File("Sub/b.jpg", 20)
            .File("LICENCE", 5);

        var types = source.Scan().GetTypeTotals();

        types.Count.Must().Be(2);
        types[0].TotalBytes.Must().Be(30);
        types[0].FileCount.Must().Be(2);
        types[1].Must().Be(new StorageTypeTotal(string.Empty, 5, 1));
    }
}
