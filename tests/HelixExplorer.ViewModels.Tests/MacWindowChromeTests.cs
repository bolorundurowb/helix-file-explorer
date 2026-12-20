#if HELIX_MACOS
using Avalonia;
using Avalonia.Controls;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class MacWindowChromeTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, ThemeMode.Light, 1200)]
    [InlineData(true, ThemeMode.Light, 1200)]
    [InlineData(false, ThemeMode.Dark, 1200)]
    [InlineData(true, ThemeMode.Dark, 1200)]
    [InlineData(false, ThemeMode.Light, 800)]
    [InlineData(true, ThemeMode.Light, 800)]
    [InlineData(false, ThemeMode.Dark, 800)]
    [InlineData(true, ThemeMode.Dark, 800)]
    public void Capture_shouldRenderBothTabLayouts_whenNativeWindowDecorationsAreEnabled(
        bool vertical, ThemeMode mode, int width)
    {
        var size = new PixelSize(width, width == 800 ? 600 : 720);
        var layout = vertical ? "Vertical" : "Horizontal";
        var path = HeadlessScreenshot.Capture(
            $"MacOS-NativeDecorations-{layout}-{mode}-{size.Width}-after", size, mode, services =>
            {
                services.AddSingleton<IQuickAccessProvider, SampleStudio>();
                services.AddSingleton<IVolumeProvider, SampleStudio>();
                services.AddSingleton<IFileSystemProvider, SampleStudio>();
            },
            async (window, vm) =>
            {
                var projects = vm.SelectedTab!;
                projects.LeftPane.NavigateTo("/Users/Studio/Projects");
                await projects.LeftPane.RefreshAsync();

                vm.NewTabCommand.Execute(null);
                var downloads = vm.SelectedTab!;
                downloads.LeftPane.NavigateTo("/Users/Studio/Downloads");
                await downloads.LeftPane.RefreshAsync();

                vm.NewTabCommand.Execute(null);
                var archive = vm.SelectedTab!;
                archive.LeftPane.NavigateTo("/Users/Studio/Archive");
                await archive.LeftPane.RefreshAsync();

                vm.SelectedTab = projects;
                if (vertical)
                    vm.ToggleTabOrientationCommand.Execute(null);

                window.UpdateLayout();

                window.ExtendClientAreaToDecorationsHint.Must().BeFalse();
                window.WindowDecorations.Must().Be(WindowDecorations.Full);
                window.FindControl<Border>("TabStripChrome")!.Padding.Must().Be(new Thickness(4, 0));
                window.FindControl<Grid>("TabStripHost")!.IsEffectivelyVisible.Must().Be(!vertical);
                window.FindControl<Border>("VerticalTabsPanel")!.IsEffectivelyVisible.Must().Be(vertical);
                window.FindControl<Grid>("VerticalTabsTitleBar")!.IsEffectivelyVisible.Must().Be(vertical);
                vm.SelectedTab.Must().Be(projects);
                projects.LeftPane.Entries.Count.Must().Be(5);
            });

        output.WriteLine(path);
        using var image = SKBitmap.Decode(path);
        image.Width.Must().Be(size.Width);
        image.Height.Must().Be(size.Height);
        image.Pixels.Distinct().Take(64).Count().Must().Be(64);
    }

    private sealed class SampleStudio : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) =>
            folder == KnownFolderKind.Home ? "/Users/Studio" : $"/Users/Studio/{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() =>
        [
            (KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
            (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads"),
            (KnownFolderKind.Pictures, GetPath(KnownFolderKind.Pictures), "Pictures")
        ];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new("/", "Macintosh HD", "Macintosh HD", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(
            string path, CancellationToken cancellationToken = default)
        {
            string[] names = ["Artwork", "Reference", "Brief.txt", "Schedule.csv", "Notes.md"];
            var entries = names.Select(name =>
                new FileSystemEntry(Path.Combine(path, name), name, !Path.HasExtension(name), 2048,
                    new DateTime(2026, 12, 7, 10, 30, 0, DateTimeKind.Utc), Path.GetExtension(name))).ToArray();

            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }
}
#endif
