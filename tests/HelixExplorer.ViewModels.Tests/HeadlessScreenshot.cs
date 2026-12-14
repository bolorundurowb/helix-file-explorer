using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using HelixExplorer.Core.Theming;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

internal static class HeadlessScreenshot
{
    public static string Capture(string name, PixelSize size, ThemeMode theme,
        Action<IServiceCollection> configure, Func<MainWindow, MainWindowViewModel, Task> arrange)
        => Capture(name, size, theme, configure, (window, vm, _) => arrange(window, vm));

    public static string Capture(string name, PixelSize size, ThemeMode theme,
        Action<IServiceCollection> configure, Func<MainWindow, MainWindowViewModel, IThemeService, Task> arrange)
    {
        var root = Directory.CreateTempSubdirectory("helix-fixture-");
        try
        {
            var services = HeadlessWindowServices.Create(root.FullName);
            configure(services);
            return HeadlessSession.WithIsolatedTheme(async themes =>
            {
                services.AddSingleton<IThemeService>(themes);
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var vm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
                vm.InitializeWindow(restoreSession: false);
                themes.ApplyTheme(theme);
                var window = new MainWindow { DataContext = vm, Width = size.Width, Height = size.Height };
                try
                {
                    window.Show();
                    await arrange(window, vm, themes);
                    return SaveFrame(window, name);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    public static string SaveFrame(Window window, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Use a file name without a directory.", nameof(name));

        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("No frame was rendered.");
        var output = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "HelixScreenshots"));
        var path = Path.Combine(output.FullName, $"{name}-{Guid.NewGuid():N}.png");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        return path;
    }
}
