using Avalonia;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class FileOperationQueueUiTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 1200)]
    [InlineData(ThemeMode.Light, 840)]
    public void StatusCentreQueueControls_shouldReorderPauseCancelAndRenderCleanly(ThemeMode theme, int width)
    {
        var scheduler = new FileOperationQueueScheduler(options: new FileOperationQueueOptions(HeavyTransferThresholdBytes: 1024));
        var activeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        var finalPath = HeadlessScreenshot.Capture(
            $"StatusQueueAfter-{theme}-{width}",
            new PixelSize(width, 720),
            theme,
            services =>
            {
                services.AddSingleton<IFileOperationQueueScheduler>(scheduler);
                services.AddSingleton<Func<DateTimeOffset>>(() => now);
            },
            async (window, vm) =>
            {
                // Before: active transfer without competing queue items.
                vm.OperationReporter.Begin(
                    FileOperationKind.Copy,
                    totalItems: 4,
                    "Copying 4 items…",
                    @"C:\Studio\Raw",
                    @"D:\Backup\Raw",
                    totalBytes: 400L * 1024 * 1024);
                now = now.AddSeconds(2);
                vm.OperationReporter.Report(new FileOperationProgress(
                    1, 4, @"C:\Studio\Raw\Scene01.mov", FileOperationKind.Copy,
                    TransferredBytes: 100L * 1024 * 1024, TotalBytes: 400L * 1024 * 1024));
                window.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StatusQueueBefore-{theme}-{width}"));

                var owner = vm.OperationReporter.WindowOwnerId;
                var job1 = new QueuedFileOperationRequest(Guid.NewGuid(), owner, FileOperationKind.Copy, "Copy Scene01.mov", [@"C:\Studio\Raw\Scene01.mov"], @"D:\Backup\Raw", 400L * 1024 * 1024);
                var job2 = new QueuedFileOperationRequest(Guid.NewGuid(), owner, FileOperationKind.Copy, "Copy Archive_2026.zip", [@"C:\Builds\Archive_2026.zip"], @"D:\Backup\Releases", 250L * 1024 * 1024);
                var job3 = new QueuedFileOperationRequest(Guid.NewGuid(), owner, FileOperationKind.Move, "Move Exports_Q4", [@"C:\Studio\Exports"], @"D:\Backup\Exports", 180L * 1024 * 1024);

                var t1 = scheduler.EnqueueAsync(job1, async ct =>
                {
                    activeStarted.TrySetResult();
                    await activeRelease.Task.WaitAsync(ct);
                    return true;
                });
                await activeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var t2 = scheduler.EnqueueAsync(job2, _ => Task.FromResult(true));
                var t3 = scheduler.EnqueueAsync(job3, _ => Task.FromResult(true));

                // Drive queue reorder & pause via reporter commands.
                vm.OperationReporter.Queued.Count.Must().Be(2);
                vm.OperationReporter.MoveQueuedUpCommand.Execute(job3.Id);
                vm.OperationReporter.Queued[0].Id.Must().Be(job3.Id);

                window.UpdateLayout();

                // Clean up background tasks after capture is armed by testing pause/resume and cancelling remaining.
                vm.OperationReporter.PauseAllQueueCommand.Execute(null);
                vm.OperationReporter.IsQueuePaused.Must().BeTrue();
                vm.OperationReporter.ResumeAllQueueCommand.Execute(null);
                vm.OperationReporter.IsQueuePaused.Must().BeFalse();

                // Keep screenshot showing the two queued items cleanly before finalising!
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StatusQueueMid-{theme}-{width}"));

                // Cancel job2 & release job1 so no tasks leak after test.
                vm.OperationReporter.CancelQueuedCommand.Execute(job2.Id);
                activeRelease.TrySetResult();
                await t1;
                await t3;
                try { await t2; } catch (TaskCanceledException) { }
            });

        output.WriteLine(finalPath);
        File.Exists(finalPath).Must().BeTrue();
    }
}
