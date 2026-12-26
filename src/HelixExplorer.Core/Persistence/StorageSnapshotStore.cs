using System.Globalization;
using System.Text.Json;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Persistence;

public sealed class StorageSnapshotStore(IAppDatabase db) : IStorageSnapshotStore
{
    public IReadOnlyList<StorageSnapshot> Load(string rootPath)
    {
        db.Initialize();
        var snapshots = new List<StorageSnapshot>();

        lock (db.ConnectionGate)
        {
            using var command = db.Connection.CreateCommand();
            command.CommandText = """
                SELECT path, taken_utc, total_bytes, is_partial, is_truncated, folders_json
                FROM storage_snapshots
                WHERE path_key = @key
                ORDER BY id DESC;
                """;
            command.Parameters.AddWithValue("@key", PathUtilities.GetPathKey(rootPath));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!DateTimeOffset.TryParse(
                        reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var taken)
                    || DeserializeFolders(reader.GetString(5)) is not { } folders)
                {
                    continue;
                }

                snapshots.Add(new StorageSnapshot(
                    reader.GetString(0),
                    taken,
                    reader.GetInt64(2),
                    reader.GetBoolean(3),
                    reader.GetBoolean(4),
                    folders));
            }
        }

        return snapshots;
    }

    public void Save(StorageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        db.Initialize();
        var folders = JsonSerializer.Serialize(snapshot.FolderBytes);

        lock (db.ConnectionGate)
        {
            using var transaction = db.Connection.BeginTransaction();
            using var command = db.Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO storage_snapshots (path, path_key, taken_utc, total_bytes, is_partial, is_truncated, folders_json)
                VALUES (@path, @key, @taken, @total, @partial, @truncated, @folders);

                DELETE FROM storage_snapshots
                WHERE path_key = @key
                  AND id NOT IN (
                      SELECT id FROM storage_snapshots WHERE path_key = @key ORDER BY id DESC LIMIT @maxSnapshots);

                DELETE FROM storage_snapshots
                WHERE path_key NOT IN (
                    SELECT path_key FROM storage_snapshots GROUP BY path_key ORDER BY MAX(id) DESC LIMIT @maxFolders);
                """;
            command.Parameters.AddWithValue("@path", snapshot.RootPath);
            command.Parameters.AddWithValue("@key", PathUtilities.GetPathKey(snapshot.RootPath));
            command.Parameters.AddWithValue("@taken", snapshot.TakenUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("@total", snapshot.TotalBytes);
            command.Parameters.AddWithValue("@partial", snapshot.IsPartial);
            command.Parameters.AddWithValue("@truncated", snapshot.IsTruncated);
            command.Parameters.AddWithValue("@folders", folders);
            command.Parameters.AddWithValue("@maxSnapshots", IStorageSnapshotStore.MaxSnapshotsPerFolder);
            command.Parameters.AddWithValue("@maxFolders", IStorageSnapshotStore.MaxFolders);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void Clear(string rootPath)
    {
        db.Initialize();

        lock (db.ConnectionGate)
        {
            using var command = db.Connection.CreateCommand();
            command.CommandText = "DELETE FROM storage_snapshots WHERE path_key = @key;";
            command.Parameters.AddWithValue("@key", PathUtilities.GetPathKey(rootPath));
            command.ExecuteNonQuery();
        }
    }

    private static Dictionary<string, long>? DeserializeFolders(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, long>>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
