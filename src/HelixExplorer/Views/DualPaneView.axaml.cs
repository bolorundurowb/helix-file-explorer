using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using HelixExplorer.Controls;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class DualPaneView : UserControl
{
    private const double SplitterSize = 6;

    private TabViewModel? _tab;

    public DualPaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        ApplyOrientation(PaneSplitOrientation.Vertical);

        // The pane content (DataGrid/ListBox/VirtualizingFileGrid) marks PointerPressed handled
        // for its own selection before the event can bubble to the host grids. Register activation
        // on the Tunnel route with handledEventsToo:true so a single click updates the active pane
        // immediately (before the list consumes the press), rather than lagging one click behind.
        LeftHost.AddHandler(PointerPressedEvent, OnLeftActivate, RoutingStrategies.Tunnel, handledEventsToo: true);
        RightHost.AddHandler(PointerPressedEvent, OnRightActivate, RoutingStrategies.Tunnel, handledEventsToo: true);
        LeftHost.AddHandler(GotFocusEvent, OnLeftActivate, RoutingStrategies.Bubble, handledEventsToo: true);
        RightHost.AddHandler(GotFocusEvent, OnRightActivate, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_tab is not null)
            _tab.PropertyChanged -= OnTabPropertyChanged;

        _tab = DataContext as TabViewModel;
        if (_tab is not null)
        {
            _tab.PropertyChanged += OnTabPropertyChanged;
            ApplyOrientation(_tab.Orientation);
        }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.Orientation) or nameof(TabViewModel.IsDualPane)
            && _tab is not null)
        {
            ApplyOrientation(_tab.Orientation);
        }
    }

    private void ApplyOrientation(PaneSplitOrientation orientation)
    {
        DualGrid.ColumnDefinitions.Clear();
        DualGrid.RowDefinitions.Clear();

        if (orientation == PaneSplitOrientation.Vertical)
        {
            DualGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 240 });
            DualGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            DualGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 240 });

            Grid.SetColumn(LeftHost, 0);
            Grid.SetRow(LeftHost, 0);
            Grid.SetColumn(Splitter, 1);
            Grid.SetRow(Splitter, 0);
            Grid.SetColumn(RightHost, 2);
            Grid.SetRow(RightHost, 0);

            Splitter.Width = SplitterSize;
            Splitter.Height = double.NaN;
            Splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            Splitter.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            DualGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            DualGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            DualGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));

            Grid.SetRow(LeftHost, 0);
            Grid.SetColumn(LeftHost, 0);
            Grid.SetRow(Splitter, 1);
            Grid.SetColumn(Splitter, 0);
            Grid.SetRow(RightHost, 2);
            Grid.SetColumn(RightHost, 0);

            Splitter.Height = SplitterSize;
            Splitter.Width = double.NaN;
            Splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            Splitter.VerticalAlignment = VerticalAlignment.Stretch;
        }
    }

    private void OnLeftActivate(object? sender, RoutedEventArgs e)
    {
        if (_tab is not null)
            _tab.SetActivePane(_tab.LeftPane);
    }

    private void OnRightActivate(object? sender, RoutedEventArgs e)
    {
        if (_tab?.RightPane is { } right)
            _tab.SetActivePane(right);
    }

    public bool FocusAddress(PaneViewModel? pane)
        => OmnibarFocus.Focus(AddressFor(pane));

    public bool FocusFileSurface(PaneViewModel? pane)
        => OmnibarFocus.FocusFileSurface(HostFor(pane));

    public bool ContainsAddress(Visual visual)
        => OmnibarFocus.IsWithin(LeftAddress, visual) || OmnibarFocus.IsWithin(RightAddress, visual);

    public bool FileSurfaceContains(PaneViewModel? pane, Visual visual)
    {
        var host = HostFor(pane);
        return OmnibarFocus.IsWithin(host, visual)
               && !OmnibarFocus.IsWithin(LeftAddress, visual)
               && !OmnibarFocus.IsWithin(RightAddress, visual);
    }

    private Omnibar AddressFor(PaneViewModel? pane)
        => ReferenceEquals(pane, _tab?.RightPane) ? RightAddress : LeftAddress;

    private Control HostFor(PaneViewModel? pane)
        => _tab?.IsDualPane != true ? SingleHost
            : ReferenceEquals(pane, _tab.RightPane) ? RightHost : LeftHost;
}

internal static class OmnibarFocus
{
    public static bool Focus(Omnibar? omnibar)
    {
        if (omnibar is null)
            return false;

        var box = omnibar.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(static box => box.IsEffectivelyVisible);
        if (box is not null)
            return box.Focus(NavigationMethod.Tab);

        omnibar.BeginEditPath();
        return true;
    }

    public static bool FocusFileSurface(Control host)
    {
        var pane = host.GetVisualDescendants().OfType<PaneView>().FirstOrDefault();
        if (pane is null)
            return host.Focus();

        Control? target = pane.GetVisualDescendants().OfType<DataGrid>().FirstOrDefault(static control => control.IsEffectivelyVisible);
        target ??= pane.GetVisualDescendants().OfType<VirtualizingFileGrid>().FirstOrDefault(static control => control.IsEffectivelyVisible);
        target ??= pane.GetVisualDescendants().OfType<ListBox>().LastOrDefault(static control => control.IsEffectivelyVisible);
        return target?.Focus(NavigationMethod.Tab) == true || pane.Focus(NavigationMethod.Tab);
    }

    public static bool IsWithin(Visual? ancestor, object? source)
        => ancestor is not null
           && source is Visual visual
           && (ReferenceEquals(ancestor, visual) || ancestor.IsVisualAncestorOf(visual));
}
