using Avalonia;
using Avalonia.Styling;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels.Tests;

public sealed class AvaloniaThemeServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyTheme_shouldResolveSystemPreference_whenSystemModeIsSelected(bool isLight)
    {
        HeadlessSession.RunOnUiThread(() =>
        {
            var app = Application.Current!;
            var previous = app.RequestedThemeVariant;
            using var source = new TestSystemThemeWatcher(isLight);
            var themes = new AvaloniaThemeService(systemTheme: source);

            try
            {
                themes.ApplyTheme(ThemeMode.System);

                AvaloniaThemeService.EffectiveVariant.Must().Be(isLight ? ThemeVariant.Light : ThemeVariant.Dark);
            }
            finally
            {
                app.RequestedThemeVariant = previous;
                _ = new AvaloniaThemeService();
            }
        });
    }

    private sealed class TestSystemThemeWatcher(bool isLight) : ISystemThemeWatcher
    {
        public event Action? Changed { add { } remove { } }

        public bool? TryReadIsLightTheme() => isLight;

        public void Dispose() { }
    }
}
