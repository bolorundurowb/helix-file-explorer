using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Settings;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    internal AvaloniaFilePreviewProvider FilePreview { get; }
    internal void OpenPreviewedFile(string path)
    {
        if (!ArchivePath.IsVirtual(path) && ArchivePath.HasArchiveExtension(path) && ActivePane is { } pane)
            pane.NavigateTo(path);
        else
            _fileOpen.Open(path, _operationReporter.Fail);
    }

    public PreviewPaneViewModel PreviewPane { get; private set; } = null!;

    public bool IsPreviewPaneVisible => IsBrowserTab && PreviewPane.IsOpen;

    private void InitializePreviewPane(MainWindowViewModelDependencies dependencies, AppSettings settings)
    {
        PreviewPane = new PreviewPaneViewModel(
            dependencies.FilePreview,
            dependencies.UiDispatcher,
            OpenPreviewedFile,
            _settingsCoordinator.ScheduleSave,
            settings,
            dependencies.StorageEntries,
            RequestStorageAnalysis);
        PreviewPane.PropertyChanged += OnPreviewPanePropertyChanged;
    }

    private void OnPreviewPanePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PreviewPaneViewModel.IsOpen))
            OnPropertyChanged(nameof(IsPreviewPaneVisible));
    }

    private void RefreshPreviewPane()
        => PreviewPane.UpdateFromPane(IsBrowserTab ? ActivePane : null, SizeDisplay);

    [RelayCommand]
    private void TogglePreviewPane()
    {
        PreviewPane.IsOpen = !PreviewPane.IsOpen;
        if (PreviewPane.IsOpen)
            RefreshPreviewPane();
    }

    [RelayCommand]
    private void TogglePreviewPanePlacement() => PreviewPane.TogglePlacementCommand.Execute(null);
}
