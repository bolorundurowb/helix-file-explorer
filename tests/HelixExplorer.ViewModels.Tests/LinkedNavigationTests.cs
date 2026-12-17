using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class LinkedNavigationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void LinkedNavigation_shouldSyncMatchingFoldersPauseOnMissingPeerAndPreserveViewModes(ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"LinkedNav-Paused-{theme}-1200-after", new PixelSize(1200, 680), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, TreeLocations>();
            services.AddSingleton<IVolumeProvider, TreeLocations>();
            services.AddSingleton<IFileSystemProvider, TreeLocations>();
        }, async (window, vm) =>
        {
            var tab = vm.SelectedTab!;
            tab.LeftPane.NavigateTo(@"C:\Studio\LeftRoot");
            window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
            tab.IsDualPane.Must().BeTrue();
            tab.RightPane!.NavigateTo(@"C:\Studio\RightRoot");
            await tab.LeftPane.RefreshAsync();
            await tab.RightPane.RefreshAsync();

            // Set independent view modes before linking
            tab.LeftPane.SetViewModeCommand.Execute(LayoutMode.Details);
            tab.RightPane.SetViewModeCommand.Execute(LayoutMode.List);
            window.UpdateLayout();

            output.WriteLine($"BEFORE: {HeadlessScreenshot.SaveFrame(window, $"LinkedNav-{theme}-1200-before")}");

            // Explicitly link navigation from the two roots
            tab.ToggleLinkedNavigationCommand.Execute(null);
            tab.IsLinkedNavigation.Must().BeTrue();
            window.UpdateLayout();
            output.WriteLine($"LINKED: {HeadlessScreenshot.SaveFrame(window, $"LinkedNav-Active-{theme}-1200-after")}");

            var leftNavCount = 0;
            var rightNavCount = 0;
            tab.LeftPane.Navigated += (_, _) => leftNavCount++;
            tab.RightPane.Navigated += (_, _) => rightNavCount++;

            // Navigate into matching child folder -> exactly one navigation per pane
            tab.LeftPane.NavigateTo(@"C:\Studio\LeftRoot\Shared");
            await tab.LeftPane.RefreshAsync();
            await tab.RightPane.RefreshAsync();

            leftNavCount.Must().Be(1);
            rightNavCount.Must().Be(1);
            PathUtilities.PathsEqual(tab.RightPane.CurrentPath, @"C:\Studio\RightRoot\Shared").Must().BeTrue();
            tab.LeftPane.ViewMode.Must().Be(LayoutMode.Details);
            tab.RightPane.ViewMode.Must().Be(LayoutMode.List);

            // Go back -> both return to roots with one navigation per pane
            leftNavCount = 0;
            rightNavCount = 0;
            tab.LeftPane.GoBackCommand.Execute(null);
            await tab.LeftPane.RefreshAsync();
            await tab.RightPane.RefreshAsync();

            leftNavCount.Must().Be(1);
            rightNavCount.Must().Be(1);
            PathUtilities.PathsEqual(tab.LeftPane.CurrentPath, @"C:\Studio\LeftRoot").Must().BeTrue();
            PathUtilities.PathsEqual(tab.RightPane.CurrentPath, @"C:\Studio\RightRoot").Must().BeTrue();

            // Enter a folder missing on the right -> pauses linking without moving right pane
            rightNavCount = 0;
            tab.LeftPane.NavigateTo(@"C:\Studio\LeftRoot\LeftOnly");
            await tab.LeftPane.RefreshAsync();
            window.UpdateLayout();

            tab.IsLinkedNavigationPaused.Must().BeTrue();
            rightNavCount.Must().Be(0);
            PathUtilities.PathsEqual(tab.RightPane.CurrentPath, @"C:\Studio\RightRoot").Must().BeTrue();
            output.WriteLine($"PAUSED: {HeadlessScreenshot.SaveFrame(window, $"LinkedNav-Paused-{theme}-1200-after")}");

            // Recover to roots, then unlink
            tab.ReturnToLinkedRootsCommand.Execute(null);
            tab.IsLinkedNavigation.Must().BeTrue();
            PathUtilities.PathsEqual(tab.LeftPane.CurrentPath, @"C:\Studio\LeftRoot").Must().BeTrue();

            tab.UnlinkNavigationCommand.Execute(null);
            tab.HasLinkedNavigation.Must().BeFalse();
        });

        output.WriteLine(path);
    }

    private sealed class TreeLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        private static readonly HashSet<string> ExistingFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Studio\LeftRoot",
            @"C:\Studio\LeftRoot\Shared",
            @"C:\Studio\LeftRoot\LeftOnly",
            @"C:\Studio\RightRoot",
            @"C:\Studio\RightRoot\Shared",
        };

        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public bool DirectoryExists(string path)
            => ExistingFolders.Contains(Path.TrimEndingDirectorySeparator(path));

        public bool FileExists(string path) => false;

        public string ResolvePath(string path) => path;

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var normalized = Path.TrimEndingDirectorySeparator(path);
            var modified = new DateTime(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);
            FileSystemEntry[] entries = normalized.ToLowerInvariant() switch
            {
                @"c:\studio\leftroot" => [
                    new(Path.Combine(normalized, "Shared"), "Shared", true, 0, modified, ""),
                    new(Path.Combine(normalized, "LeftOnly"), "LeftOnly", true, 0, modified, ""),
                    new(Path.Combine(normalized, "Readme.md"), "Readme.md", false, 1_024, modified, ".md"),
                ],
                @"c:\studio\rightroot" => [
                    new(Path.Combine(normalized, "Shared"), "Shared", true, 0, modified, ""),
                    new(Path.Combine(normalized, "Readme.md"), "Readme.md", false, 1_024, modified, ".md"),
                ],
                _ => [
                    new(Path.Combine(normalized, "Item.txt"), "Item.txt", false, 512, modified, ".txt"),
                ],
            };
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }
    }
}
