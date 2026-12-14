using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SidebarSectionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1040, ThemeMode.Light)]
    [InlineData(800, ThemeMode.Dark)]
    public void Sidebar_shouldReorderCollapseHideToggleRailNavigateAndRestoreDefaults(int width, ThemeMode theme)
    {
        var locations = new SampleSidebarLocations();

        var railPath = HeadlessScreenshot.Capture($"SidebarRail-{width}", new PixelSize(width, 600), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider>(locations);
            services.AddSingleton<IVolumeProvider>(locations);
            services.AddSingleton<IFileSystemProvider>(locations);
        }, async (window, vm) =>
        {
            var home = (HomePageViewModel)window.GetVisualDescendants().OfType<Views.HomePageView>().Single().DataContext!;
            await home.DriveRefresh;
            window.UpdateLayout();

            var originalWidth = vm.SidebarWidth;

            // Reorder via keyboard command (Move Drives up above Pinned) and drag helper (Move Network to top).
            vm.MoveSidebarSectionUpCommand.Execute(SidebarSectionIds.Drives);
            SectionOrder(vm).Must().Be("drives,pinned,network");

            vm.ReorderSidebarSection(SidebarSectionIds.Network, SidebarSectionIds.Drives);
            SectionOrder(vm).Must().Be("network,drives,pinned");

            // Collapse Pinned section — its header remains but its child items are hidden.
            vm.ToggleSidebarSectionCollapsedCommand.Execute(SidebarSectionIds.Pinned);
            vm.SidebarItems.Any(i => i.Kind == SidebarItemKind.Pinned).Must().BeFalse();
            vm.SidebarItems.Any(i => i.SectionId == SidebarSectionIds.Pinned).Must().BeTrue();

            // Capture expanded layout with reordered & collapsed sections.
            window.UpdateLayout();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"SidebarExpanded-{width}"));

            // Hide all sections — Restore button remains visible and keyboard-focusable.
            vm.HideSidebarSectionCommand.Execute(SidebarSectionIds.Pinned);
            vm.HideSidebarSectionCommand.Execute(SidebarSectionIds.Drives);
            vm.HideSidebarSectionCommand.Execute(SidebarSectionIds.Network);
            window.UpdateLayout();

            vm.HasHiddenSidebarSections.Must().BeTrue();
            var restoreButton = window.FindControl<Button>("RestoreSidebarSectionsButton")!;
            restoreButton.IsEffectivelyVisible.Must().BeTrue();
            restoreButton.Focus(NavigationMethod.Tab).Must().BeTrue();

            // Restore defaults.
            vm.ResetSidebarSectionsCommand.Execute(null);
            vm.HasHiddenSidebarSections.Must().BeFalse();
            SectionOrder(vm).Must().Be("pinned,drives,network");

            // Toggle icon-only rail, verify expanded width is preserved, and navigate to a drive.
            vm.ToggleSidebarRailCommand.Execute(null);
            window.UpdateLayout();

            vm.IsSidebarRail.Must().BeTrue();
            vm.SidebarColumnWidth.Value.Must().Be(SidebarColumnLayout.RailWidth);
            vm.SidebarWidth.Must().Be(originalWidth);
            vm.SidebarItems.All(i => !i.IsSectionHeader && !i.ShowsLabel && !string.IsNullOrEmpty(i.EffectiveToolTip)).Must().BeTrue();

            var drive = vm.SidebarItems.First(i => i.Kind == SidebarItemKind.Drive);
            vm.ActivePane!.NavigateTo(drive.Path!);
            await vm.ActivePane.RefreshAsync();
            vm.ActivePane.CurrentPath.Must().Be(@"C:\");
            window.UpdateLayout();
        });

        output.WriteLine(railPath);
    }

    private static string SectionOrder(MainWindowViewModel vm)
        => string.Join(",", vm.SidebarItems.Where(i => i.IsSectionHeader && i.SectionId is not null).Select(i => i.SectionId!));

    private sealed class SampleSidebarLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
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
                new FileSystemEntry(Path.Combine(path, "Brief.txt"), "Brief.txt", false, 2048, Stamp, ".txt")
            ]));

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }
}
