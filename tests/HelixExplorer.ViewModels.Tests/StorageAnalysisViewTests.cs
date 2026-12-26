using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Storage;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class StorageAnalysisViewTests(ITestOutputHelper output)
{
    private static readonly string Studio = OperatingSystem.IsWindows() ? @"C:\Studio" : "/Studio";

    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Light, 720)]
    public void StorageAnalysis_shouldDrillDownByKeyboardAndReturnFocus(ThemeMode theme, int width)
    {
        var fixture = new StudioFixture();

        var path = HeadlessScreenshot.Capture($"StorageGrowth-{theme}-{width}", new PixelSize(width, 720), theme, fixture.Register, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(Studio);
            await pane.RefreshAsync();
            var grid = await FocusListingAsync(window, pane);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"Storage-{theme}-{width}-before"));
            fixture.Reads.Must().Be(0);

            pane.AnalyzeStorageCommand.Execute(null);
            await vm.StorageAnalysis.Scan!.StartCommand.ExecutionTask!;
            window.UpdateLayout();
            var view = window.FindControl<StorageAnalysisView>("StorageAnalysisPanel")!;
            var rows = view.FindControl<ListBox>("StorageRowList")!;
            await SettleFocusAsync();
            view.IsEffectivelyVisible.Must().BeTrue();
            view.IsKeyboardFocusWithin.Must().BeTrue();
            vm.StorageAnalysis.Scan.TotalText.StartsWith("At least").Must().BeTrue();
            vm.StorageAnalysis.Scan.HasNotice.Must().BeTrue();
            vm.StorageAnalysis.Rows[0].Name.Must().Be("Footage");

            rows.SelectedIndex = 0;
            rows.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StorageFolders-{theme}-{width}-after"));

            Press(window, Key.Enter, PhysicalKey.Enter);
            vm.StorageAnalysis.CurrentFolderPath.Must().Be(Path.Combine(Studio, "Footage"));
            rows.IsKeyboardFocusWithin.Must().BeTrue();
            Press(window, Key.Back, PhysicalKey.Backspace);
            vm.StorageAnalysis.CurrentFolderPath.Must().Be(Studio);
            vm.StorageAnalysis.SelectedRow!.Name.Must().Be("Footage");
            rows.IsKeyboardFocusWithin.Must().BeTrue();

            foreach (var choice in vm.StorageAnalysis.Views.Skip(1).Where(choice => choice.View != StorageView.Growth))
            {
                vm.StorageAnalysis.SelectedView = choice;
                vm.StorageAnalysis.HasRows.Must().BeTrue();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"Storage{choice.View}-{theme}-{width}-after"));
            }

            Press(window, Key.Escape, PhysicalKey.Escape);
            vm.IsStorageAnalysisOpen.Must().BeFalse();
            grid.IsKeyboardFocusWithin.Must().BeTrue();

            fixture.Grow();
            await vm.OpenStorageAnalysisAsync(Studio);
            vm.StorageAnalysis.SelectedView = vm.StorageAnalysis.Views.Single(choice => choice.View == StorageView.Growth);
            vm.StorageAnalysis.Rows.Single().Name.Must().Be("Audio");
        });

        output.WriteLine(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void CancelScan_shouldKeepPartialResultsAndFocusUntilTheScanIsResumed(ThemeMode theme)
    {
        var fixture = new StudioFixture { BlockedFolder = Path.Combine(Studio, "Audio") };

        var path = HeadlessScreenshot.Capture($"StorageCancelled-{theme}-1200-after", new PixelSize(1200, 720), theme, fixture.Register, async (window, vm) =>
        {
            var opened = vm.OpenStorageAnalysisAsync(Studio);
            await fixture.Blocked.Task;
            window.UpdateLayout();
            var view = window.FindControl<StorageAnalysisView>("StorageAnalysisPanel")!;
            var cancel = view.FindControl<Button>("CancelScanButton")!;
            var resume = view.FindControl<Button>("ResumeScanButton")!;
            await SettleFocusAsync();
            cancel.Focus(NavigationMethod.Tab).Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StorageScanning-{theme}-1200-after"));

            Press(window, Key.Enter, PhysicalKey.Enter);
            await opened;
            window.UpdateLayout();
            vm.StorageAnalysis.Scan!.State.Must().Be(StorageScanState.Cancelled);
            vm.StorageAnalysis.Scan.TotalText.StartsWith("At least").Must().BeTrue();
            vm.StorageAnalysis.HasRows.Must().BeTrue();
            resume.IsFocused.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StorageCancelled-{theme}-1200-after"));

            fixture.BlockedFolder = null;
            Press(window, Key.Enter, PhysicalKey.Enter);
            await vm.StorageAnalysis.Scan.ResumeCommand.ExecutionTask!;
            vm.StorageAnalysis.Scan.State.Must().Be(StorageScanState.Finished);
            vm.StorageAnalysis.Scan.Progress.TotalBytes.Must().Be(fixture.TotalBytes);
        });

        output.WriteLine(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void FolderSize_shouldScanOnlyWhenRequested(ThemeMode theme)
    {
        var fixture = new StudioFixture();

        var path = HeadlessScreenshot.Capture($"FolderSizeBottom-{theme}-1200-after", new PixelSize(1200, 720), theme, fixture.Register, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(Studio);
            await pane.RefreshAsync();
            vm.TogglePreviewPaneCommand.Execute(null);
            pane.UpdateSelection([pane.Entries.Single(entry => entry.Name == "Footage")]);
            await vm.PreviewPane.PendingLoad;
            window.UpdateLayout();
            var control = window.GetVisualDescendants().OfType<FolderSizeControl>().Single(item => item.IsEffectivelyVisible);
            var calculate = control.FindControl<Button>("CalculateFolderSizeButton")!;
            fixture.Reads.Must().Be(0);
            vm.PreviewPane.FolderSize!.TotalText.Must().Be("Not calculated");
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FolderSizeIdle-{theme}-1200-after"));

            calculate.Focus(NavigationMethod.Tab).Must().BeTrue();
            Press(window, Key.Enter, PhysicalKey.Enter);
            await vm.PreviewPane.FolderSize.StartCommand.ExecutionTask!;
            window.UpdateLayout();

            vm.PreviewPane.FolderSize.State.Must().Be(StorageScanState.Finished);
            vm.PreviewPane.FolderSize.Progress.FileCount.Must().Be(3);
            calculate.IsFocused.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FolderSize-{theme}-1200-after"));
            vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Bottom);
            window.UpdateLayout();
        });

        output.WriteLine(path);
    }

    [Fact]
    public void EntryContextMenu_shouldOfferStorageAnalysisForOneFolderOnly()
    {
        var fixture = new StudioFixture();

        var path = HeadlessScreenshot.Capture("StorageContextMenu-1200-after", new PixelSize(1200, 860), ThemeMode.Light, fixture.Register, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(Studio);
            await pane.RefreshAsync();
            var grid = await FocusListingAsync(window, pane);
            var menu = (ContextMenu)grid.FindAncestorOfType<PaneView>()!.FindResource("EntryContextMenu")!;
            var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Analyse storage"));

            pane.UpdateSelection([pane.Entries.Single(entry => entry.Name == "Brief.txt")]);
            menu.Open(grid);
            await Task.Yield();
            item.IsVisible.Must().BeFalse();
            menu.Close();

            pane.UpdateSelection([pane.Entries.Single(entry => entry.Name == "Footage")]);
            menu.Open(grid);
            await Task.Yield();
            item.IsVisible.Must().BeTrue();
        });

        output.WriteLine(path);
    }

    [Fact]
    public void ShowInPane_shouldSelectTheItemInTheFileList()
    {
        var fixture = new StudioFixture();

        HeadlessScreenshot.Capture("StorageShowInPane", new PixelSize(1200, 720), ThemeMode.Light, fixture.Register, async (_, vm) =>
        {
            vm.ActivePane!.NavigateTo(Studio);
            await vm.OpenStorageAnalysisAsync(Studio);
            vm.StorageAnalysis.SelectedView = vm.StorageAnalysis.Views.Single(choice => choice.View == StorageView.LargestFiles);
            vm.StorageAnalysis.SelectedRow = vm.StorageAnalysis.Rows[0];

            await vm.StorageAnalysis.ShowInPaneCommand.ExecuteAsync(null);

            vm.IsStorageAnalysisOpen.Must().BeFalse();
            Path.TrimEndingDirectorySeparator(vm.ActivePane.CurrentPath!).Must().Be(Path.Combine(Studio, "Footage"));
            vm.ActivePane.SelectedEntry!.Name.Must().Be("Interview 4K.mov");
        });
    }

    private static async Task<DataGrid> FocusListingAsync(MainWindow window, PaneViewModel pane)
    {
        window.UpdateLayout();
        await Task.Yield();
        var grid = window.GetVisualDescendants().OfType<PaneView>()
            .Single(view => view.IsEffectivelyVisible && view.DataContext == pane)
            .FindControl<DataGrid>("DetailsGrid")!;
        grid.Focus();
        return grid;
    }

    // The window moves focus into a new panel with a queued job.
    private static async Task SettleFocusAsync()
        => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        window.UpdateLayout();
    }

    /// <summary>One synthetic tree that supplies both the file listing and the storage scan.</summary>
    private sealed class StudioFixture : IStorageEntrySource, IFileSystemProvider
    {
        private const long Megabyte = 1024 * 1024;
        private static readonly DateTime Stamp = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        private readonly Dictionary<string, List<StorageEntry>> _folders = [];
        private readonly string _unreadable = Path.Combine(Studio, "Clients", "Private");
        private int _reads;

        public StudioFixture()
        {
            Add("Audio", new StorageEntry("Theme.wav", false, 420 * Megabyte), new("Voiceover.wav", false, 180 * Megabyte));
            Add("Clients", new StorageEntry("Contract.pdf", false, 6 * Megabyte), new("Private", true, 0));
            Add("Clients/Private");
            Add("Footage", new StorageEntry("Interview 4K.mov", false, 6_300 * Megabyte), new("B-roll.mp4", false, 2_150 * Megabyte), new("Proxies", true, 0));
            Add("Footage/Proxies", new StorageEntry("Interview proxy.mp4", false, 310 * Megabyte));
            Add("Website", new StorageEntry("node_modules", true, 0), new("index.html", false, 40_000));
            Add("Website/node_modules", new StorageEntry("bundle.js", false, 260 * Megabyte));
            Add("Unused drafts");
            _folders[Studio] =
            [
                new("Audio", true, 0), new("Clients", true, 0), new("Footage", true, 0), new("Unused drafts", true, 0),
                new("Website", true, 0), new("Archive drive", true, 0, IsLink: true), new("Brief.txt", false, 2_048),
            ];
        }

        public int Reads => Volatile.Read(ref _reads);

        /// <summary>A folder whose read waits until the scan is cancelled.</summary>
        public string? BlockedFolder { get; set; }

        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long TotalBytes => _folders.Values.SelectMany(entries => entries).Sum(entry => entry.SizeBytes);

        public void Register(IServiceCollection services)
        {
            services.AddSingleton<IStorageEntrySource>(this);
            services.AddSingleton<IFileSystemProvider>(this);
        }

        public void Grow() => _folders[Path.Combine(Studio, "Audio")].Add(new("Remaster.wav", false, 750 * Megabyte));

        public void ReadDirectory(string path, List<StorageEntry> entries, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            if (path == BlockedFolder)
            {
                Blocked.TrySetResult();
                cancellationToken.WaitHandle.WaitOne();
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (path == _unreadable)
                throw new UnauthorizedAccessException("Access is denied.");
            entries.AddRange(_folders[path]);
        }

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DirectoryListing(path, _folders.GetValueOrDefault(Path.TrimEndingDirectorySeparator(path), []).Select(entry => new FileSystemEntry(
                Path.Combine(path, entry.Name), entry.Name, entry.IsDirectory, entry.SizeBytes, Stamp,
                entry.IsDirectory ? string.Empty : Path.GetExtension(entry.Name))).ToArray()));

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;

        public bool DirectoryExists(string path) => _folders.ContainsKey(Path.TrimEndingDirectorySeparator(path));

        public bool FileExists(string path) => !DirectoryExists(path);

        private void Add(string path, params StorageEntry[] entries)
            => _folders[Path.Combine([Studio, .. path.Split('/')])] = [.. entries];
    }
}
