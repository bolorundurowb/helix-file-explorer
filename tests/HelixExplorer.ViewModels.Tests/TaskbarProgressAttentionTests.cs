using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using HelixExplorer.Windows.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Vanara.PInvoke.Shell32;

namespace HelixExplorer.ViewModels.Tests;

public sealed class TaskbarProgressAttentionTests
{
    [Fact]
    public void WinAttentionService_shouldIsolateOverlappingOperationsAcrossTwoWindowsAndClearOnClose()
    {
        const nint hwndA = 0x1001;
        const nint hwndB = 0x2002;

        var backendA = new RecordingTaskbarBackend(isForeground: false);
        var backendB = new RecordingTaskbarBackend(isForeground: true);

        using var attentionA = new WinAttentionService(new FixedHandleUiHost(hwndA), NullLogger<WinAttentionService>.Instance, backendA);
        using var attentionB = new WinAttentionService(new FixedHandleUiHost(hwndB), NullLogger<WinAttentionService>.Instance, backendB);

        using var reporterA = new FileOperationReporter();
        using var reporterB = new FileOperationReporter();

        using var centreA = new StatusCentreCoordinator(reporterA, () => false, new NoOpScheduler(), attentionA);
        using var centreB = new StatusCentreCoordinator(reporterB, () => false, new NoOpScheduler(), attentionB);

        // Window A starts indeterminate, Window B starts determinate.
        reporterA.Begin(FileOperationKind.Copy, totalItems: 0, "Copying archive…");
        reporterB.Begin(FileOperationKind.Move, totalItems: 10, "Moving photos…");
        reporterB.Report(new FileOperationProgress(4, 10, "img-04.jpg", FileOperationKind.Move, 40, 100));

        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_INDETERMINATE));
        backendB.States.Last().Must().Be((hwndB, TBPFLAG.TBPF_NORMAL));
        backendB.Values.Last().Must().Be((hwndB, 40UL, 100UL));
        backendA.AllHandles.All(h => h == hwndA).Must().BeTrue();
        backendB.AllHandles.All(h => h == hwndB).Must().BeTrue();

        // Window A enters determinate 60% then pauses for a conflict decision while inactive.
        reporterA.Report(new FileOperationProgress(6, 10, "budget.xlsx", FileOperationKind.Copy, 60, 100));
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_NORMAL));
        backendA.Values.Last().Must().Be((hwndA, 60UL, 100UL));

        using (var intervention = attentionA.BeginIntervention("Waiting on file conflict: budget.xlsx"))
        {
            centreA.IsInterventionPending.Must().BeTrue();
            centreB.IsInterventionPending.Must().BeFalse();
            backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_PAUSED));
            backendA.Values.Last().Must().Be((hwndA, 60UL, 100UL));
            backendA.FlashedHandles.Must().Contain(hwndA);
            backendB.FlashedHandles.Count.Must().Be(0);

            // Window B finishes while Window A is still waiting — Window A must stay paused!
            reporterB.Complete(FileOperationKind.Move, 10, "Moved 10 items.");
            backendB.States.Last().Must().Be((hwndB, TBPFLAG.TBPF_NOPROGRESS));
            backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_PAUSED));
        }

        // Dismissing intervention restores Window A back to normal 60%.
        centreA.IsInterventionPending.Must().BeFalse();
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_NORMAL));
        backendA.Values.Last().Must().Be((hwndA, 60UL, 100UL));

        // User pauses Window A explicitly, then resumes, then fails, then closes Window A.
        reporterA.PauseOperationCommand.Execute(null);
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_PAUSED));

        reporterA.ResumeOperationCommand.Execute(null);
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_NORMAL));

        reporterA.Fail("Copy failed.");
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_ERROR));

        centreA.Dispose();
        backendA.States.Last().Must().Be((hwndA, TBPFLAG.TBPF_NOPROGRESS));
    }

    [Fact]
    public void WinAttentionService_shouldClearProgressOnCancelAndIgnoreUnavailableTaskbarHost()
    {
        const nint hwnd = 0x3003;
        var backend = new RecordingTaskbarBackend(isForeground: true);
        using var attention = new WinAttentionService(new FixedHandleUiHost(hwnd), NullLogger<WinAttentionService>.Instance, backend);
        using var reporter = new FileOperationReporter();
        using var centre = new StatusCentreCoordinator(reporter, () => false, new NoOpScheduler(), attention);

        reporter.Begin(FileOperationKind.Copy, totalItems: 4, "Copying files…");
        reporter.Report(new FileOperationProgress(2, 4, "two.txt", FileOperationKind.Copy, 50, 100));
        backend.States.Last().Must().Be((hwnd, TBPFLAG.TBPF_NORMAL));

        reporter.Cancelled("Operation cancelled.");
        backend.States.Last().Must().Be((hwnd, TBPFLAG.TBPF_NOPROGRESS));

        // Unsupported host (unavailable taskbar / null HWND) must not throw and Status Centre keeps working.
        using var unsupportedAttention = new WinAttentionService(
            new FixedHandleUiHost(IntPtr.Zero),
            NullLogger<WinAttentionService>.Instance,
            new UnavailableTaskbarBackend());
        using var unsupportedReporter = new FileOperationReporter();
        using var unsupportedCentre = new StatusCentreCoordinator(
            unsupportedReporter,
            () => false,
            new NoOpScheduler(),
            unsupportedAttention);

        unsupportedReporter.Begin(FileOperationKind.Copy, totalItems: 2, "Copying on unsupported host…");
        using (unsupportedAttention.BeginIntervention("Confirm replace"))
        {
            unsupportedCentre.IsInterventionPending.Must().BeTrue();
        }

        unsupportedCentre.IsInterventionPending.Must().BeFalse();
        unsupportedReporter.Complete(FileOperationKind.Copy, 2, "Copied 2 items.");
        unsupportedReporter.Completed.Count.Must().Be(1);
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1200, "light")]
    [InlineData(ThemeMode.Dark, 1200, "dark")]
    [InlineData(ThemeMode.Light, 840, "compact")]
    public void StatusCentreFlyout_shouldRenderPausedAndInterventionState(ThemeMode theme, int width, string label)
    {
        var outDir = Environment.GetEnvironmentVariable("HELIX_SCREENSHOT_DIR");
        var fakeAttention = new SignalAttentionService();

        var saved = HeadlessScreenshot.Capture(
            $"TaskbarIntervention-{label}-after",
            new Avalonia.PixelSize(width, 720),
            theme,
            sc => sc.AddScoped<IAttentionService>(_ => fakeAttention),
            (_, vm) =>
            {
                vm.OperationReporter.Begin(
                    FileOperationKind.Copy,
                    totalItems: 12,
                    "Copying project assets…",
                    sourceSummary: @"C:\Projects\Helix\Assets",
                    destinationPath: @"D:\Releases\v3.0\Assets",
                    totalBytes: 240L * 1024 * 1024);
                vm.OperationReporter.Report(new FileOperationProgress(
                    7,
                    12,
                    "brand-kit.psd",
                    FileOperationKind.Copy,
                    144L * 1024 * 1024,
                    240L * 1024 * 1024));
                vm.OperationReporter.PauseOperationCommand.Execute(null);
                fakeAttention.BeginIntervention("Waiting on file conflict: brand-kit.psd");

                if (!vm.IsStatusCentreOpen)
                    vm.ToggleStatusCentreCommand.Execute(null);

                return Task.CompletedTask;
            });

        File.Exists(saved).Must().BeTrue();
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.Copy(saved, Path.Combine(outDir, $"TaskbarIntervention-{width}-{label}-after.png"), overwrite: true);
        }
    }

    private sealed class FixedHandleUiHost(nint handle) : IUiHost
    {
        public nint GetMainWindowHandle() => handle;
        public (int X, int Y) GetPointerScreenPosition() => (0, 0);
        public Task SetClipboardTextAsync(string text) => Task.CompletedTask;
    }

    private sealed class RecordingTaskbarBackend(bool isForeground) : IWinTaskbarBackend
    {
        public List<(nint Hwnd, TBPFLAG State)> States { get; } = [];
        public List<(nint Hwnd, ulong Completed, ulong Total)> Values { get; } = [];
        public List<nint> FlashedHandles { get; } = [];

        public IEnumerable<nint> AllHandles =>
            States.Select(s => s.Hwnd)
                .Concat(Values.Select(v => v.Hwnd))
                .Concat(FlashedHandles);

        public bool TrySetProgressState(nint hwnd, TBPFLAG state)
        {
            States.Add((hwnd, state));
            return true;
        }

        public bool TrySetProgressValue(nint hwnd, ulong completed, ulong total)
        {
            Values.Add((hwnd, completed, total));
            return true;
        }

        public void Flash(nint hwnd) => FlashedHandles.Add(hwnd);

        public bool IsForeground(nint hwnd) => isForeground;

        public void Dispose() { }
    }

    private sealed class UnavailableTaskbarBackend : IWinTaskbarBackend
    {
        public bool TrySetProgressState(nint hwnd, TBPFLAG state) => false;
        public bool TrySetProgressValue(nint hwnd, ulong completed, ulong total) => false;
        public void Flash(nint hwnd) { }
        public bool IsForeground(nint hwnd) => false;
        public void Dispose() { }
    }

    private sealed class SignalAttentionService : IAttentionService
    {
        public event EventHandler<string?>? InterventionChanged;

        public void ShowProgress(double? fraction) { }
        public void ShowPaused(double? fraction) { }
        public void ShowError() { }
        public void ClearProgress() { }
        public void NotifyIfInactive(string title, string message, bool isError) { }
        public void FlashIfInactive() { }

        public IDisposable BeginIntervention(string? reason = null)
        {
            InterventionChanged?.Invoke(this, reason ?? "Waiting for your decision");
            return new Scope(() => InterventionChanged?.Invoke(this, null));
        }

        private sealed class Scope(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed class NoOpScheduler : IStatusCentreScheduler
    {
        public IDisposable Schedule(TimeSpan delay, Action callback) => new Dummy();

        private sealed class Dummy : IDisposable
        {
            public void Dispose() { }
        }
    }
}
