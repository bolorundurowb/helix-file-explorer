using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ArchivePreviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void ArchivePreview_shouldInspectMembersAndClearWhenSelectionChanges(ThemeMode theme)
    {
        using var fixture = new ArchiveFixture();
        var path = HeadlessScreenshot.Capture($"ArchiveInspector-{theme}-1200-after", new PixelSize(1200, 680), theme, services =>
        {
            services.AddSingleton<IFileSystemProvider>(fixture);
            services.AddSingleton<IArchiveProvider, SharpCompressArchiveProvider>();
        }, async (window, vm) =>
        {
            var pane = vm.SelectedTab!.LeftPane;
            pane.NavigateTo(fixture.Root);
            await pane.RefreshAsync();
            var entry = pane.Entries.Single(e => e.Name == "Field notes.zip");
            var protectedEntry = pane.Entries.Single(e => e.Name == "Private.zip");
            var brokenEntry = pane.Entries.Single(e => e.Name == "Broken.zip");
            pane.UpdateSelection([entry]);
            vm.PreviewPane.PaneWidth = 360;
            vm.TogglePreviewPaneCommand.Execute(null);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            window.UpdateLayout();

            vm.PreviewPane.HasArchive.Must().BeTrue();
            var archive = vm.PreviewPane.ArchivePreview!;
            archive.Summary.Must().StartWith("5 entries");
            var control = window.GetVisualDescendants().OfType<ArchivePreviewControl>().Single(c => c.IsEffectivelyVisible);
            await SelectOverview(window, control, archive);
            output.WriteLine($"INSPECTOR: {HeadlessScreenshot.SaveFrame(window, $"ArchiveInspector-{theme}-1200-after")}");

            var preview = new FilePreviewWindow(vm.FilePreview, [entry.FullPath, protectedEntry.FullPath, brokenEntry.FullPath], 0, _ => { })
            {
                Width = 680,
                Height = 480,
            };
            try
            {
                preview.Show();
                var quick = preview.FindControl<ArchivePreviewControl>("ArchivePreview")!;
                await WaitFor(() => quick.IsVisible);
                var quickArchive = (ArchivePreviewViewModel)quick.DataContext!;
                await SelectOverview(preview, quick, quickArchive);
                output.WriteLine($"QUICK: {HeadlessScreenshot.SaveFrame(preview, $"ArchiveQuickLook-{theme}-680-after")}");

                preview.Width = 460;
                preview.UpdateLayout();
                output.WriteLine($"COMPACT: {HeadlessScreenshot.SaveFrame(preview, $"ArchiveQuickLookCompact-{theme}-460-after")}");

                var next = preview.FindControl<Button>("NextFile")!;
                next.Focus().Must().BeTrue();
                preview.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                preview.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                await WaitFor(() => quick.IsVisible && quick.DataContext is ArchivePreviewViewModel newArchive
                    && !ReferenceEquals(newArchive, quickArchive));
                quickArchive.Document.Must().BeNull();
                var lockedArchive = (ArchivePreviewViewModel)quick.DataContext!;
                var lockedTree = quick.FindControl<TreeView>("EntryTree")!;
                lockedTree.SelectedItem = lockedArchive.Entries.Single();
                lockedArchive.StatusNote.Must().Contain("password protected");
                output.WriteLine($"LOCKED: {HeadlessScreenshot.SaveFrame(preview, $"ArchiveLocked-{theme}-460-after")}");

                next.Focus().Must().BeTrue();
                preview.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                preview.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                await WaitFor(() => preview.FindControl<Button>("OpenFileButton")!.IsVisible);
                quick.DataContext.Must().BeNull();
                output.WriteLine($"INVALID: {HeadlessScreenshot.SaveFrame(preview, $"ArchiveInvalid-{theme}-460-after")}");
            }
            finally
            {
                preview.Close();
            }

            // Replacing the inspector selection must cancel any member work and remove the old tree.
            vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Bottom);
            vm.PreviewPane.PaneHeight = 360;
            window.UpdateLayout();
            var bottomControl = window.GetVisualDescendants().OfType<ArchivePreviewControl>()
                .Single(item => item.Name == "BottomArchivePreview");
            bottomControl.IsEffectivelyVisible.Must().BeTrue();
            await SelectOverview(window, bottomControl, archive);
            output.WriteLine($"BOTTOM: {HeadlessScreenshot.SaveFrame(window, $"ArchiveInspectorBottom-{theme}-1200-after")}");
            vm.PreviewPane.SetPlacementCommand.Execute(PreviewPanePlacement.Right);
            window.Width = 820;
            window.UpdateLayout();
            output.WriteLine($"COMPACT INSPECTOR: {HeadlessScreenshot.SaveFrame(window, $"ArchiveInspectorCompact-{theme}-820-after")}");
            window.Width = 1200;
            window.UpdateLayout();

            pane.UpdateSelection([protectedEntry]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            archive.Document.Must().BeNull();
            vm.PreviewPane.ArchivePreview!.Entries.Single().IsEncrypted.Must().BeTrue();

            pane.UpdateSelection([brokenEntry]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            vm.PreviewPane.ArchivePreview.Must().BeNull();
            vm.PreviewPane.IsUnavailable.Must().BeTrue();
            fixture.GetFileNames().Must().HaveCount(3);
            pane.UpdateSelection([entry]);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            await SelectOverview(window, control, vm.PreviewPane.ArchivePreview!);
        });
        output.WriteLine($"INSPECTOR FINAL: {path}");
    }

    [Fact]
    public void ArchivePreview_shouldCancelInFlightMemberWhenArchiveChanges()
    {
        using var fixture = new ArchiveFixture();
        using var profile = new TemporaryProfile();
        var archiveProvider = new BlockingArchiveProvider();

        HeadlessSession.RunOnUiThread(async () =>
        {
            var services = HeadlessWindowServices.Create(profile.Root);
            services.AddSingleton<IFileSystemProvider>(fixture);
            services.AddSingleton<IArchiveProvider>(archiveProvider);
            using var provider = services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();
            var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
            vm.InitializeWindow(restoreSession: false);
            var pane = vm.SelectedTab!.LeftPane;
            pane.NavigateTo(fixture.Root);
            await pane.RefreshAsync();
            var entry = pane.Entries.Single(e => e.Name == "Field notes.zip");
            var replacement = pane.Entries.Single(e => e.Name == "Private.zip");
            pane.UpdateSelection([entry]);
            vm.TogglePreviewPaneCommand.Execute(null);
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            var original = vm.PreviewPane.ArchivePreview!;
            original.SelectedMember = original.Entries.Single(node => node.Name == "Read me.txt");
            await archiveProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            pane.UpdateSelection([replacement]);
            await original.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.PreviewPane.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));

            archiveProvider.WasCancelled.Task.IsCompletedSuccessfully.Must().BeTrue();
            original.Document.Must().BeNull();
            vm.PreviewPane.ArchivePreview!.Entries.Single().Name.Must().Be("secret.txt");
            return true;
        });
    }

    private sealed class TemporaryProfile : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("helix-archive-test-profile-").FullName;
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class BlockingArchiveProvider : IArchiveProvider
    {
        private readonly SharpCompressArchiveProvider _inner = new(NullLogger<SharpCompressArchiveProvider>.Instance);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WasCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsArchiveFile(string path) => _inner.IsArchiveFile(path);
        public ArchivePreviewListing InspectPreview(byte[] data, string path, CancellationToken token = default)
            => _inner.InspectPreview(data, path, token);

        public ArchiveMemberPreview ReadPreviewMember(byte[] data, string path, int entryIndex, int maximumBytes, CancellationToken token = default)
        {
            Started.SetResult();
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                WasCancelled.SetResult();
            token.ThrowIfCancellationRequested();
            return _inner.ReadPreviewMember(data, path, entryIndex, maximumBytes, token);
        }

        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default)
            => _inner.EnumerateAsync(virtualPath, token);
        public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
            => throw new InvalidOperationException("Preview must never extract.");
        public ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default)
            => throw new InvalidOperationException("Preview must never create an archive.");
        public ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default)
            => throw new InvalidOperationException("Preview must never extract.");
        public ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default)
            => throw new InvalidOperationException("Preview must never extract.");
        public void CleanupExtractedFiles() { }
    }

    private static async Task SelectOverview(Window window, ArchivePreviewControl control, ArchivePreviewViewModel archive)
    {
        window.UpdateLayout();
        var tree = control.FindControl<TreeView>("EntryTree")!;
        var folder = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(item => item.DataContext is ArchivePreviewNode node && node.Name == "Documentation");
        folder.Focus(NavigationMethod.Tab).Must().BeTrue();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        window.UpdateLayout();
        folder.IsExpanded.Must().BeTrue();

        var overview = archive.Entries.Single(node => node.Name == "Documentation").Children.Single(node => node.Name == "Overview.md");
        var item = tree.GetVisualDescendants().OfType<TreeViewItem>().Single(container => ReferenceEquals(container.DataContext, overview));
        item.Focus(NavigationMethod.Tab).Must().BeTrue();
        item.BringIntoView();
        var point = item.TranslatePoint(new Point(30, item.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        await archive.PendingLoad.WaitAsync(TimeSpan.FromSeconds(5));
        archive.SelectedMember.Must().Be(overview);
        archive.Document!.RawText.Must().Contain("Field notes");
        window.UpdateLayout();
    }

    private static async Task WaitFor(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
            await Task.Delay(20, timeout.Token);
    }

    private sealed class ArchiveFixture : IFileSystemProvider, IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("helix-archive-preview-").FullName;

        public ArchiveFixture()
        {
            using (var archive = ZipFile.Open(Path.Combine(Root, "Field notes.zip"), ZipArchiveMode.Create))
            {
                AddEntry(archive, "Documentation/Overview.md", "# Field notes\n\nA weekend survey of coastal vegetation.\n\n- Site A: lagoon\n- Site B: dunes\n");
                AddEntry(archive, "Documentation/Checklist.txt", "Map\nNotebook\nCamera\n");
                AddEntry(archive, "Survey/Measurements.csv", "Site,Height,Count\nLagoon,0.4,12\nDunes,0.8,24\n");
                AddEntry(archive, "Survey/Locations.json", "{\"sites\":[\"Lagoon\",\"Dunes\"]}");
                AddEntry(archive, "Read me.txt", "Field notes collected in December.\n");
            }

            // A real ZipCrypto member generated with zip -P fixture, kept in memory to avoid external test tools.
            File.WriteAllBytes(Path.Combine(Root, "Private.zip"), Convert.FromBase64String("UEsDBAoACQAAAE+elV3M+XgVGQAAAA0AAAAKAAAAc2VjcmV0LnR4dOYXJu7PAnC/Vchxn2eBvU4fdEDlb4OO9+1QSwcIzPl4FRkAAAANAAAAUEsBAh4DCgAJAAAAT56VXcz5eBUZAAAADQAAAAoAAAAAAAAAAQAAAKSBAAAAAHNlY3JldC50eHRQSwUGAAAAAAEAAQA4AAAAUQAAAAAA"));
            File.WriteAllText(Path.Combine(Root, "Broken.zip"), "not an archive");
        }

        private static void AddEntry(ZipArchive archive, string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }

        public IReadOnlyList<string> GetFileNames() => Directory.GetFiles(Root);

        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        {
            var entries = GetFileNames().Select(name =>
            {
                FileInfo file = new(name);
                return new FileSystemEntry(file.FullName, file.Name, false, file.Length,
                    new DateTime(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc), file.Extension);
            }).ToArray();
            return ValueTask.FromResult(new DirectoryListing(path, entries));
        }

        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
        public string ResolvePath(string path) => path;
        public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
