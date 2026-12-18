using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Persistence;

/// <summary>
/// Persists versioned saved search definitions and recent search history separately
/// from search results so saved queries survive history clears and window restarts.
/// </summary>
public interface ISearchLibraryStore
{
    event EventHandler? Changed;

    IReadOnlyList<SavedSearchDefinition> LoadSavedSearches();

    void UpsertSavedSearch(SavedSearchDefinition definition);

    bool DeleteSavedSearch(Guid id);

    IReadOnlyList<SearchHistoryEntry> LoadRecentSearches(int limit = 20);

    void RecordSearchHistory(SearchHistoryEntry entry, int maxEntries = 30);

    void ClearSearchHistory();
}
