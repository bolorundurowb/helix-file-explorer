using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using CoreDragDropEffects = HelixExplorer.Core.Infrastructure.DragDropEffects;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SpringLoadedDragCoordinatorTests(ITestOutputHelper output)
{
    [Fact]
    public void HoverAndCancelThenDrop_shouldRestorePriorPathAndSelection_andCommitOnlyOneTransfer()
    {
        var scheduler = new ManualDelayScheduler();
        var fileOps = new RecordingFileOperationService();
        var fs = new NestedFolderFileSystem();

        HeadlessSession.RunOnUiThread(async () =>
        {
            var root = Directory.CreateTempSubdirectory("helix-spring-");
            try
            {
                var services = HeadlessWindowServices.Create(root.FullName);
                services.AddSingleton<IDelayScheduler>(scheduler);
                services.AddSingleton<IFileSystemProvider>(fs);
                services.AddSingleton<IQuickAccessProvider>(fs);
                services.AddSingleton<IVolumeProvider>(fs);
                services.AddSingleton<IFileOperationService>(fileOps);

                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);

                var pane = vm.ActivePane!;
                pane.NavigateTo(@"C:\Studio\Projects");
                await pane.RefreshAsync();

                var brief = pane.Entries.Single(e => e.Name == "Brief.txt");
                var artwork = pane.Entries.Single(e => e.Name == "Artwork");
                pane.SelectEntry(brief, KeyModifiers.None);
                pane.SelectedEntries.Single().Name.Must().Be("Brief.txt");

                // 1. Advance across two targets (Folder -> Subfolder), then cancel.
                vm.SpringLoadedDrag.HoverFolder(pane, artwork, [brief.FullPath]);
                artwork.IsSpringLoading.Must().BeTrue();
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                await pane.RefreshAsync();

                pane.CurrentPath.Must().Be(@"C:\Studio\Projects\Artwork\");
                artwork.IsSpringLoading.Must().BeFalse();

                var finals = pane.Entries.Single(e => e.Name == "Finals");
                vm.SpringLoadedDrag.HoverFolder(pane, finals, [brief.FullPath]);
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                await pane.RefreshAsync();

                pane.CurrentPath.Must().Be(@"C:\Studio\Projects\Artwork\Finals\");
                fileOps.Operations.Count.Must().Be(0);

                // Cancelling must restore prior path AND selection without committing any transfer.
                vm.SpringLoadedDrag.Cancel().Must().BeTrue();
                await pane.RefreshAsync();

                pane.CurrentPath.Must().Be(@"C:\Studio\Projects\");
                pane.SelectedEntries.Single().Name.Must().Be("Brief.txt");
                fileOps.Operations.Count.Must().Be(0);

                // 2. Repeat across two targets, then commit a drop — verify exactly one transfer.
                artwork = pane.Entries.Single(e => e.Name == "Artwork");
                vm.SpringLoadedDrag.HoverFolder(pane, artwork, [brief.FullPath]);
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                await pane.RefreshAsync();

                finals = pane.Entries.Single(e => e.Name == "Finals");
                vm.SpringLoadedDrag.HoverFolder(pane, finals, [brief.FullPath]);
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                await pane.RefreshAsync();

                vm.SpringLoadedDrag.CommitDrop();
                await pane.HandleDropAsync([brief.FullPath], pane.CurrentPath, isCopy: true);

                fileOps.Operations.Count.Must().Be(1);
                fileOps.Operations[0].Destination.Must().Be(@"C:\Studio\Projects\Artwork\Finals\");
                vm.SpringLoadedDrag.HasNavigated.Must().BeFalse();
                return true;
            }
            finally
            {
                root.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void HoverTabAndBreadcrumbAndFavourite_shouldSwitchAndRespectEarlyLeave()
    {
        var scheduler = new ManualDelayScheduler();
        var fs = new NestedFolderFileSystem();

        HeadlessSession.RunOnUiThread(async () =>
        {
            var root = Directory.CreateTempSubdirectory("helix-spring-targets-");
            try
            {
                var services = HeadlessWindowServices.Create(root.FullName);
                services.AddSingleton<IDelayScheduler>(scheduler);
                services.AddSingleton<IFileSystemProvider>(fs);
                services.AddSingleton<IQuickAccessProvider>(fs);
                services.AddSingleton<IVolumeProvider>(fs);

                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);

                var firstTab = vm.SelectedTab!;
                firstTab.LeftPane.NavigateTo(@"C:\Studio\Projects\Artwork");
                await firstTab.LeftPane.RefreshAsync();

                vm.NewTabCommand.Execute(null);
                var secondTab = vm.SelectedTab!;
                secondTab.LeftPane.NavigateTo(@"C:\Studio\Archive");
                await secondTab.LeftPane.RefreshAsync();
                vm.SelectedTab = firstTab;

                // Leaving a breadcrumb early cancels activation.
                var crumbHighlighted = false;
                vm.SpringLoadedDrag.HoverBreadcrumb(firstTab.LeftPane, @"C:\Studio\Projects", "Projects", v => crumbHighlighted = v);
                crumbHighlighted.Must().BeTrue();
                scheduler.Advance(TimeSpan.FromMilliseconds(200));
                vm.SpringLoadedDrag.LeaveTarget();
                crumbHighlighted.Must().BeFalse();
                scheduler.Advance(TimeSpan.FromSeconds(2));
                firstTab.LeftPane.CurrentPath.Must().Be(@"C:\Studio\Projects\Artwork\");

                // Hovering a tab opens that tab after delay, and Cancel restores the original tab.
                vm.SpringLoadedDrag.HoverTab(secondTab);
                secondTab.IsSpringLoading.Must().BeTrue();
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                vm.SelectedTab.Must().Be(secondTab);
                secondTab.IsSpringLoading.Must().BeFalse();

                // Hovering a favourite opens the favourite in the active pane.
                var fav = vm.SidebarItems.First(item => item.IsNavigable && item.Title == "Projects");
                vm.SpringLoadedDrag.HoverFavourite(fav);
                fav.IsSpringLoading.Must().BeTrue();
                scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
                await secondTab.LeftPane.RefreshAsync();
                secondTab.LeftPane.CurrentPath.Must().Be(@"C:\Studio\Projects\");

                vm.SpringLoadedDrag.Cancel().Must().BeTrue();
                vm.SelectedTab.Must().Be(firstTab);
                await firstTab.LeftPane.RefreshAsync();
                firstTab.LeftPane.CurrentPath.Must().Be(@"C:\Studio\Projects\Artwork\");
                return true;
            }
            finally
            {
                root.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void IsEligibleDestination_shouldRejectSelfAndDescendant()
    {
        SpringLoadedDragCoordinator.IsEligibleDestination(@"C:\Studio\Projects\Artwork", [@"C:\Studio\Projects\Artwork"])
            .Must().BeFalse();
        SpringLoadedDragCoordinator.IsEligibleDestination(@"C:\Studio\Projects\Artwork\Finals", [@"C:\Studio\Projects\Artwork"])
            .Must().BeFalse();
        SpringLoadedDragCoordinator.IsEligibleDestination(@"C:\Studio\Projects\Artwork2", [@"C:\Studio\Projects\Artwork"])
            .Must().BeTrue();
    }

    [Fact]
    public void ExternalFileDragService_contract_shouldReturnResultFromAdapter()
    {
        IExternalFileDragService fake = new FakeExternalDragService(CoreDragDropEffects.Copy);

        var effect = fake.DoDragDrop([@"C:\Studio\Projects\Brief.txt"], CoreDragDropEffects.Copy | CoreDragDropEffects.Move);

        effect.Must().Be(CoreDragDropEffects.Copy);
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Light, 840)]
    public void Capture_shouldRenderSpringLoadedArmedAndNavigatedStates(ThemeMode theme, int width)
    {
        var scheduler = new ManualDelayScheduler();
        var fs = new NestedFolderFileSystem();

        var path = HeadlessScreenshot.Capture($"SpringLoadedNavigated-{theme}-{width}", new PixelSize(width, 640), theme, services =>
        {
            services.AddSingleton<IDelayScheduler>(scheduler);
            services.AddSingleton<IFileSystemProvider>(fs);
            services.AddSingleton<IQuickAccessProvider>(fs);
            services.AddSingleton<IVolumeProvider>(fs);
        }, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(@"C:\Studio\Projects");
            await pane.RefreshAsync();
            var brief = pane.Entries.Single(e => e.Name == "Brief.txt");
            var artwork = pane.Entries.Single(e => e.Name == "Artwork");
            pane.SelectEntry(brief, KeyModifiers.None);

            // Baseline "before" state: plain drop highlight without spring-loading feedback
            artwork.IsDropTarget = true;
            window.UpdateLayout();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SpringLoadedBefore-{theme}-{width}"));

            // Armed state: folder hovered during drag with "Opening…" badge + banner
            vm.SpringLoadedDrag.HoverFolder(pane, artwork, [brief.FullPath]);
            window.UpdateLayout();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SpringLoadedArmed-{theme}-{width}"));

            // Advance scheduler: opens Artwork and shows navigated banner with Return button
            artwork.IsDropTarget = false;
            scheduler.Advance(SpringLoadedNavigationController.DefaultHoverDelay);
            await pane.RefreshAsync();
            window.UpdateLayout();

            var restoreButton = window.FindControl<Button>("RestorePreDragButton")!;
            restoreButton.IsEffectivelyVisible.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SpringLoadedOpened-{theme}-{width}"));

            // Keyboard Escape restores original path and selection
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await pane.RefreshAsync();
            pane.CurrentPath.Must().Be(@"C:\Studio\Projects\");
            pane.SelectedEntries.Single().Name.Must().Be("Brief.txt");
            vm.SpringLoadedDrag.IsActive.Must().BeFalse();
        });

        output.WriteLine(path);
    }

    private sealed class FakeExternalDragService(CoreDragDropEffects result) : IExternalFileDragService
    {
        public CoreDragDropEffects DoDragDrop(IReadOnlyList<string> physicalPaths, CoreDragDropEffects allowedEffects)
            => physicalPaths.Count == 0 ? CoreDragDropEffects.None : result & allowedEffects;
    }

    private sealed class RecordingFileOperationService : IFileOperationService
    {
        public List<(string Kind, IReadOnlyList<string> Sources, string Destination)> Operations { get; } = [];

        public ValueTask<FileOperationResult> CopyAsync(
            IReadOnlyList<string> sources,
            string destination,
            IProgress<FileOperationProgress>? progress = null,
            IFileConflictResolver? conflicts = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
        {
            Operations.Add(("Copy", sources.ToArray(), destination));
            return ValueTask.FromResult(new FileOperationResult(sources.Count, 0, 0, []));
        }

        public ValueTask<FileOperationResult> MoveAsync(
            IReadOnlyList<string> sources,
            string destination,
            IProgress<FileOperationProgress>? progress = null,
            IFileConflictResolver? conflicts = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
        {
            Operations.Add(("Move", sources.ToArray(), destination));
            return ValueTask.FromResult(new FileOperationResult(sources.Count, 0, 0, []));
        }

        public ValueTask<FileOperationResult> DeleteAsync(
            IReadOnlyList<string> paths,
            bool permanently,
            IProgress<FileOperationProgress>? progress = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
            => ValueTask.FromResult(new FileOperationResult(paths.Count, 0, 0, []));

        public ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default)
            => ValueTask.FromResult(new FileOperationResult(1, 0, 0, []));

        public ValueTask<string> CreateFileAsync(string parentPath, ClipboardContent content, Func<string, Task<bool?>> chooseFormat, CancellationToken ct = default)
            => ValueTask.FromResult(Path.Combine(parentPath, "New.txt"));

        public ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => ValueTask.FromResult(Path.Combine(parentPath, name));

        public ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => ValueTask.FromResult<string?>(Path.Combine(parentPath, name));

        public ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default)
            => ValueTask.FromResult(true);

        public ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default)
            => ValueTask.FromResult(true);
    }

    private sealed class ManualDelayScheduler : IDelayScheduler
    {
        private readonly List<ScheduledEntry> _entries = [];
        private TimeSpan _now;

        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            var entry = new ScheduledEntry(_now + delay, callback);
            _entries.Add(entry);
            return entry;
        }

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            while (true)
            {
                var next = _entries
                    .Where(e => !e.Cancelled && !e.Fired && e.Due <= _now)
                    .OrderBy(e => e.Due)
                    .FirstOrDefault();
                if (next is null)
                    break;

                next.Fired = true;
                next.Callback();
            }
        }

        private sealed class ScheduledEntry(TimeSpan due, Action callback) : IDisposable
        {
            public TimeSpan Due { get; } = due;
            public Action Callback { get; } = callback;
            public bool Cancelled { get; private set; }
            public bool Fired { get; set; }
            public void Dispose() => Cancelled = true;
        }
    }

    private sealed class NestedFolderFileSystem : IFileSystemProvider, IQuickAccessProvider, IVolumeProvider
    {
        private static readonly DateTime Stamp = new(2026, 12, 16, 11, 0, 0, DateTimeKind.Utc);

        private static readonly Dictionary<string, IReadOnlyList<FileSystemEntry>> Folders = new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Studio\Projects"] =
            [
                Dir(@"C:\Studio\Projects\Artwork", "Artwork"),
                File(@"C:\Studio\Projects\Brief.txt", "Brief.txt", ".txt", 2048),
                File(@"C:\Studio\Projects\Schedule.csv", "Schedule.csv", ".csv", 4096),
            ],
            [@"C:\Studio\Projects\Artwork"] =
            [
                Dir(@"C:\Studio\Projects\Artwork\Finals", "Finals"),
                File(@"C:\Studio\Projects\Artwork\Mockup.png", "Mockup.png", ".png", 18_432),
            ],
            [@"C:\Studio\Projects\Artwork\Finals"] =
            [
                File(@"C:\Studio\Projects\Artwork\Finals\Hero.png", "Hero.png", ".png", 32_768),
            ],
            [@"C:\Studio\Archive"] =
            [
                File(@"C:\Studio\Archive\Notes.md", "Notes.md", ".md", 1536),
            ],
        };

        public string GetPath(KnownFolderKind folder) => folder == KnownFolderKind.Home ? PaneConstants.HomeRoute : @"C:\Studio\Projects";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, @"C:\Studio\Projects", "Projects")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var entries = Folders.TryGetValue(Trim(path), out var found) ? found : [];
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => Folders.ContainsKey(Trim(path));
        public bool FileExists(string path) => false;

        private static string Trim(string path) => path.TrimEnd('\\');
        private static FileSystemEntry Dir(string path, string name)
            => new(path, name, true, 0, Stamp, string.Empty);
        private static FileSystemEntry File(string path, string name, string ext, long size)
            => new(path, name, false, size, Stamp, ext);
    }
}
