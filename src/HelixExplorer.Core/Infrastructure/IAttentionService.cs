namespace HelixExplorer.Core.Infrastructure;

/// <summary>
/// Window-level signals for when the user is not looking at the window: taskbar progress, paused
/// and error states, a toast when an operation ends, and intervention requests when a decision is
/// waiting.
/// </summary>
/// <remarks>
/// One instance per window. Callers do not check focus themselves; the "if inactive" members decide,
/// so a focused window is never interrupted by its own toast or flash.
/// </remarks>
public interface IAttentionService
{
    /// <summary>
    /// Raised when the window enters or leaves a pending user-intervention state (such as a file
    /// conflict or confirmation prompt). The argument is the reason when pending, or null when cleared.
    /// </summary>
    event EventHandler<string?>? InterventionChanged
    {
        add { }
        remove { }
    }

    /// <param name="fraction">0 to 1, or null while the total is unknown.</param>
    void ShowProgress(double? fraction);

    /// <summary>
    /// Shows the taskbar button in the paused state (amber/yellow on Windows) at the given fraction,
    /// or full when unknown so the paused indicator stays visible.
    /// </summary>
    void ShowPaused(double? fraction) => ShowProgress(fraction);

    /// <summary>Keeps the taskbar button in the error state until <see cref="ClearProgress"/>.</summary>
    void ShowError();

    void ClearProgress();

    void NotifyIfInactive(string title, string message, bool isError);

    void FlashIfInactive();

    /// <summary>
    /// Signals that the owning window is waiting on a user decision (for example a file conflict).
    /// Displays the paused/attention taskbar state and flashes the window if inactive; disposing the
    /// returned handle restores the previous progress state.
    /// </summary>
    IDisposable BeginIntervention(string? reason = null)
    {
        FlashIfInactive();
        return NullInterventionScope.Instance;
    }

    private sealed class NullInterventionScope : IDisposable
    {
        public static NullInterventionScope Instance { get; } = new();
        public void Dispose() { }
    }
}
