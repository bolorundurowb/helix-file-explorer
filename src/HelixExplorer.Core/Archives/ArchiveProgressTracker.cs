using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// Applies cancellation, pausing and progress to every block read, and limits how often progress is
/// raised so that archives with many small files do not flood the UI thread.
/// </summary>
internal sealed class ArchiveProgressTracker(
    ArchiveOperationPhase phase,
    IProgress<ArchiveOperationProgress>? progress,
    IFileOperationControl? control,
    CancellationToken token)
{
    private const long ReportIntervalMilliseconds = 100;

    private long _processed;
    private long _lastReport = long.MinValue;

    public long TotalBytes { get; set; }

    public string CurrentPath { get; set; } = string.Empty;

    public void Checkpoint()
    {
        token.ThrowIfCancellationRequested();
        control?.WaitIfPaused(token);
    }

    public void Advance(long bytes) => MoveTo(_processed + bytes);

    public void MoveTo(long processed)
    {
        _processed = processed;
        if (progress is null)
            return;

        var now = Environment.TickCount64;
        if (_lastReport != long.MinValue && now - _lastReport < ReportIntervalMilliseconds)
            return;

        _lastReport = now;
        progress.Report(new ArchiveOperationProgress(phase, processed, TotalBytes, CurrentPath));
    }
}
