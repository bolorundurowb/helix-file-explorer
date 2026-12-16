using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class HomePageView : UserControl
{
    public HomePageView()
    {
        InitializeComponent();
    }

    private void OnWorkspaces(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel window)
            window.ShowWorkspacesCommand.Execute(null);
    }

    private void OnTilesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not WrapPanel panel || !e.WidthChanged)
            return;

        var minimum = panel.DataContext is HomeSection { Id: "drives" } ? 280 : 220;
        var columns = Math.Max(1, (int)(e.NewSize.Width / minimum));
        panel.ItemWidth = Math.Floor(e.NewSize.Width / columns);
    }

    private void OnPinContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu)
            return;

        if (menu.Tag is not HomeQuickAccessItem { IsManageable: true })
            e.Cancel = true;
    }

    private void OnPinRenamePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not TextBox box || !box.IsVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!box.IsVisible)
                return;

            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnPinRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: HomeQuickAccessItem item } || DataContext is not HomePageViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.CommitRenamePin(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelRenamePin(item);
            e.Handled = true;
        }
    }

    private void OnPinRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: HomeQuickAccessItem { IsRenaming: true } item }
            || DataContext is not HomePageViewModel vm)
        {
            return;
        }

        vm.CommitRenamePin(item);
    }
}
