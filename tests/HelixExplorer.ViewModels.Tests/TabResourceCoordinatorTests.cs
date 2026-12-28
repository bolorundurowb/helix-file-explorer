using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class TabResourceCoordinatorTests(ITestOutputHelper output)
{
    private sealed class NoOpDelayScheduler : IDelayScheduler
    {
        public IDisposable Schedule(TimeSpan delay, Action callback) => new NoOpDisposable();

        private sealed class NoOpDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class SynchronousLocalFileSystem : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!Directory.Exists(path))
                return ValueTask.FromResult(new DirectoryListing(path, []));

            var entries = new List<FileSystemEntry>();
            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                var info = new DirectoryInfo(dir);
                entries.Add(new FileSystemEntry(
                    info.FullName,
                    info.Name,
                    IsDirectory: true,
                    SizeBytes: 0,
                    ModifiedUtc: info.LastWriteTimeUtc,
                    Extension: string.Empty));
            }

            foreach (var file in Directory.EnumerateFiles(path))
            {
                var info = new FileInfo(file);
                entries.Add(new FileSystemEntry(
                    info.FullName,
                    info.Name,
                    IsDirectory: false,
                    SizeBytes: info.Length,
                    ModifiedUtc: info.LastWriteTimeUtc,
                    Extension: info.Extension));
            }

            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => Path.GetFullPath(path);

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public bool FileExists(string path) => File.Exists(path);
    }

    private static (ServiceProvider Root, IServiceScope Scope, MainWindowViewModel WindowVm, Func<DateTimeOffset> AdvanceClock)
        CreateWindowGraph(string isolatedProfileDir)
    {
        var now = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        var services = HeadlessWindowServices.Create(isolatedProfileDir);
        services.AddSingleton<IFileSystemProvider, SynchronousLocalFileSystem>();
        services.AddSingleton<IDelayScheduler, NoOpDelayScheduler>();
        services.AddSingleton<Func<DateTimeOffset>>(() => now);

        var root = services.BuildServiceProvider(validateScopes: true);
        var scope = root.CreateScope();
        var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
        vm.InitializeWindow(restoreSession: false);
        return (root, scope, vm, () =>
        {
            now = now.AddMinutes(20);
            return now;
        });
    }

    private static async Task<TabViewModel> OpenFolderTabAsync(MainWindowViewModel vm, string path)
    {
        vm.NewTabCommand.Execute(null);
        var tab = vm.SelectedTab!;
        tab.LeftPane.NavigateTo(path);
        await tab.LeftPane.RefreshAsync();
        return tab;
    }

    [Fact]
    public void ReclaimIdleTabs_shouldReleaseResourcesAndRestoreFreshListingSelectionAndScroll_whenReactivated()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-tab-reclaim-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var activeDir = Path.Combine(tempRoot, "Active");
        var idleDir = Path.Combine(tempRoot, "Idle");
        var editingDir = Path.Combine(tempRoot, "Editing");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(activeDir);
        Directory.CreateDirectory(idleDir);
        Directory.CreateDirectory(editingDir);

        File.WriteAllText(Path.Combine(idleDir, "QuarterlyReport.txt"), "report");
        File.WriteAllText(Path.Combine(idleDir, "Notes.txt"), "notes");
        File.WriteAllText(Path.Combine(activeDir, "Index.txt"), "active");
        File.WriteAllText(Path.Combine(editingDir, "Draft.txt"), "draft");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var (root, scope, vm, advanceClock) = CreateWindowGraph(profileDir);
                try
                {
                    var idleTab = await OpenFolderTabAsync(vm, idleDir);
                    idleTab.LeftPane.SavedScrollOffset = 248.5;
                    var reportEntry = idleTab.LeftPane.Entries.First(e => e.Name == "QuarterlyReport.txt");
                    idleTab.LeftPane.SelectEntry(reportEntry, KeyModifiers.None);

                    var editingTab = await OpenFolderTabAsync(vm, editingDir);
                    var draftEntry = editingTab.LeftPane.Entries.First(e => e.Name == "Draft.txt");
                    editingTab.LeftPane.SelectEntry(draftEntry, KeyModifiers.None);
                    editingTab.LeftPane.BeginRenameCommand.Execute(null);

                    var activeTab = await OpenFolderTabAsync(vm, activeDir);

                    idleTab.RetainedEntryCount.Must().Be(2);
                    idleTab.ActiveWatcherCount.Must().Be(1);

                    // Advance past the default 15-minute threshold and run reclamation.
                    advanceClock();
                    var suspendedCount = vm.TabResources.ReclaimIdleTabs();

                    suspendedCount.Must().Be(1);
                    idleTab.IsSuspended.Must().BeTrue();
                    idleTab.RetainedEntryCount.Must().Be(0);
                    idleTab.RetainedVisualCount.Must().Be(0);
                    idleTab.ActiveWatcherCount.Must().Be(0);
                    idleTab.TabOpacity.Must().Be(0.72);
                    idleTab.PreviewPrimaryPath.TrimEnd('\\').Must().Be(idleDir.TrimEnd('\\'));
                    idleTab.PreviewSampleEntries.Contains("QuarterlyReport.txt").Must().BeTrue();

                    // Active tab and tab with active rename edit must never be reclaimed.
                    activeTab.IsSuspended.Must().BeFalse();
                    editingTab.IsSuspended.Must().BeFalse();

                    // Mutate filesystem while the idle tab is sleeping.
                    File.WriteAllText(Path.Combine(idleDir, "AddedWhileSleeping.txt"), "new");

                    double? restoredScroll = null;
                    idleTab.LeftPane.ScrollRestoreRequested += (_, y) => restoredScroll = y;

                    // Switch back to the sleeping tab and await transparent reactivation.
                    vm.SelectedTab = idleTab;
                    if (vm.PendingTabReactivation is { } reactivation)
                        await reactivation;

                    idleTab.IsSuspended.Must().BeFalse();
                    idleTab.TabOpacity.Must().Be(1.0);
                    idleTab.ActiveWatcherCount.Must().Be(1);
                    idleTab.LeftPane.Entries.Any(e => e.Name == "AddedWhileSleeping.txt").Must().BeTrue();
                    idleTab.LeftPane.SelectedEntries.Select(e => e.Name).Contains("QuarterlyReport.txt").Must().BeTrue();
                    restoredScroll.Must().Be(248.5);
                }
                finally
                {
                    vm.Dispose();
                    scope.Dispose();
                    root.Dispose();
                }

                return true;
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ShowTabPreview_shouldRespectPreferenceAndToggleCleanly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-tab-preview-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var folderDir = Path.Combine(tempRoot, "Folder");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(folderDir);
        File.WriteAllText(Path.Combine(folderDir, "DesignSpec.md"), "spec");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var (root, scope, vm, _) = CreateWindowGraph(profileDir);
                try
                {
                    var tab = await OpenFolderTabAsync(vm, folderDir);

                    vm.IsTabPreviewOpen.Must().BeFalse();
                    tab.HoverToolTip.Must().BeNull();
                    vm.ToggleActiveTabPreviewCommand.Execute(null);
                    vm.IsTabPreviewOpen.Must().BeTrue();
                    vm.PreviewedTab.Must().Be(tab);

                    vm.ShowTabPreviews = false;
                    vm.IsTabPreviewOpen.Must().BeFalse();
                    tab.HoverToolTip.Must().Be(tab.TabToolTip);

                    vm.ShowTabPreview(tab);
                    vm.IsTabPreviewOpen.Must().BeFalse();

                    vm.ShowTabPreviews = true;
                    tab.HoverToolTip.Must().BeNull();
                    vm.ShowTabPreview(tab);
                    vm.IsTabPreviewOpen.Must().BeTrue();

                    vm.HideTabPreview();
                    vm.IsTabPreviewOpen.Must().BeFalse();
                }
                finally
                {
                    vm.Dispose();
                    scope.Dispose();
                    root.Dispose();
                }

                return true;
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Light, 840)]
    public void TabPreviewCard_shouldRenderCleanlyInMainWindow(ThemeMode theme, int width)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-tab-shot-{Guid.NewGuid():N}");
        var projectDir = Path.Combine(tempRoot, "HelixDesign");
        var archiveDir = Path.Combine(tempRoot, "ReleaseNotes");
        Directory.CreateDirectory(projectDir);
        Directory.CreateDirectory(archiveDir);
        File.WriteAllText(Path.Combine(projectDir, "Architecture.md"), "architecture notes");
        File.WriteAllText(Path.Combine(projectDir, "ThemeTokens.axaml"), "theme tokens");
        File.WriteAllText(Path.Combine(projectDir, "Benchmarks.csv"), "benchmarks");
        File.WriteAllText(Path.Combine(archiveDir, "v3-roadmap.md"), "roadmap");
        File.WriteAllText(Path.Combine(archiveDir, "changelog-draft.md"), "changelog draft");

        var now = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        try
        {
            var finalPath = HeadlessScreenshot.Capture(
                $"TabPreviewActive-{theme}-{width}",
                new PixelSize(width, 680),
                theme,
                services =>
                {
                    services.AddSingleton<IFileSystemProvider, SynchronousLocalFileSystem>();
                    services.AddSingleton<IDelayScheduler, NoOpDelayScheduler>();
                    services.AddSingleton<Func<DateTimeOffset>>(() => now);
                },
                async (window, vm) =>
                {
                    var sleepingTab = await OpenFolderTabAsync(vm, archiveDir);
                    var activeTab = await OpenFolderTabAsync(vm, projectDir);
                    activeTab.ToggleDualPaneCommand.Execute(null);
                    activeTab.RightPane!.NavigateTo(archiveDir);
                    await activeTab.RightPane.RefreshAsync();

                    now = now.AddMinutes(20);
                    vm.TabResources.ReclaimIdleTabs();
                    sleepingTab.IsSuspended.Must().BeTrue();
                    var tabTitleTips = window.GetVisualDescendants().OfType<TextBlock>()
                        .Where(block => block.Name == "TabTitle")
                        .Select(ToolTip.GetTip)
                        .ToArray();
                    tabTitleTips.Must().NotBeEmpty();
                    tabTitleTips.Where(tip => tip is not null).Must().BeEmpty();

                    // Before: no preview overlay shown.
                    window.UpdateLayout();
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"TabPreviewBefore-{theme}-{width}"));

                    // Sleeping tab preview card anchored directly under the sleeping tab.
                    vm.ShowTabPreview(sleepingTab);
                    window.UpdateLayout();
                    output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"TabPreviewSleeping-{theme}-{width}"));

                    // Split active tab preview card anchored directly under the active tab.
                    vm.ShowTabPreview(activeTab);
                    window.UpdateLayout();
                });

            output.WriteLine(finalPath);
            File.Exists(finalPath).Must().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
