using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class StreamingSearchContextTests
{
    [Fact]
    public void StreamingSearch_shouldDiscardOutOfOrderBatchesShowCappedStatusAndOpenContainingFolderWithSelection()
    {
        HeadlessSession.RunOnUiThread(async () =>
        {
            var root = @"C:\Workspace";
            var deepFolder = @"C:\Workspace\Finance\2026";
            var matchedFile = Path.Combine(deepFolder, "quarterly_forecast.md");
            var siblingFile = Path.Combine(deepFolder, "budget_notes.md");

            var folderListings = new Dictionary<string, IReadOnlyList<FileSystemEntry>>(StringComparer.OrdinalIgnoreCase)
            {
                [root] =
                [
                    new FileSystemEntry(@"C:\Workspace\Finance", "Finance", true, 0, DateTime.UtcNow, string.Empty, false),
                ],
                [deepFolder] =
                [
                    new FileSystemEntry(siblingFile, "budget_notes.md", false, 4096, DateTime.UtcNow, ".md", false),
                    new FileSystemEntry(matchedFile, "quarterly_forecast.md", false, 8192, DateTime.UtcNow, ".md", false),
                ],
            };

            var stubFs = new FolderAwareStubFileSystem(folderListings);
            var services = HeadlessWindowServices.Create(root);
            services.AddSingleton<IFileSystemProvider>(stubFs);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();
            var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
            vm.InitializeWindow(restoreSession: false);

            var pane = vm.ActivePane!;
            pane.NavigateTo(root);
            await pane.RefreshAsync();

            pane.EnterSearchMode();
            var staleGen = pane.BeginStreamingSearchSession();
            var currentGen = pane.BeginStreamingSearchSession();

            var staleEntry = new FileSystemEntry(@"C:\Workspace\old.txt", "old.txt", false, 100, DateTime.UtcNow, ".txt", false);
            var staleBatch = new SearchBatch(
                [new SearchMatchItem(staleEntry, SearchMatchContext.Empty)],
                ScannedCount: 10,
                UnreadableCount: 0,
                Capped: false,
                IsFinal: true);

            var matchEntry = new FileSystemEntry(matchedFile, "quarterly_forecast.md", false, 8192, DateTime.UtcNow, ".md", false);
            var matchContext = new SearchMatchContext(
                "…quarterly revenue forecast exceeded Q4 target…",
                LineNumber: 14,
                NameHighlights: [new SearchMatchHighlight(10, 8)],
                ParentDirectory: deepFolder);
            var currentBatch1 = new SearchBatch(
                [new SearchMatchItem(matchEntry, matchContext)],
                ScannedCount: 180,
                UnreadableCount: 2,
                Capped: false,
                IsFinal: false);

            // Deliver current batch first, then a late/out-of-order stale batch — stale batch MUST be ignored!
            pane.TryApplySearchBatch(currentGen, currentBatch1).Must().BeTrue();
            pane.TryApplySearchBatch(staleGen, staleBatch).Must().BeFalse();

            pane.Entries.Count.Must().Be(1);
            pane.Entries[0].Name.Must().Be("quarterly_forecast.md");
            pane.Entries[0].HasNameHighlight.Must().BeTrue();
            pane.Entries[0].MatchHighlightText.Must().Be("forecast");
            pane.Entries[0].MatchSnippet.Must().Contain("Line 14:");
            pane.IsSearchStreaming.Must().BeTrue();
            pane.SearchUnreadableCount.Must().Be(2);

            // User selects the partial match while search is still streaming.
            pane.SelectedEntry = pane.Entries[0];
            pane.SelectedEntries.Clear();
            pane.SelectedEntries.Add(pane.Entries[0]);

            // Final capped batch arrives — selection MUST survive and capped banner must be shown!
            var secondEntry = new FileSystemEntry(siblingFile, "budget_notes.md", false, 4096, DateTime.UtcNow, ".md", false);
            var finalCappedBatch = new SearchBatch(
                [new SearchMatchItem(secondEntry, new SearchMatchContext("…updated forecast assumptions…", 6, [], deepFolder))],
                ScannedCount: 500,
                UnreadableCount: 2,
                Capped: true,
                IsFinal: true);
            pane.TryApplySearchBatch(currentGen, finalCappedBatch).Must().BeTrue();

            pane.IsSearchStreaming.Must().BeFalse();
            pane.IsSearchCapped.Must().BeTrue();
            pane.HasSearchStatusBanner.Must().BeTrue();
            pane.SearchStatusBannerText.Must().Contain("results capped");
            pane.SearchStatusBannerText.Must().Contain("2 unreadable items skipped");
            pane.SelectedEntry!.FullPath.Must().Be(matchedFile);

            // Open containing folder -> navigates to Finance\2026, exits search mode, and selects matchedFile!
            await pane.OpenContainingFolderAsync(pane.SelectedEntry);

            pane.IsSearchMode.Must().BeFalse();
            pane.CurrentPath.Must().Be(deepFolder);
            pane.Entries.Count.Must().Be(2);
            pane.SelectedEntry.Must().NotBeNull();
            pane.SelectedEntry!.FullPath.Must().Be(matchedFile);
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 1200, "dark")]
    [InlineData(ThemeMode.Light, 840, "compact")]
    public void StreamingSearch_shouldRenderHighlightsSnippetsAndCappedBanner(ThemeMode theme, int width, string label)
    {
        var outDir = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");
        var root = @"C:\Workspace";
        var listings = new Dictionary<string, IReadOnlyList<FileSystemEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            [root] = [],
        };
        var stubFs = new FolderAwareStubFileSystem(listings);

        var saved = HeadlessScreenshot.Capture(
            $"StreamingSearch-{label}-after",
            new Avalonia.PixelSize(width, 720),
            theme,
            sc => sc.AddSingleton<IFileSystemProvider>(stubFs),
            async (_, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(root);
                await pane.RefreshAsync();
                pane.EnterSearchMode();
                pane.FilterText = "forecast ext:md,pdf";

                var gen = pane.BeginStreamingSearchSession();
                var batch = new SearchBatch(
                    [
                        new SearchMatchItem(
                            new FileSystemEntry(@"C:\Workspace\Finance\2026\quarterly_forecast.md", "quarterly_forecast.md", false, 8192, DateTime.UtcNow, ".md", false),
                            new SearchMatchContext("…Q4 revenue forecast exceeded target by 14%…", 14, [new SearchMatchHighlight(10, 8)], @"C:\Workspace\Finance\2026")),
                        new SearchMatchItem(
                            new FileSystemEntry(@"C:\Workspace\Finance\2026\annual_forecast_deck.pdf", "annual_forecast_deck.pdf", false, 2_450_000, DateTime.UtcNow, ".pdf", false),
                            new SearchMatchContext(null, null, [new SearchMatchHighlight(7, 8)], @"C:\Workspace\Finance\2026")),
                        new SearchMatchItem(
                            new FileSystemEntry(@"C:\Workspace\Notes\planning_notes.md", "planning_notes.md", false, 3420, DateTime.UtcNow, ".md", false),
                            new SearchMatchContext("…see updated forecast appendix before Friday…", 42, [], @"C:\Workspace\Notes")),
                    ],
                    ScannedCount: 1420,
                    UnreadableCount: 3,
                    Capped: true,
                    IsFinal: true);

                pane.TryApplySearchBatch(gen, batch);
                pane.SelectedEntry = pane.Entries[0];
                pane.SelectedEntries.Clear();
                pane.SelectedEntries.Add(pane.Entries[0]);
            });

        File.Exists(saved).Must().BeTrue();
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.Copy(saved, Path.Combine(outDir, $"StreamingSearch-{width}-{label}-after.png"), overwrite: true);
        }
    }

    private sealed class FolderAwareStubFileSystem(
        IReadOnlyDictionary<string, IReadOnlyList<FileSystemEntry>> listings) : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var entries = listings.TryGetValue(path, out var list) ? list : [];
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }
}
