using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class HomePageTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1360, ThemeMode.Light)]
    [InlineData(800, ThemeMode.Dark)]
    public void ClearHistory_shouldRemoveRecentWork_whenHomeHasFilesAndFolders(int width, ThemeMode theme)
    {
        var launcher = new FakeFileLauncher();
        var locations = new SeededHomeLocations();

        var emptyPath = HeadlessScreenshot.Capture($"HomeEmpty-{width}", new PixelSize(width, 640), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider>(locations);
            services.AddSingleton<IVolumeProvider>(locations);
            services.AddSingleton<IFileSystemProvider>(locations);
            services.AddSingleton<IFileLauncher>(launcher);
        }, async (window, vm) =>
        {
            var home = (HomePageViewModel)window.GetVisualDescendants().OfType<Views.HomePageView>().Single().DataContext!;
            await home.DriveRefresh;

            home.SetRecentFiles([@"C:\Studio\Projects\Brief.txt", @"C:\Studio\Missing\Gone.txt"]);
            home.SetRecentFolders([@"C:\Studio\Projects"]);
            window.UpdateLayout();

            // Empty optional section (network) stays hidden; populated sections are visible.
            home.Sections.Single(s => s.Id == "network").IsVisible.Must().BeFalse();
            home.Sections.Single(s => s.Id == "files").IsVisible.Must().BeTrue();
            home.Sections.Single(s => s.Id == "folders").IsVisible.Must().BeTrue();
            home.Sections.Single(s => s.Id == "pins").IsVisible.Must().BeTrue();
            home.Sections.Single(s => s.Id == "drives").IsVisible.Must().BeTrue();

            var drives = home.Sections.Single(s => s.Id == "drives").Items.Cast<HomeDriveItem>().ToArray();
            drives.Single(d => d.IsReady).IsLowSpace.Must().BeTrue();
            drives.Any(d => d.UsageText.StartsWith("Low space", StringComparison.Ordinal)).Must().BeTrue();
            drives.Any(d => !d.IsReady && d.UsageText == "Not ready").Must().BeTrue();

            output.WriteLine(SaveFrame(window, $"HomePopulated-{width}"));

            // Switch to list presentation and reorder a section.
            home.IsList = true;
            var drivesSection = home.Sections.Single(s => s.Id == "drives");
            var originalIndex = home.Sections.IndexOf(drivesSection);
            home.MoveUpCommand.Execute(drivesSection);
            home.Sections.IndexOf(drivesSection).Must().Be(originalIndex - 1);

            // Open a recent file and a missing file without blocking Home.
            var recentFiles = home.Sections.Single(s => s.Id == "files").Items.Cast<HomeRecentItem>().ToArray();
            await home.OpenRecentCommand.ExecuteAsync(recentFiles[0]);
            launcher.OpenedPaths.Must().Contain(@"C:\Studio\Projects\Brief.txt");
            home.OpenError.Must().BeNull();

            await home.OpenRecentCommand.ExecuteAsync(recentFiles[1]);
            home.OpenError.Must().NotBeNull();

            // Clear history and disable remaining sections to verify empty layout.
            home.ClearHistoryCommand.Execute(null);
            home.HasHistory.Must().BeFalse();
            home.Sections.Single(s => s.Id == "files").IsVisible.Must().BeFalse();
            home.Sections.Single(s => s.Id == "folders").IsVisible.Must().BeFalse();

            foreach (var section in home.Sections)
                section.Enabled = false;

            home.IsEmpty.Must().BeTrue();
            window.UpdateLayout();
        });

        output.WriteLine(emptyPath);
    }

    private static string SaveFrame(Window window, string name)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("No frame was rendered.");
        var outputDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "HelixScreenshots"));
        var path = Path.Combine(outputDir.FullName, $"{name}-{Guid.NewGuid():N}.png");
        frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        return path;
    }

    private sealed class FakeFileLauncher : IFileLauncher
    {
        public List<string> OpenedPaths { get; } = [];

        public Task OpenAsync(string path)
        {
            if (path.Contains("Missing", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("The file could not be found.", path);

            OpenedPaths.Add(path);
            return Task.CompletedTask;
        }
    }

    private sealed class SeededHomeLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() =>
        [
            (KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
            (KnownFolderKind.Downloads, GetPath(KnownFolderKind.Downloads), "Downloads"),
            (KnownFolderKind.Pictures, GetPath(KnownFolderKind.Pictures), "Pictures")
        ];

        public IReadOnlyList<VolumeInfo> GetVolumes() =>
        [
            new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 22L << 30),
            new(@"D:\", "Backup", "Backup (D:)", DriveType.Removable, false, 0, 0)
        ];

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DirectoryListing(path,
            [
                new FileSystemEntry(Path.Combine(path, "Brief.txt"), "Brief.txt", false, 2048,
                    new DateTime(2026, 1, 12, 10, 30, 0, DateTimeKind.Utc), ".txt")
            ]));

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => !path.Contains("Missing", StringComparison.OrdinalIgnoreCase);
        public bool FileExists(string path) => !path.Contains("Missing", StringComparison.OrdinalIgnoreCase);
    }
}
