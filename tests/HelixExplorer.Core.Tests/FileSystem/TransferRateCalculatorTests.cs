using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class TransferRateCalculatorTests
{
    [Fact]
    public void Sample_shouldReturnNull_whenByteTotalsAreUnknownOrElapsedTooShort()
    {
        var start = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var calc = new TransferRateCalculator();
        calc.Reset(start);

        var unknown = calc.Sample(start.AddSeconds(2), transferredBytes: -1, totalBytes: -1);
        unknown.BytesPerSecond.Must().BeNull();
        unknown.EstimatedRemaining.Must().BeNull();

        var tooEarly = calc.Sample(start.AddMilliseconds(100), transferredBytes: 1024, totalBytes: 10240);
        tooEarly.BytesPerSecond.Must().BeNull();
        tooEarly.EstimatedRemaining.Must().BeNull();
    }

    [Fact]
    public void Sample_shouldComputeSpeedAndEta_fromControlledSamplesAndFakeClock()
    {
        var start = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var calc = new TransferRateCalculator();
        calc.Reset(start);

        // 10 MiB transferred in 2 seconds out of 50 MiB -> 5 MiB/s, 8 seconds remaining.
        var snapshot = calc.Sample(start.AddSeconds(2), transferredBytes: 10L * 1024 * 1024, totalBytes: 50L * 1024 * 1024);

        snapshot.BytesPerSecond.Must().NotBeNull();
        Math.Round(snapshot.BytesPerSecond!.Value).Must().Be(5L * 1024 * 1024);
        snapshot.EstimatedRemaining.Must().Be(TimeSpan.FromSeconds(8));
        TransferRateCalculator.FormatSpeed(snapshot.BytesPerSecond).Must().Be("5.0 MiB/s");
        TransferRateCalculator.FormatEta(snapshot.EstimatedRemaining).Must().Be("~8s remaining");
    }

    [Fact]
    public void PauseAndResume_shouldExcludePausedTimeFromAverageSpeed()
    {
        var start = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var calc = new TransferRateCalculator();
        calc.Reset(start);
        calc.Pause(start.AddSeconds(1));

        // While paused, sampling returns null so speed never falsely drops to 0 B/s.
        var whilePaused = calc.Sample(start.AddSeconds(30), transferredBytes: 1024, totalBytes: 4096);
        whilePaused.BytesPerSecond.Must().BeNull();

        calc.Resume(start.AddSeconds(61));
        var afterResume = calc.Sample(start.AddSeconds(62), transferredBytes: 2L * 1024 * 1024, totalBytes: 4L * 1024 * 1024);

        // Active elapsed time is 2s (1s before pause + 1s after resume) -> 1 MiB/s.
        afterResume.BytesPerSecond.Must().NotBeNull();
        Math.Round(afterResume.BytesPerSecond!.Value).Must().Be(1L * 1024 * 1024);
    }
}
