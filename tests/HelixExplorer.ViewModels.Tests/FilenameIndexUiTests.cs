using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class FilenameIndexUiTests
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 840, "compact-dark")]
    public void Settings_shouldRenderAndControlIndexedSearch(ThemeMode theme, int width, string label)
    {
        var output = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");
        void Save(string path, string scenario)
        {
            if (output is not null)
                File.Copy(path, Path.Combine(output, $"{scenario}-{label}-{width}-after.png"), true);
        }

        var source = new SampleIndex();
        var direct = new SampleDirectFileSystem();
        var after = HeadlessScreenshot.Capture($"IndexScope-{label}", new PixelSize(width, 720), theme,
            services =>
            {
                services.AddSingleton<IFilenameIndexSource>(source);
                services.AddSingleton<IFileSystemProvider>(direct);
            }, async (window, vm) =>
            {
                var pane = vm.ActivePane!;
                pane.NavigateTo(@"C:\Work");
                await pane.RefreshAsync();
                pane.EnterFilterMode();
                window.UpdateLayout();
                var scope = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ScopeIndexedButton");
                scope.IsEnabled.Must().BeFalse();

                vm.OpenSettingsCommand.Execute(null);
                window.UpdateLayout();
                var settings = window.GetVisualDescendants().OfType<SettingsPage>().Single(page => page.IsEffectivelyVisible);
                var settingsVm = (SettingsPageViewModel)settings.DataContext!;
                settingsVm.SelectSection(settingsVm.Sections.Single(section => section.Key == "search"));
                window.UpdateLayout();
                var indexPanel = settings.FindControl<StackPanel>("IndexSettingsPanel")!;
                settings.FindControl<Button>("EnableIndexButton")!.Classes.Contains("primary").Must().BeTrue();
                indexPanel.GetVisualDescendants().OfType<Button>().All(button => button.Classes.Contains("action")).Must().BeTrue();
                Save(HeadlessScreenshot.SaveFrame(window, $"IndexDisabled-{label}"), "IndexDisabled");

                await vm.FilenameIndex.ConfigureAsync(new FilenameIndexConfiguration(false, false,
                    [@"C:\Work", @"C:\Archive"], [@"C:\Work\Private"]));
                await settingsVm.ToggleIndexCommand.ExecuteAsync(null);
                await source.ScanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Save(HeadlessScreenshot.SaveFrame(window, $"IndexBuilding-{label}"), "IndexBuilding");
                source.ReleaseScan();
                await WaitReadyAsync(vm.FilenameIndex);
                settingsVm.IndexEnabled.Must().BeTrue();
                settingsVm.IndexCoverage.Must().Contain("1 of 2");
                window.UpdateLayout();
                indexPanel.GetVisualDescendants().OfType<Button>().All(button => button.Classes.Contains("action")).Must().BeTrue();
                settings.FindControl<Button>("EnableIndexButton")!.Classes.Contains("primary").Must().BeFalse();
                Save(HeadlessScreenshot.SaveFrame(window, $"IndexSettings-{label}"), "IndexSettings");

                var settingsTab = vm.SelectedTab;
                vm.SelectedTab = vm.Tabs.Single(tab => tab.ActivePane == pane);
                pane.EnterFilterMode();
                pane.SelectIndexedScopeCommand.Execute(null);
                pane.FilterText = "*.txt";
                await WaitForSearchAsync(pane);
                pane.Entries.Select(entry => entry.Name).ToHashSet().SetEquals(new[] { "Design notes.txt", "Timeline.txt", "Archive.txt" }).Must().BeTrue();
                direct.Searches.Must().Contain(@"C:\Archive");
                vm.SelectedTab = settingsTab;
                await settingsVm.ToggleIndexPauseCommand.ExecuteAsync(null);
                settingsVm.IndexPaused.Must().BeTrue();
                Save(HeadlessScreenshot.SaveFrame(window, $"IndexPaused-{label}"), "IndexPaused");
                await settingsVm.ToggleIndexPauseCommand.ExecuteAsync(null);
                await WaitReadyAsync(vm.FilenameIndex);

                await settingsVm.RemoveIndexRootCommand.ExecuteAsync(@"C:\Archive");
                await WaitReadyAsync(vm.FilenameIndex);
                await settingsVm.RemoveIndexExclusionCommand.ExecuteAsync(@"C:\Work\Private");
                await WaitReadyAsync(vm.FilenameIndex);

                vm.SelectedTab = vm.Tabs.Single(tab => tab.ActivePane == pane);
                pane.EnterFilterMode();
                pane.SelectIndexedScopeCommand.Execute(null);
                pane.SearchScope.Must().Be(SearchScopeKind.IndexedSystem);
                pane.FilterText = "*.txt";
                await WaitForSearchAsync(pane);
                pane.Entries.Select(entry => entry.Name).ToHashSet().SetEquals(new[] { "Design notes.txt", "Timeline.txt" }).Must().BeTrue();
            });
        Save(after, "IndexScope");
    }

    private static async Task WaitForSearchAsync(PaneViewModel pane)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (pane.IsSearchStreaming && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        pane.IsSearchStreaming.Must().BeFalse();
    }

    private static async Task WaitReadyAsync(FilenameIndex index)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (index.Status.All(root => root.State != FilenameIndexState.Ready) && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        index.Status.Any(root => root.State == FilenameIndexState.Ready).Must().BeTrue();
    }

    private sealed class SampleDirectFileSystem : IFileSystemProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Searches { get; } = new();
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken token = default)
            => ValueTask.FromResult(new DirectoryListing(path, []));
        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken token = default)
        {
            Searches.Enqueue(path);
            return ValueTask.FromResult(path.EndsWith("Archive", StringComparison.Ordinal)
                ? new SearchResult([new FileSystemEntry(Path.Combine(path, "Archive.txt"), "Archive.txt", false, 3072, DateTime.UtcNow, ".txt")], false)
                : new SearchResult([
                    new FileSystemEntry(Path.Combine(path, "Design notes.txt"), "Design notes.txt", false, 1024, DateTime.UtcNow, ".txt"),
                    new FileSystemEntry(Path.Combine(path, "Timeline.txt"), "Timeline.txt", false, 2048, DateTime.UtcNow, ".txt")], false));
        }
        public string ResolvePath(string path) => path;
        public bool DirectoryExists(string path) => true;
        public bool FileExists(string path) => true;
    }

    private sealed class SampleIndex : IFilenameIndexSource
    {
        private readonly ManualResetEventSlim _release = new(false);
        public TaskCompletionSource ScanStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ReleaseScan() => _release.Set();
        public bool Supports(string root) => root.EndsWith("Work", StringComparison.Ordinal);
        public IDisposable Watch(string root, Action<string?> changed) => new Watcher();
        public IEnumerable<IndexedFile> Enumerate(string root, string path, bool includeSelf, Func<string, bool> excluded, CancellationToken token)
        {
            ScanStarted.TrySetResult();
            _release.Wait(token);
            yield return new IndexedFile(new FileSystemEntry(Path.Combine(root, "Design notes.txt"), "Design notes.txt", false, 1024, DateTime.UtcNow, ".txt"), false);
            yield return new IndexedFile(new FileSystemEntry(Path.Combine(root, "Timeline.txt"), "Timeline.txt", false, 2048, DateTime.UtcNow, ".txt"), false);
        }
        private sealed class Watcher : IDisposable { public void Dispose() { } }
    }
}
