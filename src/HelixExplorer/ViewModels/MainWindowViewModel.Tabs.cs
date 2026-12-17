using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVerticalTabs))]
    [NotifyPropertyChangedFor(nameof(IsHorizontalTabs))]
    [NotifyPropertyChangedFor(nameof(ShowVerticalTabsInSidebar))]
    [NotifyPropertyChangedFor(nameof(ShowVerticalTabsRail))]
    private TabStripOrientation _tabOrientation = TabStripOrientation.Horizontal;

    [ObservableProperty]
    private string _tabSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _isTabSearchOpen;

    [ObservableProperty]
    private TabViewModel? _selectedTabSearchResult;

    public ObservableCollection<TabGroupViewModel> TabGroups { get; } = [];
    public ObservableCollection<VerticalTabRowViewModel> VerticalTabRows { get; } = [];
    public ObservableCollection<TabViewModel> FilteredSearchTabs { get; } = [];

    public bool IsVerticalTabs => TabOrientation == TabStripOrientation.Vertical;
    public bool IsHorizontalTabs => TabOrientation == TabStripOrientation.Horizontal;
    public bool ShowVerticalTabsInSidebar => IsVerticalTabs && !IsSidebarRail && !IsSidebarCollapsed;
    public bool ShowVerticalTabsRail => IsVerticalTabs && IsSidebarRail && !IsSidebarCollapsed;
    public bool HasTabSearchQuery => !string.IsNullOrWhiteSpace(TabSearchQuery);

    partial void OnTabOrientationChanged(TabStripOrientation value)
    {
        if (value == TabStripOrientation.Vertical && IsSidebarCollapsed)
            IsSidebarCollapsed = false;

        _settingsCoordinator.ScheduleSave(settings => settings.TabOrientation = value);

        RebuildTabViews();
    }

    partial void OnTabSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasTabSearchQuery));
        RebuildTabViews();
    }

    [RelayCommand]
    private void ToggleTabOrientation()
        => TabOrientation = IsVerticalTabs ? TabStripOrientation.Horizontal : TabStripOrientation.Vertical;

    [RelayCommand]
    private void SetTabOrientation(TabStripOrientation orientation)
        => TabOrientation = orientation;

    [RelayCommand]
    private void ToggleTabSearch()
    {
        if (IsTabSearchOpen)
            CloseTabSearch();
        else
            OpenTabSearch();
    }

    [RelayCommand]
    private void OpenTabSearch()
    {
        TabSearchQuery = string.Empty;
        IsTabSearchOpen = true;
        RebuildTabViews();
        SelectedTabSearchResult = SelectedTab ?? FilteredSearchTabs.FirstOrDefault();
    }

    [RelayCommand]
    private void CloseTabSearch()
    {
        IsTabSearchOpen = false;
        TabSearchQuery = string.Empty;
    }

    [RelayCommand]
    private void ClearTabSearch() => TabSearchQuery = string.Empty;

    [RelayCommand]
    private void ActivateTab(TabViewModel? tab)
    {
        if (tab is null || !Tabs.Contains(tab))
            return;

        if (!string.IsNullOrWhiteSpace(tab.GroupId))
        {
            var group = TabGroups.FirstOrDefault(g => string.Equals(g.Id, tab.GroupId, StringComparison.Ordinal));
            if (group is { IsCollapsed: true })
                group.IsCollapsed = false;
        }

        SelectedTab = tab;
        if (IsTabSearchOpen)
            CloseTabSearch();
        else
            RebuildTabViews();
    }

    [RelayCommand]
    private void ActivateSelectedTabSearchResult()
    {
        var target = SelectedTabSearchResult ?? FilteredSearchTabs.FirstOrDefault();
        if (target is not null)
            ActivateTab(target);
        else
            CloseTabSearch();
    }

    public void MoveTabSearchSelection(int delta)
    {
        if (FilteredSearchTabs.Count == 0)
        {
            SelectedTabSearchResult = null;
            return;
        }

        var index = SelectedTabSearchResult is null ? -1 : FilteredSearchTabs.IndexOf(SelectedTabSearchResult);
        var next = index < 0
            ? (delta >= 0 ? 0 : FilteredSearchTabs.Count - 1)
            : ((index + delta) % FilteredSearchTabs.Count + FilteredSearchTabs.Count) % FilteredSearchTabs.Count;
        SelectedTabSearchResult = FilteredSearchTabs[next];
    }

    public TabGroupViewModel CreateTabGroup(string name, params TabViewModel[] tabs)
    {
        var trimmed = string.IsNullOrWhiteSpace(name)
            ? $"Group {TabGroups.Count + 1}"
            : name.Trim();

        var group = new TabGroupViewModel(Guid.NewGuid().ToString("N"), trimmed);
        TabGroups.Add(group);

        foreach (var tab in tabs)
        {
            if (Tabs.Contains(tab))
            {
                tab.GroupId = group.Id;
                tab.GroupName = group.Name;
            }
        }

        RebuildTabViews();
        return group;
    }

    [RelayCommand]
    private void CreateTabGroupForSelectedTab()
    {
        var groupName = $"Group {TabGroups.Count + 1}";
        if (SelectedTab is not null)
            CreateTabGroup(groupName, SelectedTab);
        else
            CreateTabGroup(groupName);
    }

    public void AssignTabToGroup(TabViewModel tab, string? groupId)
    {
        if (!Tabs.Contains(tab))
            return;

        if (string.IsNullOrWhiteSpace(groupId))
        {
            tab.GroupId = null;
            tab.GroupName = null;
        }
        else
        {
            var group = TabGroups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
            if (group is null)
                return;

            tab.GroupId = group.Id;
            tab.GroupName = group.Name;
        }

        RebuildTabViews();
    }

    [RelayCommand]
    private void ToggleTabGroupCollapsed(TabGroupViewModel? group)
    {
        if (group is null)
            return;

        group.IsCollapsed = !group.IsCollapsed;
        RebuildTabViews();
    }

    public void RenameTabGroup(TabGroupViewModel group, string newName)
    {
        var trimmed = newName.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        group.Name = trimmed;
        foreach (var tab in Tabs)
        {
            if (string.Equals(tab.GroupId, group.Id, StringComparison.Ordinal))
                tab.GroupName = trimmed;
        }

        RebuildTabViews();
    }

    [RelayCommand]
    private void UngroupTabGroup(TabGroupViewModel? group)
    {
        if (group is null)
            return;

        foreach (var tab in Tabs)
        {
            if (string.Equals(tab.GroupId, group.Id, StringComparison.Ordinal))
            {
                tab.GroupId = null;
                tab.GroupName = null;
            }
        }

        TabGroups.Remove(group);
        RebuildTabViews();
    }

    public void MoveTabByDelta(TabViewModel tab, int delta)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
            return;

        var target = Math.Clamp(index + delta, 0, Tabs.Count - 1);
        if (target != index)
            MoveTab(index, target);
    }

    [RelayCommand]
    private void MoveSelectedTabEarlier()
    {
        if (SelectedTab is not null)
            MoveTabByDelta(SelectedTab, -1);
    }

    [RelayCommand]
    private void MoveSelectedTabLater()
    {
        if (SelectedTab is not null)
            MoveTabByDelta(SelectedTab, 1);
    }

    private void OnTabMoveEarlierRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            MoveTabByDelta(tab, -1);
    }

    private void OnTabMoveLaterRequested(object? sender, EventArgs e)
    {
        if (sender is TabViewModel tab)
            MoveTabByDelta(tab, 1);
    }

    internal void RestoreTabGroups(IEnumerable<TabGroupSnapshot> snapshots)
    {
        TabGroups.Clear();
        foreach (var snapshot in snapshots)
        {
            if (string.IsNullOrWhiteSpace(snapshot.Id) || string.IsNullOrWhiteSpace(snapshot.Name))
                continue;

            TabGroups.Add(new TabGroupViewModel(snapshot.Id, snapshot.Name, snapshot.IsCollapsed));
        }

        RebuildTabViews();
    }

    private List<TabGroupSnapshot> CaptureTabGroupSnapshots()
        => TabGroups.Select(g => g.CreateSnapshot()).ToList();

    internal void RebuildTabViews()
    {
        var groupById = new Dictionary<string, TabGroupViewModel>(StringComparer.Ordinal);
        foreach (var group in TabGroups)
        {
            group.TabCount = 0;
            group.ContainsActiveTab = false;
            groupById[group.Id] = group;
        }

        var titleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var tab in Tabs)
        {
            if (!string.IsNullOrWhiteSpace(tab.GroupId) && groupById.TryGetValue(tab.GroupId, out var group))
            {
                if (!string.Equals(tab.GroupName, group.Name, StringComparison.Ordinal))
                    tab.GroupName = group.Name;

                if (!tab.IsPinned)
                {
                    group.TabCount++;
                    if (ReferenceEquals(tab, SelectedTab))
                        group.ContainsActiveTab = true;
                }
            }
            else if (tab.GroupName is not null)
            {
                tab.GroupName = null;
            }

            titleCounts[tab.Title] = titleCounts.TryGetValue(tab.Title, out var count) ? count + 1 : 1;
        }

        var query = TabSearchQuery;
        var isSearching = !string.IsNullOrWhiteSpace(query);

        FilteredSearchTabs.Clear();
        foreach (var tab in Tabs)
        {
            if (TabSearchMatcher.Matches(
                    query,
                    tab.Title,
                    tab.Label,
                    tab.GroupName,
                    tab.LeftPane.CurrentPath,
                    tab.RightPane?.CurrentPath))
            {
                FilteredSearchTabs.Add(tab);
            }
        }

        if (SelectedTabSearchResult is null || !FilteredSearchTabs.Contains(SelectedTabSearchResult))
            SelectedTabSearchResult = FilteredSearchTabs.FirstOrDefault();

        VerticalTabRows.Clear();

        // 1. Pinned tabs stay visible at the top so pinning is always preserved across layouts and group collapses.
        foreach (var tab in Tabs)
        {
            if (!tab.IsPinned || !FilteredSearchTabs.Contains(tab))
                continue;

            var showSubtitle = isSearching || titleCounts.GetValueOrDefault(tab.Title) > 1;
            VerticalTabRows.Add(VerticalTabRowViewModel.ForTab(
                tab,
                isGroupedTab: false,
                isSelected: ReferenceEquals(tab, SelectedTab),
                showPathSubtitle: showSubtitle));
        }

        // 2. Tab groups and their member tabs.
        foreach (var group in TabGroups)
        {
            var members = Tabs.Where(t => !t.IsPinned && string.Equals(t.GroupId, group.Id, StringComparison.Ordinal)).ToList();
            if (isSearching)
            {
                var matched = members.Where(t => FilteredSearchTabs.Contains(t)).ToList();
                if (matched.Count == 0)
                    continue;

                VerticalTabRows.Add(VerticalTabRowViewModel.ForGroup(group));
                foreach (var tab in matched)
                {
                    VerticalTabRows.Add(VerticalTabRowViewModel.ForTab(
                        tab,
                        isGroupedTab: true,
                        isSelected: ReferenceEquals(tab, SelectedTab),
                        showPathSubtitle: true));
                }
            }
            else
            {
                VerticalTabRows.Add(VerticalTabRowViewModel.ForGroup(group));
                if (group.IsCollapsed)
                    continue;

                foreach (var tab in members)
                {
                    var showSubtitle = titleCounts.GetValueOrDefault(tab.Title) > 1;
                    VerticalTabRows.Add(VerticalTabRowViewModel.ForTab(
                        tab,
                        isGroupedTab: true,
                        isSelected: ReferenceEquals(tab, SelectedTab),
                        showPathSubtitle: showSubtitle));
                }
            }
        }

        // 3. Ungrouped non-pinned tabs.
        foreach (var tab in Tabs)
        {
            if (tab.IsPinned)
                continue;
            if (!string.IsNullOrWhiteSpace(tab.GroupId) && groupById.ContainsKey(tab.GroupId))
                continue;
            if (!FilteredSearchTabs.Contains(tab))
                continue;

            var showSubtitle = isSearching || titleCounts.GetValueOrDefault(tab.Title) > 1;
            VerticalTabRows.Add(VerticalTabRowViewModel.ForTab(
                tab,
                isGroupedTab: false,
                isSelected: ReferenceEquals(tab, SelectedTab),
                showPathSubtitle: showSubtitle));
        }
    }

    private void NotifyVerticalTabSidebarVisibility()
    {
        OnPropertyChanged(nameof(ShowVerticalTabsInSidebar));
        OnPropertyChanged(nameof(ShowVerticalTabsRail));
    }
}
