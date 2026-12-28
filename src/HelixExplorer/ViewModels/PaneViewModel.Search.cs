using HelixExplorer.Localization;
using HelixExplorer.Core.FileSystem;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;

namespace HelixExplorer.ViewModels;

public partial class PaneViewModel
{
    private void OnIndexConfigurationChanged() => _dispatcher.Post(() =>
    {
        if (_disposed)
            return;
        OnPropertyChanged(nameof(CanUseIndexedScope));
        if (IsIndexedScope && !CanUseIndexedScope)
            SetSearchScope(SearchScopeKind.Subfolders);
        else if (IsIndexedScope && !string.IsNullOrWhiteSpace(FilterText))
            OnFilterTextChanged(FilterText);
    });

    public static string IndexedScopeUnavailableTooltip =>
        UiStrings.Get("IndexedSystemSearchIsUnavailableUntilASearch");

    private readonly Dictionary<string, SearchMatchContext> _searchMatchContexts = new(PathUtilities.PathComparer);
    private readonly List<FileSystemEntry> _streamedSearchEntries = [];
    private long _activeSearchGeneration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurrentFolderScope))]
    [NotifyPropertyChangedFor(nameof(IsSubfoldersScope))]
    [NotifyPropertyChangedFor(nameof(IsSelectedLocationsScope))]
    [NotifyPropertyChangedFor(nameof(IsIndexedScope))]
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

    public bool IsIndexedScope => SearchScope == SearchScopeKind.IndexedSystem;
    public bool CanUseIndexedScope => _searchCoordinator.Index?.Configuration is { Enabled: true, Roots.Length: > 0 };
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
                parts.Add(UiStrings.Format(_streamedSearchEntries.Count == 1 ? "SearchingMatchesScannedOne" : "SearchingMatchesScannedOther", _streamedSearchEntries.Count, SearchScannedCount));
            }
            else if (IsSearchCapped)
            {
                parts.Add(UiStrings.Format("ShowingFirstMatchesResultsCappedNarrowYourQuery", _streamedSearchEntries.Count));
            }
            else
            {
                parts.Add(UiStrings.Format(_streamedSearchEntries.Count == 1 ? "MatchesOne" : "MatchesOther", _streamedSearchEntries.Count));
            }

            if (SearchUnreadableCount > 0)
            {
                parts.Add(UiStrings.Format(SearchUnreadableCount == 1 ? "UnreadableItemsSkippedOne" : "UnreadableItemsSkippedOther", SearchUnreadableCount));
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
        0 => string.IsNullOrWhiteSpace(CurrentPath) ? UiStrings.Get("NoLocations") : Path.GetFileName(CurrentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        1 => Path.GetFileName(SelectedSearchLocations[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        var n => UiStrings.Format("Locations", n),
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
        OnPropertyChanged(nameof(CanSaveCurrentSearch));
        OnPropertyChanged(nameof(SaveSearchScopeSummary));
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

        if (batch.IsFinal && !string.IsNullOrWhiteSpace(FilterText) && _lastRecordedSearchGeneration != generation)
        {
            _lastRecordedSearchGeneration = generation;
            RecordSearchHistoryEntry(FilterText, SearchScope, GetEffectiveSearchRoots());
        }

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
        if (IsIndexedScope && _searchCoordinator.Index is { } index)
            return index.Configuration.Roots;
        if (SearchScope == SearchScopeKind.SelectedLocations && SelectedSearchLocations.Count > 0)
            return SelectedSearchLocations.ToList();

        return string.IsNullOrWhiteSpace(CurrentPath) ? [] : [CurrentPath];
    }

    [RelayCommand]
    public async Task OpenContainingFolderAsync(EntryItemViewModel? item = null)
    {
        var target = item ?? SelectedEntry;
        if (target is not null)
            await ShowInContainingFolderAsync(target.FullPath).ConfigureAwait(true);
    }

    /// <summary>Opens the folder that holds <paramref name="targetPath"/> and selects the item there.</summary>
    internal async Task ShowInContainingFolderAsync(string targetPath)
    {
        var parent = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrWhiteSpace(parent))
            return;

        ClearFilter();
        _pendingSelectionRestore = new HashSet<string>(PathUtilities.PathComparer) { targetPath };
        _pendingSelectedEntryPath = targetPath;
        NavigateTo(parent);
        await RefreshAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public void SetSearchScope(SearchScopeKind scope)
    {
        if ((scope == SearchScopeKind.IndexedSystem && !CanUseIndexedScope) || !CanQueryListing)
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

    [RelayCommand]
    public void SelectIndexedScope() => SetSearchScope(SearchScopeKind.IndexedSystem);

    public void AddSearchLocation(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (!SelectedSearchLocations.Any(p => PathUtilities.PathsEqual(p, path)))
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

        var existing = SelectedSearchLocations.FirstOrDefault(p => PathUtilities.PathsEqual(p, path));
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

    private long _lastRecordedSearchGeneration;
    private bool _suppressHistorySettingPersist;

    [ObservableProperty]
    private bool _isSearchLibraryOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveSearchEditorHeading))]
    [NotifyPropertyChangedFor(nameof(SaveSearchConfirmLabel))]
    private bool _isSaveSearchEditorOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveSearchEditorHeading))]
    [NotifyPropertyChangedFor(nameof(SaveSearchConfirmLabel))]
    private Guid? _editingSavedSearchId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmSaveSearch))]
    private string _saveSearchNameInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmSaveSearch))]
    private string _saveSearchQueryInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchHistoryToggleLabel))]
    [NotifyPropertyChangedFor(nameof(RecentSearchesEmptyText))]
    private bool _isSearchHistoryEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchLibraryNotice))]
    private string _searchLibraryNoticeText = string.Empty;

    public ObservableCollection<SavedSearchDefinition> SavedSearches { get; } = [];

    public ObservableCollection<SearchHistoryEntry> RecentSearches { get; } = [];

    public bool HasSavedSearches => SavedSearches.Count > 0;

    public bool HasRecentSearches => RecentSearches.Count > 0;

    public bool HasSearchLibraryNotice => !string.IsNullOrWhiteSpace(SearchLibraryNoticeText);

    public bool CanSaveCurrentSearch => !string.IsNullOrWhiteSpace(FilterText);

    public bool CanConfirmSaveSearch =>
        !string.IsNullOrWhiteSpace(SaveSearchNameInput)
        && !string.IsNullOrWhiteSpace(SaveSearchQueryInput);

    public string SaveSearchEditorHeading =>
        EditingSavedSearchId.HasValue ? UiStrings.Get("EditSavedSearch") : UiStrings.Get("SaveSearch");

    public string SaveSearchConfirmLabel =>
        EditingSavedSearchId.HasValue ? UiStrings.Get("Update") : UiStrings.Get("Save");

    public string SearchLibraryButtonLabel =>
        SavedSearches.Count > 0 ? UiStrings.Format("Saved", SavedSearches.Count) : UiStrings.Get("SavedRecent");

    public string SearchHistoryToggleLabel =>
        IsSearchHistoryEnabled ? UiStrings.Get("DisableHistory") : UiStrings.Get("EnableHistory");

    public string RecentSearchesEmptyText =>
        IsSearchHistoryEnabled
            ? UiStrings.Get("NoRecentSearchesYet")
            : UiStrings.Get("SearchHistoryIsDisabledQueriesAreNotRecorded");

    public string SaveSearchScopeSummary =>
        SavedSearchFormatting.FormatScopeSummary(SearchScope, GetEffectiveSearchRoots());

    private void InitializeSearchLibrary()
    {
        _suppressHistorySettingPersist = true;
        try
        {
            IsSearchHistoryEnabled = _settingsStore.Load().SearchHistoryEnabled;
        }
        finally
        {
            _suppressHistorySettingPersist = false;
        }

        if (_searchLibrary is null)
            return;

        _searchLibrary.Changed += OnSearchLibraryChanged;
        ReloadSearchLibrary();
    }

    private void DisposeSearchLibrary()
    {
        if (_searchLibrary is not null)
            _searchLibrary.Changed -= OnSearchLibraryChanged;
    }

    private void OnSearchLibraryChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        _dispatcher.Post(ReloadSearchLibrary);
    }

    public void ReloadSearchLibrary()
    {
        if (_disposed || _searchLibrary is null)
            return;

        var saved = _searchLibrary.LoadSavedSearches();
        SavedSearches.Clear();
        foreach (var item in saved)
            SavedSearches.Add(item);

        var recent = _searchLibrary.LoadRecentSearches();
        RecentSearches.Clear();
        foreach (var item in recent)
            RecentSearches.Add(item);

        OnPropertyChanged(nameof(HasSavedSearches));
        OnPropertyChanged(nameof(HasRecentSearches));
        OnPropertyChanged(nameof(SearchLibraryButtonLabel));
    }

    partial void OnIsSearchHistoryEnabledChanged(bool value)
    {
        if (_suppressHistorySettingPersist)
            return;

        _settingsStore.Update(settings => settings.SearchHistoryEnabled = value);
    }

    [RelayCommand]
    public void ToggleSearchLibrary()
    {
        IsSearchLibraryOpen = !IsSearchLibraryOpen;
        if (IsSearchLibraryOpen)
            ReloadSearchLibrary();
    }

    [RelayCommand]
    public void BeginSaveCurrentSearch()
    {
        if (string.IsNullOrWhiteSpace(FilterText))
            return;

        EditingSavedSearchId = null;
        SaveSearchQueryInput = FilterText.Trim();
        SaveSearchNameInput = SuggestSavedSearchName(SaveSearchQueryInput);
        SearchLibraryNoticeText = string.Empty;
        IsSearchLibraryOpen = true;
        IsSaveSearchEditorOpen = true;
        OnPropertyChanged(nameof(SaveSearchScopeSummary));
    }

    [RelayCommand]
    public void BeginEditSavedSearch(SavedSearchDefinition? saved)
    {
        if (saved is null)
            return;

        EditingSavedSearchId = saved.Id;
        SaveSearchNameInput = saved.Name;
        SaveSearchQueryInput = saved.Query;
        SearchScope = saved.Scope == SearchScopeKind.IndexedSystem && !CanUseIndexedScope ? SearchScopeKind.SelectedLocations : saved.Scope;
        if (SearchScope == SearchScopeKind.SelectedLocations)
        {
            SelectedSearchLocations.Clear();
            foreach (var root in saved.RootPaths)
                SelectedSearchLocations.Add(root);
            OnPropertyChanged(nameof(SelectedLocationsSummary));
        }

        SearchLibraryNoticeText = string.Empty;
        IsSearchLibraryOpen = true;
        IsSaveSearchEditorOpen = true;
        OnPropertyChanged(nameof(SaveSearchScopeSummary));
    }

    [RelayCommand]
    public void CancelSaveSearchEditor()
    {
        IsSaveSearchEditorOpen = false;
        EditingSavedSearchId = null;
    }

    [RelayCommand]
    public void CommitSaveSearch()
    {
        if (!CanConfirmSaveSearch || _searchLibrary is null)
            return;

        var now = DateTimeOffset.UtcNow;
        var existing = EditingSavedSearchId.HasValue
            ? SavedSearches.FirstOrDefault(s => s.Id == EditingSavedSearchId.Value)
            : null;

        var roots = GetEffectiveSearchRoots();
        if (existing is not null && roots.Count == 0 && existing.RootPaths.Count > 0)
            roots = existing.RootPaths;

        var definition = new SavedSearchDefinition(
            Id: existing?.Id ?? Guid.NewGuid(),
            Name: SaveSearchNameInput.Trim(),
            Query: SaveSearchQueryInput.Trim(),
            Scope: SearchScope,
            RootPaths: roots,
            DefinitionVersion: SavedSearchDefinition.CurrentDefinitionVersion,
            CreatedUtc: existing?.CreatedUtc ?? now,
            UpdatedUtc: now);

        _searchLibrary.UpsertSavedSearch(definition);
        ReloadSearchLibrary();
        IsSaveSearchEditorOpen = false;
        EditingSavedSearchId = null;
        SearchLibraryNoticeText = string.Empty;
    }

    public SavedSearchDefinition? SaveCurrentSearch(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(FilterText) || _searchLibrary is null)
            return null;

        var now = DateTimeOffset.UtcNow;
        var definition = new SavedSearchDefinition(
            Id: Guid.NewGuid(),
            Name: name.Trim(),
            Query: FilterText.Trim(),
            Scope: SearchScope,
            RootPaths: GetEffectiveSearchRoots(),
            DefinitionVersion: SavedSearchDefinition.CurrentDefinitionVersion,
            CreatedUtc: now,
            UpdatedUtc: now);

        _searchLibrary.UpsertSavedSearch(definition);
        ReloadSearchLibrary();
        return definition;
    }

    [RelayCommand]
    public void DeleteSavedSearch(SavedSearchDefinition? saved)
    {
        if (saved is null || _searchLibrary is null)
            return;

        if (EditingSavedSearchId == saved.Id)
            CancelSaveSearchEditor();

        _searchLibrary.DeleteSavedSearch(saved.Id);
        ReloadSearchLibrary();
    }

    [RelayCommand]
    public async Task RunSavedSearchAsync(SavedSearchDefinition? saved)
    {
        if (saved is null)
            return;

        SearchLibraryNoticeText = string.Empty;
        var (resolvedRoots, replaced) = await ResolveRootsWithReplacementAsync(saved.Name, saved.RootPaths)
            .ConfigureAwait(true);

        if (resolvedRoots is null)
        {
            SearchLibraryNoticeText = UiStrings.Format("TheFolderForIsNoLongerAvailable", saved.Name);
            return;
        }

        if (replaced && _searchLibrary is not null)
        {
            var updated = saved with
            {
                RootPaths = resolvedRoots,
                UpdatedUtc = DateTimeOffset.UtcNow,
            };
            _searchLibrary.UpsertSavedSearch(updated);
            ReloadSearchLibrary();
            SearchLibraryNoticeText = UiStrings.Format("UpdatedToSearchTheReplacementFolder", saved.Name);
        }

        await ExecuteStoredSearchAsync(saved.Query, saved.Scope, resolvedRoots).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RunRecentSearchAsync(SearchHistoryEntry? entry)
    {
        if (entry is null)
            return;

        SearchLibraryNoticeText = string.Empty;
        var (resolvedRoots, _) = await ResolveRootsWithReplacementAsync(entry.Query, entry.RootPaths)
            .ConfigureAwait(true);

        if (resolvedRoots is null)
        {
            SearchLibraryNoticeText = UiStrings.Get("TheOriginalSearchFolderIsNoLongerAvailable");
            return;
        }

        await ExecuteStoredSearchAsync(entry.Query, entry.Scope, resolvedRoots).ConfigureAwait(true);
    }

    [RelayCommand]
    public void ClearSearchHistory()
    {
        if (_searchLibrary is null)
            return;

        _searchLibrary.ClearSearchHistory();
        ReloadSearchLibrary();
        SearchLibraryNoticeText = string.Empty;
    }

    [RelayCommand]
    public void ToggleSearchHistoryEnabled()
    {
        IsSearchHistoryEnabled = !IsSearchHistoryEnabled;
    }

    public void RecordCurrentSearchInHistory()
    {
        if (string.IsNullOrWhiteSpace(FilterText))
            return;

        RecordSearchHistoryEntry(FilterText, SearchScope, GetEffectiveSearchRoots());
    }

    private void RecordSearchHistoryEntry(string query, SearchScopeKind scope, IReadOnlyList<string> roots)
    {
        if (!IsSearchHistoryEnabled || _searchLibrary is null || string.IsNullOrWhiteSpace(query))
            return;

        var entry = new SearchHistoryEntry(
            Id: Guid.NewGuid(),
            Query: query.Trim(),
            Scope: scope,
            RootPaths: roots,
            ExecutedUtc: DateTimeOffset.UtcNow);

        _searchLibrary.RecordSearchHistory(entry);
        ReloadSearchLibrary();
    }

    private async Task<(IReadOnlyList<string>? Roots, bool Replaced)> ResolveRootsWithReplacementAsync(
        string label,
        IReadOnlyList<string> originalRoots)
    {
        if (originalRoots.Count == 0)
            return (GetEffectiveSearchRoots(), false);

        var resolved = new List<string>(originalRoots.Count);
        var replaced = false;

        foreach (var root in originalRoots)
        {
            if (Directory.Exists(root))
            {
                resolved.Add(root);
                continue;
            }

            var parentHint = Path.GetDirectoryName(root);
            var replacement = await _dialogs.PickFolderAsync(
                UiStrings.Format("ChooseReplacementFolderFor", label),
                Directory.Exists(parentHint) ? parentHint : CurrentPath).ConfigureAwait(true);

            if (!string.IsNullOrWhiteSpace(replacement) && Directory.Exists(replacement))
            {
                resolved.Add(replacement);
                replaced = true;
            }
        }

        if (resolved.Count == 0)
            return (null, false);

        return (resolved, replaced);
    }

    private async Task ExecuteStoredSearchAsync(string query, SearchScopeKind scope, IReadOnlyList<string> roots)
    {
        var effectiveScope = scope == SearchScopeKind.IndexedSystem && !CanUseIndexedScope
            ? SearchScopeKind.SelectedLocations
            : scope;

        if (effectiveScope == SearchScopeKind.SelectedLocations)
        {
            SelectedSearchLocations.Clear();
            foreach (var root in roots)
                SelectedSearchLocations.Add(root);
            OnPropertyChanged(nameof(SelectedLocationsSummary));

            SearchScope = SearchScopeKind.SelectedLocations;
            OmnibarMode = OmnibarMode.Search;
        }
        else
        {
            if (roots.Count > 0)
            {
                var targetRoot = roots[0];
                if (!PathUtilities.PathsEqual(CurrentPath, targetRoot))
                    NavigateTo(targetRoot);

                await RefreshAsync().ConfigureAwait(true);
            }

            SearchScope = effectiveScope;
            OmnibarMode = effectiveScope == SearchScopeKind.CurrentFolder
                ? OmnibarMode.Filter
                : OmnibarMode.Search;
        }

        if (string.Equals(FilterText, query, StringComparison.Ordinal))
            OnFilterTextChanged(query);
        else
            FilterText = query;

        if (effectiveScope == SearchScopeKind.CurrentFolder)
            RecordSearchHistoryEntry(query, effectiveScope, roots);

        OnPropertyChanged(nameof(CanResetSearch));
        OnPropertyChanged(nameof(SaveSearchScopeSummary));
    }

    private static string SuggestSavedSearchName(string query)
    {
        var trimmed = query.Trim();
        return trimmed.Length <= 32 ? trimmed : trimmed[..32].TrimEnd();
    }
}
