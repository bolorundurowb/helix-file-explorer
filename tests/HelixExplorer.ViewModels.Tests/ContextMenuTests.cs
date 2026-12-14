using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ContextMenuTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1040, ThemeMode.Light)]
    [InlineData(800, ThemeMode.Dark)]
    public void EntryContextMenu_shouldExposeApplicableActionsAndCounts_whenSelectionChanges(int width, ThemeMode theme)
    {
        var shellMenu = new FakeShellContextMenuService();
        var locations = new SampleContextLocations();

        var multiPath = HeadlessScreenshot.Capture($"ContextMenuMulti-{width}", new PixelSize(width, 640), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider>(locations);
            services.AddSingleton<IVolumeProvider>(locations);
            services.AddSingleton<IFileSystemProvider>(locations);
            services.AddSingleton<IShellContextMenuService>(shellMenu);
        }, async (window, vm) =>
        {
            var pane = vm.ActivePane!;
            pane.NavigateTo(@"C:\Studio\Projects");
            await pane.RefreshAsync();
            window.UpdateLayout();

            var paneView = window.GetVisualDescendants().OfType<PaneView>()
                .Single(p => p.IsEffectivelyVisible && p.DataContext == pane);
            var grid = paneView.FindControl<DataGrid>("DetailsGrid")!;
            var menu = (ContextMenu)paneView.FindResource("EntryContextMenu")!;

            // Single file selection: primary actions + gestures visible, inapplicable actions hidden.
            var brief = pane.Entries.Single(e => e.Name == "Brief.txt");
            pane.UpdateSelection([brief]);
            menu.Open(grid);
            await Task.Yield();
            window.UpdateLayout();

            var singleItems = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToArray();
            singleItems.Any(i => Equals(i.Header, "Open") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Cut") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Copy") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Rename") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Delete") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Properties") && i.InputGesture is not null).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Show more options")).Must().BeTrue();
            singleItems.Any(i => Equals(i.Header, "Restore")).Must().BeFalse();
            singleItems.Any(i => Equals(i.Header, "Extract here")).Must().BeFalse();
            singleItems.Any(i => Equals(i.Header, "Folder colour")).Must().BeFalse();

            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"ContextMenuSingle-{width}"));

            // Dismissing the menu restores focus to the active listing.
            menu.Close();
            await Task.Yield();
            grid.IsKeyboardFocusWithin.Must().BeTrue();

            var artwork = pane.Entries.Single(e => e.Name == "Artwork");
            pane.UpdateSelection([artwork, brief]);
            menu.Open(grid);
            await Task.Yield();
            window.UpdateLayout();

            var multiItems = menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToArray();
            multiItems.Count(i => Equals(i.Header, "2 selected")).Must().Be(1);
            multiItems.Any(i => Equals(i.Header, "Sort by")).Must().BeFalse();
            multiItems.Any(i => Equals(i.Header, "Cut")).Must().BeTrue();
            multiItems.Any(i => Equals(i.Header, "Copy")).Must().BeTrue();
            multiItems.Any(i => Equals(i.Header, "Delete")).Must().BeTrue();
            multiItems.Any(i => Equals(i.Header, "Compress to ZIP")).Must().BeTrue();
            multiItems.Any(i => Equals(i.Header, "Rename")).Must().BeFalse();

            // Verify native Windows menu hand-off through IShellContextMenuService.
            await pane.ShowMoreOptionsCommand.ExecuteAsync(null);
            shellMenu.MoreOptionsCalls.Count.Must().Be(1);
            shellMenu.MoreOptionsCalls[0].Paths.Count.Must().Be(2);
        });

        output.WriteLine(multiPath);
    }

    private sealed class FakeShellContextMenuService : IShellContextMenuService
    {
        public List<(string FolderPath, IReadOnlyList<string> Paths)> MoreOptionsCalls { get; } = [];
        public List<string> PropertiesCalls { get; } = [];

        public ValueTask ShowMoreOptionsAsync(
            string folderPath,
            IReadOnlyList<string> paths,
            nint ownerHwnd,
            int screenX,
            int screenY,
            CancellationToken cancellationToken = default)
        {
            MoreOptionsCalls.Add((folderPath, paths.ToArray()));
            return ValueTask.CompletedTask;
        }

        public ValueTask ShowPropertiesAsync(string path, nint ownerHwnd, CancellationToken cancellationToken = default)
        {
            PropertiesCalls.Add(path);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SampleContextLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        private static readonly DateTime Stamp = new(2026, 1, 12, 11, 30, 0, DateTimeKind.Utc);

        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() =>
        [
            (KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
            (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads")
        ];

        public IReadOnlyList<VolumeInfo> GetVolumes() =>
        [
            new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)
        ];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DirectoryListing(path,
            [
                new FileSystemEntry(Path.Combine(path, "Artwork"), "Artwork", true, 0, Stamp, string.Empty),
                new FileSystemEntry(Path.Combine(path, "Brief.txt"), "Brief.txt", false, 2048, Stamp, ".txt")
            ]));

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }
}
