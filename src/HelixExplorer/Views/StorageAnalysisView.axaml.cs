using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class StorageAnalysisView : UserControl
{
    public StorageAnalysisView()
    {
        InitializeComponent();
        StorageRowList.ContainerPrepared += OnRowContainerPrepared;
        // ListBox marks Enter as handled for its own selection, so read the key before it does.
        StorageRowList.AddHandler(KeyDownEvent, OnRowKeyDown, RoutingStrategies.Tunnel);
        ButtonFocusHandover.Attach(this, ResumeScanButton, CancelScanButton, ScanAgainButton);
    }

    internal Control InitialFocus => CloseButton;

    private static void OnRowContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (sender is ListBox list && list.Items[e.Index] is StorageRow row)
            Avalonia.Automation.AutomationProperties.SetName(e.Container, row.AccessibleName);
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is StorageRow row)
            OpenRow(row);
    }

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DataContext is not StorageAnalysisViewModel analysis)
            return;

        if (e.Key == Key.Enter && analysis.SelectedRow is { CanDrillDown: true } row)
        {
            OpenRow(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && analysis.IsFoldersView && analysis.GoUpCommand.CanExecute(null))
        {
            analysis.GoUpCommand.Execute(null);
            FocusSelectedRow();
            e.Handled = true;
        }
    }

    private void OpenRow(StorageRow row)
    {
        if (DataContext is not StorageAnalysisViewModel analysis || !row.CanDrillDown)
            return;

        analysis.OpenRowCommand.Execute(row);
        FocusSelectedRow();
    }

    // Replacing the rows removes the focused container, which would otherwise drop keyboard focus.
    private void FocusSelectedRow()
    {
        if (StorageRowList.SelectedItem is not { } selected)
        {
            GoUpButton.Focus();
            return;
        }

        StorageRowList.ScrollIntoView(selected);
        StorageRowList.UpdateLayout();
        StorageRowList.ContainerFromItem(selected)?.Focus(NavigationMethod.Directional);
    }
}
