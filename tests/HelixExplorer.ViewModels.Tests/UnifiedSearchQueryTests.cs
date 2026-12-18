using Avalonia.Controls;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class UnifiedSearchQueryTests
{
    [Fact]
    public void PaneViewModel_shouldRoundTripQuotedQueryThroughChipsSwitchScopeShowSyntaxErrorsAndRestoreFocus()
    {
        HeadlessSession.RunOnUiThread(async () =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"helix-search-100-{Guid.NewGuid():N}");
            var subDir = Path.Combine(tempDir, "nested");
            var extraDir = Path.Combine(tempDir, "extra");
            Directory.CreateDirectory(subDir);
            Directory.CreateDirectory(extraDir);

            try
            {
                var topReport = Path.Combine(tempDir, "quarterly report 2026.pdf");
                var draftReport = Path.Combine(tempDir, "quarterly report draft.pdf");
                var nestedReport = Path.Combine(subDir, "quarterly report annex.pdf");
                var extraReport = Path.Combine(extraDir, "quarterly report extra.pdf");
                await File.WriteAllBytesAsync(topReport, new byte[2 * 1024 * 1024]);
                await File.WriteAllBytesAsync(draftReport, new byte[2 * 1024 * 1024]);
                await File.WriteAllBytesAsync(nestedReport, new byte[2 * 1024 * 1024]);
                await File.WriteAllBytesAsync(extraReport, new byte[2 * 1024 * 1024]);

                var entries = new[]
                {
                    new FileSystemEntry(topReport, "quarterly report 2026.pdf", false, 2 * 1024 * 1024, DateTime.UtcNow, ".pdf", false),
                    new FileSystemEntry(draftReport, "quarterly report draft.pdf", false, 2 * 1024 * 1024, DateTime.UtcNow, ".pdf", false),
                };
                var stubFs = new StubSearchFileSystem(entries, [nestedReport, extraReport]);

                var services = HeadlessWindowServices.Create(tempDir);
                services.AddSingleton<IFileSystemProvider>(stubFs);
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                var pane = vm.ActivePane!;
                pane.NavigateTo(tempDir);
                await pane.RefreshAsync();

                var focusRequested = 0;
                pane.FocusQueryInputRequested += (_, _) => focusRequested++;

                // Ctrl+F enters CurrentFolder scope.
                pane.EnterFilterMode();
                pane.SearchScope.Must().Be(SearchScopeKind.CurrentFolder);
                pane.IsFilterMode.Must().BeTrue();

                pane.FilterText = "\"quarterly report\" ext:pdf size:>1mb -draft";
                pane.SearchFilterChips.Count.Must().Be(4);
                pane.HasSearchQueryError.Must().BeFalse();
                pane.Entries.Count.Must().Be(1);
                pane.Entries[0].Name.Must().Be("quarterly report 2026.pdf");

                // Remove the -draft exclusion chip -> both files match, quoted phrase preserved, focus restored.
                var excludeChip = pane.SearchFilterChips.Single(c => c.Kind == SearchFilterChipKind.Exclude);
                pane.RemoveSearchChipCommand.Execute(excludeChip);
                pane.FilterText.Must().Contain("\"quarterly report\"");
                pane.SearchFilterChips.Count.Must().Be(3);
                pane.Entries.Count.Must().Be(2);
                focusRequested.Must().BeGreaterThan(0);

                // Switch to Subfolders scope (and verify Indexed scope is ignored).
                pane.SetSearchScopeCommand.Execute(SearchScopeKind.IndexedSystem);
                pane.SearchScope.Must().Be(SearchScopeKind.CurrentFolder);

                pane.SelectSubfoldersScopeCommand.Execute(null);
                pane.SearchScope.Must().Be(SearchScopeKind.Subfolders);
                pane.IsSearchMode.Must().BeTrue();

                // Invalid syntax surfaces clear feedback without throwing.
                pane.FilterText = "\"unterminated size:>abc";
                pane.HasSearchQueryError.Must().BeTrue();
                pane.SearchQueryErrorText.Must().Contain("Unterminated quote");

                // No-matches empty state in current folder.
                pane.SelectCurrentFolderScopeCommand.Execute(null);
                pane.FilterText = "definitely-no-file-matches-xyz";
                pane.Entries.Count.Must().Be(0);
                pane.IsNoMatchesState.Must().BeTrue();

                // Reset restores unfiltered entries, clears query/chips and requests focus.
                var beforeResetFocus = focusRequested;
                pane.ResetSearchFiltersCommand.Execute(null);
                pane.FilterText.Must().Be(string.Empty);
                pane.SearchFilterChips.Count.Must().Be(0);
                pane.Entries.Count.Must().Be(2);
                focusRequested.Must().BeGreaterThan(beforeResetFocus);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 1200, "dark")]
    [InlineData(ThemeMode.Light, 840, "compact")]
    public void SearchBarControl_shouldRenderUnifiedScopesChipsAndErrorFeedback(ThemeMode theme, int width, string label)
    {
        var outDir = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");
        var sampleEntries = new[]
        {
            new FileSystemEntry(@"C:\Work\quarterly report 2026.pdf", "quarterly report 2026.pdf", false, 3_400_000, DateTime.UtcNow, ".pdf", false),
            new FileSystemEntry(@"C:\Work\quarterly report summary.pdf", "quarterly report summary.pdf", false, 1_850_000, DateTime.UtcNow, ".pdf", false),
            new FileSystemEntry(@"C:\Work\quarterly report draft.pdf", "quarterly report draft.pdf", false, 2_100_000, DateTime.UtcNow, ".pdf", false),
        };
        var stubFs = new StubSearchFileSystem(sampleEntries, []);

        var saved = HeadlessScreenshot.Capture(
            $"UnifiedSearch-{label}-after",
            new Avalonia.PixelSize(width, 720),
            theme,
            sc => sc.AddSingleton<IFileSystemProvider>(stubFs),
            async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(@"C:\Work");
                await pane.RefreshAsync();
                pane.EnterFilterMode();
                pane.FilterText = "\"quarterly report\" type:document ext:pdf size:>1mb -draft";

                // Verify Indexed scope pill is visibly disabled in the real visual tree.
                var indexedButton = window.FindControl<Button>("ScopeIndexedButton");
                if (indexedButton is not null)
                    indexedButton.IsEnabled.Must().BeFalse();
            });

        File.Exists(saved).Must().BeTrue();
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.Copy(saved, Path.Combine(outDir, $"UnifiedSearch-{width}-{label}-after.png"), overwrite: true);
        }
    }

    private sealed class StubSearchFileSystem(
        IReadOnlyList<FileSystemEntry> folderEntries,
        IReadOnlyList<string> recursivePaths) : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DirectoryListing(path, folderEntries));

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
        {
            var parsed = SearchQueryParser.Parse(query);
            var matched = recursivePaths
                .Select(p => new FileSystemEntry(p, Path.GetFileName(p), false, 2 * 1024 * 1024, DateTime.UtcNow, Path.GetExtension(p), false))
                .Where(e => SearchQueryEvaluator.MatchesEntry(e, parsed))
                .ToList();
            return ValueTask.FromResult(new SearchResult(matched, false));
        }

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }
}
