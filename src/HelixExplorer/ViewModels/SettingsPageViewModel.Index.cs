using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Search;

namespace HelixExplorer.ViewModels;

public sealed partial class SettingsPageViewModel
{
    private FilenameIndex Index => Main.FilenameIndex;

    public bool IndexEnabled => Index.Configuration.Enabled;
    public bool IndexPaused => Index.Configuration.Paused;
    public string IndexEnableLabel => IndexEnabled ? "Disable indexing" : "Enable indexing";
    public bool CanRebuildIndex => IndexEnabled && !IndexPaused && IndexRoots.Count > 0;
    public string IndexPauseLabel => IndexPaused ? "Resume" : "Pause";
    public IReadOnlyList<FilenameIndexStatus> IndexRoots => Index.Status;
    public IReadOnlyList<string> IndexExclusions => Index.Configuration.Exclusions;
    public string IndexCoverage
    {
        get
        {
            var roots = IndexRoots;
            return roots.Count == 0 ? "No folders selected" :
                $"{roots.Count(root => root.State == FilenameIndexState.Ready)} of {roots.Count} folders ready · {roots.Sum(root => root.Count):N0} entries";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIndexError))]
    private string _indexError = string.Empty;

    public bool HasIndexError => !string.IsNullOrEmpty(IndexError);

    private int _indexRefreshQueued;

    private void OnIndexChanged()
    {
        if (Interlocked.Exchange(ref _indexRefreshQueued, 1) == 0)
            Main.IndexUiDispatcher.Post(RefreshIndexStatus);
    }

    private void RefreshIndexStatus()
    {
        Interlocked.Exchange(ref _indexRefreshQueued, 0);
        OnPropertyChanged(nameof(IndexEnabled));
        OnPropertyChanged(nameof(IndexPaused));
        OnPropertyChanged(nameof(IndexEnableLabel));
        OnPropertyChanged(nameof(IndexPauseLabel));
        OnPropertyChanged(nameof(CanRebuildIndex));
        OnPropertyChanged(nameof(IndexRoots));
        OnPropertyChanged(nameof(IndexExclusions));
        OnPropertyChanged(nameof(IndexCoverage));
    }

    internal void AttachIndex() => Index.Changed += OnIndexChanged;

    internal void DetachIndex() => Index.Changed -= OnIndexChanged;

    private async Task ApplyIndexAsync(Func<FilenameIndexConfiguration, FilenameIndexConfiguration> update)
    {
        try
        {
            IndexError = string.Empty;
            await Index.UpdateAsync(update);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            IndexError = "Unable to save indexing settings. Try again.";
        }
    }

    [RelayCommand]
    private Task ToggleIndexAsync() => ApplyIndexAsync(configuration => configuration with { Enabled = !configuration.Enabled, Paused = false });

    [RelayCommand]
    private Task ToggleIndexPauseAsync() => ApplyIndexAsync(configuration => configuration with { Paused = !configuration.Paused });

    [RelayCommand]
    private Task RebuildIndexAsync() => Index.RebuildAsync();

    [RelayCommand]
    private async Task AddIndexRootAsync()
    {
        var path = await _dialogs.PickFolderAsync("Choose a folder to index");
        if (!string.IsNullOrWhiteSpace(path))
            await ApplyIndexAsync(configuration => configuration with { Roots = [.. configuration.Roots, path] });
    }

    [RelayCommand]
    private async Task AddIndexExclusionAsync()
    {
        var path = await _dialogs.PickFolderAsync("Choose a folder to exclude");
        if (!string.IsNullOrWhiteSpace(path))
            await ApplyIndexAsync(configuration => configuration with { Exclusions = [.. configuration.Exclusions, path] });
    }

    [RelayCommand]
    private Task RemoveIndexRootAsync(string root) => ApplyIndexAsync(configuration => configuration with
    {
        Roots = configuration.Roots.Where(path => !PathUtilities.PathsEqual(path, root)).ToArray()
    });

    [RelayCommand]
    private Task RemoveIndexExclusionAsync(string root) => ApplyIndexAsync(configuration => configuration with
    {
        Exclusions = configuration.Exclusions.Where(path => !PathUtilities.PathsEqual(path, root)).ToArray()
    });
}
