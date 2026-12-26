using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Storage;
using HelixExplorer.Localization;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public enum StorageView
{
    Folders,
    LargestFiles,
    Types,
    BuildOutputs,
    EmptyFolders,
    Growth,
    Skipped,
}

public sealed record StorageViewChoice(StorageView View, string Label);

public sealed record StorageBaselineChoice(string Label, StorageSnapshot Snapshot);

/// <param name="Share">Percentage of the total being broken down, or null when a share has no meaning.</param>
/// <param name="Location">The item to show in the file pane, or null when the row is not one item.</param>
/// <param name="Folder">The folder this row opens inside the analysis, or null when it has no breakdown.</param>
public sealed record StorageRow(
    string Name,
    string Detail,
    string SizeText,
    double? Share = null,
    string? Location = null,
    StorageFolder? Folder = null,
    bool IsFolder = false)
{
    public bool HasShare => Share is not null;

    public double ShareValue => Share ?? 0;

    public string ShareText => Share is { } share ? share.ToString("0.0", CultureInfo.CurrentCulture) + "%" : string.Empty;

    public bool HasDetail => Detail.Length > 0;

    public bool CanDrillDown => Folder is not null;

    public string AccessibleName => string.Join(", ", new[] { Name, SizeText, ShareText, Detail }.Where(part => part.Length > 0));
}

/// <summary>Breaks down what uses storage in one folder. Nothing is scanned until the panel is opened.</summary>
public sealed partial class StorageAnalysisViewModel : ObservableObject, IDisposable
{
    public const int MaxRows = 500;

    private static readonly StorageViewChoice[] AllViews =
    [
        new(StorageView.Folders, UiStrings.StorageViewFolders),
        new(StorageView.LargestFiles, UiStrings.StorageViewLargestFiles),
        new(StorageView.Types, UiStrings.StorageViewTypes),
        new(StorageView.BuildOutputs, UiStrings.StorageViewBuildOutputs),
        new(StorageView.EmptyFolders, UiStrings.StorageViewEmptyFolders),
        new(StorageView.Growth, UiStrings.StorageViewGrowth),
        new(StorageView.Skipped, UiStrings.StorageViewSkipped),
    ];

    private readonly IStorageEntrySource _source;
    private readonly IStorageSnapshotStore _snapshots;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string, Task> _showInPane;
    private readonly Action _closeRequested;
    private readonly ILogger _logger;

    private Results? _results;
    private SizeDisplayMode _sizeDisplay;

    public StorageAnalysisViewModel(
        IStorageEntrySource source,
        IStorageSnapshotStore snapshots,
        Func<DateTimeOffset> utcNow,
        Func<string, Task> showInPane,
        Action closeRequested,
        ILogger logger)
    {
        _source = source;
        _snapshots = snapshots;
        _utcNow = utcNow;
        _showInPane = showInPane;
        _closeRequested = closeRequested;
        _logger = logger;
    }

    public IReadOnlyList<StorageViewChoice> Views => AllViews;

