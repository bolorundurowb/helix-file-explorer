using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Tests;

public sealed class BoundedNetworkListingCacheTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 14, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Save_shouldStoreAndRetrieveSnapshot_whenPathIsUnc()
    {
        var cache = new BoundedNetworkListingCache();
        var entries = new[]
        {
            MakeEntry(@"\\fileserver\projects\readme.md", "readme.md", isDirectory: false)
        };

        cache.Save(@"//fileserver//projects/", entries, T0);
        var found = cache.TryGet(@"\\fileserver\projects", out var snapshot);

        found.Must().BeTrue();
        snapshot.LocationPath.Must().Be(@"\\fileserver\projects");
        snapshot.CapturedAtUtc.Must().Be(T0);
        snapshot.Entries.Count.Must().Be(1);
        snapshot.Entries[0].Name.Must().Be("readme.md");
        snapshot.IsTruncated.Must().BeFalse();
    }

    [Fact]
    public void Save_shouldIgnoreLocalPaths_whenPathIsNotNetwork()
    {
        var cache = new BoundedNetworkListingCache();
        var entries = new[] { MakeEntry(@"C:\Users\demo\doc.txt", "doc.txt", isDirectory: false) };

        cache.Save(@"C:\Users\demo", entries, T0);
        var found = cache.TryGet(@"C:\Users\demo", out _);

        found.Must().BeFalse();
        cache.Count.Must().Be(0);
    }

    [Fact]
    public void Save_shouldEvictLeastRecentlyUsedLocation_whenCapacityIsExceeded()
    {
        var cache = new BoundedNetworkListingCache(maxLocations: 2);

        cache.Save(@"\\nas\share-a", [MakeEntry(@"\\nas\share-a\a.txt", "a.txt", false)], T0);
        cache.Save(@"\\nas\share-b", [MakeEntry(@"\\nas\share-b\b.txt", "b.txt", false)], T0.AddMinutes(1));
        cache.TryGet(@"\\nas\share-a", out _).Must().BeTrue(); // refresh share-a as MRU
        cache.Save(@"\\nas\share-c", [MakeEntry(@"\\nas\share-c\c.txt", "c.txt", false)], T0.AddMinutes(2));

        cache.Count.Must().Be(2);
        cache.TryGet(@"\\nas\share-a", out _).Must().BeTrue();
        cache.TryGet(@"\\nas\share-b", out _).Must().BeFalse();
        cache.TryGet(@"\\nas\share-c", out _).Must().BeTrue();
    }

    [Fact]
    public void Save_shouldTruncateEntries_whenEntryCountExceedsPerLocationLimit()
    {
        var cache = new BoundedNetworkListingCache(maxLocations: 4, maxEntriesPerLocation: 2);
        var entries = new[]
        {
            MakeEntry(@"\\nas\share\1.txt", "1.txt", false),
            MakeEntry(@"\\nas\share\2.txt", "2.txt", false),
            MakeEntry(@"\\nas\share\3.txt", "3.txt", false)
        };

        cache.Save(@"\\nas\share", entries, T0);
        var found = cache.TryGet(@"\\nas\share", out var snapshot);

        found.Must().BeTrue();
        snapshot.Entries.Count.Must().Be(2);
        snapshot.IsTruncated.Must().BeTrue();
    }

    [Fact]
    public void Save_shouldStripCredentialsFromRemoteUriKey_whenPathContainsUserInfo()
    {
        var cache = new BoundedNetworkListingCache();
        var entries = new[] { MakeEntry("smb://nas.local/media/movie.mkv", "movie.mkv", false) };

        cache.Save("smb://alice:supersecret@nas.local/media/", entries, T0);
        var found = cache.TryGet("smb://nas.local/media", out var snapshot);

        found.Must().BeTrue();
        snapshot.LocationPath.Must().NotContain("alice");
        snapshot.LocationPath.Must().NotContain("supersecret");
    }

    [Fact]
    public void Save_shouldCopyEntries_whenSourceListMutatesAfterSave()
    {
        var cache = new BoundedNetworkListingCache();
        var mutable = new List<FileSystemEntry>
        {
            MakeEntry(@"\\nas\docs\spec.pdf", "spec.pdf", false)
        };

        cache.Save(@"\\nas\docs", mutable, T0);
        mutable.Clear();
        var found = cache.TryGet(@"\\nas\docs", out var snapshot);

        found.Must().BeTrue();
        snapshot.Entries.Count.Must().Be(1);
    }

    private static FileSystemEntry MakeEntry(string fullPath, string name, bool isDirectory)
        => new(fullPath, name, isDirectory, 128, T0.UtcDateTime, Path.GetExtension(name));
}
