using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class DuplicateGroupTests
{
    private static readonly DateTime Stamp = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GetExtraLocations_shouldKeepTheOldestCopy()
    {
        var group = Group(
            new DuplicateLocation("new", Stamp.AddDays(2), 0, 1),
            new DuplicateLocation("old", Stamp, 1, 1),
            new DuplicateLocation("middle", Stamp.AddDays(1), 2, 1));

        var extras = group.GetExtraLocations().Select(location => location.FullPath);

        extras.Must().BeEquivalentTo(["middle", "new"]);
    }

    [Fact]
    public void GetExtraLocations_shouldLeaveOutCopies_whenALinkElsewhereKeepsTheSpaceInUse()
    {
        var group = Group(
            new DuplicateLocation("linked", Stamp.AddDays(1), 0, 2),
            new DuplicateLocation("single", Stamp, 1, 1));

        var extras = group.GetExtraLocations().Select(location => location.FullPath);

        extras.Must().BeEquivalentTo(["single"]);
        group.ReclaimableBytes.Must().Be(100);
    }

    [Fact]
    public void GetFreedBytes_shouldCountAHardLinkedCopy_onlyWhenEveryLinkIsRemoved()
    {
        var group = Group(
            new DuplicateLocation("link 1", Stamp, 0, 2),
            new DuplicateLocation("link 2", Stamp, 0, 2),
            new DuplicateLocation("other", Stamp, 1, 1));

        var oneLink = group.GetFreedBytes(new HashSet<string> { "link 1" });
        var bothLinks = group.GetFreedBytes(new HashSet<string> { "link 1", "link 2" });

        oneLink.Must().Be(0);
        bothLinks.Must().Be(100);
    }

    [Fact]
    public void Without_shouldLowerTheLinkCount_whenAHardLinkWasDeleted()
    {
        var group = Group(
            new DuplicateLocation("link 1", Stamp, 0, 2),
            new DuplicateLocation("link 2", Stamp, 0, 2),
            new DuplicateLocation("other", Stamp, 1, 1));

        var remaining = group.Without(new HashSet<string> { "link 1" }, new HashSet<string>())!;

        remaining.GetFreedBytes(new HashSet<string> { "link 2" }).Must().Be(100);
    }

    [Fact]
    public void Without_shouldReturnNull_whenOneCopyRemains()
    {
        var group = Group(
            new DuplicateLocation("a", Stamp, 0, 1),
            new DuplicateLocation("b", Stamp, 1, 1));

        var remaining = group.Without(new HashSet<string>(), new HashSet<string> { "b" });

        (remaining is null).Must().BeTrue();
    }

    private static DuplicateGroup Group(params DuplicateLocation[] locations) => new(100, "hash", locations);
}
