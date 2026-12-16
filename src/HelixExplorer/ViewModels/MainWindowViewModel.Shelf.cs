using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    public FileShelfViewModel FileShelf { get; }

    [RelayCommand]
    private void AddSelectionToShelf()
    {
        if (CanUseGlobalFileShortcuts() && ActivePane is { } pane)
            AddPaneSelectionToShelf(pane);
    }

    internal void AddPaneSelectionToShelf(PaneViewModel pane)
    {
        if (pane.HasSelectionForOps)
            FileShelf.Add(pane.SelectedEntries.Where(entry => !ArchivePath.IsVirtual(entry.FullPath)));
    }
}
