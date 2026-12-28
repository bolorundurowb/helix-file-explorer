using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Formatting;
using HelixExplorer.Core.Settings;

namespace HelixExplorer.Core.FileSystem;

public sealed record QueuedOperationInfo(
    Guid Id,
    FileOperationKind Kind,
    string Title,
    string? SourceSummary = null,
    string? DestinationPath = null,
    long EstimatedBytes = -1,
    string? StorageLabel = null,
    bool CanMoveUp = false,
    bool CanMoveDown = false);

public readonly record struct TransferRateSnapshot(
    double? BytesPerSecond,
    TimeSpan? EstimatedRemaining);

/// <summary>
/// Computes honest transfer speed and remaining-time estimates from monotonic progress samples.
/// Returns null whenever byte totals are unknown or insufficient time/bytes have elapsed, so
/// unknown progress is never presented as a misleading zero or fake ETA.
/// </summary>
public sealed class TransferRateCalculator
{
    private const double MinElapsedSeconds = 0.25;
    private readonly Queue<(DateTimeOffset Timestamp, long Bytes)> _window = new();
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _pausedAt;
    private TimeSpan _pausedDuration = TimeSpan.Zero;

    public void Reset(DateTimeOffset nowUtc)
    {
        _window.Clear();
        _startedAt = nowUtc;
        _pausedAt = null;
        _pausedDuration = TimeSpan.Zero;
    }

    public void Pause(DateTimeOffset nowUtc)
    {
        _pausedAt ??= nowUtc;
    }

    public void Resume(DateTimeOffset nowUtc)
    {
        if (_pausedAt is { } paused)
        {
            var delta = nowUtc - paused;
            if (delta > TimeSpan.Zero)
                _pausedDuration += delta;
            _pausedAt = null;
            _window.Clear();
        }
    }

    public TransferRateSnapshot Sample(DateTimeOffset nowUtc, long transferredBytes, long totalBytes)
    {
        if (_pausedAt is not null || transferredBytes <= 0 || totalBytes <= 0)
            return default;

        _startedAt ??= nowUtc;
        _window.Enqueue((nowUtc, transferredBytes));

        // Keep a short 5-second rolling window for responsive speed updates.
        while (_window.Count > 1 && nowUtc - _window.Peek().Timestamp > TimeSpan.FromSeconds(5))
            _window.Dequeue();

        var baseline = _window.Peek();
        var windowElapsed = (nowUtc - baseline.Timestamp).TotalSeconds;
        var windowBytes = transferredBytes - baseline.Bytes;

        double rate;
        if (windowElapsed >= MinElapsedSeconds && windowBytes > 0)
        {
            rate = windowBytes / windowElapsed;
        }
        else
        {
            var totalElapsed = (nowUtc - _startedAt.Value - _pausedDuration).TotalSeconds;
            if (totalElapsed < MinElapsedSeconds)
                return default;
            rate = transferredBytes / totalElapsed;
        }

        if (rate <= 0 || double.IsNaN(rate) || double.IsInfinity(rate))
            return default;

        TimeSpan? eta = null;
        var remainingBytes = Math.Max(0, totalBytes - transferredBytes);
        if (remainingBytes > 0)
        {
            var remainingSeconds = remainingBytes / rate;
            if (!double.IsNaN(remainingSeconds) && !double.IsInfinity(remainingSeconds) && remainingSeconds < TimeSpan.FromDays(7).TotalSeconds)
                eta = TimeSpan.FromSeconds(Math.Ceiling(remainingSeconds));
        }
        else
        {
            eta = TimeSpan.Zero;
        }

        return new TransferRateSnapshot(rate, eta);
    }

    public static string FormatSpeed(double? bytesPerSecond)
    {
        if (bytesPerSecond is not { } rate || rate <= 0)
            return string.Empty;

        return DomainStrings.Format("S", FileSizeFormatter.Format((long)Math.Round(rate), SizeDisplayMode.Binary, isDirectory: false));
    }

    public static string FormatEta(TimeSpan? remaining)
    {
        if (remaining is not { } eta)
            return string.Empty;

        if (eta.TotalSeconds <= 0)
            return DomainStrings.Get("Finishing");
        if (eta.TotalSeconds < 60)
            return DomainStrings.Format("SRemaining", Math.Max(1, (int)Math.Ceiling(eta.TotalSeconds)));
        if (eta.TotalHours < 1)
            return DomainStrings.Format("MSRemaining", (int)eta.TotalMinutes, eta.Seconds);

        return DomainStrings.Format("HMRemaining", (int)eta.TotalHours, eta.Minutes);
    }

    public static string FormatBytesProgress(long transferredBytes, long totalBytes)
    {
        if (transferredBytes < 0 && totalBytes < 0)
            return string.Empty;

        if (transferredBytes >= 0 && totalBytes > 0)
        {
            var done = FileSizeFormatter.Format(transferredBytes, SizeDisplayMode.Binary, isDirectory: false);
            var total = FileSizeFormatter.Format(totalBytes, SizeDisplayMode.Binary, isDirectory: false);
            return DomainStrings.Format("Of", done, total);
        }

        if (transferredBytes > 0)
            return DomainStrings.Format("Transferred", FileSizeFormatter.Format(transferredBytes, SizeDisplayMode.Binary, isDirectory: false));

        return string.Empty;
    }
}
