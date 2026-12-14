using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class TypographyAndSpacingTests(ITestOutputHelper output)
{
    private const string LongFileName = "Quarterly-Financial-Review-2026-Final-Approved-Copy.xlsx";
    private const string MixedScriptFileName = "プロジェクト-Ελλάδα-العربية-Report.pdf";

    [Theory]
    [InlineData(1040, ThemeMode.Light, 14.0, 32.0, LayoutMode.Details, "DetailsDefault")]
    [InlineData(800, ThemeMode.Dark, 18.0, 40.0, LayoutMode.Details, "DetailsEnlarged")]
    [InlineData(800, ThemeMode.Dark, 18.0, 40.0, LayoutMode.List, "ListEnlarged")]
    public void Listing_shouldKeepExtensionVisible_whenTextSizeChanges(
        int width,
        ThemeMode theme,
        double fontSize,
        double rowHeight,
        LayoutMode viewMode,
        string label)
    {
        var previousFontSize = HeadlessSession.RunOnUiThread(() => Application.Current!.Resources["HelixEntryFontSize"]);
        var previousSidebarSize = HeadlessSession.RunOnUiThread(() => Application.Current!.Resources["HelixSidebarFontSize"]);
        var previousRowHeight = HeadlessSession.RunOnUiThread(() => Application.Current!.Resources["HelixRowHeight"]);

        try
        {
            var path = HeadlessScreenshot.Capture($"Typography-{label}-{width}", new PixelSize(width, 520), theme, services =>
            {
                services.AddSingleton<IQuickAccessProvider, SampleTypographyLocations>();
                services.AddSingleton<IVolumeProvider, SampleTypographyLocations>();
                services.AddSingleton<IFileSystemProvider, SampleTypographyLocations>();
            }, async (window, vm) =>
            {
                Application.Current!.Resources["HelixEntryFontSize"] = fontSize;
                Application.Current!.Resources["HelixSidebarFontSize"] = fontSize;
                Application.Current!.Resources["HelixRowHeight"] = rowHeight;

                var pane = vm.ActivePane!;
                pane.NavigateTo(@"C:\Studio\Typography");
                await pane.RefreshAsync();
                pane.ViewMode = viewMode;
                window.UpdateLayout();

                var paneView = window.GetVisualDescendants().OfType<PaneView>()
                    .Single(p => p.IsEffectivelyVisible && p.DataContext == pane);

                // Verify the long filename's extension is rendered in its own non-trimmed TextBlock.
                var extensionBlock = paneView.GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(tb => tb.IsEffectivelyVisible && tb.Text == ".xlsx");
                extensionBlock.Must().NotBeNull();
                extensionBlock!.Bounds.Width.Must().BeGreaterThan(0);
                extensionBlock.Bounds.Height.Must().BeLessThanOrEqualTo(rowHeight);

                // Verify mixed-script filename renders visibly.
                var mixedStemBlock = paneView.GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(tb => tb.IsEffectivelyVisible && tb.Text is not null && tb.Text.Contains("プロジェクト", StringComparison.Ordinal));
                mixedStemBlock.Must().NotBeNull();
                mixedStemBlock!.Bounds.Height.Must().BeLessThanOrEqualTo(rowHeight);
            });

            output.WriteLine(path);
        }
        finally
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                Application.Current!.Resources["HelixEntryFontSize"] = previousFontSize;
                Application.Current!.Resources["HelixSidebarFontSize"] = previousSidebarSize;
                Application.Current!.Resources["HelixRowHeight"] = previousRowHeight;
            });
        }
    }

    private sealed class SampleTypographyLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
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
                new FileSystemEntry(Path.Combine(path, LongFileName), LongFileName, false, 48_128, Stamp, ".xlsx"),
                new FileSystemEntry(Path.Combine(path, MixedScriptFileName), MixedScriptFileName, false, 124_928, Stamp, ".pdf"),
                new FileSystemEntry(Path.Combine(path, "Brief.txt"), "Brief.txt", false, 2048, Stamp, ".txt")
            ]));

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }
}
