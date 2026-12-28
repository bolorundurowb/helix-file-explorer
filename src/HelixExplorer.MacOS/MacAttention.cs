using HelixExplorer.Core.Localization;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.MacOS;

internal sealed class MacDockAttention(IUiThreadDispatcher dispatcher)
{
    private readonly object _gate = new();
    private readonly Dictionary<MacAttention, string> _badges = [];

    internal void Set(MacAttention owner, string? state)
    {
        lock (_gate)
        {
            if (state is null) _badges.Remove(owner);
            else _badges[owner] = state;
        }

        dispatcher.Post(() =>
        {
            string? badge;
            lock (_gate)
            {
                var values = _badges.Values;
                badge = values.Contains("!") ? "!" : values.Contains("Ⅱ") ? "Ⅱ"
                    : values.Count > 1 ? DomainStrings.Format("Jobs", values.Count) : values.FirstOrDefault();
            }
            MacObjectiveC.WithPool(() =>
            {
                // Headless tests and early startup can run without an AppKit application.
                var app = MacObjectiveC.SharedApplicationIfMainThread();
                if (app == 0) return 0;
                var tile = MacObjectiveC.Send(app, "dockTile");
                MacObjectiveC.Send(tile, "setBadgeLabel:", badge is null ? 0 : MacObjectiveC.String(badge));
                MacObjectiveC.Send(tile, "display");
                return 0;
            });
        });
    }

    internal void FlashIfInactive() => dispatcher.Post(() =>
    {
        MacObjectiveC.WithPool(() =>
        {
            var app = MacObjectiveC.SharedApplicationIfMainThread();
            if (app != 0 && MacObjectiveC.Send(app, "isActive") == 0)
                MacObjectiveC.Send(app, "requestUserAttention:", 10);
            return 0;
        });
    });
}

internal sealed class MacAttention(MacDockAttention dock) : IAttentionService, IDisposable
{
    private string? _progress;
    private int _interventions;
    private bool _disposed;
    public event EventHandler<string?>? InterventionChanged;

    public void ShowProgress(double? fraction)
    {
        _progress = fraction is double value ? $"{Math.Clamp(value * 100, 0, 100):0}%" : "…";
        Update();
    }

    public void ShowPaused(double? fraction)
    {
        _progress = "Ⅱ";
        Update();
    }

    public void ShowError()
    {
        _progress = "!";
        Update();
        FlashIfInactive();
    }

    public void ClearProgress()
    {
        _progress = null;
        Update();
    }

    public void NotifyIfInactive(string title, string message, bool isError) => FlashIfInactive();
    public void FlashIfInactive() => dock.FlashIfInactive();

    public IDisposable BeginIntervention(string? reason = null)
    {
        _interventions++;
        InterventionChanged?.Invoke(this, reason ?? DomainStrings.Get("ActionRequired"));
        Update();
        FlashIfInactive();
        return new Scope(() =>
        {
            if (_disposed || --_interventions != 0) return;
            InterventionChanged?.Invoke(this, null);
            Update();
        });
    }

    private void Update()
    {
        if (!_disposed)
            dock.Set(this, _interventions > 0 ? "!" : _progress);
    }

    public void Dispose()
    {
        _disposed = true;
        dock.Set(this, null);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;
        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
