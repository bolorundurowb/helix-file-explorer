using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    public StorageAnalysisViewModel StorageAnalysis { get; private set; } = null!;

    [ObservableProperty]
    private bool _isStorageAnalysisOpen;

    private void InitializeStorageAnalysis(MainWindowViewModelDependencies dependencies)
    {
        StorageAnalysis = new StorageAnalysisViewModel(
            dependencies.StorageEntries,
            dependencies.StorageSnapshots,
            dependencies.UtcClock,
            path => ActivePane?.ShowInContainingFolderAsync(path) ?? Task.CompletedTask,
            () => IsStorageAnalysisOpen = false,
            _batchLogger);
    }

    private void OnAnalyzeStorageRequested(object? sender, string path) => RequestStorageAnalysis(path);

    private void RequestStorageAnalysis(string path)
        => FireAndForgetSafe.Run(OpenStorageAnalysisAsync(path), _batchLogger, "analyse storage");

    internal Task OpenStorageAnalysisAsync(string path)
    {
        IsStorageAnalysisOpen = true;
        return StorageAnalysis.OpenAsync(path, SizeDisplay);
    }

    [RelayCommand]
    private void CloseStorageAnalysis() => StorageAnalysis.CloseCommand.Execute(null);
}
