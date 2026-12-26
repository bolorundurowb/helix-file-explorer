using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Tests.Persistence;

public sealed class StorageSnapshotStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("helix-storage-store-").FullName;
    private readonly SqliteAppDatabase _db;
    private readonly StorageSnapshotStore _store;

    public StorageSnapshotStoreTests()
    {
        var settingsPath = Path.Combine(_root, "settings.json");
        _db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), ":memory:", settingsPath);
        _store = new StorageSnapshotStore(_db);
    }

    [Fact]
    public void Load_shouldReturnTheSavedSnapshot()
    {
        var saved = CreateSnapshot("Projects", totalBytes: 12) with { IsPartial = true };
        _store.Save(saved);

        var loaded = _store.Load(saved.RootPath).Single();

        loaded.RootPath.Must().Be(saved.RootPath);
        loaded.TakenUtc.Must().Be(saved.TakenUtc);
        loaded.TotalBytes.Must().Be(12);
        loaded.IsPartial.Must().BeTrue();
        loaded.FolderBytes["Media"].Must().Be(12);
    }

    [Fact]
    public void Save_shouldKeepOnlyTheNewestSnapshotsOfAFolder()
    {
        for (var bytes = 1; bytes <= IStorageSnapshotStore.MaxSnapshotsPerFolder + 2; bytes++)
            _store.Save(CreateSnapshot("Projects", bytes));

        var loaded = _store.Load(CreateSnapshot("Projects", 0).RootPath);

        loaded.Count.Must().Be(IStorageSnapshotStore.MaxSnapshotsPerFolder);
        loaded[0].TotalBytes.Must().Be(IStorageSnapshotStore.MaxSnapshotsPerFolder + 2);
        loaded[^1].TotalBytes.Must().Be(3);
    }

    [Fact]
    public void Save_shouldForgetTheOldestFolder_whenThereAreTooManyFolders()
    {
        for (var index = 0; index <= IStorageSnapshotStore.MaxFolders; index++)
            _store.Save(CreateSnapshot($"Folder{index}", 1));

        var oldest = _store.Load(CreateSnapshot("Folder0", 0).RootPath);
        var next = _store.Load(CreateSnapshot("Folder1", 0).RootPath);

        oldest.Count.Must().Be(0);
        next.Count.Must().Be(1);
    }

    [Fact]
    public void Clear_shouldRemoveOnlyTheRequestedFolder()
    {
        var first = CreateSnapshot("First", 1);
        var second = CreateSnapshot("Second", 1);
        _store.Save(first);
        _store.Save(second);

        _store.Clear(first.RootPath);

        _store.Load(first.RootPath).Count.Must().Be(0);
        _store.Load(second.RootPath).Count.Must().Be(1);
    }

    public void Dispose()
    {
        _db.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private StorageSnapshot CreateSnapshot(string name, long totalBytes)
        => new(
            Path.Combine(_root, name),
            new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            totalBytes,
            IsPartial: false,
            IsTruncated: false,
            new Dictionary<string, long> { ["Media"] = totalBytes });
}
