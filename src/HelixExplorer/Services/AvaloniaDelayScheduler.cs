using Avalonia.Threading;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

/// <summary>
/// UI-thread delay scheduler backed by Avalonia's <see cref="DispatcherTimer"/>.
/// </summary>
public sealed class AvaloniaDelayScheduler(IUiThreadDispatcher uiDispatcher) : IDelayScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var cancelled = 0;
        IDisposable? timer = null;

        void Arm()
        {
            if (Volatile.Read(ref cancelled) != 0)
                return;

            timer = DispatcherTimer.RunOnce(() =>
            {
                if (Interlocked.Exchange(ref cancelled, 1) == 0)
                    callback();
            }, delay);
        }

        if (uiDispatcher.CheckAccess())
            Arm();
        else
            uiDispatcher.Post(Arm);

        return new Cancellation(() =>
        {
            if (Interlocked.Exchange(ref cancelled, 1) != 0)
                return;

            if (uiDispatcher.CheckAccess())
                timer?.Dispose();
            else
                uiDispatcher.Post(() => timer?.Dispose());
        });
    }

    private sealed class Cancellation(Action cancel) : IDisposable
    {
        public void Dispose() => cancel();
    }
}
