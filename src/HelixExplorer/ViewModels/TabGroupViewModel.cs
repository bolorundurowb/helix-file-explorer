using CommunityToolkit.Mvvm.ComponentModel;
using HelixExplorer.Core.Session;

namespace HelixExplorer.ViewModels;

public sealed partial class TabGroupViewModel : ObservableObject
{
    public TabGroupViewModel(string id, string name, bool isCollapsed = false)
    {
        Id = id;
        _name = name;
        _isCollapsed = isCollapsed;
    }

    public string Id { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsCollapsedActiveDot))]
    private bool _isCollapsed;

    [ObservableProperty]
    private int _tabCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsCollapsedActiveDot))]
    private bool _containsActiveTab;

    public bool ShowsCollapsedActiveDot => IsCollapsed && ContainsActiveTab;

    public TabGroupSnapshot CreateSnapshot() => new()
    {
        Id = Id,
        Name = Name,
        IsCollapsed = IsCollapsed
    };
}
