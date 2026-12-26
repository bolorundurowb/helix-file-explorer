using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Tests.Storage;

/// <summary>An in-memory folder tree with unreadable folders, links and repeated identities.</summary>
internal sealed class FakeStorageEntrySource : IStorageEntrySource
{
    private readonly Dictionary<string, List<StorageEntry>> _folders = [];
    private readonly HashSet<string> _unreadable = [];

    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "storage-root");

    public List<string> Reads { get; } = [];

    public Action<string>? Reading { get; set; }

    public FakeStorageEntrySource() => _folders[Root] = [];

    public FakeStorageEntrySource File(string path, long size, ulong? id = null)
        => Add(path, isDirectory: false, size, isLink: false, id);

    public FakeStorageEntrySource Folder(string path, ulong? id = null) => Add(path, isDirectory: true, 0, isLink: false, id);

    public FakeStorageEntrySource Link(string path) => Add(path, isDirectory: true, 0, isLink: true, id: null);

    public FakeStorageEntrySource Unreadable(string path)
    {
        Folder(path);
        _unreadable.Add(FullPath(path));
        return this;
    }

    public void ReadDirectory(string path, List<StorageEntry> entries, CancellationToken cancellationToken)
    {
        Reading?.Invoke(path);
        cancellationToken.ThrowIfCancellationRequested();
        Reads.Add(path);
        entries.AddRange(_folders[path]);
        if (_unreadable.Contains(path))
            throw new UnauthorizedAccessException("Access is denied.");
    }

    public StorageScan Scan()
    {
        var scan = new StorageScan(this, Root);
        scan.Run(progress: null, CancellationToken.None);
        return scan;
    }

    public static string FullPath(string path) => Path.Combine([Root, .. path.Split('/')]);

    private FakeStorageEntrySource Add(string path, bool isDirectory, long size, bool isLink, ulong? id)
    {
        var fullPath = FullPath(path);
        var parent = Path.GetDirectoryName(fullPath)!;
        if (!_folders.TryGetValue(parent, out var siblings))
        {
            Folder(string.Join('/', path.Split('/')[..^1]));
            siblings = _folders[parent];
        }

        siblings.Add(new StorageEntry(
            Path.GetFileName(fullPath), isDirectory, size, isLink, id is { } value ? new StorageItemIdentity(1, value) : null));
        if (isDirectory)
            _folders.TryAdd(fullPath, []);
        return this;
    }
}
