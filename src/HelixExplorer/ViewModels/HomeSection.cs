using CommunityToolkit.Mvvm.ComponentModel;

namespace HelixExplorer.ViewModels;

public sealed partial class HomeSection(string id, string title) : ObservableObject
{
    public string Id { get; } = id;
    public string Title { get; } = title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible))]
    private bool _enabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible))]
    private IReadOnlyList<object> _items = [];

    public bool IsVisible => Enabled && Items.Count > 0;
}
