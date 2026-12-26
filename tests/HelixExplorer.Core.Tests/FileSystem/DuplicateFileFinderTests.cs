using System.Collections.Concurrent;
using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class DuplicateFileFinderTests : IDisposable
{
    private static readonly DateTime Stamp = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Directory.CreateTempSubdirectory("helix-duplicates-").FullName;
    private readonly HookedFiles _files = new();
    private readonly FakeStorage _storage = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task FindAsync_shouldGroupIdenticalContent_whenNamesDiffer()
    {
        var first = Write("Reports/budget.csv", "same bytes");
        var second = Write("Backup/budget copy.csv", "same bytes");
        Write("Reports/other.csv", "a different length");

        var result = await FindAsync();

        var group = result.Groups.Single();
        PathsOf(group).Must().BeEquivalentTo([first, second]);
        group.ReclaimableBytes.Must().Be(10);
        result.FilesScanned.Must().Be(3);
        result.Issues.Count.Must().Be(0);
    }

    [Fact]
    public async Task FindAsync_shouldReportNothing_whenSameSizeFilesHaveDifferentBytes()
    {
        Write("a.txt", "1111");
        Write("b.txt", "2222");

        var result = await FindAsync();

        result.Groups.Count.Must().Be(0);
    }

    [Fact]
    public async Task FindAsync_shouldReadOnlyFilesThatShareASize()
    {
        Write("a.txt", "1111");
        Write("b.txt", "2222");
        var unique = Write("c.txt", "the only file of this size");

        await FindAsync();

        _files.Hashed.Count.Must().Be(2);
        _files.Hashed.Contains(unique).Must().BeFalse();
    }

    [Fact]
    public async Task FindAsync_shouldLeaveOutAFile_whenItChangesAfterBeingRead()
    {
        var first = Write("a.txt", "same");
        var second = Write("b.txt", "same");
        var changing = Write("c.txt", "same");
        _files.AfterHash = path =>
        {
            if (path != changing)
                return;
            File.WriteAllText(path, "edit");
            File.SetLastWriteTimeUtc(path, Stamp.AddMinutes(1));
        };

        var result = await FindAsync();

        PathsOf(result.Groups.Single()).Must().BeEquivalentTo([first, second]);
        result.Issues.Single().Must().Be(new DuplicateScanIssue(changing, DuplicateScanIssueKind.Changed));
    }

    [Fact]
    public async Task FindAsync_shouldReportUnreadableItems_andContinue()
    {
        Write("a.txt", "same");
        Write("b.txt", "same");
        var locked = Write("locked.txt", "same");
        Write("Private/c.txt", "same");
        var blocked = Path.Combine(_root, "Private");
        _files.UnreadableFile = locked;
        _files.UnreadableFolder = blocked;

        var result = await FindAsync();

        result.Groups.Single().Locations.Count.Must().Be(2);
        result.Issues.Select(issue => issue.Path).Must().BeEquivalentTo([blocked, locked]);
        result.Issues.All(issue => issue.Kind == DuplicateScanIssueKind.Unreadable).Must().BeTrue();
    }

    [Fact]
    public async Task FindAsync_shouldReportNothing_whenEveryMatchIsAHardLinkToOneFile()
    {
        _storage.Set(Write("a.txt", "same"), fileId: 900, linkCount: 2);
        _storage.Set(Write("b.txt", "same"), fileId: 900, linkCount: 2);

        var result = await FindAsync();

        result.Groups.Count.Must().Be(0);
    }

    [Fact]
    public async Task FindAsync_shouldCountHardLinksAsOneCopy()
    {
        _storage.Set(Write("a.txt", "same"), fileId: 900, linkCount: 2);
        _storage.Set(Write("b.txt", "same"), fileId: 900, linkCount: 2);
        Write("c.txt", "same");

        var group = (await FindAsync()).Groups.Single();

        group.Locations.Count.Must().Be(3);
        group.CopyCount.Must().Be(2);
        group.ReclaimableBytes.Must().Be(4);
    }

    [Fact]
    public async Task FindAsync_shouldListOneFileOnce_whenItIsReachedThroughTwoPaths()
    {
        _storage.Set(Write("a.txt", "same"), fileId: 900, linkCount: 1);
        _storage.Set(Write("b.txt", "same"), fileId: 900, linkCount: 1);
        Write("c.txt", "same");

        var group = (await FindAsync()).Groups.Single();

        group.Locations.Count.Must().Be(2);
    }

    [Fact]
    public async Task FindAsync_shouldNotReadOnlineOnlyFiles()
    {
        Write("a.txt", "same");
        var online = Write("b.txt", "same");
        _storage.SetOnlineOnly(online);

        var result = await FindAsync();

        result.Groups.Count.Must().Be(0);
        result.Issues.Single().Must().Be(new DuplicateScanIssue(online, DuplicateScanIssueKind.OnlineOnly));
        _files.Hashed.Contains(online).Must().BeFalse();
    }

    [Theory]
    [InlineData("Cache")]
    [InlineData("*.bak")]
    [InlineData("Cache/copy.bak")]
    public async Task FindAsync_shouldSkipExcludedItems(string exclusion)
    {
        Write("a.txt", "same");
        Write("Cache/copy.bak", "same");

        var result = await FindAsync(exclusions: [exclusion]);

        result.Groups.Count.Must().Be(0);
        result.FilesScanned.Must().Be(1);
    }

    [Fact]
    public async Task FindAsync_shouldSkipAnExcludedFolder_whenGivenItsFullPath()
    {
        Write("a.txt", "same");
        Write("Cache/copy.txt", "same");

        var result = await FindAsync(exclusions: [Path.Combine(_root, "Cache")]);

        result.FilesScanned.Must().Be(1);
    }

    [Fact]
    public async Task FindAsync_shouldScanEachFileOnce_whenRootsOverlap()
    {
        Write("Nested/a.txt", "same");

        var result = await FindAsync(roots: [_root, Path.Combine(_root, "Nested"), _root]);

        result.FilesScanned.Must().Be(1);
        result.Groups.Count.Must().Be(0);
    }

    [Fact]
    public async Task FindAsync_shouldIgnoreEmptyFiles()
    {
        Write("a.txt", string.Empty);
        Write("b.txt", string.Empty);

        var result = await FindAsync();

        result.Groups.Count.Must().Be(0);
    }

    [Fact]
    public async Task FindAsync_shouldStop_whenCancelledWhileReading()
    {
        Write("a.txt", "same");
        Write("b.txt", "same");
        using var cancellation = new CancellationTokenSource();
        _files.AfterHash = _ => cancellation.Cancel();

        await Ensure.ThrowsAsync<OperationCanceledException>(
            () => CreateFinder().FindAsync(new DuplicateScanOptions([_root], []), cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task CheckRemovalAsync_shouldApproveFiles_whenAMatchingCopyRemains()
    {
        Write("a.txt", "same");
        var extra = Write("b.txt", "same");
        var group = (await FindAsync()).Groups.Single();

        var check = await CheckAsync(group, extra);

        check.Approved.Must().BeEquivalentTo([extra]);
        check.Rejected.Count.Must().Be(0);
    }

    [Fact]
    public async Task CheckRemovalAsync_shouldRejectAFile_whenItsContentsChangedButItsSizeAndDateDidNot()
    {
        Write("a.txt", "same");
        var extra = Write("b.txt", "same");
        var group = (await FindAsync()).Groups.Single();
        Write("b.txt", "edit");

        var check = await CheckAsync(group, extra);

        check.Approved.Count.Must().Be(0);
        check.Rejected.Must().BeEquivalentTo([extra]);
    }

    [Fact]
    public async Task CheckRemovalAsync_shouldRejectEveryFile_whenNoRemainingCopyMatches()
    {
        var kept = Write("a.txt", "same");
        var extra = Write("b.txt", "same");
        var group = (await FindAsync()).Groups.Single();
        File.Delete(kept);

        var check = await CheckAsync(group, extra);

        check.Approved.Count.Must().Be(0);
        check.Rejected.Must().BeEquivalentTo([kept, extra]);
    }

    [Fact]
    public async Task CheckRemovalAsync_shouldRejectEveryFile_whenAllCopiesAreRequested()
    {
        var first = Write("a.txt", "same");
        var second = Write("b.txt", "same");
        var group = (await FindAsync()).Groups.Single();

        var check = await CheckAsync(group, first, second);

        check.Approved.Count.Must().Be(0);
    }

    private DuplicateFileFinder CreateFinder() => new(_files, _storage);

    private Task<DuplicateScanResult> FindAsync(string[]? roots = null, string[]? exclusions = null)
        => CreateFinder().FindAsync(new DuplicateScanOptions(roots ?? [_root], exclusions ?? []));

    private Task<DuplicateRemovalCheck> CheckAsync(DuplicateGroup group, params string[] paths)
        => CreateFinder().CheckRemovalAsync([new DuplicateRemovalRequest(group, paths.ToHashSet())]);

    private static IEnumerable<string> PathsOf(DuplicateGroup group)
        => group.Locations.Select(location => location.FullPath);

    private string Write(string relativePath, string contents)
    {
        var path = Path.GetFullPath(Path.Combine(_root, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        File.SetLastWriteTimeUtc(path, Stamp);
        return path;
    }

    private sealed class HookedFiles : ITreeSyncFileAccessor
    {
        private readonly LocalTreeSyncFileAccessor _inner = LocalTreeSyncFileAccessor.Instance;

        public ConcurrentBag<string> Hashed { get; } = [];
        public Action<string>? AfterHash { get; set; }
        public string? UnreadableFile { get; set; }
        public string? UnreadableFolder { get; set; }

        public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
            => directoryPath == UnreadableFolder
                ? throw new UnauthorizedAccessException()
                : _inner.EnumerateChildren(directoryPath, includeHidden);

        public string? ResolveCanonicalDirectoryPath(string directoryPath)
            => _inner.ResolveCanonicalDirectoryPath(directoryPath);

        public async Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
        {
            if (filePath == UnreadableFile)
                throw new IOException("The file is in use.");

            Hashed.Add(filePath);
            var hash = await _inner.ComputeSha256Async(filePath, cancellationToken);
            AfterHash?.Invoke(filePath);
            cancellationToken.ThrowIfCancellationRequested();
            return hash;
        }

        public FolderTreeEntrySide? TryStatFile(string filePath) => _inner.TryStatFile(filePath);

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
            => throw new InvalidOperationException("A scan must never write.");
    }

    private sealed class FakeStorage : IFileStorageInfoProvider
    {
        private readonly ConcurrentDictionary<string, FileStorageInfo> _known = new();
        private int _nextId;

        public void Set(string path, uint fileId, uint linkCount)
            => _known[path] = new FileStorageInfo(1, fileId, linkCount, IsOnlineOnly: false);

        public void SetOnlineOnly(string path) => _known[path] = new FileStorageInfo(0, 0, 0, IsOnlineOnly: true);

        public FileStorageInfo? GetStorageInfo(string filePath)
            => _known.GetOrAdd(
                filePath,
                _ => new FileStorageInfo(1, (UInt128)Interlocked.Increment(ref _nextId), 1, IsOnlineOnly: false));
    }
}
