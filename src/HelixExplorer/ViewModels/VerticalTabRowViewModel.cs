using CommunityToolkit.Mvvm.ComponentModel;

namespace HelixExplorer.ViewModels;

/// <summary>
/// A lightweight row projected into the vertical tab list.
/// References the existing <see cref="TabViewModel"/> or <see cref="TabGroupViewModel"/> without duplicating panes.
/// </summary>
public sealed partial class VerticalTabRowViewModel : ObservableObject
{
    private VerticalTabRowViewModel(
        TabGroupViewModel? group,
        TabViewModel? tab,
        bool isGroupedTab,
        bool isSelected,
        bool showPathSubtitle)
    {
        Group = group;
        Tab = tab;
        IsGroupedTab = isGroupedTab;
        _isSelected = isSelected;
        ShowPathSubtitle = showPathSubtitle;
    }

    public static VerticalTabRowViewModel ForGroup(TabGroupViewModel group)
        => new(group, null, isGroupedTab: false, isSelected: false, showPathSubtitle: false);

    public static VerticalTabRowViewModel ForTab(
        TabViewModel tab,
        bool isGroupedTab,
        bool isSelected,
        bool showPathSubtitle)
        => new(null, tab, isGroupedTab, isSelected, showPathSubtitle);

    public bool IsGroupHeader => Group is not null;
    public bool IsTab => Tab is not null;
    public TabGroupViewModel? Group { get; }
    public TabViewModel? Tab { get; }
    public bool IsGroupedTab { get; }
    public bool ShowPathSubtitle { get; }

    [ObservableProperty]
    private bool _isSelected;
}
