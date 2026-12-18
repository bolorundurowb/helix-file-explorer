using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

/// <summary>
/// UI-thread delay scheduler backed by a one-shot <see cref="Timer"/> that marshals firing back
/// onto <see cref="IUiThreadDispatcher"/>. Using a thread-pool timer avoids touching Avalonia's
/// dispatcher on schedule or disposal, so ViewModels stay safe to create and dispose off-thread.
/// </summary>
public sealed class AvaloniaDelayScheduler(IUiThreadDispatcher uiDispatcher) : IDelayScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var effectiveDelay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        var cancelled = 0;
        Timer? timer = null;

        timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref cancelled, 1) != 0)
                return;

            timer?.Dispose();
            if (uiDispatcher.CheckAccess())
                callback();
            else
                uiDispatcher.Post(callback);
        }, null, effectiveDelay, Timeout.InfiniteTimeSpan);

        return new Cancellation(() =>
        {
            if (Interlocked.Exchange(ref cancelled, 1) == 0)
                timer.Dispose();
        });
    }

    private sealed class Cancellation(Action cancel) : IDisposable
    {
        public void Dispose() => cancel();
    }
}
