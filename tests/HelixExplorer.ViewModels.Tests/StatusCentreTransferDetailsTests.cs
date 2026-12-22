using Avalonia;
using Avalonia.Controls;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

[Collection("Headless")]
public sealed class StatusCentreTransferDetailsTests(ITestOutputHelper output)
{
    [Fact]
    public void ReportProgress_shouldTrackIndeterminateActivePartialAndCompletedStates_withFakeClock()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        using var reporter = new FileOperationReporter(() => now);

        // 1. Indeterminate state keeps speed and ETA honestly blank.
        reporter.Begin(FileOperationKind.Copy, totalItems: 0, "Preparing copy…", @"C:\Projects\Videos", @"D:\Backup\Videos");
        reporter.IsIndeterminate.Must().BeTrue();
        reporter.TransferSpeedText.Must().Be(string.Empty);
        reporter.TransferEtaText.Must().Be(string.Empty);
        reporter.ActiveEndpointsText.Must().Be(@"C:\Projects\Videos → D:\Backup\Videos");

        // 2. Determinate active state with controlled byte samples & fake clock.
        now = now.AddSeconds(2);
        reporter.Report(new FileOperationProgress(
            CompletedItems: 2,
            TotalItems: 5,
            CurrentPath: @"C:\Projects\Videos\Clip03.mp4",
            Kind: FileOperationKind.Copy,
            TransferredBytes: 20L * 1024 * 1024,
            TotalBytes: 100L * 1024 * 1024));

        reporter.IsIndeterminate.Must().BeFalse();
        reporter.ProgressPercentText.Must().Be("20%");
        reporter.RemainingItemsText.Must().Be("3 items remaining");
        reporter.TransferredBytesText.Must().Be("20.0 MiB of 100.0 MiB");
        reporter.TransferSpeedText.Must().Be("10.0 MiB/s");
        reporter.TransferEtaText.Must().Be("~8s remaining");

        // 3. Partially successful completion exposes expandable error details, destination, and undo.
        reporter.CompletePartial(
            FileOperationKind.Copy,
            succeededCount: 3,
            failedCount: 2,
            "3 completed, 2 failed.",
            ["Clip04.mp4: Access denied", "Clip05.mp4: Disk full"],
            destinationPath: @"D:\Backup\Videos",
            canUndo: true);

        reporter.HasActive.Must().BeFalse();
        var partial = reporter.Completed.Single();
        partial.IsPartial.Must().BeTrue();
        partial.HasErrorDetails.Must().BeTrue();
        partial.IsErrorExpanded.Must().BeFalse();
        partial.ToggleErrorDetailsCommand.Execute(null);
        partial.IsErrorExpanded.Must().BeTrue();
        partial.ErrorDetails.Count.Must().Be(2);
        partial.HasDestination.Must().BeTrue();
        partial.CanUndo.Must().BeTrue();

        // 4. Clearing optional history empties recent list cleanly.
        reporter.ClearCompletedCommand.Execute(null);
        reporter.HasCompleted.Must().BeFalse();
    }

    [Fact]
    public void OpenStatusDestination_shouldNavigateAndPermitUndo_whenOperationCompleted()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"helix-status-act-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempRoot, "Profile");
        var destDir = Path.Combine(tempRoot, "Destination");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(destDir);
        var copiedFile = Path.Combine(destDir, "Export.txt");
        File.WriteAllText(copiedFile, "hello");

        try
        {
            HeadlessSession.RunOnUiThread(async () =>
            {
                var services = HeadlessWindowServices.Create(profileDir);
                using var root = services.BuildServiceProvider(validateScopes: true);
                using var scope = root.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                var history = root.GetRequiredService<IFileOperationHistory>();
                vm.InitializeWindow(restoreSession: false);

                try
                {
                    history.Push(new FileOperationBatch(
                        UndoableOperationKind.Copy,
                        "copy of 1 item",
                        [new FileOperationChange(Path.Combine(tempRoot, "Source.txt"), copiedFile)]));

                    vm.OperationReporter.Begin(FileOperationKind.Copy, 1, "Copying 1 item…", tempRoot, destDir);
                    vm.OperationReporter.Complete(FileOperationKind.Copy, 1, "Copied 1 item.", destDir, canUndo: true);

                    vm.OpenStatusDestinationCommand.Execute(destDir);
                    Path.TrimEndingDirectorySeparator(vm.ActivePane!.CurrentPath).Must().Be(Path.TrimEndingDirectorySeparator(destDir));

                    history.CanUndo.Must().BeTrue();
                    await vm.UndoFromStatusCentreCommand.ExecuteAsync(null);
                    history.CanUndo.Must().BeFalse();
                }
                finally
                {
                    vm.Dispose();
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
    public void StatusCentreFlyout_shouldRenderActiveQueuedPartialAndCompletedStates(ThemeMode theme, int width)
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        var finalPath = HeadlessScreenshot.Capture(
            $"StatusCentreAfter-{theme}-{width}",
            new PixelSize(width, 720),
            theme,
            services =>
            {
                services.AddSingleton<Func<DateTimeOffset>>(() => now);
            },
            (window, vm) =>
            {
                // Before: empty idle Status Centre.
                vm.StatusCentre.Toggle();
                window.UpdateLayout();
                output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"StatusCentreBefore-{theme}-{width}"));

                // Populate completed, partial (with expanded error details), queued, and active transfer.
                vm.OperationReporter.Begin(FileOperationKind.Copy, 4, "Copying 4 items…", @"C:\Projects\Assets", @"D:\Archive\Assets");
                vm.OperationReporter.Complete(FileOperationKind.Copy, 4, "Copied 4 items.", @"D:\Archive\Assets", canUndo: true);

                vm.OperationReporter.Begin(FileOperationKind.Move, 5, "Moving 5 items…", @"C:\Projects\Exports", @"D:\Archive\Exports");
                vm.OperationReporter.CompletePartial(
                    FileOperationKind.Move,
                    succeededCount: 3,
                    failedCount: 2,
                    "3 completed, 2 failed.",
                    ["Render_04.exr: File is open in another process", "Render_05.exr: Access denied"],
                    destinationPath: @"D:\Archive\Exports",
                    canUndo: true);
                vm.OperationReporter.Completed[0].ToggleErrorDetailsCommand.Execute(null);

                vm.OperationReporter.SetQueuedOperations(
                [
                    new QueuedOperationInfo(Guid.NewGuid(), FileOperationKind.Copy, "Copy ReleaseBuild.zip", @"C:\Builds", @"E:\Releases")
                ]);

                vm.OperationReporter.Begin(
                    FileOperationKind.Copy,
                    totalItems: 8,
                    "Copying 8 items…",
                    @"C:\Studio\Footage",
                    @"E:\Backup\Footage",
                    totalBytes: 200L * 1024 * 1024);
                now = now.AddSeconds(4);
                vm.OperationReporter.Report(new FileOperationProgress(
                    CompletedItems: 3,
                    TotalItems: 8,
                    CurrentPath: @"C:\Studio\Footage\Take_04.mov",
                    Kind: FileOperationKind.Copy,
                    TransferredBytes: 80L * 1024 * 1024,
                    TotalBytes: 200L * 1024 * 1024));

                window.UpdateLayout();
                return Task.CompletedTask;
            });

        output.WriteLine(finalPath);
        File.Exists(finalPath).Must().BeTrue();
    }
}
