using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Services;

/// <summary>
/// Startup wiring extracted from <see cref="App.axaml.cs"/> so the bootstrap layer stays thin and testable.
/// </summary>
public sealed class ApplicationStartupCoordinator(
    ISettingsStore settingsStore,
    IThemeService themeService,
    IUiFontService uiFontService,
    IAccentBrushService accentBrushes,
    IFolderColorService folderColors,
    ISystemThemeWatcher themeWatcher,
    IUiThreadDispatcher dispatcher)
    : IDisposable
{
    private bool _disposed;
    private Action<ThemeMode>? _onThemeChanged;

    public void Initialize(Avalonia.Application application, MainWindowViewModel mainWindowViewModel)
    {
        var settings = settingsStore.Load();

        ApplyAppearance(themeService, settings);
        uiFontService.ApplyFont(settings.UiFont);
        accentBrushes.ApplyCustomAccent(settings.AccentColorArgb);

        // Keep a reference to the handler so it can be unsubscribed on Dispose (otherwise the
        // singleton theme service keeps this coordinator — and its graph — alive for the app's life).
        _onThemeChanged = _ => accentBrushes.ApplyCustomAccent(accentBrushes.CustomAccentArgb);
        themeService.ThemeChanged += _onThemeChanged;
        themeWatcher.Changed += OnSystemThemeChanged;

        WireResourceConverters(application, settings);
        WireMainWindowViewModel(mainWindowViewModel);
    }

    internal static void ApplyAppearance(IThemeService themes, AppSettings settings)
    {
        themes.ApplyLayout(settings.Density, settings.InterfaceScale);
        themes.ApplyTheme(settings.Theme);
    }

    private void WireResourceConverters(Avalonia.Application application, Core.Settings.AppSettings settings)
    {
        if (application.Resources.TryGetResource("FileSizeConverter", application.ActualThemeVariant, out var converterObj)
            && converterObj is Converters.FileSizeConverter converter)
        {
            converter.Mode = settings.SizeDisplay;
        }

        if (application.Resources.TryGetResource("FolderColorConverter", application.ActualThemeVariant, out var folderColorObj)
            && folderColorObj is Converters.FolderColorConverter folderColorConverter)
        {
            folderColorConverter.FolderColors = folderColors;
        }

        if (application.Resources.TryGetResource("FolderIconBrushConverter", application.ActualThemeVariant, out var folderIconBrushObj)
            && folderIconBrushObj is Converters.FolderIconBrushConverter folderIconBrushConverter)
        {
            folderIconBrushConverter.FolderColors = folderColors;
        }

        if (application.Resources.TryGetResource("EntryIconBrushConverter", application.ActualThemeVariant, out var iconBrushObj)
            && iconBrushObj is Converters.EntryIconBrushConverter iconBrushConverter)
        {
            iconBrushConverter.FolderColors = folderColors;
        }
    }

    private static void WireMainWindowViewModel(MainWindowViewModel mainWindowViewModel)
    {
        if (mainWindowViewModel is null)
            return;

        mainWindowViewModel.SizeDisplayChanged += mode =>
        {
            if (Avalonia.Application.Current?.Resources.TryGetResource(
                    "FileSizeConverter",
                    Avalonia.Application.Current.ActualThemeVariant,
                    out var converterObj) == true
                && converterObj is Converters.FileSizeConverter converter)
            {
                converter.Mode = mode;
            }
        };
    }

    private void OnSystemThemeChanged()
    {
        void Apply()
        {
            if (!_disposed)
                themeService.ApplyTheme(settingsStore.Load().Theme);
        }

        if (dispatcher.CheckAccess())
            Apply();
        else
            dispatcher.Post(Apply);
    }

    public void Dispose()
    {
        _disposed = true;
        themeWatcher.Changed -= OnSystemThemeChanged;
        if (_onThemeChanged is not null)
        {
            themeService.ThemeChanged -= _onThemeChanged;
            _onThemeChanged = null;
        }

    }
}
