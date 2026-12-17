using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PreviewPaneTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void PreviewPane_shouldSwitchAcrossPanesPersistPreferencesAndClearWhenHidden(ThemeMode theme)
    {
        var imageBytes = CreateSamplePng(160, 100);
        var textBytes = Encoding.UTF8.GetBytes("# Release Notes\n\nPreview pane displays text and image metadata.");
        var previewSource = new SyntheticPreviewSource(imageBytes, textBytes);

        var path = HeadlessScreenshot.Capture($"PreviewPane-{theme}-1200-after", new PixelSize(1200, 680), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, PreviewSampleLocations>();
            services.AddSingleton<IVolumeProvider, PreviewSampleLocations>();
            services.AddSingleton<IFileSystemProvider, PreviewSampleLocations>();
            services.AddSingleton<IFilePreviewSource>(previewSource);
        }, async (window, vm) =>
        {
            var tab = vm.SelectedTab!;
            tab.LeftPane.NavigateTo(@"C:\Studio\Projects");
            window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
            tab.IsDualPane.Must().BeTrue();
            tab.RightPane!.NavigateTo(@"C:\Studio\Archive");
            await tab.LeftPane.RefreshAsync();
            await tab.RightPane.RefreshAsync();

            var poster = tab.LeftPane.Entries.Single(e => e.Name == "Poster.png");
            var brief = tab.LeftPane.Entries.Single(e => e.Name == "Brief.txt");
            var notes = tab.RightPane.Entries.Single(e => e.Name == "Notes.md");

            tab.SetActivePane(tab.LeftPane);
            tab.LeftPane.UpdateSelection([poster]);
            tab.RightPane.UpdateSelection([notes]);
            window.UpdateLayout();

            output.WriteLine($"BEFORE: {HeadlessScreenshot.SaveFrame(window, $"PreviewPane-{theme}-1200-before")}");

            // Toggle preview pane on with Alt+P
            window.KeyPress(Key.P, RawInputModifiers.Alt, PhysicalKey.P, null);
            vm.PreviewPane.IsOpen.Must().BeTrue();
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            vm.PreviewPane.IsSingleState.Must().BeTrue();
            vm.PreviewPane.Heading.Must().Be("Poster.png");
            vm.PreviewPane.HasImage.Must().BeTrue();
            vm.PreviewPane.HasImageMetadata.Must().BeTrue();
            vm.PreviewPane.ImageDimensions.Must().Be("160 × 100 px");
            vm.PreviewPane.ImageFormat.Must().Be("PNG");
            vm.PreviewPane.ItemLocation.Must().Be(@"C:\Studio\Projects");

            // Capture main after screenshot (Right placement, image + metadata)
            output.WriteLine($"AFTER_RIGHT: {HeadlessScreenshot.SaveFrame(window, $"PreviewPane-{theme}-1200-after")}");

            // Switch active pane -> preview updates to Right pane's selected item
            tab.SetActivePane(tab.RightPane);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            vm.PreviewPane.Heading.Must().Be("Notes.md");
            vm.PreviewPane.HasText.Must().BeTrue();
            vm.PreviewPane.HasImage.Must().BeFalse();
            vm.PreviewPane.PreviewText!.Contains("Release Notes").Must().BeTrue();

            // Switch to Bottom placement and verify layout
            vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Bottom);
            window.UpdateLayout();
            vm.PreviewPane.IsBottomPlacement.Must().BeTrue();
            output.WriteLine($"AFTER_BOTTOM: {HeadlessScreenshot.SaveFrame(window, $"PreviewPaneBottom-{theme}-1200-after")}");

            // Multiple selection summary
            tab.SetActivePane(tab.LeftPane);
            tab.LeftPane.UpdateSelection([poster, brief]);
            window.UpdateLayout();
            vm.PreviewPane.IsMultipleState.Must().BeTrue();
            vm.PreviewPane.Heading.Must().Be("2 items selected");
            vm.PreviewPane.HasImage.Must().BeFalse();
            vm.PreviewPane.HasText.Must().BeFalse();

            // Empty selection summary
            tab.LeftPane.UpdateSelection([]);
            window.UpdateLayout();
            vm.PreviewPane.IsEmptyState.Must().BeTrue();
            vm.PreviewPane.Heading.Must().Be("Projects");

            // Back to Right placement, select image, focus divider and resize with keyboard
            vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Right);
            tab.LeftPane.UpdateSelection([poster]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            var splitter = window.FindControl<GridSplitter>("PreviewSplitter")!;
            splitter.IsVisible.Must().BeTrue();
            splitter.Focus(NavigationMethod.Tab).Must().BeTrue();
            splitter.IsKeyboardFocusWithin.Must().BeTrue();

            var widthBefore = vm.PreviewPane.PaneWidth;
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            window.UpdateLayout();
            vm.PreviewPane.PaneWidth.Must().BeGreaterThan(widthBefore);

            // Hide inspector -> stale content is cleared immediately
            vm.TogglePreviewPaneCommand.Execute(null);
            vm.PreviewPane.IsOpen.Must().BeFalse();
            vm.PreviewPane.PreviewImage.Must().BeNull();
            vm.PreviewPane.PreviewText.Must().BeNull();
            vm.PreviewPane.HasImage.Must().BeFalse();
            vm.PreviewPane.HasText.Must().BeFalse();

            // Reopen inspector -> reloads fresh content and preserves resized width
            var resizedWidth = vm.PreviewPane.PaneWidth;
            vm.TogglePreviewPaneCommand.Execute(null);
            vm.PreviewPane.IsOpen.Must().BeTrue();
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            vm.PreviewPane.Heading.Must().Be("Poster.png");
            vm.PreviewPane.HasImage.Must().BeTrue();
            vm.PreviewPane.PaneWidth.Must().Be(resizedWidth);
        });

        output.WriteLine(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void PreviewPane_shouldRetainFileAccessAndDividerFocus_whenWindowIsCompact(ThemeMode theme)
    {
        var imageBytes = CreateSamplePng(160, 100);
        var textBytes = Encoding.UTF8.GetBytes("Compact width preview content.");
        var previewSource = new SyntheticPreviewSource(imageBytes, textBytes);

        var path = HeadlessScreenshot.Capture($"PreviewPaneCompact-{theme}-820-after", new PixelSize(820, 620), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, PreviewSampleLocations>();
            services.AddSingleton<IVolumeProvider, PreviewSampleLocations>();
            services.AddSingleton<IFileSystemProvider, PreviewSampleLocations>();
            services.AddSingleton<IFilePreviewSource>(previewSource);
        }, async (window, vm) =>
        {
            var tab = vm.SelectedTab!;
            tab.LeftPane.NavigateTo(@"C:\Studio\Projects");
            await tab.LeftPane.RefreshAsync();

            var poster = tab.LeftPane.Entries.Single(e => e.Name == "Poster.png");
            tab.LeftPane.UpdateSelection([poster]);
            vm.PreviewPane.PaneWidth = 480;
            vm.TogglePreviewPaneCommand.Execute(null);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            var browserPanes = window.FindControl<DualPaneView>("BrowserPanes")!;
            browserPanes.Bounds.Width.Must().BeGreaterThanOrEqualTo(300);

            var splitter = window.FindControl<GridSplitter>("PreviewSplitter")!;
            splitter.Focus(NavigationMethod.Tab).Must().BeTrue();
            splitter.IsKeyboardFocusWithin.Must().BeTrue();
            window.UpdateLayout();
        });

        output.WriteLine($"COMPACT: {path}");
    }

    private static byte[] CreateSamplePng(int width, int height)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0x1E, 0x3A, 0x5F));
        using var paint = new SKPaint { Color = new SKColor(0x38, 0xBD, 0xF8), IsAntialias = true };
        canvas.DrawRoundRect(new SKRoundRect(new SKRect(18, 18, width - 18, height - 18), 12), paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class SyntheticPreviewSource(byte[] imageBytes, byte[] textBytes) : IFilePreviewSource
    {
        public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
        {
            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<byte[]?>(imageBytes);
            if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<byte[]?>(textBytes);
            return Task.FromResult<byte[]?>(null);
        }
    }

    private sealed class PreviewSampleLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
                (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public bool DirectoryExists(string path) => true;

        public bool FileExists(string path) => false;

        public string ResolvePath(string path) => path;

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var modified = new DateTime(2026, 12, 16, 14, 30, 0, DateTimeKind.Utc);
            FileSystemEntry[] entries = Path.TrimEndingDirectorySeparator(path).EndsWith("Archive", StringComparison.OrdinalIgnoreCase)
                ? [new FileSystemEntry(Path.Combine(path, "Notes.md"), "Notes.md", false, 2_048, modified, ".md")]
                : [
                    new FileSystemEntry(Path.Combine(path, "Artwork"), "Artwork", true, 0, modified, ""),
                    new FileSystemEntry(Path.Combine(path, "Brief.txt"), "Brief.txt", false, 4_096, modified, ".txt"),
                    new FileSystemEntry(Path.Combine(path, "Poster.png"), "Poster.png", false, 18_432, modified, ".png"),
                ];
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }
    }
}
