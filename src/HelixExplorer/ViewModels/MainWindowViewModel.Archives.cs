using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.ViewModels;

public partial class MainWindowViewModel
{
    public ArchiveCreationViewModel ArchiveCreation { get; }

    public ArchiveCheckViewModel ArchiveCheck { get; }

    [ObservableProperty]
    private bool _isArchiveCreationOpen;

    [ObservableProperty]
    private bool _isArchiveCheckOpen;

    [RelayCommand]
    internal async Task OpenArchiveCreationAsync(PaneViewModel? pane)
    {
        if (pane is not { CanCreateArchive: true })
            return;

        var sources = pane.SelectedEntries.Select(entry => entry.FullPath).ToArray();
        var directory = pane.CurrentPath;
        await ArchiveCreation.PrepareAsync(sources, directory, () => RefreshPanesShowingAsync(directory)).ConfigureAwait(true);
        IsArchiveCreationOpen = true;
    }

    [RelayCommand]
    internal async Task OpenArchiveCheckAsync(PaneViewModel? pane)
    {
        if (pane?.ArchiveToCheck is not { } archive)
            return;

        await ArchiveCheck.PrepareAsync(archive, GetExtractedFolder(archive)).ConfigureAwait(true);
        IsArchiveCheckOpen = true;
    }

    // Matches the folder that "Extract here" creates beside the archive.
    private static string? GetExtractedFolder(string archivePath)
        => Path.GetDirectoryName(archivePath) is { } directory
            ? Path.Combine(directory, Path.GetFileNameWithoutExtension(archivePath))
            : null;

    private async Task RefreshPanesShowingAsync(string directory)
    {
        foreach (var pane in new[] { SelectedTab?.LeftPane, SelectedTab?.RightPane })
        {
            if (pane is not null && PathUtilities.PathsEqual(pane.CurrentPath, directory))
                await pane.RefreshAsync(showLoading: false).ConfigureAwait(true);
        }
    }
}