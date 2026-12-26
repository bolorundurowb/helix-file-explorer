using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class NestedArchiveBrowsingTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void NestedArchiveBrowsing_shouldRenderBannerAndAllowSelectiveExtraction(ThemeMode theme)
    {
        var fakeArchive = new FakeNestedArchiveProvider();
        var fakeDialogs = new FakeArchiveDialogService
        {
            PickedFolder = Path.Combine(Path.GetTempPath(), "helix-extract-target"),
            PasswordResponse = "secret-pass"
        };

        var captured = HeadlessScreenshot.Capture(
            $"NestedArchive-{theme}-1100-after",
            new PixelSize(1100, 680),
            theme,
            services =>
            {
                services.AddSingleton<IArchiveProvider>(fakeArchive);
                services.AddScoped<IUserDialogService>(_ => fakeDialogs);
            },
            async (window, vm) =>
            {
                var pane = vm.SelectedTab!.LeftPane;
                var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(fakeArchive.HostArchivePath, "sub/inner.zip"));
                pane.NavigateTo(nestedRoot);
                await pane.RefreshAsync();

                pane.IsArchive.Must().BeTrue();
                pane.ArchiveBannerTitle.Must().Be($"Nested archive (depth 1 of {ArchiveBudgets.Default.MaxNestingDepth})");
                pane.Entries.Count.Must().Be(2);

                var selected = pane.Entries.Single(e => e.Name == "report.txt");
                pane.UpdateSelection([selected]);
                window.UpdateLayout();

                pane.ArchiveBannerSummary.Must().Be("1 selected · extract or drag out");
                var banner = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ArchiveContextBanner");
                banner.IsVisible.Must().BeTrue();

                await pane.ExtractToCommand.ExecuteAsync(null);
                fakeArchive.LastExtractedPaths.Count.Must().Be(1);
                fakeArchive.LastExtractedPaths[0].Must().Be(selected.FullPath);
                fakeArchive.LastDestinationDirectory.Must().Be(fakeDialogs.PickedFolder);

                var dragged = await pane.ResolvePhysicalPathsAsync([selected.FullPath]);
                dragged.Count.Must().Be(1);
                File.Exists(dragged[0]).Must().BeTrue();

                // Verify password callback works without retaining secrets across calls.
                var firstPrompt = await fakeArchive.LastOptions!.PasswordProvider!(
                    new ArchivePasswordRequest("inner.zip", nestedRoot, IsRetry: false),
                    CancellationToken.None);
                var secondPrompt = await fakeArchive.LastOptions!.PasswordProvider!(
                    new ArchivePasswordRequest("inner.zip", nestedRoot, IsRetry: false),
                    CancellationToken.None);
                firstPrompt.Must().Be("secret-pass");
                secondPrompt.Must().Be("secret-pass");
                fakeDialogs.PasswordPromptCount.Must().Be(2);
            });

        output.WriteLine($"CAPTURED: {captured}");
        File.Exists(captured).Must().BeTrue();
    }

    [Fact]
    public void ArchiveSearch_shouldQueryArchiveProviderForMemberNamesAndContents()
    {
        var fakeArchive = new FakeNestedArchiveProvider();

        HeadlessScreenshot.Capture(
            "NestedArchiveSearch-Light-1100-after",
            new PixelSize(1100, 680),
            ThemeMode.Light,
            services =>
            {
                services.AddSingleton<IArchiveProvider>(fakeArchive);
            },
            async (_, vm) =>
            {
                var pane = vm.SelectedTab!.LeftPane;
                var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(fakeArchive.HostArchivePath, "sub/inner.zip"));
                pane.NavigateTo(nestedRoot);
                await pane.RefreshAsync();

                pane.OmnibarMode = OmnibarMode.Search;
                pane.FilterText = "needle";

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (fakeArchive.SearchCallCount == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(25);

                fakeArchive.SearchCallCount.Must().BeGreaterThanOrEqualTo(1);
                fakeArchive.LastSearchQuery.Must().Be("needle");
            });
    }

    [Fact]
    public void ExternalDragPayloadBuilder_shouldBuildTransferForExtractedArchiveMember()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempFile = Path.Combine(Path.GetTempPath(), $"helix-drag-{Guid.NewGuid():N}.txt");
        File.WriteAllText(tempFile, "drag payload");
        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var window = new Window { Width = 300, Height = 200 };
                window.Show();
                try
                {
                    var builder = new AvaloniaExternalFileDragPayloadBuilder(
                        NullLogger<AvaloniaExternalFileDragPayloadBuilder>.Instance);
                    var transfer = await builder.BuildAsync(window.StorageProvider, [tempFile]);
                    transfer.Must().NotBeNull();
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    private sealed class FakeNestedArchiveProvider : IArchiveProvider, IDisposable
    {
        private readonly string _tempDir;
        private readonly string _extractedFile;

        public FakeNestedArchiveProvider()
        {
            _tempDir = Directory.CreateTempSubdirectory("helix-fake-archive-").FullName;
            HostArchivePath = Path.Combine(_tempDir, "outer.zip");
            File.WriteAllBytes(HostArchivePath, []);
            _extractedFile = Path.Combine(_tempDir, "report.txt");
            File.WriteAllText(_extractedFile, "nested report");
        }

        public string HostArchivePath { get; }
        public IReadOnlyList<string> LastExtractedPaths { get; private set; } = [];
        public string? LastDestinationDirectory { get; private set; }
        public ArchiveOperationOptions? LastOptions { get; private set; }
        public int SearchCallCount { get; private set; }
        public string? LastSearchQuery { get; private set; }

        public bool IsArchiveFile(string path) => ArchivePath.HasArchiveExtension(path);

        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default)
            => EnumerateAsync(virtualPath, options: null, token);

        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(
            string virtualPath,
            ArchiveOperationOptions? options,
            CancellationToken token = default)
        {
            LastOptions = options;
            var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(HostArchivePath, "sub/inner.zip"));
            IReadOnlyList<FileSystemEntry> entries =
            [
                new(ArchivePath.Combine(nestedRoot, "report.txt"), "report.txt", false, 2048, DateTime.UtcNow, ".txt"),
                new(ArchivePath.Combine(nestedRoot, "notes.md"), "notes.md", false, 512, DateTime.UtcNow, ".md")
            ];
            return ValueTask.FromResult(entries);
        }

        public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
            => ExtractEntryAsync(virtualPath, options: null, token);

        public ValueTask<string?> ExtractEntryAsync(
            string virtualPath,
            ArchiveOperationOptions? options,
            CancellationToken token = default)
        {
            LastOptions = options;
            return ValueTask.FromResult<string?>(_extractedFile);
        }

        public ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask<ArchiveExtractionResult> ExtractVirtualEntriesAsync(
            IReadOnlyList<string> virtualPaths,
            string destinationDirectory,
            ArchiveOperationOptions? options,
            CancellationToken token = default)
        {
            LastExtractedPaths = virtualPaths;
            LastDestinationDirectory = destinationDirectory;
            LastOptions = options;
            return ValueTask.FromResult(new ArchiveExtractionResult([_extractedFile], 0, 0));
        }

        public ValueTask<ArchiveSearchResult> SearchAsync(
            string virtualRootPath,
            string query,
            ArchiveSearchOptions? options = null,
            CancellationToken token = default)
        {
            SearchCallCount++;
            LastSearchQuery = query;
            var entry = new FileSystemEntry(
                ArchivePath.Combine(virtualRootPath, "report.txt"),
                "report.txt",
                false,
                2048,
                DateTime.UtcNow,
                ".txt");
            var item = new SearchMatchItem(
                entry,
                new SearchMatchContext("contains needle token", 2, [], virtualRootPath));
            return ValueTask.FromResult(new ArchiveSearchResult([item], 2, 0, false));
        }

        public void CleanupExtractedFiles() { }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FakeArchiveDialogService : IUserDialogService
    {
        public string? PickedFolder { get; set; }
        public string? PasswordResponse { get; set; }
        public int PasswordPromptCount { get; private set; }

        public Task<bool?> ChoosePasteFormatAsync(string extension) => Task.FromResult<bool?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null, string? cancelLabel = null, bool destructive = false) => Task.FromResult(true);
        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;
        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => Task.CompletedTask;
        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll) => Task.FromResult<FileConflictResolution?>(null);
        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title, string? initialPath = null, CancellationToken cancellationToken = default) => Task.FromResult(PickedFolder);
        public Task<string?> PromptPasswordAsync(string title, string message, string? confirmLabel = null, CancellationToken cancellationToken = default)
        {
            PasswordPromptCount++;
            return Task.FromResult(PasswordResponse);
        }
    }
}