    [ObservableProperty]
    private StorageScanViewModel? _scan;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFoldersView))]
    [NotifyPropertyChangedFor(nameof(IsGrowthView))]
    private StorageViewChoice _selectedView = AllViews[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentFolderPath))]
    [NotifyCanExecuteChangedFor(nameof(GoUpCommand))]
    private StorageFolder? _currentFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    private IReadOnlyList<StorageRow> _rows = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowInPaneCommand))]
    private StorageRow? _selectedRow;

    [ObservableProperty]
    private string _caption = string.Empty;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBaselines))]
    [NotifyCanExecuteChangedFor(nameof(ClearSnapshotsCommand))]
    private IReadOnlyList<StorageBaselineChoice> _baselines = [];

    [ObservableProperty]
    private StorageBaselineChoice? _selectedBaseline;

    public bool HasRows => Rows.Count > 0;

    public bool HasBaselines => Baselines.Count > 0;

    public bool IsFoldersView => SelectedView.View == StorageView.Folders;

    public bool IsGrowthView => SelectedView.View == StorageView.Growth;

    public string CurrentFolderPath => CurrentFolder?.FullPath ?? string.Empty;

    partial void OnSelectedViewChanged(StorageViewChoice value) => RefreshRows();

    partial void OnSelectedBaselineChanged(StorageBaselineChoice? value)
    {
        if (IsGrowthView)
            RefreshRows();
    }

    public Task OpenAsync(string path, SizeDisplayMode sizeDisplay)
    {
        Scan?.Dispose();
        _sizeDisplay = sizeDisplay;
        var scan = new StorageScanViewModel(_source, path, sizeDisplay, PublishAsync);
        scan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StorageScanViewModel.State)
                && ReferenceEquals(scan, Scan)
                && scan.State == StorageScanState.Scanning)
            {
                // The scan is changing these totals again, so they must not stay on screen or be opened.
                ClearResults();
            }
        };

        Scan = scan;
        SelectedView = AllViews[0];
        Baselines = [];
        ClearResults();
        return scan.StartCommand.ExecuteAsync(null);
    }

    /// <summary>Opens a folder row inside the analysis. Other rows have no further breakdown.</summary>
    [RelayCommand]
    private void OpenRow(StorageRow? row)
    {
        if (row?.Folder is not { } folder || _results is null)
            return;

        CurrentFolder = folder;
        RefreshRows();
        SelectedRow = Rows.Count > 0 ? Rows[0] : null;
    }

    private bool CanGoUp() => CurrentFolder?.Parent is not null;

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        if (CurrentFolder is not { Parent: { } parent } child)
            return;

        CurrentFolder = parent;
        RefreshRows();
        SelectedRow = Rows.FirstOrDefault(row => ReferenceEquals(row.Folder, child));
    }

    private bool CanShowInPane() => SelectedRow?.Location is not null;

    [RelayCommand(CanExecute = nameof(CanShowInPane))]
    private async Task ShowInPaneAsync()
    {
        if (SelectedRow?.Location is not { } location)
            return;

        Close();
        await _showInPane(location).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(HasBaselines))]
    private async Task ClearSnapshotsAsync()
    {
        if (Scan is not { } scan)
            return;

        try
        {
            await Task.Run(() => _snapshots.Clear(scan.Path)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not clear storage snapshots");
            return;
        }

        if (!ReferenceEquals(scan, Scan))
            return;

        Baselines = [];
        SelectedBaseline = null;
        RefreshRows();
    }

    [RelayCommand]
    private void Close()
    {
        Scan?.Dispose();
        Scan = null;
        ClearResults();
        _closeRequested();
    }

    private async Task PublishAsync(StorageScan scan)
    {
        var owner = Scan;
        var results = await Task.Run(() => BuildResults(scan)).ConfigureAwait(true);
        // The panel may have been closed or reopened while the results were being prepared.
        if (owner is null || !ReferenceEquals(owner, Scan))
            return;

        _results = results;
        CurrentFolder = scan.Root;
        Baselines = results.Baselines;
        SelectedBaseline = Baselines.Count > 0 ? Baselines[0] : null;
        RefreshRows();
    }

    private Results BuildResults(StorageScan scan)
    {
        StorageSnapshot? current = null;
        IReadOnlyList<StorageBaselineChoice> baselines = [];
        if (scan.IsFinished && (scan.Root.FileCount > 0 || !scan.Root.IsIncomplete))
        {
            current = StorageSnapshot.FromScan(scan, _utcNow());
            try
            {
                baselines = [.. _snapshots.Load(current.RootPath)
                    .Select(snapshot => new StorageBaselineChoice(FormatTaken(snapshot), snapshot))];
                _snapshots.Save(current);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not update storage snapshots");
            }
        }

        return new Results(
            scan,
            StorageFolderClassifier.FindDeveloperOutputs(scan.Root),
            StorageFolderClassifier.FindEmptyFolders(scan.Root),
            current,
            baselines);
    }

    private static string FormatTaken(StorageSnapshot snapshot)
    {
        var taken = snapshot.TakenUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
        return snapshot.IsPartial ? UiStrings.StorageIncompleteSnapshot(taken) : taken;
    }

    private void ClearResults()
    {
        _results = null;
        CurrentFolder = null;
        RefreshRows();
    }

    private void RefreshRows()
    {
        SelectedRow = null;
        if (_results is not { } results)
        {
            Rows = [];
            Caption = string.Empty;
            EmptyText = UiStrings.StorageWaiting;
            return;
        }

        var (rows, count, caption, emptyText) = SelectedView.View switch
        {
            StorageView.LargestFiles => BuildLargestFiles(results),
            StorageView.Types => BuildTypes(results),
            StorageView.BuildOutputs => BuildDeveloperOutputs(results),
            StorageView.EmptyFolders => BuildEmptyFolders(results),
            StorageView.Growth => BuildGrowth(results),
            StorageView.Skipped => BuildSkipped(results),
            _ => BuildFolders(CurrentFolder ?? results.Scan.Root),
        };
        Rows = [.. rows.Take(MaxRows)];
        Caption = Rows.Count < count ? $"{caption} {UiStrings.StorageRowLimit(Rows.Count, count)}" : caption;
        EmptyText = emptyText;
    }

    private RowSet BuildFolders(StorageFolder folder)
    {
        var rows = new List<(long Bytes, StorageRow Row)>(folder.Children.Count + 1);
        foreach (var child in folder.Children)
        {
            var size = FormatSize(child.TotalBytes);
            var detail = UiStrings.StorageCounts(child.FileCount, child.FolderCount);
            rows.Add((child.TotalBytes, new StorageRow(
                child.Name,
                child.IsIncomplete ? $"{detail} · {UiStrings.StorageIncomplete}" : detail,
                child.IsIncomplete ? UiStrings.StorageAtLeast(size) : size,
                GetShare(child.TotalBytes, folder.TotalBytes),
                child.FullPath,
                child,
                IsFolder: true)));
        }

        if (folder.DirectFileCount > 0)
        {
            rows.Add((folder.DirectBytes, new StorageRow(
                UiStrings.StorageLooseFiles,
                UiStrings.StorageFileCount(folder.DirectFileCount),
                FormatSize(folder.DirectBytes),
                GetShare(folder.DirectBytes, folder.TotalBytes))));
        }

        return new RowSet(
            rows.OrderByDescending(item => item.Bytes).Select(item => item.Row),
            rows.Count,
            UiStrings.StorageFoldersCaption,
            folder.IsIncomplete ? UiStrings.StorageNothingRead : UiStrings.StorageFolderEmpty);
    }

    private RowSet BuildLargestFiles(Results results)
    {
        var files = results.Scan.GetLargestFiles();
        return new RowSet(
            files.Select(file => new StorageRow(
                file.Name,
                file.Folder.FullPath,
                FormatSize(file.SizeBytes),
                GetShare(file.SizeBytes, results.Scan.Root.TotalBytes),
                file.FullPath)),
            files.Count,
            UiStrings.StorageLargestFilesCaption(StorageScan.MaxLargestFiles),
            UiStrings.StorageNoFiles);
    }

    private RowSet BuildTypes(Results results)
    {
        var types = results.Scan.GetTypeTotals();
        return new RowSet(
            types.Select(type => new StorageRow(
                type.Extension.Length == 0 ? UiStrings.StorageNoExtension : type.Extension.ToLowerInvariant(),
                UiStrings.StorageFileCount(type.FileCount),
                FormatSize(type.TotalBytes),
                GetShare(type.TotalBytes, results.Scan.Root.TotalBytes))),
            types.Count,
            UiStrings.StorageTypesCaption,
            UiStrings.StorageNoFiles);
    }

    private RowSet BuildDeveloperOutputs(Results results)
        => new(
            results.DeveloperOutputs.Select(output => new StorageRow(
                output.Folder.Name,
                $"{UiStrings.StorageOutputKind(output.Kind)} · {output.Folder.Parent?.FullPath}",
                output.Folder.IsIncomplete
                    ? UiStrings.StorageAtLeast(FormatSize(output.Folder.TotalBytes))
                    : FormatSize(output.Folder.TotalBytes),
                GetShare(output.Folder.TotalBytes, results.Scan.Root.TotalBytes),
                output.Folder.FullPath,
                IsFolder: true)),
            results.DeveloperOutputs.Count,
            UiStrings.StorageBuildOutputsCaption,
            UiStrings.StorageNoBuildOutputs);

    private static RowSet BuildEmptyFolders(Results results)
        => new(
            results.EmptyFolders.Select(folder => new StorageRow(
                folder.Name,
                folder.Parent?.FullPath ?? string.Empty,
                folder.FolderCount == 0 ? string.Empty : UiStrings.StorageEmptySubfolders(folder.FolderCount),
                Location: folder.FullPath,
                IsFolder: true)),
            results.EmptyFolders.Count,
            UiStrings.StorageEmptyFoldersCaption,
            results.Scan.Root.IsIncomplete ? UiStrings.StorageNoEmptyFoldersSoFar : UiStrings.StorageNoEmptyFolders);

    private RowSet BuildGrowth(Results results)
    {
        if (results.Snapshot is not { } current)
            return new RowSet([], 0, UiStrings.StorageGrowthCaption, UiStrings.StorageGrowthNeedsFullScan);
        if (SelectedBaseline is not { Snapshot: { } earlier })
            return new RowSet([], 0, UiStrings.StorageGrowthCaption, UiStrings.StorageGrowthNeedsSnapshot);

        var changes = current.GetChangesSince(earlier);
        var caption = UiStrings.StorageGrowthSummary(FormatChange(current.TotalBytes - earlier.TotalBytes));
        if (current.IsPartial || earlier.IsPartial)
            caption = $"{caption} {UiStrings.StorageGrowthPartial}";

        return new RowSet(
            changes.Select(change =>
            {
                var isLoose = change.Name == StorageSnapshot.LooseFilesKey;
                return new StorageRow(
                    isLoose ? UiStrings.StorageLooseFiles : change.Name,
                    UiStrings.StorageChangeDetail(FormatSize(change.BeforeBytes), FormatSize(change.AfterBytes)),
                    FormatChange(change.DeltaBytes),
                    // A folder that shrank to nothing may no longer exist, so there is nothing to show.
                    Location: isLoose || change.AfterBytes == 0 ? null : Path.Combine(current.RootPath, change.Name),
                    IsFolder: !isLoose);
            }),
            changes.Count,
            caption,
            UiStrings.StorageNoGrowth);
    }

    private static RowSet BuildSkipped(Results results)
    {
        var items = results.Scan.GetSkippedItems();
        var count = Enum.GetValues<StorageSkipReason>().Sum(results.Scan.GetSkippedCount);
        return new RowSet(
            items.Select(item => new StorageRow(
                Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path)) is { Length: > 0 } name ? name : item.Path,
                $"{UiStrings.StorageSkipReason(item.Reason)} · {item.Path}",
                string.Empty,
                Location: item.Path,
                IsFolder: item.Reason == StorageSkipReason.Unreadable)),
            count,
            UiStrings.StorageSkippedCaption,
            results.Scan.IsFinished ? UiStrings.StorageNothingSkipped : UiStrings.StorageNothingSkippedSoFar);
    }

    private string FormatSize(long bytes) => FileSizeFormatter.Format(bytes, _sizeDisplay, isDirectory: false);

    private string FormatChange(long bytes) => bytes switch
    {
        > 0 => "+" + FormatSize(bytes),
        < 0 => "−" + FormatSize(-bytes),
        _ => FormatSize(0),
    };

    private static double GetShare(long bytes, long total) => total == 0 ? 0 : bytes * 100.0 / total;

    public void Dispose() => Scan?.Dispose();

    private sealed record Results(
        StorageScan Scan,
        IReadOnlyList<DeveloperOutput> DeveloperOutputs,
        IReadOnlyList<StorageFolder> EmptyFolders,
        StorageSnapshot? Snapshot,
        IReadOnlyList<StorageBaselineChoice> Baselines);

    /// <param name="Count">All matches, which can be more than the rows that are shown.</param>
    private readonly record struct RowSet(IEnumerable<StorageRow> Rows, int Count, string Caption, string EmptyText);
}
