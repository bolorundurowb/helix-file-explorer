namespace HelixExplorer.Core.Infrastructure;

/// <summary>
/// Schedules a one-shot callback after a delay. Kept behind an interface so time-dependent UI
/// workflows (spring-loaded drag navigation, idle timers) stay deterministic in unit tests.
/// </summary>
public interface IDelayScheduler
{
    IDisposable Schedule(TimeSpan delay, Action callback);
}
