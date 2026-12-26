using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Tests.Storage;

public sealed class StorageSnapshotTests
{
    private static readonly DateTimeOffset Taken = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FromScan_shouldThrow_whenTheScanIsNotFinished()
    {
        var scan = new StorageScan(new FakeStorageEntrySource(), FakeStorageEntrySource.Root);

        Action act = () => StorageSnapshot.FromScan(scan, Taken);

        Ensure.Throws<InvalidOperationException>(act);
    }

    [Fact]
    public void GetChangesSince_shouldListGrowthFirstAndIncludeRemovedFolders()
    {
        var earlier = StorageSnapshot.FromScan(new FakeStorageEntrySource()
            .File("Same/a", 5).File("Grew/a", 10).File("Gone/a", 30).Scan(), Taken);
        var later = StorageSnapshot.FromScan(new FakeStorageEntrySource()
            .File("Same/a", 5).File("Grew/a", 60).File("New/a", 20).Scan(), Taken.AddDays(1));

        var changes = later.GetChangesSince(earlier);

        changes.SequenceEqual(
        [
            new StorageChange("Grew", 10, 60),
            new StorageChange("New", 0, 20),
            new StorageChange("Gone", 30, 0),
        ]).Must().BeTrue();
    }

    [Fact]
    public void GetChangesSince_shouldLeaveOutUnknownFolders_whenTheEarlierSnapshotWasTruncated()
    {
        var later = StorageSnapshot.FromScan(new FakeStorageEntrySource().File("Unknown/a", 20).Scan(), Taken);
        var earlier = later with { IsTruncated = true, FolderBytes = new Dictionary<string, long>() };

        var changes = later.GetChangesSince(earlier);

        changes.Any(change => change.Name == "Unknown").Must().BeFalse();
    }
}
