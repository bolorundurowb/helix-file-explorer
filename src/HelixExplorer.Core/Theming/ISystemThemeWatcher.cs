namespace HelixExplorer.Core.Theming;

public interface ISystemThemeWatcher : IDisposable
{
    event Action? Changed;

    /// <summary>Returns null if the platform preference is unavailable.</summary>
    bool? TryReadIsLightTheme();
}
