using HelixExplorer.Core.FileSystem;
using System.Globalization;
using System.Text.Json;
using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Persistence;

/// <summary>
/// SQLite-backed <see cref="ISearchLibraryStore"/>. All commands execute under
/// <see cref="IAppDatabase.ConnectionGate"/> against the versioned v3 schema.
/// </summary>
public sealed class SearchLibraryStore(IAppDatabase db) : ISearchLibraryStore
{
    public event EventHandler? Changed;

    public IReadOnlyList<SavedSearchDefinition> LoadSavedSearches()
    {
        db.Initialize();
        var results = new List<SavedSearchDefinition>();

        lock (db.ConnectionGate)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, query, scope, roots_json, definition_version, created_utc, updated_utc
                FROM saved_searches
                ORDER BY updated_utc DESC, name COLLATE NOCASE ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!Guid.TryParse(reader.GetString(0), out var id))
                    continue;

                var name = reader.GetString(1);
                var query = reader.GetString(2);
                var scope = (SearchScopeKind)reader.GetInt32(3);
                var roots = DeserializeRoots(reader.GetString(4));
                var version = reader.GetInt32(5);
                var created = ParseTimestamp(reader.GetString(6));
                var updated = ParseTimestamp(reader.GetString(7));

                results.Add(new SavedSearchDefinition(id, name, query, scope, roots, version, created, updated));
            }
        }

        return results;
    }

    public void UpsertSavedSearch(SavedSearchDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        db.Initialize();

        var normalizedRoots = NormalizeRoots(definition.RootPaths);
        var version = definition.DefinitionVersion > 0
            ? definition.DefinitionVersion
            : SavedSearchDefinition.CurrentDefinitionVersion;

        lock (db.ConnectionGate)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO saved_searches (
                    id, name, query, scope, roots_json, definition_version, created_utc, updated_utc
                )
                VALUES (
                    @id, @name, @query, @scope, @rootsJson, @version, @createdUtc, @updatedUtc
                )
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    query = excluded.query,
                    scope = excluded.scope,
                    roots_json = excluded.roots_json,
                    definition_version = excluded.definition_version,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("@id", definition.Id.ToString("D"));
            cmd.Parameters.AddWithValue("@name", definition.Name.Trim());
            cmd.Parameters.AddWithValue("@query", definition.Query);
            cmd.Parameters.AddWithValue("@scope", (int)definition.Scope);
            cmd.Parameters.AddWithValue("@rootsJson", JsonSerializer.Serialize(normalizedRoots));
            cmd.Parameters.AddWithValue("@version", version);
            cmd.Parameters.AddWithValue("@createdUtc", definition.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@updatedUtc", definition.UpdatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool DeleteSavedSearch(Guid id)
    {
        db.Initialize();
        int affected;

        lock (db.ConnectionGate)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "DELETE FROM saved_searches WHERE id = @id;";
            cmd.Parameters.AddWithValue("@id", id.ToString("D"));
            affected = cmd.ExecuteNonQuery();
        }

        if (affected > 0)
            Changed?.Invoke(this, EventArgs.Empty);

        return affected > 0;
    }

    public IReadOnlyList<SearchHistoryEntry> LoadRecentSearches(int limit = 20)
    {
        db.Initialize();
        var cappedLimit = Math.Clamp(limit, 1, 200);
        var results = new List<SearchHistoryEntry>();

        lock (db.ConnectionGate)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, query, scope, roots_json, executed_utc
                FROM search_history
                ORDER BY executed_utc DESC
                LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@limit", cappedLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!Guid.TryParse(reader.GetString(0), out var id))
                    continue;

                var query = reader.GetString(1);
                var scope = (SearchScopeKind)reader.GetInt32(2);
                var roots = DeserializeRoots(reader.GetString(3));
                var executed = ParseTimestamp(reader.GetString(4));

                results.Add(new SearchHistoryEntry(id, query, scope, roots, executed));
            }
        }

        return results;
    }

    public void RecordSearchHistory(SearchHistoryEntry entry, int maxEntries = 30)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Query))
            return;

        db.Initialize();
        var trimmedQuery = entry.Query.Trim();
        var normalizedRoots = NormalizeRoots(entry.RootPaths);
        var rootsJson = JsonSerializer.Serialize(normalizedRoots);
        var cappedMax = Math.Clamp(maxEntries, 1, 200);

        lock (db.ConnectionGate)
        {
            using var tx = db.Connection.BeginTransaction();

            // Deduplicate matching (query, scope, roots) so repeating a search bumps it to the top.
            using (var dedupe = db.Connection.CreateCommand())
            {
                dedupe.Transaction = tx;
                dedupe.CommandText = """
                    DELETE FROM search_history
                    WHERE query = @query COLLATE NOCASE
                      AND scope = @scope
                      AND roots_json = @rootsJson COLLATE NOCASE;
                    """;
                dedupe.Parameters.AddWithValue("@query", trimmedQuery);
                dedupe.Parameters.AddWithValue("@scope", (int)entry.Scope);
                dedupe.Parameters.AddWithValue("@rootsJson", rootsJson);
                dedupe.ExecuteNonQuery();
            }

            using (var insert = db.Connection.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO search_history (id, query, scope, roots_json, executed_utc)
                    VALUES (@id, @query, @scope, @rootsJson, @executedUtc);
                    """;
                insert.Parameters.AddWithValue("@id", entry.Id.ToString("D"));
                insert.Parameters.AddWithValue("@query", trimmedQuery);
                insert.Parameters.AddWithValue("@scope", (int)entry.Scope);
                insert.Parameters.AddWithValue("@rootsJson", rootsJson);
                insert.Parameters.AddWithValue("@executedUtc", entry.ExecutedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                insert.ExecuteNonQuery();
            }

            using (var trim = db.Connection.CreateCommand())
            {
                trim.Transaction = tx;
                trim.CommandText = """
                    DELETE FROM search_history
                    WHERE id NOT IN (
                        SELECT id FROM search_history
                        ORDER BY executed_utc DESC
                        LIMIT @maxEntries
                    );
                    """;
                trim.Parameters.AddWithValue("@maxEntries", cappedMax);
                trim.ExecuteNonQuery();
            }

            tx.Commit();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSearchHistory()
    {
        db.Initialize();
        int affected;

        lock (db.ConnectionGate)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "DELETE FROM search_history;";
            affected = cmd.ExecuteNonQuery();
        }

        if (affected > 0)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string[] NormalizeRoots(IReadOnlyList<string> roots)
    {
        if (roots.Count == 0)
            return [];

        var seen = new HashSet<string>(PathUtilities.PathComparer);
        var list = new List<string>(roots.Count);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            var trimmed = root.Trim();
            if (seen.Add(trimmed))
                list.Add(trimmed);
        }

        return [.. list];
    }

    private static string[] DeserializeRoots(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTimeOffset ParseTimestamp(string value)
    {
        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;
    }
}
