using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class DuplicateFilesView : UserControl
{
    public DuplicateFilesView()
    {
        InitializeComponent();

        // The list handles Space and Enter itself, so they must be taken on the way down.
        DuplicateList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Observe(DataContext as DuplicateFilesViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Observe(null);
    }

    private DuplicateFilesViewModel? _observed;

    private void Observe(DuplicateFilesViewModel? viewModel)
    {
        if (_observed is not null)
            _observed.PropertyChanged -= OnViewModelPropertyChanged;
        _observed = viewModel;
        if (_observed is not null)
            _observed.PropertyChanged += OnViewModelPropertyChanged;
    }

    // Starting or finishing work hides or disables the control that had focus, so focus follows the work.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DuplicateFilesViewModel.Activity))
            return;

        DispatcherTimer.RunOnce(() =>
        {
            if (IsEffectivelyVisible)
                InitialFocus.Focus();
        }, TimeSpan.Zero, DispatcherPriority.Loaded);
    }

    internal Control InitialFocus
        => CancelDuplicatesButton.IsVisible ? CancelDuplicatesButton
            : DuplicateList is { IsVisible: true, IsEffectivelyEnabled: true } ? DuplicateList
            : ScanDuplicatesButton.IsEffectivelyEnabled ? ScanDuplicatesButton
            : AddDuplicateRootButton;

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DuplicateList.SelectedItem is not DuplicateLocationRow row)
            return;

        if (e.Key == Key.Space)
            row.Toggle();
        else if (e.Key == Key.Enter)
            OpenLocation(row);
        else
            return;

        e.Handled = true;
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Two quick clicks on the checkbox or the button are clicks, not a request to open the row.
        if (e.Source is Control source
            && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is DuplicateLocationRow row)
            OpenLocation(row);
    }

    private void OpenLocation(DuplicateLocationRow row)
        => (DataContext as DuplicateFilesViewModel)?.OpenLocationCommand.Execute(row);

    // The clicked button disappears with its row, which would otherwise drop focus behind the overlay.
    private void OnRemoveRootClick(object? sender, RoutedEventArgs e) => AddDuplicateRootButton.Focus();
}
