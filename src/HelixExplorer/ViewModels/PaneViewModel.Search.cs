using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Search;

namespace HelixExplorer.ViewModels;

public partial class PaneViewModel
{
    public const string IndexedScopeUnavailableTooltip =
        "Indexed system search is unavailable until a search index provider is installed.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurrentFolderScope))]
    [NotifyPropertyChangedFor(nameof(IsSubfoldersScope))]
    [NotifyPropertyChangedFor(nameof(IsSelectedLocationsScope))]
    [NotifyPropertyChangedFor(nameof(CanResetSearch))]
    private SearchScopeKind _searchScope = SearchScopeKind.CurrentFolder;

    public ObservableCollection<SearchFilterChip> SearchFilterChips { get; } = [];

    public ObservableCollection<string> SelectedSearchLocations { get; } = [];

    public ParsedSearchQuery ParsedQuery { get; private set; } = ParsedSearchQuery.Empty;

    public bool IsCurrentFolderScope => SearchScope == SearchScopeKind.CurrentFolder;

    public bool IsSubfoldersScope => SearchScope == SearchScopeKind.Subfolders;

    public bool IsSelectedLocationsScope => SearchScope == SearchScopeKind.SelectedLocations;

    public bool HasSearchFilterChips => SearchFilterChips.Count > 0;

    public bool HasSearchQueryError => ParsedQuery.HasErrors;

    public string SearchQueryErrorText => ParsedQuery.FirstErrorMessage;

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
    }

    internal IReadOnlyList<string> GetEffectiveSearchRoots()
    {
        if (SearchScope == SearchScopeKind.SelectedLocations && SelectedSearchLocations.Count > 0)
            return SelectedSearchLocations.ToList();

        return string.IsNullOrWhiteSpace(CurrentPath) ? [] : [CurrentPath];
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
