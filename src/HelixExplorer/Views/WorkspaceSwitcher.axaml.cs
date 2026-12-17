using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class WorkspaceSwitcher : UserControl
{
    public WorkspaceSwitcher() => InitializeComponent();

    internal Control InitialFocus => CloseButton;

    internal void FocusEditor(MainWindowViewModel window)
    {
        DispatcherTimer.RunOnce(() =>
        {
            if (!window.IsWorkspaceManagerOpen)
                return;

            if (window.IsNamingWorkspace)
            {
                NameField.Focus();
                NameField.SelectAll();
            }
            else if (window.IsConfirmingWorkspaceChange)
                CancelButton.Focus();
            else if (window.HasWorkspaces)
                WorkspaceList.Focus();
            else
                CloseButton.Focus();
        }, TimeSpan.Zero, DispatcherPriority.Loaded);
    }

    private void OnWorkspaceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control
            && control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null
            && DataContext is MainWindowViewModel vm)
            vm.OpenWorkspaceCommand.Execute(null);
    }
}
