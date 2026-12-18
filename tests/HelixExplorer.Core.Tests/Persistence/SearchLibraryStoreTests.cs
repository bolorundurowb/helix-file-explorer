using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using Microsoft.Data.Sqlite;

namespace HelixExplorer.Core.Tests.Persistence;

public sealed class SearchLibraryStoreTests
{
    private static string NewTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"helix-search-lib-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string root)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    [Fact]
    public void UpsertAndDeleteSavedSearch_shouldPersistVersionedDefinitionAcrossReopen()
    {
        var root = NewTempRoot();
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");

        try
        {
            var id = Guid.NewGuid();
            var now = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

            using (var db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), dbPath, settingsPath))
            {
                var store = new SearchLibraryStore(db);
                store.UpsertSavedSearch(new SavedSearchDefinition(
                    id,
                    "Budget PDFs",
                    "budget ext:pdf",
                    SearchScopeKind.Subfolders,
                    [@"C:\Finance"],
                    SavedSearchDefinition.CurrentDefinitionVersion,
                    now,
                    now));
            }

            using (var db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), dbPath, settingsPath))
            {
                var store = new SearchLibraryStore(db);
                var loaded = store.LoadSavedSearches();

                loaded.Count.Must().Be(1);
                loaded[0].Id.Must().Be(id);
                loaded[0].Name.Must().Be("Budget PDFs");
                loaded[0].Query.Must().Be("budget ext:pdf");
                loaded[0].Scope.Must().Be(SearchScopeKind.Subfolders);
                loaded[0].RootPaths.Count.Must().Be(1);
                loaded[0].RootPaths[0].Must().Be(@"C:\Finance");
                loaded[0].DefinitionVersion.Must().Be(SavedSearchDefinition.CurrentDefinitionVersion);

                store.DeleteSavedSearch(id).Must().BeTrue();
            }

            using (var db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), dbPath, settingsPath))
            {
                var store = new SearchLibraryStore(db);
                store.LoadSavedSearches().Count.Must().Be(0);
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void ClearSearchHistory_shouldPreserveSavedSearches()
    {
        var root = NewTempRoot();
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");

        try
        {
            using var db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), dbPath, settingsPath);
            var store = new SearchLibraryStore(db);
            var now = DateTimeOffset.UtcNow;

            store.UpsertSavedSearch(new SavedSearchDefinition(
                Guid.NewGuid(),
                "Invoices",
                "invoice ext:pdf",
                SearchScopeKind.CurrentFolder,
                [@"C:\Invoices"],
                SavedSearchDefinition.CurrentDefinitionVersion,
                now,
                now));

            store.RecordSearchHistory(new SearchHistoryEntry(
                Guid.NewGuid(),
                "draft notes",
                SearchScopeKind.Subfolders,
                [@"C:\Docs"],
                now));

            store.LoadRecentSearches().Count.Must().Be(1);

            store.ClearSearchHistory();

            store.LoadRecentSearches().Count.Must().Be(0);
            store.LoadSavedSearches().Count.Must().Be(1);
            store.LoadSavedSearches()[0].Name.Must().Be("Invoices");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void RecordSearchHistory_shouldDeduplicateMatchingQueryAndOrderNewestFirst()
    {
        var root = NewTempRoot();
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");

        try
        {
            using var db = new SqliteAppDatabase(new JsonSettingsStore(settingsPath), dbPath, settingsPath);
            var store = new SearchLibraryStore(db);
            var t1 = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
            var t2 = t1.AddMinutes(5);
            var t3 = t1.AddMinutes(10);

            store.RecordSearchHistory(new SearchHistoryEntry(Guid.NewGuid(), "alpha", SearchScopeKind.Subfolders, [@"C:\Work"], t1));
            store.RecordSearchHistory(new SearchHistoryEntry(Guid.NewGuid(), "beta", SearchScopeKind.Subfolders, [@"C:\Work"], t2));
            store.RecordSearchHistory(new SearchHistoryEntry(Guid.NewGuid(), "alpha", SearchScopeKind.Subfolders, [@"C:\Work"], t3));

            var recent = store.LoadRecentSearches();

            recent.Count.Must().Be(2);
            recent[0].Query.Must().Be("alpha");
            recent[1].Query.Must().Be("beta");
        }
        finally
        {
            Cleanup(root);
        }
    }
}
