using HelixExplorer.Core.Theming;
using HelixExplorer.Core.Settings;
using Microsoft.Win32;

namespace HelixExplorer.Windows.Theming;

/// <summary>Observes Windows appearance and contrast preferences on the system events thread.</summary>
public sealed class WinThemeWatcher : ISystemThemeWatcher
{
    public event Action? Changed;

    private readonly IHighContrastSource _highContrast;
    private readonly ISettingsStore _settingsStore;

    // 0 = live, 1 = disposed. Accessed from both the system-events thread and the disposing thread.
    private int _disposed;

    // 1 while a contrast theme was active at the last check, so turning it off also re-applies.
    private int _highContrastActive;

    public WinThemeWatcher(
        IHighContrastSource highContrast, ISettingsStore settingsStore)
    {
        _highContrast = highContrast;
        _settingsStore = settingsStore;
        _highContrastActive = highContrast.TryReadActivePalette() is null ? 0 : 1;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        switch (e.Category)
        {
            case UserPreferenceCategory.General:
                if (_settingsStore.Load().Theme == ThemeMode.System)
                    Changed?.Invoke();
                break;

            case UserPreferenceCategory.Accessibility:
            case UserPreferenceCategory.Color:
                var active = _highContrast.TryReadActivePalette() is not null;
                var wasActive = Interlocked.Exchange(ref _highContrastActive, active ? 1 : 0) != 0;
                if (active || wasActive)
                    Changed?.Invoke();
                break;
        }
    }

    /// <summary>
    /// Windows app theme: true for light, false for dark. Null when the value cannot be read.
    /// </summary>
    public bool? TryReadIsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") switch
            {
                0 => false,
                1 => true,
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
