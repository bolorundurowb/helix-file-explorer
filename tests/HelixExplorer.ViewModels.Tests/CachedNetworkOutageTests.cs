using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Localization;
using HelixExplorer.ViewModels;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class CachedNetworkOutageTests
{
    private const string SharePath = @"\\nas-demo\engineering";
    private const string EmptySharePath = @"\\nas-demo\empty-share";
    private const string UncachedSharePath = @"\\nas-demo\never-visited";

    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 14, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task RefreshAsync_shouldShowCachedEntriesWithTimestampAndOfflineState_whenNetworkShareTimesOut()
    {
        var clock = T0;
        var cache = new BoundedNetworkListingCache();
        var failWithTimeout = false;
        var entries = new[]
        {
            MakeEntry($@"{SharePath}\specs", "specs", isDirectory: true),
            MakeEntry($@"{SharePath}\roadmap.md", "roadmap.md", isDirectory: false)
        };

        var fs = new ConfigurableFileSystem((path, _) =>
        {
            if (failWithTimeout)
                return Task.FromException<DirectoryListing>(new TimeoutException("The network share timed out."));
            return Task.FromResult(new DirectoryListing(path, entries));
        });

        using var coordinator = CreateCoordinator(fs, cache, () => clock);
        var host = new RecordingRefreshHost(SharePath);

        await coordinator.RefreshAsync(host, showLoading: false);

        host.IsShowingCached.Must().BeFalse();
        host.PublishedEntries.Count.Must().Be(2);

        failWithTimeout = true;
        clock = T0.AddMinutes(5);
        await coordinator.RefreshAsync(host, showLoading: false);

        host.IsShowingCached.Must().BeTrue();
        host.CachedAtUtc.Must().Be(T0);
        host.PublishedEntries.Count.Must().Be(2);
        host.FaultMessage.Must().BeNull();
    }

    [Fact]
    public async Task RefreshAsync_shouldDistinguishNoCachedDataFromEmptyFolder_whenNetworkShareIsUnavailable()
    {
        var clock = T0;
        var cache = new BoundedNetworkListingCache();
        var offline = false;

        var fs = new ConfigurableFileSystem((path, _) =>
        {
            if (offline)
                return Task.FromException<DirectoryListing>(new IOException("The network path was not found."));
            return Task.FromResult(new DirectoryListing(path, Array.Empty<FileSystemEntry>()));
        });

        using var coordinator = CreateCoordinator(fs, cache, () => clock);

        // Seed an empty cached folder first, then go offline.
        var emptyHost = new RecordingRefreshHost(EmptySharePath);
        await coordinator.RefreshAsync(emptyHost, showLoading: false);
        offline = true;
        await coordinator.RefreshAsync(emptyHost, showLoading: false);

        var emptyState = PanePresentation.ResolveContentState(
            isHome: false,
            hasFreshListing: true,
            hasFault: emptyHost.FaultMessage is not null,
            accessDenied: emptyHost.FaultAccessDenied,
            itemCount: emptyHost.PublishedEntries.Count,
            filterOrSearchActive: false);
        emptyHost.IsShowingCached.Must().BeTrue();
        emptyState.Must().Be(PaneContentState.Empty);

        // Now visit an uncached share while offline.
        var uncachedHost = new RecordingRefreshHost(UncachedSharePath);
        await coordinator.RefreshAsync(uncachedHost, showLoading: false);

        var uncachedState = PanePresentation.ResolveContentState(
            isHome: false,
            hasFreshListing: false,
            hasFault: uncachedHost.FaultMessage is not null,
            accessDenied: uncachedHost.FaultAccessDenied,
            itemCount: uncachedHost.PublishedEntries.Count,
            filterOrSearchActive: false);
        var uncachedCopy = PanePresentation.DescribeContent(
            uncachedState,
            filterText: null,
            faultMessage: uncachedHost.FaultMessage,
            isNetworkLocationWithoutCache: !uncachedHost.IsShowingCached && NetworkPath.IsNetworkLocation(UncachedSharePath));

        uncachedHost.IsShowingCached.Must().BeFalse();
        uncachedState.Must().Be(PaneContentState.Unavailable);
        uncachedCopy.Detail.Must().NotBeNull();
        uncachedCopy.Detail!.Must().Contain(UiStrings.NetworkOfflineNoCacheDetail);
        uncachedCopy.ShowRetry.Must().BeTrue();
    }

    [Fact]
    public async Task RefreshAsync_shouldKeepCacheIntactOnFailureAndReplaceOnReconnectionWithRemovedEntry()
    {
        var clock = T0;
        var cache = new BoundedNetworkListingCache();
        var phase = 0;

        var initial = new[]
        {
            MakeEntry($@"{SharePath}\keep.txt", "keep.txt", isDirectory: false),
            MakeEntry($@"{SharePath}\removed.txt", "removed.txt", isDirectory: false)
        };
        var recovered = new[]
        {
            MakeEntry($@"{SharePath}\keep.txt", "keep.txt", isDirectory: false)
        };

        var fs = new ConfigurableFileSystem((path, _) => phase switch
        {
            0 => Task.FromResult(new DirectoryListing(path, initial)),
            1 => Task.FromException<DirectoryListing>(new IOException("Share offline")),
            _ => Task.FromResult(new DirectoryListing(path, recovered))
        });

        using var coordinator = CreateCoordinator(fs, cache, () => clock);
        var host = new RecordingRefreshHost(SharePath);

        // Initial live listing
        await coordinator.RefreshAsync(host, showLoading: false);
        host.PublishedEntries.Count.Must().Be(2);

        // Outage: falls back to cached snapshot, does not overwrite cache
        phase = 1;
        clock = T0.AddMinutes(3);
        await coordinator.RefreshAsync(host, showLoading: false);
        host.IsShowingCached.Must().BeTrue();
        host.CachedAtUtc.Must().Be(T0);
        host.PublishedEntries.Count.Must().Be(2);

        // Reconnect: removed.txt is gone, cache is replaced with new timestamp
        phase = 2;
        clock = T0.AddMinutes(7);
        await coordinator.RefreshAsync(host, showLoading: false);
        host.IsShowingCached.Must().BeFalse();
        host.PublishedEntries.Count.Must().Be(1);
        host.PublishedEntries[0].Name.Must().Be("keep.txt");
        cache.TryGet(SharePath, out var updated).Must().BeTrue();
        updated.CapturedAtUtc.Must().Be(T0.AddMinutes(7));
        updated.Entries.Count.Must().Be(1);
    }

    [Fact]
    public async Task RefreshAsync_shouldCancelPendingPresentation_whenNavigatingAwayBeforeLateResponse()
    {
        var cache = new BoundedNetworkListingCache();
        var pendingShare = new TaskCompletionSource<DirectoryListing>(TaskCreationOptions.RunContinuationsAsynchronously);

        var fs = new ConfigurableFileSystem((path, ct) =>
        {
            if (PathUtilities.PathsEqual(path, SharePath))
                return pendingShare.Task.WaitAsync(ct);

            return Task.FromResult(new DirectoryListing(path,
                [MakeEntry(@"C:\Local\local.txt", "local.txt", isDirectory: false)]));
        });

        using var coordinator = CreateCoordinator(fs, cache, () => T0);
        var host = new RecordingRefreshHost(SharePath);

        var slowNetworkRefresh = coordinator.RefreshAsync(host, showLoading: false);

        // Navigate away to a local folder before the network response arrives.
        host.CurrentPath = @"C:\Local";
        await coordinator.RefreshAsync(host, showLoading: false);

        // Complete the late network response.
        pendingShare.TrySetResult(new DirectoryListing(SharePath,
            [MakeEntry($@"{SharePath}\late.txt", "late.txt", isDirectory: false)]));
        await slowNetworkRefresh;

        host.CurrentPath.Must().Be(@"C:\Local");
        host.IsShowingCached.Must().BeFalse();
        host.PublishedEntries.Count.Must().Be(1);
        host.PublishedEntries[0].Name.Must().Be("local.txt");
    }

    [Fact]
    public async Task NetworkLocationCoordinator_shouldPreserveLastKnownLocationsDuringOutageAndReplaceOnSuccess()
    {
        var clock = T0;
        var phase = 0;
        var provider = new FakeNetworkLocationProvider(() => phase switch
        {
            0 => Task.FromResult(new NetworkDiscoveryResult(
                [new NetworkLocationInfo(@"\\NAS-01", "NAS-01")],
                NetworkDiscoveryStatus.Discovered)),
            1 => Task.FromResult(NetworkDiscoveryResult.Failed()),
            _ => Task.FromResult(new NetworkDiscoveryResult(
                [new NetworkLocationInfo(@"\\NAS-02", "NAS-02")],
                NetworkDiscoveryStatus.Discovered))
        });

        using var coordinator = new NetworkLocationCoordinator(
            provider,
            new FakeNetworkAvailability(),
            new InlineDispatcher(),
            () => clock);
        var host = new FakeNetworkHost();

        await coordinator.RefreshAsync(host);
        coordinator.Locations.Count.Must().Be(1);
        coordinator.Locations[0].DisplayName.Must().Be("NAS-01");
        coordinator.IsUsingCachedLocations.Must().BeFalse();
        coordinator.LastDiscoveredAtUtc.Must().Be(T0);

        // Outage: keeps NAS-01
        phase = 1;
        clock = T0.AddMinutes(2);
        await coordinator.RefreshAsync(host);
        coordinator.Locations.Count.Must().Be(1);
        coordinator.Locations[0].DisplayName.Must().Be("NAS-01");
        coordinator.IsUsingCachedLocations.Must().BeTrue();

        // Recovery: replaces with NAS-02
        phase = 2;
        clock = T0.AddMinutes(5);
        await coordinator.RefreshAsync(host);
        coordinator.Locations.Count.Must().Be(1);
        coordinator.Locations[0].DisplayName.Must().Be("NAS-02");
        coordinator.IsUsingCachedLocations.Must().BeFalse();
        coordinator.LastDiscoveredAtUtc.Must().Be(T0.AddMinutes(5));
    }

    [Fact]
    public void PaneViewModel_shouldGateUnsafeActionsOnStaleEntriesAndRenderOfflineBanner()
    {
        var root = Directory.CreateTempSubdirectory("helix-net-outage-");
        try
        {
            var offline = false;
            var removedEntry = false;
            var cache = new BoundedNetworkListingCache();
            var shareEntries = new[]
            {
                MakeEntry($@"{SharePath}\docs", "docs", isDirectory: true),
                MakeEntry($@"{SharePath}\report.pdf", "report.pdf", isDirectory: false),
                MakeEntry($@"{SharePath}\obsolete.txt", "obsolete.txt", isDirectory: false)
            };

            var fs = new ConfigurableFileSystem((path, _) =>
            {
                if (PathUtilities.PathsEqual(path, SharePath))
                {
                    if (offline)
                        return Task.FromException<DirectoryListing>(new TimeoutException("Share timed out"));

                    var list = removedEntry
                        ? shareEntries.Where(e => e.Name != "obsolete.txt").ToArray()
                        : shareEntries;
                    return Task.FromResult(new DirectoryListing(path, list));
                }

                return Task.FromResult(new DirectoryListing(path, Array.Empty<FileSystemEntry>()));
            });

            var services = HeadlessWindowServices.Create(root.FullName);
            services.AddSingleton<IFileSystemProvider>(fs);
            services.AddSingleton<INetworkListingCache>(cache);
            services.AddSingleton<Func<DateTimeOffset>>(() => T0);

            HeadlessSession.RunOnUiThread(async () =>
            {
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);

                var window = new MainWindow { DataContext = vm, Width = 1100, Height = 700 };
                try
                {
                    window.Show();
                    var pane = vm.SelectedTab!.LeftPane;

                    // 1. Live navigation to network share seeds cache
                    pane.NavigateTo(SharePath);
                    await pane.RefreshAsync(showLoading: false);
                    pane.IsShowingCachedListing.Must().BeFalse();
                    pane.Entries.Count.Must().Be(3);

                    // 2. Simulate timeout -> falls back to cached listing with offline banner
                    offline = true;
                    await pane.RefreshAsync(showLoading: false);
                    pane.IsShowingCachedListing.Must().BeTrue();
                    pane.Entries.Count.Must().Be(3);
                    pane.CachedListingBannerTitle.Must().Be(UiStrings.NetworkOfflineCachedTitle);
                    pane.CachedListingTimestampText.Must().NotBeEmpty();

                    // Select stale file -> unsafe actions disabled
                    var fileEntry = pane.Entries.First(e => !e.IsDirectory);
                    pane.UpdateSelection([fileEntry]);
                    pane.CanModifyHere().Must().BeFalse();
                    pane.CutCommand.CanExecute(null).Must().BeFalse();
                    pane.CopyCommand.CanExecute(null).Must().BeFalse();
                    pane.DeleteCommand.CanExecute(null).Must().BeFalse();
                    pane.BeginRenameCommand.CanExecute(null).Must().BeFalse();
                    pane.NewFolderCommand.CanExecute(null).Must().BeFalse();
                    pane.OpenInTerminalCommand.CanExecute(null).Must().BeFalse();
                    pane.ShowPropertiesCommand.CanExecute(null).Must().BeFalse();
                    pane.OpenCommand.CanExecute(null).Must().BeFalse();
                    pane.CopyPathCommand.CanExecute(null).Must().BeTrue();

                    // Select stale folder -> directory navigation still allowed
                    var dirEntry = pane.Entries.First(e => e.IsDirectory);
                    pane.UpdateSelection([dirEntry]);
                    pane.OpenCommand.CanExecute(null).Must().BeTrue();

                    // Verify banner is visible in real Avalonia visual tree with styles
                    window.UpdateLayout();
                    var banner = window.GetVisualDescendants()
                        .OfType<Border>()
                        .FirstOrDefault(b => b.Name == "OfflineCacheBanner");
                    banner.Must().NotBeNull();
                    banner!.IsVisible.Must().BeTrue();

                    using (var frame = window.CaptureRenderedFrame())
                    {
                        frame.Must().NotBeNull();
                        var captureDir = Environment.GetEnvironmentVariable("HELIX_CAPTURE_ISSUE_107_SCREENSHOTS");
                        if (!string.IsNullOrWhiteSpace(captureDir))
                        {
                            Directory.CreateDirectory(captureDir);
                            frame!.Save(Path.Combine(captureDir, "offline-cached-banner-1100-after.png"),
                                Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        }
                    }

                    // 3. Reconnect with removed entry -> recovers cleanly and re-enables actions
                    offline = false;
                    removedEntry = true;
                    await pane.RefreshAsync(showLoading: false);
                    pane.IsShowingCachedListing.Must().BeFalse();
                    pane.Entries.Count.Must().Be(2);
                    pane.Entries.Any(e => e.Name == "obsolete.txt").Must().BeFalse();
                    pane.CanModifyHere().Must().BeTrue();
                    pane.NewFolderCommand.CanExecute(null).Must().BeTrue();

                    window.UpdateLayout();
                    using (var recoveredFrame = window.CaptureRenderedFrame())
                    {
                        recoveredFrame.Must().NotBeNull();
                        var captureDir = Environment.GetEnvironmentVariable("HELIX_CAPTURE_ISSUE_107_SCREENSHOTS");
                        if (!string.IsNullOrWhiteSpace(captureDir))
                        {
                            recoveredFrame!.Save(Path.Combine(captureDir, "recovered-live-listing-1100-after.png"),
                                Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        }
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static PaneRefreshCoordinator CreateCoordinator(
        IFileSystemProvider fs,
        INetworkListingCache cache,
        Func<DateTimeOffset> clock)
        => new(
            fs,
            new EmptyArchiveProvider(),
            new EmptyGitProvider(),
            new InlineDispatcher(),
            NullLogger<PaneRefreshCoordinator>.Instance,
            cache,
            clock);

    private static FileSystemEntry MakeEntry(string fullPath, string name, bool isDirectory)
        => new(fullPath, name, isDirectory, isDirectory ? 0 : 2048, T0.UtcDateTime, isDirectory ? string.Empty : Path.GetExtension(name));

    private sealed class RecordingRefreshHost(string path) : IPaneRefreshHost
    {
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
        public DirectorySortMode DirectorySort => DirectorySortMode.FoldersFirst;
        public GroupByMode GroupBy => GroupByMode.None;

        public bool IsShowingCached { get; private set; }
        public DateTimeOffset? CachedAtUtc { get; private set; }
        public string? CachedError { get; private set; }
        public string? FaultMessage { get; private set; }
        public bool FaultAccessDenied { get; private set; }
        public IReadOnlyList<EntryItemViewModel> PublishedEntries { get; private set; } = [];

        public void SetLoading(bool loading) { }
        public void SetStatusText(string text) { }
        public void SetRefreshActive(bool active) { }

        public void SetRefreshFault(string? message, bool accessDenied)
        {
            FaultMessage = message;
            FaultAccessDenied = accessDenied;
        }

        public void SetCachedListingState(bool isCached, DateTimeOffset? capturedAtUtc, string? errorMessage)
        {
            IsShowingCached = isCached;
            CachedAtUtc = capturedAtUtc;
            CachedError = errorMessage;
        }

        public ListingPublishResult ApplySortAndPublish(ListingPublishRequest request)
        {
            var result = new PaneListingCoordinator().ApplySortAndPublish(request);
            PublishedEntries = result.Entries;
            return result;
        }

        public void OnNavigated() { }
        public void ApplyGitSnapshot(GitStatusSnapshot snapshot, GitStatus status) { }
        public void StopWatcher() { }
        public void RestartWatcher() { }
        public void RequestRefresh() { }
    }

    private sealed class ConfigurableFileSystem(Func<string, CancellationToken, Task<DirectoryListing>> list) : IFileSystemProvider
    {
        public async ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => await list(path, cancellationToken);
        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);
        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }

    private sealed class EmptyArchiveProvider : IArchiveProvider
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

    private sealed class EmptyGitProvider : IGitProvider
    {
        public bool IsInsideRepository(string path) => false;
        public ValueTask<GitStatusSnapshot> GetStatusAsync(string directoryPath, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(GitStatusSnapshot.Empty);
        public ValueTask<IReadOnlyList<string>> ListBranchesAsync(string directoryPath, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<string>>([]);
        public ValueTask<bool> CheckoutBranchAsync(string directoryPath, string branchName, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private sealed class InlineDispatcher : IUiThreadDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
    }

    private sealed class FakeNetworkLocationProvider(Func<Task<NetworkDiscoveryResult>> discover) : INetworkLocationProvider
    {
        public async ValueTask<NetworkDiscoveryResult> GetNetworkLocationsAsync(CancellationToken cancellationToken = default)
            => await discover();
    }

    private sealed class FakeNetworkAvailability : INetworkDiscoveryAvailability
    {
        public bool IsUnavailable => false;
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public void Refresh() { }
    }

    private sealed class FakeNetworkHost : INetworkLocationHost
    {
        public bool IsDisposed => false;
        public bool IsDiscoveringNetwork { get; set; }
        public bool HasNetworkNotice { get; set; }
        public string NetworkBannerText { get; set; } = string.Empty;
        public void RebuildSidebar(IReadOnlyList<NetworkLocationInfo> locations) { }
        public void RefreshHomeDashboard(IReadOnlyList<NetworkLocationInfo> locations) { }
    }
}
