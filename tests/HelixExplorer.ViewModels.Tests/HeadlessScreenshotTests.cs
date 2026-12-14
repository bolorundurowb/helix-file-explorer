using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class HeadlessScreenshotTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, false, 800, 650)]
    [InlineData(false, true, 800, 650)]
    [InlineData(true, false, 1360, 640)]
    [InlineData(true, true, 1360, 640)]
    public void Capture_shouldRenderTheRequestedWindow(bool split, bool dark, int width, int height)
    {
        var theme = dark ? ThemeMode.Dark : ThemeMode.Light;
        var previous = HeadlessSession.RunOnUiThread(() => Application.Current!.RequestedThemeVariant);
        var name = $"{(split ? "Split" : "Home")}-{theme}";

        var path = HeadlessScreenshot.Capture(name, new PixelSize(width, height), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, SampleLocations>();
            services.AddSingleton<IVolumeProvider, SampleLocations>();
            services.AddSingleton<IFileSystemProvider, SampleLocations>();
        }, split ? ShowSplitAsync : ShowHomeAsync);

        output.WriteLine(path);
        using var bitmap = SKBitmap.Decode(path);
        bitmap.Width.Must().Be(width);
        bitmap.Height.Must().Be(height);
        // Reject flat or empty surfaces without making glyph antialiasing part of the contract.
        bitmap.Pixels.Distinct().Take(64).Count().Must().Be(64);
        (bitmap.GetPixel(10, height / 2).Red < 128).Must().Be(dark);
        HeadlessSession.RunOnUiThread(() => Application.Current!.RequestedThemeVariant).Must().Be(previous);
    }

    private static Task ShowHomeAsync(Window window, MainWindowViewModel vm)
    {
        vm.ActivePane!.IsHome.Must().BeTrue();
        window.UpdateLayout();
        var card = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("homeCard"));
        card.Focus(NavigationMethod.Tab).Must().BeTrue();
        card.IsKeyboardFocusWithin.Must().BeTrue();
        return Task.CompletedTask;
    }

    private static async Task ShowSplitAsync(Window window, MainWindowViewModel vm)
    {
        var tab = vm.SelectedTab!;
        tab.LeftPane.NavigateTo(@"C:\Studio\Projects");
        window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
        tab.IsDualPane.Must().BeTrue();
        tab.RightPane!.NavigateTo(@"C:\Studio\Archive");
        await tab.LeftPane.RefreshAsync();
        await tab.RightPane.RefreshAsync();
        tab.LeftPane.Entries.Any(item => item.Name == "Brief.txt").Must().BeTrue();
        tab.RightPane.Entries.Any(item => item.Name == "Notes.md").Must().BeTrue();
    }

    internal sealed class SampleLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
                 (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads"),
                 (KnownFolderKind.Pictures, GetPath(KnownFolderKind.Pictures), "Pictures")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = Path.TrimEndingDirectorySeparator(path).EndsWith("Projects", StringComparison.OrdinalIgnoreCase)
                ? ["Artwork", "Brief.txt", "Schedule.csv"]
                : ["Invoices", "Receipts", "Notes.md"];
            return ValueTask.FromResult(new DirectoryListing(path, names.Select(name =>
                new FileSystemEntry(Path.Combine(path, name), name, !Path.HasExtension(name), 2048,
                    new DateTime(2026, 1, 12, 10, 30, 0, DateTimeKind.Utc), Path.GetExtension(name))).ToArray()));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
    }
}
