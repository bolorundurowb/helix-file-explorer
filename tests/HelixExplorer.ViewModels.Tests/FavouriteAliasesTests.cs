using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class FavouriteAliasesTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1180, ThemeMode.Light)]
    [InlineData(820, ThemeMode.Dark)]
    public void RefreshPins_shouldKeepFavouritesInSync_whenLabelsAndOrderChange(int width, ThemeMode theme)
    {
        var locations = new SampleFavouriteLocations();

        var finalPath = HeadlessScreenshot.Capture($"FavouritesRestored-{width}-{theme}", new PixelSize(width, 640), theme, services =>
        {
            services.AddSingleton<IQuickAccessProvider>(locations);
            services.AddSingleton<IVolumeProvider>(locations);
            services.AddSingleton<IFileSystemProvider>(locations);
        }, async (window, vm) =>
        {
            var home = (HomePageViewModel)window.GetVisualDescendants().OfType<Views.HomePageView>().Single().DataContext!;
            locations.UiThreadId = Environment.CurrentManagedThreadId;
            await home.DriveRefresh;

            // Pin two folders with identical leaf names plus seed a missing target via legacy PinnedPaths migration.
            vm.PinPath(SampleFavouriteLocations.BetaReportsPath);
            vm.PinPath(SampleFavouriteLocations.AlphaReportsPath);

            var settingsStore = window.DataContext is MainWindowViewModel ? vm : null;
            settingsStore.Must().NotBeNull();

            vm.RenamePinnedItem(SampleFavouriteLocations.AlphaReportsPath, "Alpha reports");
            vm.RenamePinnedItem(SampleFavouriteLocations.BetaReportsPath, "Beta reports");
            window.UpdateLayout();

            await Task.WhenAll(vm.SidebarPinRefresh, home.PinRefresh);
            locations.ProbedMissingPathOnUiThread.Must().BeFalse();
            // Verify sidebar and Home share the same aliases, order, and missing-target flag.
            var sidebarPins = vm.SidebarItems.Where(i => i.Kind == SidebarItemKind.Pinned).ToArray();
            sidebarPins.Select(i => i.Title).ToArray().Must().BeSequenceEqual(
                ["Alpha reports", "Beta reports", "Documents", "Archived"]);
            sidebarPins.Single(i => i.Path == SampleFavouriteLocations.MissingArchivePath).IsMissing.Must().BeTrue();

            var homePins = home.Sections.Single(s => s.Id == "pins").Items.Cast<HomeQuickAccessItem>().ToArray();
            homePins.Select(i => i.Title).ToArray().Must().BeSequenceEqual(
                ["Alpha reports", "Beta reports", "Documents", "Archived"]);
            homePins.Single(i => i.Path == SampleFavouriteLocations.MissingArchivePath).IsMissing.Must().BeTrue();

            // Open inline rename on the first pin and capture the editing state with keyboard focus.
            var alphaItem = vm.SidebarItems.First(i => i.Path == SampleFavouriteLocations.AlphaReportsPath);
            vm.BeginSidebarRename(alphaItem);
            window.UpdateLayout();
            alphaItem.IsRenaming.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FavouritesRename-{width}-{theme}"));

            // Cancel rename without mutating the alias.
            vm.CancelSidebarRename(alphaItem);
            alphaItem.IsRenaming.Must().BeFalse();

            // Reorder Beta reports above Alpha reports, then remove Beta reports to show the Undo banner.
            vm.MovePinnedItem(SampleFavouriteLocations.BetaReportsPath, -1);
            vm.SidebarItems.Where(i => i.Kind == SidebarItemKind.Pinned).Select(i => i.Title).ToArray()
                .Must().BeSequenceEqual(["Beta reports", "Alpha reports", "Documents", "Archived"]);

            vm.UnpinPath(SampleFavouriteLocations.BetaReportsPath);
            await Task.WhenAll(vm.SidebarPinRefresh, home.PinRefresh);
            window.UpdateLayout();

            vm.HasPendingPinUndo.Must().BeTrue();
            var sidebarUndoButton = window.FindControl<Button>("SidebarUndoRemovePinButton")!;
            sidebarUndoButton.IsEffectivelyVisible.Must().BeTrue();
            window.GetVisualDescendants().OfType<Button>()
                .Count(button => button.IsEffectivelyVisible && button.Command == vm.UndoRemovePinCommand)
                .Must().Be(1);
            sidebarUndoButton.Focus(NavigationMethod.Tab).Must().BeTrue();
            window.UpdateLayout();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"FavouritesUndoBanner-{width}-{theme}"));

            // Undo removal — original index (0) and alias ("Beta reports") must be restored on both surfaces.
            vm.UndoRemovePinCommand.Execute(null);
            window.UpdateLayout();

            vm.HasPendingPinUndo.Must().BeFalse();
            vm.SidebarItems.Where(i => i.Kind == SidebarItemKind.Pinned).Select(i => i.Title).ToArray()
                .Must().BeSequenceEqual(["Beta reports", "Alpha reports", "Documents", "Archived"]);

            var homeAfterUndo = home.Sections.Single(s => s.Id == "pins").Items.Cast<HomeQuickAccessItem>().ToArray();
            homeAfterUndo.Where(i => i.IsManageable).Select(i => i.Title).ToArray()
                .Must().BeSequenceEqual(["Beta reports", "Alpha reports", "Documents", "Archived"]);

            // Restore original label on Alpha reports and verify Beta reports retains its alias.
            vm.RestorePinnedItemLabel(SampleFavouriteLocations.AlphaReportsPath);
            await Task.WhenAll(vm.SidebarPinRefresh, home.PinRefresh);
            window.UpdateLayout();
            vm.SidebarItems.First(i => i.Path == SampleFavouriteLocations.AlphaReportsPath).Title.Must().Be("Reports");
            vm.SidebarItems.First(i => i.Path == SampleFavouriteLocations.AlphaReportsPath).HasCustomAlias.Must().BeFalse();
            vm.SidebarItems.First(i => i.Path == SampleFavouriteLocations.BetaReportsPath).Title.Must().Be("Beta reports");
        });

        output.WriteLine(finalPath);
    }

    [Fact]
    public void Favourites_shouldPreserveAliasesOrderAndRealPathsAcrossRestart()
    {
        var tempRoot = Directory.CreateTempSubdirectory("helix-fav-restart-");
        try
        {
            var alphaReports = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "alpha", "Reports")).FullName;
            var betaReports = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "beta", "Reports")).FullName;
            var alphaMarker = Path.Combine(alphaReports, "alpha.txt");
            var betaMarker = Path.Combine(betaReports, "beta.txt");
            File.WriteAllText(alphaMarker, "alpha");
            File.WriteAllText(betaMarker, "beta");

            var settingsPath = Path.Combine(tempRoot.FullName, "persisted-settings.json");
            var settingsStore = new JsonSettingsStore(settingsPath);
            settingsStore.Save(new AppSettings
            {
                RestoreSessionOnStartup = false,
                AutoCheckForUpdates = false
            });
            var quickAccess = new EmptyQuickAccessProvider(tempRoot.FullName);

            HeadlessSession.RunOnUiThread(() =>
            {
                // First session: pin both same-named folders, alias them, remove and undo one, then flush settings.
                var services1 = HeadlessWindowServices.Create(tempRoot.FullName);
                services1.AddSingleton<ISettingsStore>(settingsStore);
                services1.AddSingleton<IQuickAccessProvider>(quickAccess);
                using (var provider1 = services1.BuildServiceProvider(validateScopes: true))
                using (var scope1 = provider1.CreateScope())
                {
                    var vm1 = scope1.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                    vm1.InitializeWindow(restoreSession: false);

                    vm1.PinPath(betaReports);
                    vm1.PinPath(alphaReports);
                    vm1.RenamePinnedItem(alphaReports, "Alpha reports");
                    vm1.RenamePinnedItem(betaReports, "Beta reports");

                    vm1.UnpinPath(betaReports);
                    vm1.HasPendingPinUndo.Must().BeTrue();
                    vm1.UndoRemovePinCommand.Execute(null);

                    vm1.Dispose();
                }

                // Second session (restart): reload from the same persisted settings file.
                var services2 = HeadlessWindowServices.Create(tempRoot.FullName);
                services2.AddSingleton<ISettingsStore>(settingsStore);
                services2.AddSingleton<IQuickAccessProvider>(quickAccess);
                using var provider2 = services2.BuildServiceProvider(validateScopes: true);
                using var scope2 = provider2.CreateScope();
                var vm2 = scope2.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                var home2 = scope2.ServiceProvider.GetRequiredService<HomePageViewModel>();
                vm2.InitializeWindow(restoreSession: false);

                var pinned = vm2.SidebarItems.Where(i => i.Kind == SidebarItemKind.Pinned).ToArray();
                pinned.Length.Must().Be(2);
                pinned[0].Path.Must().Be(alphaReports);
                pinned[0].Title.Must().Be("Alpha reports");
                pinned[1].Path.Must().Be(betaReports);
                pinned[1].Title.Must().Be("Beta reports");

                var homePins = home2.Sections.Single(s => s.Id == "pins").Items
                    .Cast<HomeQuickAccessItem>()
                    .Where(i => i.IsManageable)
                    .ToArray();
                homePins.Length.Must().Be(2);
                homePins[0].Path.Must().Be(alphaReports);
                homePins[0].Title.Must().Be("Alpha reports");
                homePins[1].Path.Must().Be(betaReports);
                homePins[1].Title.Must().Be("Beta reports");

                vm2.Dispose();
            });

            // Verify both actual filesystem paths and contents are completely unchanged.
            Directory.Exists(alphaReports).Must().BeTrue();
            Directory.Exists(betaReports).Must().BeTrue();
            File.ReadAllText(alphaMarker).Must().Be("alpha");
            File.ReadAllText(betaMarker).Must().Be("beta");
            Directory.Exists(Path.Combine(tempRoot.FullName, "alpha", "Alpha reports")).Must().BeFalse();
            Directory.Exists(Path.Combine(tempRoot.FullName, "beta", "Beta reports")).Must().BeFalse();
        }
        finally
        {
            tempRoot.Delete(recursive: true);
        }
    }

    private sealed class EmptyQuickAccessProvider(string homePath) : IQuickAccessProvider
    {
        public string? GetPath(KnownFolderKind folder) => folder == KnownFolderKind.Home ? homePath : null;

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() => [];
    }

    private sealed class SampleFavouriteLocations : IQuickAccessProvider, IVolumeProvider, IFileSystemProvider
    {
        public const string AlphaReportsPath = @"C:\Studio\Alpha\Reports";
        public const string BetaReportsPath = @"C:\Studio\Beta\Reports";
        public const string MissingArchivePath = @"C:\Studio\Archived";

        private static readonly DateTime Stamp = new(2026, 1, 12, 11, 30, 0, DateTimeKind.Utc);

        public string GetPath(KnownFolderKind folder) => $@"C:\Studio\{folder}";

        public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults() =>
        [
            (KnownFolderKind.Documents, GetPath(KnownFolderKind.Documents), "Documents"),
            (KnownFolderKind.Pictures, MissingArchivePath, "Archived")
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

        public int UiThreadId { get; set; }
        public bool ProbedMissingPathOnUiThread { get; private set; }

        public bool DirectoryExists(string path)
        {
            if (!PathUtilities.PathsEqual(path, MissingArchivePath))
                return true;
            if (Environment.CurrentManagedThreadId == UiThreadId)
                ProbedMissingPathOnUiThread = true;
            return false;
        }

        public bool FileExists(string path) => true;
    }
}
