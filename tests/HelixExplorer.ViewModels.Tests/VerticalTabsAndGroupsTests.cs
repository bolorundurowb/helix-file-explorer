using Avalonia;
using Avalonia.Controls;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class VerticalTabsAndGroupsTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void VerticalTabs_shouldGroupSearchReorderReopenAndPreserveActivePaneAcrossLayouts(ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"VerticalTabs-{theme}-1200-after", new PixelSize(1200, 720), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, TabLocations>();
            services.AddSingleton<IVolumeProvider, TabLocations>();
            services.AddSingleton<IFileSystemProvider, TabLocations>();
        }, async (window, vm) =>
        {
            var pinnedTab = vm.SelectedTab!;
            pinnedTab.LeftPane.NavigateTo(@"C:\Projects\Pinned");
            await pinnedTab.LeftPane.RefreshAsync();
            pinnedTab.IsPinned = true;

            vm.NewTabCommand.Execute(null);
            var alphaSrcTab = vm.SelectedTab!;
            alphaSrcTab.Label = "src";
            alphaSrcTab.LeftPane.NavigateTo(@"C:\Projects\Alpha\src");
            await alphaSrcTab.LeftPane.RefreshAsync();

            vm.NewTabCommand.Execute(null);
            var betaSrcTab = vm.SelectedTab!;
            betaSrcTab.Label = "src";
            betaSrcTab.LeftPane.NavigateTo(@"C:\Projects\Beta\src");
            await betaSrcTab.LeftPane.RefreshAsync();

            vm.NewTabCommand.Execute(null);
            var docsTab = vm.SelectedTab!;
            docsTab.LeftPane.NavigateTo(@"C:\Projects\Docs");
            await docsTab.LeftPane.RefreshAsync();
            window.UpdateLayout();

            vm.IsHorizontalTabs.Must().BeTrue();
            output.WriteLine($"BEFORE: {HeadlessScreenshot.SaveFrame(window, $"VerticalTabs-{theme}-1200-before")}");

            // Group duplicate-named tabs into separate groups, collapse Alpha, and switch to vertical tabs.
            var alphaGroup = vm.CreateTabGroup("Alpha", alphaSrcTab);
            var betaGroup = vm.CreateTabGroup("Beta", betaSrcTab);
            vm.ToggleTabGroupCollapsedCommand.Execute(alphaGroup);
            alphaGroup.IsCollapsed.Must().BeTrue();

            vm.ToggleTabOrientationCommand.Execute(null);
            vm.IsVerticalTabs.Must().BeTrue();
            pinnedTab.IsPinned.Must().BeTrue();
            ReferenceEquals(vm.SelectedTab, docsTab).Must().BeTrue();
            window.UpdateLayout();

            output.WriteLine($"AFTER: {HeadlessScreenshot.SaveFrame(window, $"VerticalTabs-{theme}-1200-after")}");

            // Search for the duplicate-named tab in the collapsed Alpha group by path, activate it,
            // reorder it, and switch layouts while checking the exact same pane remains active.
            vm.TabSearchQuery = "Alpha src";
            vm.FilteredSearchTabs.Count.Must().Be(1);
            ReferenceEquals(vm.FilteredSearchTabs[0], alphaSrcTab).Must().BeTrue();

            var expectedActivePane = alphaSrcTab.ActivePane;
            vm.ActivateTabCommand.Execute(vm.FilteredSearchTabs[0]);
            ReferenceEquals(vm.SelectedTab, alphaSrcTab).Must().BeTrue();
            ReferenceEquals(vm.ActivePane, expectedActivePane).Must().BeTrue();
            alphaGroup.IsCollapsed.Must().BeFalse();

            var beforeMoveIndex = vm.Tabs.IndexOf(alphaSrcTab);
            vm.MoveSelectedTabLaterCommand.Execute(null);
            vm.Tabs.IndexOf(alphaSrcTab).Must().Be(beforeMoveIndex + 1);
            ReferenceEquals(vm.SelectedTab, alphaSrcTab).Must().BeTrue();
            ReferenceEquals(vm.ActivePane, expectedActivePane).Must().BeTrue();

            // Keyboard traversal in vertical orientation.
            vm.SelectNextTabCommand.Execute(null);
            ReferenceEquals(vm.SelectedTab, alphaSrcTab).Must().BeFalse();
            vm.SelectPreviousTabCommand.Execute(null);
            ReferenceEquals(vm.SelectedTab, alphaSrcTab).Must().BeTrue();

            // Switch back to horizontal and verify same tab and pane instance stay active.
            vm.ToggleTabOrientationCommand.Execute(null);
            vm.IsHorizontalTabs.Must().BeTrue();
            ReferenceEquals(vm.SelectedTab, alphaSrcTab).Must().BeTrue();
            ReferenceEquals(vm.ActivePane, expectedActivePane).Must().BeTrue();

            // Close and reopen a tab while preserving group identity.
            vm.CloseTabCommand.Execute(betaSrcTab);
            vm.Tabs.Contains(betaSrcTab).Must().BeFalse();
            vm.ReopenClosedTabCommand.Execute(null);
            vm.SelectedTab!.GroupId.Must().Be(betaGroup.Id);

            // Switch to vertical + compact sidebar rail and verify the current tab is still exposed.
            vm.ToggleTabOrientationCommand.Execute(null);
            vm.IsSidebarRail = true;
            vm.ShowVerticalTabsRail.Must().BeTrue();
            window.UpdateLayout();

            var railList = window.FindControl<ListBox>("VerticalTabsRailList");
            (railList is not null).Must().BeTrue();
            ReferenceEquals(railList!.SelectedItem, vm.SelectedTab).Must().BeTrue();

            if (theme == ThemeMode.Light)
            {
                output.WriteLine($"COMPACT_RAIL: {HeadlessScreenshot.SaveFrame(window, "VerticalTabs-Light-CompactRail-after")}");
            }

            // Workspace persistence round-trip preserves tab group identity and collapse state.
            vm.IsSidebarRail = false;
            vm.ToggleTabGroupCollapsedCommand.Execute(betaGroup);
            var workspace = new SavedWorkspace(
                Guid.NewGuid(),
                "Grouped Layout",
                new SessionDocument
                {
                    TabGroups = vm.TabGroups.Select(g => g.CreateSnapshot()).ToList(),
                    Tabs = vm.Tabs.Where(t => t.IsBrowserTab).Select(t => t.CreateSnapshot()).ToList(),
                    ActiveTabIndex = 0
                },
                vm.SidebarWidth,
                vm.IsSidebarCollapsed,
                vm.IsSidebarRail);

            vm.UngroupTabGroupCommand.Execute(alphaGroup);
            vm.TabGroups.Count.Must().Be(1);

            vm.RestoreWorkspace(workspace);
            vm.TabGroups.Count.Must().Be(2);
            vm.TabGroups.Any(g => g.Name == "Alpha").Must().BeTrue();
            vm.TabGroups.Single(g => g.Name == "Beta").IsCollapsed.Must().BeTrue();
        });

        output.WriteLine(path);
    }

    private sealed class TabLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Projects\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Projects", "Projects (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
        public string ResolvePath(string path) => path;

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            var modified = new DateTime(2026, 12, 16, 11, 0, 0, DateTimeKind.Utc);
            var fileName = directoryPath.Contains("Docs", StringComparison.OrdinalIgnoreCase)
                ? "Guide.md"
                : directoryPath.Contains("Pinned", StringComparison.OrdinalIgnoreCase)
                    ? "Notes.txt"
                    : "Program.cs";

            FileSystemEntry[] entries =
            [
                new(Path.Combine(directoryPath, fileName), fileName, false, 2048, modified, Path.GetExtension(fileName))
            ];

            return ValueTask.FromResult(new DirectoryListing(directoryPath, entries));
        }
    }
}
