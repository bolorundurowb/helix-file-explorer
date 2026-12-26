using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Persistence;

/// <summary>
/// Keeps the most recent storage snapshots. Older snapshots are removed on every save, so the history is
/// limited to <see cref="MaxSnapshotsPerFolder"/> for each of the <see cref="MaxFolders"/> latest folders.
/// </summary>
public interface IStorageSnapshotStore
{
    const int MaxSnapshotsPerFolder = 5;
    const int MaxFolders = 50;

    /// <summary>Snapshots of <paramref name="rootPath"/>, newest first.</summary>
    IReadOnlyList<StorageSnapshot> Load(string rootPath);

    void Save(StorageSnapshot snapshot);

    void Clear(string rootPath);
}
