using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;

namespace HelixExplorer.ViewModels;

public partial class PaneViewModel
{
    public const string IndexedScopeUnavailableTooltip =
        "Indexed system search is unavailable until a search index provider is installed.";

    private readonly Dictionary<string, SearchMatchContext> _searchMatchContexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemEntry> _streamedSearchEntries = [];
    private long _activeSearchGeneration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurrentFolderScope))]
    [NotifyPropertyChangedFor(nameof(IsSubfoldersScope))]
    [NotifyPropertyChangedFor(nameof(IsSelectedLocationsScope))]
    [NotifyPropertyChangedFor(nameof(CanResetSearch))]
    private SearchScopeKind _searchScope = SearchScopeKind.CurrentFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchStatusBanner))]
    [NotifyPropertyChangedFor(nameof(SearchStatusBannerText))]
    private bool _isSearchStreaming;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchStatusBanner))]
    [NotifyPropertyChangedFor(nameof(SearchStatusBannerText))]
    private bool _isSearchCapped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchStatusBanner))]
    [NotifyPropertyChangedFor(nameof(SearchStatusBannerText))]
    private int _searchScannedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchStatusBanner))]
    [NotifyPropertyChangedFor(nameof(SearchStatusBannerText))]
    private int _searchUnreadableCount;

    public ObservableCollection<SearchFilterChip> SearchFilterChips { get; } = [];

    public ObservableCollection<string> SelectedSearchLocations { get; } = [];

    public ParsedSearchQuery ParsedQuery { get; private set; } = ParsedSearchQuery.Empty;

    public bool IsCurrentFolderScope => SearchScope == SearchScopeKind.CurrentFolder;

    public bool IsSubfoldersScope => SearchScope == SearchScopeKind.Subfolders;

    public bool IsSelectedLocationsScope => SearchScope == SearchScopeKind.SelectedLocations;

    public bool HasSearchFilterChips => SearchFilterChips.Count > 0;

    public bool HasSearchQueryError => ParsedQuery.HasErrors;

    public string SearchQueryErrorText => ParsedQuery.FirstErrorMessage;

    public bool CanOpenContainingFolder => IsSearchMode && SelectedEntry is not null;

    public bool HasSearchStatusBanner =>
        IsSearchMode && (IsSearchStreaming || IsSearchCapped || SearchUnreadableCount > 0);

    public string SearchStatusBannerText
    {
        get
        {
            if (!IsSearchMode)
                return string.Empty;

            var parts = new List<string>(3);
            if (IsSearchStreaming)
            {
                parts.Add($"Searching… {_streamedSearchEntries.Count} match{(_streamedSearchEntries.Count == 1 ? string.Empty : "es")} ({SearchScannedCount} scanned)");
            }
            else if (IsSearchCapped)
            {
                parts.Add($"Showing first {_streamedSearchEntries.Count} matches (results capped — narrow your query to see more)");
            }
            else
            {
                parts.Add($"{_streamedSearchEntries.Count} match{(_streamedSearchEntries.Count == 1 ? string.Empty : "es")}");
            }

            if (SearchUnreadableCount > 0)
            {
                parts.Add($"{SearchUnreadableCount} unreadable item{(SearchUnreadableCount == 1 ? string.Empty : "s")} skipped");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool CanResetSearch =>
        !string.IsNullOrWhiteSpace(FilterText)
        || SelectedSearchLocations.Count > 0
        || SearchScope != SearchScopeKind.CurrentFolder;

    public string SelectedLocationsSummary => SelectedSearchLocations.Count switch
    {
        0 => string.IsNullOrWhiteSpace(CurrentPath) ? "No locations" : Path.GetFileName(CurrentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        1 => Path.GetFileName(SelectedSearchLocations[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        var n => $"{n} locations",
    };

    public event EventHandler? FocusQueryInputRequested;

    internal void UpdateParsedQuery(string? query)
    {
        ParsedQuery = SearchQueryParser.Parse(query);

        SearchFilterChips.Clear();
        foreach (var chip in ParsedQuery.Chips)
            SearchFilterChips.Add(chip);

        OnPropertyChanged(nameof(ParsedQuery));
        OnPropertyChanged(nameof(HasSearchFilterChips));
        OnPropertyChanged(nameof(HasSearchQueryError));
        OnPropertyChanged(nameof(SearchQueryErrorText));
        OnPropertyChanged(nameof(CanResetSearch));
        OnPropertyChanged(nameof(CanOpenContainingFolder));
    }

    internal void ResetStreamingSearchState()
    {
        _activeSearchGeneration = _searchCoordinator.CurrentGeneration;
        _streamedSearchEntries.Clear();
        _searchMatchContexts.Clear();
        IsSearchStreaming = false;
        IsSearchCapped = false;
        SearchScannedCount = 0;
        SearchUnreadableCount = 0;
        OnPropertyChanged(nameof(HasSearchStatusBanner));
        OnPropertyChanged(nameof(SearchStatusBannerText));
        OnPropertyChanged(nameof(CanOpenContainingFolder));
    }

    internal long BeginStreamingSearchSession()
    {
        _streamedSearchEntries.Clear();
        _searchMatchContexts.Clear();
        IsSearchStreaming = true;
        IsSearchCapped = false;
        SearchScannedCount = 0;
        SearchUnreadableCount = 0;
        _activeSearchGeneration = _searchCoordinator.NextGeneration();
        OnPropertyChanged(nameof(HasSearchStatusBanner));
        OnPropertyChanged(nameof(SearchStatusBannerText));
        return _activeSearchGeneration;
    }

    /// <summary>
    /// Applies one streamed search batch if its generation matches the active search. Stale or
    /// out-of-order batches from superseded queries or folders are silently discarded.
    /// </summary>
    internal bool TryApplySearchBatch(long generation, SearchBatch batch)
    {
        if (_disposed || !IsSearchMode || generation != _activeSearchGeneration)
            return false;

        foreach (var item in batch.Items)
        {
            if (!_searchMatchContexts.ContainsKey(item.Entry.FullPath))
                _streamedSearchEntries.Add(item.Entry);

            _searchMatchContexts[item.Entry.FullPath] = item.Context;
        }

        SearchScannedCount = Math.Max(SearchScannedCount, batch.ScannedCount);
        SearchUnreadableCount = Math.Max(SearchUnreadableCount, batch.UnreadableCount);
        IsSearchCapped = batch.Capped;
        IsSearchStreaming = !batch.IsFinal;

        _allEntries = _streamedSearchEntries.ToList();
        ApplySortAndPublish();

        OnPropertyChanged(nameof(HasSearchStatusBanner));
        OnPropertyChanged(nameof(SearchStatusBannerText));
        OnPropertyChanged(nameof(CanOpenContainingFolder));
        return true;
    }

    private void ApplySearchContextsToEntries(IReadOnlyList<EntryItemViewModel> entries)
    {
        if (IsSearchMode && _searchMatchContexts.Count > 0)
        {
            foreach (var item in entries)
            {
                if (_searchMatchContexts.TryGetValue(item.FullPath, out var ctx))
                    item.ApplySearchContext(ctx);
                else
                    item.ApplySearchContext(null);
            }

            return;
        }

        if (IsFilterMode && !ParsedQuery.IsEmpty)
        {
            foreach (var item in entries)
            {
                var highlights = SearchMatchHighlighter.FindNameHighlights(item.DisplayName, ParsedQuery);
                item.ApplySearchContext(highlights.Count > 0
                    ? new SearchMatchContext(null, null, highlights, null)
                    : null);
            }

            return;
        }

        foreach (var item in entries)
            item.ApplySearchContext(null);
    }

    internal IReadOnlyList<string> GetEffectiveSearchRoots()
    {
        if (SearchScope == SearchScopeKind.SelectedLocations && SelectedSearchLocations.Count > 0)
            return SelectedSearchLocations.ToList();

        return string.IsNullOrWhiteSpace(CurrentPath) ? [] : [CurrentPath];
    }

    [RelayCommand]
    public async Task OpenContainingFolderAsync(EntryItemViewModel? item = null)
    {
        var target = item ?? SelectedEntry;
        if (target is null || string.IsNullOrWhiteSpace(target.FullPath))
            return;

        var parent = Path.GetDirectoryName(target.FullPath);
        if (string.IsNullOrWhiteSpace(parent))
            return;

        var targetPath = target.FullPath;
        ClearFilter();
        _pendingSelectionRestore = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { targetPath };
        _pendingSelectedEntryPath = targetPath;
        NavigateTo(parent);
        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public void SetSearchScope(SearchScopeKind scope)
    {
        if (scope == SearchScopeKind.IndexedSystem || !CanQueryListing)
            return;

        SearchScope = scope;
        if (scope == SearchScopeKind.SelectedLocations
            && SelectedSearchLocations.Count == 0
            && !string.IsNullOrWhiteSpace(CurrentPath))
        {
            SelectedSearchLocations.Add(CurrentPath);
            OnPropertyChanged(nameof(SelectedLocationsSummary));
        }

        if (scope == SearchScopeKind.CurrentFolder)
        {
            CancelSearch();
            OmnibarMode = OmnibarMode.Filter;
            _allEntries = _directoryEntries;
            ApplySortAndPublish();
        }
        else
        {
            OmnibarMode = OmnibarMode.Search;
            if (!string.IsNullOrWhiteSpace(FilterText))
                OnFilterTextChanged(FilterText);
        }

        OnPropertyChanged(nameof(CanOpenContainingFolder));
        FocusQueryInputRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void SelectCurrentFolderScope() => SetSearchScope(SearchScopeKind.CurrentFolder);

    [RelayCommand]
    public void SelectSubfoldersScope() => SetSearchScope(SearchScopeKind.Subfolders);

    [RelayCommand]
    public void SelectLocationsScope() => SetSearchScope(SearchScopeKind.SelectedLocations);

    public void AddSearchLocation(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (!SelectedSearchLocations.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedSearchLocations.Add(path);
            OnPropertyChanged(nameof(SelectedLocationsSummary));
            OnPropertyChanged(nameof(CanResetSearch));
            if (IsSelectedLocationsScope && !string.IsNullOrWhiteSpace(FilterText))
                OnFilterTextChanged(FilterText);
        }
    }

    [RelayCommand]
    public void RemoveSearchLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var existing = SelectedSearchLocations.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
            return;

        SelectedSearchLocations.Remove(existing);
        OnPropertyChanged(nameof(SelectedLocationsSummary));
        OnPropertyChanged(nameof(CanResetSearch));

        if (IsSelectedLocationsScope && !string.IsNullOrWhiteSpace(FilterText))
            OnFilterTextChanged(FilterText);
    }

    [RelayCommand]
    public void ApplyQuickFilter(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return;

        FilterText = SearchQueryParser.AppendFilterToken(FilterText, token);
        FocusQueryInputRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void RemoveSearchChip(SearchFilterChip? chip)
    {
        if (chip is null)
            return;

        FilterText = SearchQueryParser.RemoveChip(FilterText, chip);
        FocusQueryInputRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void ResetSearchFilters()
    {
        CancelSearch();
        SelectedSearchLocations.Clear();
        OnPropertyChanged(nameof(SelectedLocationsSummary));

        if (FilterText.Length > 0)
            FilterText = string.Empty;
        else
            UpdateParsedQuery(string.Empty);

        if (IsQueryMode && SearchScope != SearchScopeKind.CurrentFolder)
        {
            SearchScope = SearchScopeKind.CurrentFolder;
            OmnibarMode = OmnibarMode.Filter;
        }

        _allEntries = _directoryEntries;
        ApplySortAndPublish();
        OnPropertyChanged(nameof(CanResetSearch));
        FocusQueryInputRequested?.Invoke(this, EventArgs.Empty);
    }
}
