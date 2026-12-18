using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class RetryFailedOperationTests
{
    [Fact]
    public async Task RetryFailedOperationCoreAsync_shouldSubmitOnlyEligibleFailedSourcesAndReconcileTotals()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"helix-retry-test-{Guid.NewGuid():N}");
        var srcDir = Path.Combine(tempDir, "src");
        var dstDir = Path.Combine(tempDir, "dst");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        try
        {
            var files = Enumerable.Range(1, 5)
                .Select(i => Path.Combine(srcDir, $"file-{i}.txt"))
                .ToList();
            foreach (var file in files)
                await File.WriteAllTextAsync(file, $"content-{Path.GetFileName(file)}");

            // Files 1-3 succeeded initially; files 4 and 5 failed.
            // Before retrying, a conflicting file appears at dst/file-5.txt.
            await File.WriteAllTextAsync(Path.Combine(dstDir, "file-5.txt"), "existing-dest");

            var fakeOps = new RecordingFileOperationService();
            var fakeDialogs = new ConflictPromptDialogService(FileConflictChoice.Replace);

            var services = HeadlessWindowServices.Create(tempDir);
            services.AddSingleton<IFileOperationService>(fakeOps);
            services.AddScoped<IUserDialogService>(_ => fakeDialogs);
            using var provider = services.BuildServiceProvider(validateScopes: true);

            using var scope = provider.CreateScope();
            var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
            var history = scope.ServiceProvider.GetRequiredService<IFileOperationHistory>();

            var initialResult = new FileOperationResult(
                Succeeded: 3,
                Skipped: 0,
                Failed: 2,
                Failures:
                [
                    new FileOperationFailure(files[3], "The file is locked by another process"),
                    new FileOperationFailure(files[4], "Network destination unavailable"),
                ])
            {
                Changes =
                [
                    new FileOperationChange(files[0], Path.Combine(dstDir, "file-1.txt")),
                    new FileOperationChange(files[1], Path.Combine(dstDir, "file-2.txt")),
                    new FileOperationChange(files[2], Path.Combine(dstDir, "file-3.txt")),
                ],
            };

            var retryRequest = FileOperationRetryPlanner.BuildRequest(
                FileOperationKind.Copy,
                files,
                dstDir,
                initialResult);

            vm.OperationReporter.CompletePartial(
                FileOperationKind.Copy,
                3,
                2,
                "3 completed, 2 failed.",
                [
                    "file-4.txt: The file is locked by another process",
                    "file-5.txt: Network destination unavailable",
                ],
                dstDir,
                canUndo: true,
                retryRequest: retryRequest);

            var failedEntry = vm.OperationReporter.Completed[0];
            failedEntry.CanRetryFailed.Must().BeTrue();
            failedEntry.RetryLabel.Must().Be("Retry failed (2)");

            var reconciled = await vm.RetryFailedOperationCoreAsync(failedEntry);

            reconciled.Must().NotBeNull();
            fakeOps.SubmittedCopySources.Count.Must().Be(1);
            fakeOps.SubmittedCopySources[0].Count.Must().Be(2);
            fakeOps.SubmittedCopySources[0][0].Must().Be(files[3]);
            fakeOps.SubmittedCopySources[0][1].Must().Be(files[4]);
            fakeDialogs.ConflictPromptCount.Must().Be(1);
            reconciled!.TotalCount.Must().Be(5);
            reconciled.SucceededCount.Must().Be(5);
            reconciled.FailedCount.Must().Be(0);
            history.CanUndo.Must().BeTrue();
            vm.OperationReporter.Completed.Count.Must().Be(1);
            vm.OperationReporter.Completed[0].Succeeded.Must().BeTrue();
            vm.OperationReporter.Completed[0].CanRetryFailed.Must().BeFalse();
            vm.OperationReporter.Completed[0].OutcomeSummaryText.Must().Be("5 succeeded");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 1200, "dark")]
    [InlineData(ThemeMode.Light, 840, "compact")]
    public void StatusCentreFlyout_shouldRenderRetryFailedBreakdown(ThemeMode theme, int width, string label)
    {
        var outDir = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");

        var saved = HeadlessScreenshot.Capture(
            $"StatusCentreRetry-{label}-after",
            new Avalonia.PixelSize(width, 720),
            theme,
            _ => { },
            (_, vm) =>
            {
                var retryReq = new FileOperationRetryRequest(
                    FileOperationKind.Move,
                    @"D:\Archive\2026-Q4",
                    [
                        new FileOperationItemOutcome(@"C:\Work\report-1.pdf", @"D:\Archive\2026-Q4\report-1.pdf", FileOperationItemStatus.Succeeded),
                        new FileOperationItemOutcome(@"C:\Work\report-2.pdf", @"D:\Archive\2026-Q4\report-2.pdf", FileOperationItemStatus.Succeeded),
                        new FileOperationItemOutcome(@"C:\Work\report-3.pdf", @"D:\Archive\2026-Q4\report-3.pdf", FileOperationItemStatus.Succeeded),
                        new FileOperationItemOutcome(@"C:\Work\budget.xlsx", @"D:\Archive\2026-Q4\budget.xlsx", FileOperationItemStatus.Failed, "File is open in another application"),
                        new FileOperationItemOutcome(@"C:\Work\slides.pptx", @"D:\Archive\2026-Q4\slides.pptx", FileOperationItemStatus.Failed, "Destination path locked"),
                    ]);

                vm.OperationReporter.CompletePartial(
                    FileOperationKind.Move,
                    3,
                    2,
                    "3 completed, 2 failed.",
                    [
                        "budget.xlsx: File is open in another application",
                        "slides.pptx: Destination path locked",
                    ],
                    @"D:\Archive\2026-Q4",
                    canUndo: true,
                    retryRequest: retryReq);

                vm.OperationReporter.Completed[0].ToggleErrorDetailsCommand.Execute(null);

                var reconciledReq = new FileOperationRetryRequest(
                    FileOperationKind.Copy,
                    @"E:\Backup\Photos",
                    [
                        new FileOperationItemOutcome(@"C:\Photos\img-01.jpg", @"E:\Backup\Photos\img-01.jpg", FileOperationItemStatus.Succeeded),
                        new FileOperationItemOutcome(@"C:\Photos\img-02.jpg", @"E:\Backup\Photos\img-02.jpg", FileOperationItemStatus.Succeeded),
                        new FileOperationItemOutcome(@"C:\Photos\img-03.jpg", @"E:\Backup\Photos\img-03.jpg", FileOperationItemStatus.Skipped, "Skipped"),
                    ]);
                vm.OperationReporter.Complete(
                    FileOperationKind.Copy,
                    2,
                    "Retry complete: 2 succeeded, 1 skipped.",
                    @"E:\Backup\Photos",
                    canUndo: true,
                    retryRequest: reconciledReq);

                vm.ToggleStatusCentreCommand.Execute(null);
                return Task.CompletedTask;
            });

        File.Exists(saved).Must().BeTrue();
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.Copy(saved, Path.Combine(outDir, $"StatusCentreRetry-{width}-{label}-after.png"), overwrite: true);
        }
    }

    private sealed class RecordingFileOperationService : IFileOperationService
    {
        public List<IReadOnlyList<string>> SubmittedCopySources { get; } = [];

        public async ValueTask<FileOperationResult> CopyAsync(
            IReadOnlyList<string> sources,
            string destination,
            IProgress<FileOperationProgress>? progress = null,
            IFileConflictResolver? conflicts = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
        {
            SubmittedCopySources.Add(sources.ToList());
            var changes = new List<FileOperationChange>();
            var skipped = 0;

            foreach (var src in sources)
            {
                var dest = Path.Combine(destination, Path.GetFileName(src));
                if (File.Exists(dest) && conflicts is not null)
                {
                    var decision = await conflicts.ResolveAsync(new FileConflictInfo(src, dest, IsDirectory: false));
                    if (decision == FileConflictChoice.Skip)
                    {
                        skipped++;
                        continue;
                    }
                }

                changes.Add(new FileOperationChange(src, dest));
            }

            return new FileOperationResult(changes.Count, skipped, 0, [])
            {
                Changes = changes,
            };
        }

        public ValueTask<FileOperationResult> MoveAsync(
            IReadOnlyList<string> sources,
            string destination,
            IProgress<FileOperationProgress>? progress = null,
            IFileConflictResolver? conflicts = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
            => CopyAsync(sources, destination, progress, conflicts, ct, control);

        public ValueTask<FileOperationResult> DeleteAsync(
            IReadOnlyList<string> paths,
            bool permanently,
            IProgress<FileOperationProgress>? progress = null,
            CancellationToken ct = default,
            IFileOperationControl? control = null)
            => ValueTask.FromResult(new FileOperationResult(paths.Count, 0, 0, []));

        public ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default)
            => ValueTask.FromResult(new FileOperationResult(1, 0, 0, []));

        public ValueTask<string> CreateFileAsync(
            string parentPath,
            ClipboardContent content,
            Func<string, Task<bool?>> chooseFormat,
            CancellationToken ct = default)
            => ValueTask.FromResult(Path.Combine(parentPath, "new.txt"));

        public ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => ValueTask.FromResult(Path.Combine(parentPath, name));

        public ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default)
            => ValueTask.FromResult<string?>(Path.Combine(parentPath, name));

        public ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default)
            => ValueTask.FromResult(true);

        public ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default)
            => ValueTask.FromResult(true);
    }

    private sealed class ConflictPromptDialogService(FileConflictChoice choice) : IUserDialogService
    {
        public int ConflictPromptCount { get; private set; }

        public Task<bool?> ChoosePasteFormatAsync(string extension) => Task.FromResult<bool?>(true);

        public Task<bool> ConfirmAsync(
            string title,
            string message,
            string? confirmLabel = null,
            string? cancelLabel = null,
            bool destructive = false)
            => Task.FromResult(true);

        public Task ShowErrorAsync(string title, string message) => Task.CompletedTask;

        public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => Task.CompletedTask;

        public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll)
        {
            ConflictPromptCount++;
            return Task.FromResult<FileConflictResolution?>(new FileConflictResolution(choice, ApplyToAll: false));
        }

        public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
    }
}
