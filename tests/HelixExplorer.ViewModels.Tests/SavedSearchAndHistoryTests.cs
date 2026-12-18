using HelixExplorer.Core.Theming;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class SavedSearchAndHistoryTests
{
    private sealed class ReplacementFolderDialogService(string? replacementFolder) : IUserDialogService
    {
        public int FolderPickerCalls { get; private set; }

        public Task<bool?> ChoosePasteFormatAsync(string extension) => Task.FromResult<bool?>(null);

        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null, string? cancelLabel = null, bool destructive = false)
            => Task.FromResult(false);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => Task.CompletedTask;

        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
            => Task.FromResult<FileConflictResolution?>(null);

        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title, string? initialPath = null, CancellationToken cancellationToken = default)
        {
            FolderPickerCalls++;
            return Task.FromResult(replacementFolder);
        }
    }

    private sealed class SyncLocalDiskFileSystem : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return ValueTask.FromResult(new DirectoryListing(path, []));

            var entries = new List<FileSystemEntry>();
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(path))
            {
                var info = new FileInfo(entryPath);
                var isDir = Directory.Exists(entryPath);
                var name = Path.GetFileName(entryPath);
                entries.Add(new FileSystemEntry(
                    entryPath,
                    name,
                    isDir,
                    isDir ? 0 : info.Length,
                    isDir ? Directory.GetLastWriteTimeUtc(entryPath) : info.LastWriteTimeUtc,
                    isDir ? string.Empty : Path.GetExtension(entryPath),
                    false));
            }

            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private static ServiceProvider BuildIsolatedProvider(
        string root,
        string dbPath,
        string settingsPath,
        bool preserveExistingSettings = false,
        IUserDialogService? dialogs = null)
    {
        var existingSettings = preserveExistingSettings && File.Exists(settingsPath)
            ? new JsonSettingsStore(settingsPath).Load()
            : null;

        var services = HeadlessWindowServices.Create(root);
        if (existingSettings is not null)
            new JsonSettingsStore(settingsPath).Save(existingSettings);

        services.AddSingleton<IFileSystemProvider, SyncLocalDiskFileSystem>();
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(settingsPath));
        services.AddSingleton<IAppDatabase>(sp =>
        {
            var db = new SqliteAppDatabase(sp.GetRequiredService<ISettingsStore>(), dbPath, settingsPath);
            db.Initialize();
            return db;
        });

        if (dialogs is not null)
            services.AddScoped<IUserDialogService>(_ => dialogs);

        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void SavedSearch_shouldPersistAcrossReopenedWindow_runAgainstChangedFixtures_andKeepPrivateQueriesOutOfHistoryWhenDisabled()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-saved-search-{Guid.NewGuid():N}");
        var dataFolder = Path.Combine(root, "Fixtures");
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(Path.Combine(dataFolder, "q1_report.txt"), "revenue");
        File.WriteAllText(Path.Combine(dataFolder, "notes.md"), "draft");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                Guid savedId;

                using (var provider1 = BuildIsolatedProvider(root, dbPath, settingsPath))
                using (var scope1 = provider1.CreateScope())
                {
                    var windowVm1 = scope1.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    windowVm1.InitializeWindow(restoreSession: false);
                    var pane1 = windowVm1.ActivePane!;
                    pane1.NavigateTo(dataFolder);
                    await pane1.RefreshAsync();

                    pane1.OmnibarMode = OmnibarMode.Filter;
                    pane1.SearchScope = SearchScopeKind.CurrentFolder;
                    pane1.FilterText = "report ext:txt";

                    var saved = pane1.SaveCurrentSearch("Quarterly reports");
                    saved.Must().NotBeNull();
                    savedId = saved!.Id;

                    pane1.ToggleSearchHistoryEnabledCommand.Execute(null);
                    pane1.IsSearchHistoryEnabled.Must().BeFalse();

                    pane1.FilterText = "secret_payroll";
                    pane1.RecordCurrentSearchInHistory();
                    pane1.RecentSearches.Count.Must().Be(0);
                }

                // Change fixtures on disk while the window is closed.
                File.WriteAllText(Path.Combine(dataFolder, "q2_report.txt"), "updated");

                // Reopen a fresh window against the same DB and settings store.
                using (var provider2 = BuildIsolatedProvider(root, dbPath, settingsPath, preserveExistingSettings: true))
                using (var scope2 = provider2.CreateScope())
                {
                    var windowVm2 = scope2.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    windowVm2.InitializeWindow(restoreSession: false);
                    var pane2 = windowVm2.ActivePane!;

                    pane2.IsSearchHistoryEnabled.Must().BeFalse();
                    pane2.SavedSearches.Count.Must().Be(1);
                    pane2.SavedSearches[0].Id.Must().Be(savedId);

                    await pane2.RunSavedSearchAsync(pane2.SavedSearches[0]);

                    pane2.Entries.Select(e => e.Name).OrderBy(n => n).ToArray()
                        .Must().BeEquivalentTo(["q1_report.txt", "q2_report.txt"]);

                    // Private query still stays out of history after reopening.
                    pane2.FilterText = "private_salary";
                    pane2.RecordCurrentSearchInHistory();
                    pane2.RecentSearches.Count.Must().Be(0);

                    // Edit and then delete saved search.
                    pane2.BeginEditSavedSearchCommand.Execute(pane2.SavedSearches[0]);
                    pane2.SaveSearchNameInput = "Updated reports";
                    pane2.CommitSaveSearchCommand.Execute(null);
                    pane2.SavedSearches[0].Name.Must().Be("Updated reports");

                    pane2.DeleteSavedSearchCommand.Execute(pane2.SavedSearches[0]);
                    pane2.SavedSearches.Count.Must().Be(0);
                }

                // Reopen a third window to confirm deletion persisted.
                using (var provider3 = BuildIsolatedProvider(root, dbPath, settingsPath, preserveExistingSettings: true))
                using (var scope3 = provider3.CreateScope())
                {
                    var windowVm3 = scope3.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    windowVm3.InitializeWindow(restoreSession: false);
                    windowVm3.ActivePane!.SavedSearches.Count.Must().Be(0);
                }

                return true;
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RunSavedSearchAsync_shouldPromptForReplacementFolder_whenOriginalRootIsMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-missing-root-{Guid.NewGuid():N}");
        var missingFolder = Path.Combine(root, "OldFolder");
        var replacementFolder = Path.Combine(root, "NewFolder");
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(replacementFolder);
        File.WriteAllText(Path.Combine(replacementFolder, "invoice_2026.pdf"), "pdf");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var dialogs = new ReplacementFolderDialogService(replacementFolder);
                using var provider = BuildIsolatedProvider(root, dbPath, settingsPath, dialogs: dialogs);
                using var scope = provider.CreateScope();

                var store = scope.ServiceProvider.GetRequiredService<ISearchLibraryStore>();
                var now = DateTimeOffset.UtcNow;
                var saved = new SavedSearchDefinition(
                    Guid.NewGuid(),
                    "Invoices",
                    "invoice ext:pdf",
                    SearchScopeKind.CurrentFolder,
                    [missingFolder],
                    SavedSearchDefinition.CurrentDefinitionVersion,
                    now,
                    now);
                store.UpsertSavedSearch(saved);

                var windowVm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                windowVm.InitializeWindow(restoreSession: false);
                var pane = windowVm.ActivePane!;

                await pane.RunSavedSearchAsync(saved);

                dialogs.FolderPickerCalls.Must().Be(1);
                PathUtilities.PathsEqual(pane.CurrentPath, replacementFolder).Must().BeTrue();
                pane.Entries.Select(e => e.Name).ToArray().Must().BeEquivalentTo(["invoice_2026.pdf"]);
                PathUtilities.PathsEqual(store.LoadSavedSearches()[0].RootPaths[0], replacementFolder).Must().BeTrue();
                return true;
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ClearSearchHistory_shouldPreserveSavedSearches_inPaneViewModel()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-clear-history-{Guid.NewGuid():N}");
        var folder = Path.Combine(root, "Work");
        var dbPath = Path.Combine(root, "helix.db");
        var settingsPath = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "design_spec.md"), "spec");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                using var provider = BuildIsolatedProvider(root, dbPath, settingsPath);
                using var scope = provider.CreateScope();

                var windowVm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                windowVm.InitializeWindow(restoreSession: false);
                var pane = windowVm.ActivePane!;
                pane.NavigateTo(folder);
                await pane.RefreshAsync();

                pane.OmnibarMode = OmnibarMode.Filter;
                pane.FilterText = "design ext:md";
                pane.SaveCurrentSearch("Design specs").Must().NotBeNull();
                pane.RecordCurrentSearchInHistory();

                pane.SavedSearches.Count.Must().Be(1);
                pane.RecentSearches.Count.Must().Be(1);

                pane.ClearSearchHistoryCommand.Execute(null);

                pane.RecentSearches.Count.Must().Be(0);
                pane.SavedSearches.Count.Must().Be(1);
                pane.SavedSearches[0].Name.Must().Be("Design specs");
                return true;
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 1200, "dark")]
    [InlineData(ThemeMode.Light, 840, "compact")]
    public void SearchLibraryUi_shouldRenderSavedSearchesAndRecentHistory_acrossThemesAndCompactWidth(
        ThemeMode theme,
        int width,
        string label)
    {
        var outDir = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");
        var root = Path.Combine(Path.GetTempPath(), $"helix-saved-ui-{Guid.NewGuid():N}");
        var folder = Path.Combine(root, "Workspace");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "quarterly_forecast.md"), "forecast summary");
        File.WriteAllText(Path.Combine(folder, "annual_budget.pdf"), "budget");

        try
        {
            var saved = HeadlessScreenshot.Capture(
                $"SavedSearches-{label}-after",
                new Avalonia.PixelSize(width, 720),
                theme,
                sc => sc.AddSingleton<IFileSystemProvider, SyncLocalDiskFileSystem>(),
                async (_, vm) =>
                {
                    var pane = vm.ActivePane!;
                    pane.NavigateTo(folder);
                    await pane.RefreshAsync();

                    pane.OmnibarMode = OmnibarMode.Filter;
                    pane.SearchScope = SearchScopeKind.Subfolders;
                    pane.FilterText = "forecast ext:md,pdf";
                    pane.SaveCurrentSearch("Quarterly forecasts");
                    pane.RecordCurrentSearchInHistory();

                    pane.SearchScope = SearchScopeKind.SelectedLocations;
                    pane.SelectedSearchLocations.Clear();
                    pane.SelectedSearchLocations.Add(folder);
                    pane.SelectedSearchLocations.Add(Path.Combine(folder, "Backups"));
                    pane.FilterText = "type:archive size:>10mb";
                    pane.SaveCurrentSearch("Large archives");

                    pane.SearchScope = SearchScopeKind.CurrentFolder;
                    pane.FilterText = "budget ext:pdf";
                    pane.RecordCurrentSearchInHistory();

                    pane.SearchScope = SearchScopeKind.Subfolders;
                    pane.FilterText = "forecast ext:md,pdf";
                    pane.IsSearchLibraryOpen = true;
                    pane.BeginSaveCurrentSearchCommand.Execute(null);
                    pane.SaveSearchNameInput = "Q4 forecasts";
                });

            File.Exists(saved).Must().BeTrue();
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
                File.Copy(saved, Path.Combine(outDir, $"SavedSearches-{width}-{label}-after.png"), overwrite: true);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
