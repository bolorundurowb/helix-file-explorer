using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class ObsoleteListingWorkTests(ITestOutputHelper output)
{
    private const string FolderA = @"C:\helix-126\alpha";
    private const string FolderB = @"C:\helix-126\beta";

    [Fact]
    public void RefreshAsync_shouldKeepTheNewerListing_whenOlderRequestsCompleteInReverseOrder()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var host = new RecordingHost(FolderA);
        var fileSystem = new DelayedFileSystem(async (path, token) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.WaitAsync(token);
                return Listing(path, "alpha.txt");
            }

            await releaseSecond.Task.WaitAsync(token);
            return Listing(path, "beta.txt");
        });
        using var coordinator = CreateCoordinator(fileSystem);

        HeadlessSession.RunOnUiThread(async () =>
        {
            var first = coordinator.RefreshAsync(host, showLoading: false);
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            host.CurrentPath = FolderB;
            var second = coordinator.RefreshAsync(host, showLoading: false);
            releaseSecond.TrySetResult();
            await second;
            releaseFirst.TrySetResult();
            await first;
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            return true;
        });

        host.PublishedNames.Must().BeSequenceEqual(["beta.txt"]);
        host.CurrentPath.Must().Be(FolderB);
    }

    [Fact]
    public void RefreshAsync_shouldIgnoreALateGitSnapshot_whenANewerRefreshHasStarted()
    {
        var gitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGit = new TaskCompletionSource<GitStatusSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gitCalls = 0;
        var host = new RecordingHost(FolderA);
        var git = new DelayedGit(async token =>
        {
            var call = Interlocked.Increment(ref gitCalls);
            if (call == 1)
            {
                gitStarted.TrySetResult();
                return await releaseGit.Task.WaitAsync(token);
            }

            return new GitStatusSnapshot(
                new GitStatus("fresh", 0, 0, 0, true),
                FolderB,
                new Dictionary<string, GitFileStatus>());
        });
        var fileSystem = new DelayedFileSystem((path, _) => Task.FromResult(Listing(path, Path.GetFileName(path) + ".txt")));
        using var coordinator = CreateCoordinator(fileSystem, git);

        HeadlessSession.RunOnUiThread(async () =>
        {
            var first = coordinator.RefreshAsync(host, showLoading: false);
            await gitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            host.CurrentPath = FolderB;
            var second = coordinator.RefreshAsync(host, showLoading: false);
            await second;
            releaseGit.TrySetResult(new GitStatusSnapshot(
                new GitStatus("stale", 1, 0, 0, true),
                FolderA,
                new Dictionary<string, GitFileStatus>()));
            await first;
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
            return true;
        });

        host.GitBranches.Contains("stale").Must().BeFalse();
        host.GitBranches.Contains("fresh").Must().BeTrue();
        host.CurrentPath.Must().Be(FolderB);
    }

    [Fact]
    public void CloseTab_shouldReleaseWatchersEntriesAndVisuals_withoutClearingTheRemainingTab()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-126-close-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var firstDir = Path.Combine(tempRoot, "First");
        var secondDir = Path.Combine(tempRoot, "Second");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(firstDir);
        Directory.CreateDirectory(secondDir);
        File.WriteAllText(Path.Combine(firstDir, "alpha.txt"), "a");
        File.WriteAllText(Path.Combine(secondDir, "beta.txt"), "b");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var services = HeadlessWindowServices.Create(profileDir);
                services.AddSingleton<IFileSystemProvider, LocalDiskFileSystem>();
                using var root = services.BuildServiceProvider(validateScopes: true);
                using var scope = root.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                try
                {
                    vm.ActivePane!.NavigateTo(firstDir);
                    await vm.ActivePane.RefreshAsync();
                    vm.ActivePane.SelectEntry(vm.ActivePane.Entries.Single(e => e.Name == "alpha.txt"), KeyModifiers.None);
                    var closed = vm.SelectedTab!;
                    closed.LeftPane.Entries.Count.Must().Be(1);
                    closed.ActiveWatcherCount.Must().Be(1);

                    vm.NewTabCommand.Execute(null);
                    vm.SelectedTab!.LeftPane.NavigateTo(secondDir);
                    await vm.SelectedTab.LeftPane.RefreshAsync();
                    var remaining = vm.SelectedTab;
                    remaining.LeftPane.SelectEntry(remaining.LeftPane.Entries.Single(e => e.Name == "beta.txt"), KeyModifiers.None);

                    vm.CloseTabCommand.Execute(closed);

                    closed.RetainedEntryCount.Must().Be(0);
                    closed.RetainedVisualCount.Must().Be(0);
                    closed.ActiveWatcherCount.Must().Be(0);
                    remaining.LeftPane.Entries.Single().Name.Must().Be("beta.txt");
                    remaining.LeftPane.SelectedEntries.Single().Name.Must().Be("beta.txt");
                    remaining.ActiveWatcherCount.Must().Be(1);
                }
                finally
                {
                    vm.Dispose();
                }

                return true;
            });
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DetailsView_shouldRequestFewerVisualsThanTheListing_whenTheFolderIsLargerThanTheViewport()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-126-visuals-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var folder = Path.Combine(tempRoot, "Many");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(folder);
        for (var i = 0; i < 80; i++)
            File.WriteAllText(Path.Combine(folder, $"tool-{i:D2}.exe"), "x");

        var visuals = new CountingVisuals();
        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var services = HeadlessWindowServices.Create(profileDir);
                services.AddSingleton<IFileSystemProvider, LocalDiskFileSystem>();
                services.AddSingleton<IFileVisualProvider>(visuals);
                using var root = services.BuildServiceProvider(validateScopes: true);
                using var scope = root.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                var window = new MainWindow { DataContext = vm, Width = 1200, Height = 720 };
                try
                {
                    window.Show();
                    var pane = vm.ActivePane!;
                    pane.SetViewMode(LayoutMode.Details);
                    pane.NavigateTo(folder);
                    await pane.RefreshAsync();
                    window.UpdateLayout();
                    await WaitUntilAsync(() => visuals.UniquePaths >= 1, TimeSpan.FromSeconds(5));
                    await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                    pane.Entries.Count.Must().Be(80);
                    visuals.UniquePaths.Must().BeLessThan(80);
                    visuals.UniquePaths.Must().BeGreaterThan(0);
                    output.WriteLine($"details-80-unique-visuals={visuals.UniquePaths}");
                }
                finally
                {
                    window.Close();
                    vm.Dispose();
                }

                return true;
            });
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(840, ThemeMode.Light)]
    [InlineData(840, ThemeMode.Dark)]
    [InlineData(1200, ThemeMode.Light)]
    [InlineData(1200, ThemeMode.Dark)]
    public void NavigateAndCloseTab_shouldKeepTheFinalFolderAndKeyboardFocus(int width, ThemeMode theme)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-126-ui-{Guid.NewGuid():N}");
        var firstDir = Path.Combine(tempRoot, "Harbour");
        var secondDir = Path.Combine(tempRoot, "Ledger");
        Directory.CreateDirectory(firstDir);
        Directory.CreateDirectory(secondDir);
        File.WriteAllText(Path.Combine(firstDir, "notes.txt"), "notes");
        File.WriteAllText(Path.Combine(secondDir, "report.txt"), "report");
        File.WriteAllText(Path.Combine(secondDir, "summary.txt"), "summary");

        try
        {
            var screenshot = HeadlessScreenshot.Capture(
                $"ObsoleteWork-{theme}-{width}",
                new PixelSize(width, 680),
                theme,
                services => services.AddSingleton<IFileSystemProvider, LocalDiskFileSystem>(),
                async (window, vm) =>
                {
                    var pane = vm.ActivePane!;
                    pane.SetViewMode(LayoutMode.Details);
                    pane.NavigateTo(firstDir);
                    pane.NavigateTo(secondDir);
                    await pane.RefreshAsync();
                    window.UpdateLayout();
                    pane.Entries.Select(e => e.Name).OrderBy(name => name).Must().BeSequenceEqual(["report.txt", "summary.txt"]);

                    var report = pane.Entries.Single(e => e.Name == "report.txt");
                    pane.SelectEntry(report, KeyModifiers.None);
                    window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    window.UpdateLayout();
                    pane.SelectedEntries.Count.Must().BeGreaterThan(0);

                    vm.NewTabCommand.Execute(null);
                    vm.SelectedTab!.LeftPane.NavigateTo(firstDir);
                    await vm.SelectedTab.LeftPane.RefreshAsync();
                    var remaining = vm.Tabs[0];
                    vm.CloseTabCommand.Execute(vm.SelectedTab);
                    vm.SelectedTab = remaining;
                    Path.TrimEndingDirectorySeparator(remaining.LeftPane.CurrentPath)
                        .Must().Be(Path.TrimEndingDirectorySeparator(secondDir));
                    remaining.LeftPane.Entries.Count.Must().Be(2);
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"ObsoleteWork-{theme}-{width}-after"));
                });

            output.WriteLine(screenshot);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static DirectoryListing Listing(string path, string name)
        => new(path, [new FileSystemEntry(Path.Combine(path, name), name, false, 1, DateTime.UtcNow, Path.GetExtension(name))]);

    private static PaneRefreshCoordinator CreateCoordinator(IFileSystemProvider fileSystem, IGitProvider? git = null)
        => new(fileSystem, new FakeArchive(), git ?? new FakeGit(), new AvaloniaUiThreadDispatcher(), NullLogger<PaneRefreshCoordinator>.Instance);

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(20);
        }

        return condition();
    }

    private sealed class RecordingHost(string path) : IPaneRefreshHost
    {
        public List<string> PublishedNames { get; } = [];
        public List<string> GitBranches { get; } = [];
        public int PublishCount { get; private set; }
        public int GitRefreshCount { get; private set; }

        public bool IsDisposed => false;
        public string CurrentPath { get; set; } = path;
        public bool IsHome => false;
        public bool IsArchive => false;
        public bool IsShellNamespace => false;
        public bool ShowHiddenFiles => true;
        public bool ShowFileExtensions => true;
        public bool IsFilterVisible => false;
        public string FilterText => string.Empty;
        public SortColumn SortColumn => SortColumn.Name;
        public bool SortDescending => false;
        public DirectorySortMode DirectorySort => DirectorySortMode.MixedWithFiles;
        public GroupByMode GroupBy => GroupByMode.None;

        public void SetLoading(bool loading) { }
        public void SetStatusText(string text) { }
        public void SetRefreshActive(bool active) { }
        public void SetRefreshFault(string? message, bool accessDenied) { }
        public void SetCachedListingState(bool isCached, DateTimeOffset? capturedAtUtc, string? errorMessage) { }

        public ListingPublishResult ApplySortAndPublish(ListingPublishRequest request)
        {
            PublishCount++;
            PublishedNames.Clear();
            foreach (var entry in request.AllEntries)
                PublishedNames.Add(entry.Name);
            return new PaneListingCoordinator().ApplySortAndPublish(request);
        }

        public void OnNavigated() { }

        public void ApplyGitSnapshot(GitStatusSnapshot snapshot, GitStatus status)
        {
            GitRefreshCount++;
            GitBranches.Add(status.Branch);
        }

        public void StopWatcher() { }
        public void RestartWatcher() { }
        public void RequestRefresh() { }
    }

    private sealed class LocalDiskFileSystem : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return ValueTask.FromResult(new DirectoryListing(path, []));

            var entries = new List<FileSystemEntry>();
            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                var info = new DirectoryInfo(dir);
                entries.Add(new FileSystemEntry(
                    info.FullName,
                    info.Name,
                    IsDirectory: true,
                    SizeBytes: 0,
                    ModifiedUtc: info.LastWriteTimeUtc,
                    Extension: string.Empty));
            }

            foreach (var file in Directory.EnumerateFiles(path))
            {
                var info = new FileInfo(file);
                entries.Add(new FileSystemEntry(
                    info.FullName,
                    info.Name,
                    IsDirectory: false,
                    SizeBytes: info.Length,
                    ModifiedUtc: info.LastWriteTimeUtc,
                    Extension: info.Extension));
            }

            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => Path.GetFullPath(path);
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private sealed class DelayedFileSystem(Func<string, CancellationToken, Task<DirectoryListing>> list) : IFileSystemProvider
    {
        public async ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => await list(path, cancellationToken);

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }

    private sealed class DelayedGit(Func<CancellationToken, Task<GitStatusSnapshot>> status) : IGitProvider
    {
        public bool IsInsideRepository(string path) => true;

        public async ValueTask<GitStatusSnapshot> GetStatusAsync(string path, CancellationToken cancellationToken = default)
            => await status(cancellationToken);

        public ValueTask<IReadOnlyList<string>> ListBranchesAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<string>>([]);

        public ValueTask<bool> CheckoutBranchAsync(string path, string branch, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private sealed class FakeGit : IGitProvider
    {
        public bool IsInsideRepository(string path) => false;
        public ValueTask<GitStatusSnapshot> GetStatusAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(GitStatusSnapshot.Empty);
        public ValueTask<IReadOnlyList<string>> ListBranchesAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<string>>([]);
        public ValueTask<bool> CheckoutBranchAsync(string path, string branch, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private sealed class FakeArchive : IArchiveProvider
    {
        public bool IsArchiveFile(string path) => false;
        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<IReadOnlyList<FileSystemEntry>>([]);
        public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<string?>(null);
        public ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default)
            => ValueTask.CompletedTask;
        public ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;
        public ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;
        public void CleanupExtractedFiles() { }
    }

    private sealed class CountingVisuals : IFileVisualProvider
    {
        private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
        public int UniquePaths
        {
            get
            {
                lock (_paths)
                    return _paths.Count;
            }
        }

        public ValueTask<FileVisualData?> GetAsync(FileVisualRequest request, CancellationToken cancellationToken = default)
        {
            lock (_paths)
                _paths.Add(request.Path);
            return ValueTask.FromResult<FileVisualData?>(null);
        }
    }
}
