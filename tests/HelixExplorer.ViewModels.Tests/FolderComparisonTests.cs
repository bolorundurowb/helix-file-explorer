using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class FolderComparisonTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void CompareFolders_shouldMarkDifferencesSelectPerSideSurviveSortAndClearOnRefresh(ThemeMode theme)
    {
        var path = HeadlessScreenshot.Capture($"CompareFolders-{theme}-1200-after", new PixelSize(1200, 680), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider, ComparisonLocations>();
            services.AddSingleton<IVolumeProvider, ComparisonLocations>();
            services.AddSingleton<IFileSystemProvider, ComparisonLocations>();
        }, async (window, vm) =>
        {
            var tab = vm.SelectedTab!;
            tab.LeftPane.NavigateTo(@"C:\Studio\Left");
            window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.D, null);
            tab.IsDualPane.Must().BeTrue();
            tab.RightPane!.NavigateTo(@"C:\Studio\Right");
            await tab.LeftPane.RefreshAsync();
            await tab.RightPane.RefreshAsync();
            window.UpdateLayout();

            output.WriteLine($"BEFORE: {HeadlessScreenshot.SaveFrame(window, $"CompareFolders-{theme}-1200-before")}");

            // Run metadata comparison
            await tab.CompareFoldersCommand.ExecuteAsync(null);
            window.UpdateLayout();

            tab.IsComparingFolders.Must().BeTrue();
            tab.ComparisonSummary.Contains("equal metadata (not byte-verified)").Must().BeTrue();
            tab.LeftPane.Entries.Single(e => e.Name == "Equal.txt").ComparisonStatus.Must().Be(FolderComparisonStatus.EqualMetadata);
            tab.LeftPane.Entries.Single(e => e.Name == "LeftOnly.txt").ComparisonStatus.Must().Be(FolderComparisonStatus.LeftOnly);
            tab.LeftPane.Entries.Single(e => e.Name == "SizeDiff.txt").ComparisonStatus.Must().Be(FolderComparisonStatus.SizeMismatch);
            tab.LeftPane.Entries.Single(e => e.Name == "Updated.txt").ComparisonStatus.Must().Be(FolderComparisonStatus.Newer);
            tab.LeftPane.Entries.Single(e => e.Name == "Locked.dat").ComparisonStatus.Must().Be(FolderComparisonStatus.Unknown);
            tab.RightPane.Entries.Single(e => e.Name == "RightOnly.txt").ComparisonStatus.Must().Be(FolderComparisonStatus.RightOnly);

            // Select left differences and capture screenshot
            tab.SelectLeftDifferencesCommand.Execute(null);
            window.UpdateLayout();
            var leftSelected = tab.LeftPane.SelectedEntries.Select(e => e.Name).OrderBy(n => n).ToArray();
            leftSelected.Must().BeEquivalentTo(["LeftOnly.txt", "Locked.dat", "SizeDiff.txt", "Updated.txt"]);
            output.WriteLine($"AFTER: {HeadlessScreenshot.SaveFrame(window, $"CompareFolders-{theme}-1200-after")}");

            // Reverse sort order and select right differences
            tab.RightPane.SortDescending = true;
            tab.SelectRightDifferencesCommand.Execute(null);
            var rightSelected = tab.RightPane.SelectedEntries.Select(e => e.Name).OrderBy(n => n).ToArray();
            rightSelected.Must().BeEquivalentTo(["Locked.dat", "RightOnly.txt", "SizeDiff.txt"]);

            // Clear comparison removes all marks
            tab.ClearComparisonCommand.Execute(null);
            tab.IsComparingFolders.Must().BeFalse();
            tab.LeftPane.Entries.All(e => e.ComparisonStatus == FolderComparisonStatus.None).Must().BeTrue();
            tab.RightPane.Entries.All(e => e.ComparisonStatus == FolderComparisonStatus.None).Must().BeTrue();

            // Refresh invalidates active comparison
            await tab.CompareFoldersCommand.ExecuteAsync(null);
            tab.IsComparingFolders.Must().BeTrue();
            await tab.LeftPane.RefreshAsync();
            tab.IsComparingFolders.Must().BeFalse();
        });

        output.WriteLine(path);
    }

    private sealed class ComparisonLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
            => [(KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents")];

        public IReadOnlyList<VolumeInfo> GetVolumes()
            => [new(@"C:\", "Studio", "Studio (C:)", DriveType.Fixed, true, 512L << 30, 180L << 30)];

        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => false;
        public string ResolvePath(string path) => path;

        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(SearchResult.Empty);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var t1 = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
            var t2 = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
            var isLeft = Path.TrimEndingDirectorySeparator(path).EndsWith("Left", StringComparison.OrdinalIgnoreCase);

            FileSystemEntry[] entries = isLeft
                ? [
                    new(Path.Combine(path, "Equal.txt"), "Equal.txt", false, 1_024, t1, ".txt"),
                    new(Path.Combine(path, "LeftOnly.txt"), "LeftOnly.txt", false, 2_048, t1, ".txt"),
                    new(Path.Combine(path, "Locked.dat"), "Locked.dat", false, -1, default, ".dat"),
                    new(Path.Combine(path, "SizeDiff.txt"), "SizeDiff.txt", false, 4_096, t1, ".txt"),
                    new(Path.Combine(path, "Updated.txt"), "Updated.txt", false, 3_072, t2, ".txt"),
                ]
                : [
                    new(Path.Combine(path, "Equal.txt"), "Equal.txt", false, 1_024, t1, ".txt"),
                    new(Path.Combine(path, "Locked.dat"), "Locked.dat", false, 512, t1, ".dat"),
                    new(Path.Combine(path, "RightOnly.txt"), "RightOnly.txt", false, 1_536, t1, ".txt"),
                    new(Path.Combine(path, "SizeDiff.txt"), "SizeDiff.txt", false, 6_144, t1, ".txt"),
                    new(Path.Combine(path, "Updated.txt"), "Updated.txt", false, 3_072, t1, ".txt"),
                ];

            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }
    }
}
