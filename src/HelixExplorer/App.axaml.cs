using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Logging;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HelixExplorer;

public partial class App : Application
{
    private IHost? _host;
    private RollingFileLoggerProvider? _fileLoggerProvider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The desktop window graph (DI host, app database, session restore) is only required under
        // the classic desktop lifetime. Headless/test hosts have no desktop lifetime and must skip it
        // so they never touch the real app data or database.
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (!AppPaths.TryPrepareStorage(out var storageError))
        {
            CrashLogger.Report("AppPaths.TryPrepareStorage", new IOException(storageError), storageError, fatal: false);
            ShowStorageFailure(desktop, storageError ?? UiStrings.CannotSaveProfileTitle);
            base.OnFrameworkInitializationCompleted();
            return;
        }

        _fileLoggerProvider = new RollingFileLoggerProvider(new RollingFileLoggerOptions
        {
            Version = AppVersion.Current,
#if DEBUG
            MinLevel = LogLevel.Debug,
#else
            MinLevel = LogLevel.Information,
#endif
        });

        _host = Host.CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
#if DEBUG
                logging.AddDebug();
#endif
                logging.AddProvider(_fileLoggerProvider);
            })
            .ConfigureServices((_, services) => services.AddHelixApplicationServices())
            .Build();

        // Initialize the app database (and run any legacy JSON migration) before any settings
        // Load/Flush or window creation so chrome saves cannot drop the legacy maps first.
        _host.Services.GetRequiredService<IAppDatabase>().Initialize();

        var startupLogger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HelixExplorer");
        startupLogger.LogInformation(
            "Helix Explorer {Version} starting. Data: {AppData}. Logs: {LogsDirectory}",
            AppVersion.Current,
            AppPaths.AppData,
            _fileLoggerProvider.LogsDirectory);

        CrashLogger.AttachLogger(startupLogger);
        AvaloniaUiThreadDispatcher.ObserveUnhandledExceptions(ex =>
            CrashLogger.Report("Dispatcher.UIThread.UnhandledException", ex, null, fatal: false));

        desktop.ShutdownRequested += OnShutdownRequested;

        var startupSettings = _host.Services.GetRequiredService<ISettingsStore>().Load();
        Localization.UiLanguage.Apply(startupSettings.UiLanguage);
        var windowHost = _host.Services.GetRequiredService<IWindowHostService>();
        var initialPath = ParseInitialPath(Program.StartupArgs);
        var workspace = initialPath is null
            ? startupSettings.Workspaces.FirstOrDefault(item => item.Id == startupSettings.StartupWorkspaceId)
            : null;
        var restoreSession = initialPath is null && workspace is null && startupSettings.RestoreSessionOnStartup;
        var mainWindow = windowHost.OpenWindowAsync(
            initialPath: initialPath,
            restoreSession: restoreSession).GetAwaiter().GetResult();
        desktop.MainWindow = mainWindow;

        var mainWindowViewModel = (MainWindowViewModel)mainWindow.DataContext!;
        if (workspace is not null)
            mainWindowViewModel.RestoreWorkspace(workspace);

        var startupCoordinator = _host.Services.GetRequiredService<ApplicationStartupCoordinator>();
        startupCoordinator.Initialize(this, mainWindowViewModel);

        base.OnFrameworkInitializationCompleted();
    }

    private static string? ParseInitialPath(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--path" or "-p" && i + 1 < args.Length)
                return args[++i];
        }

        return null;
    }

    private static void ShowStorageFailure(IClassicDesktopStyleApplicationLifetime desktop, string message)
    {
        var closeButton = new Button
        {
            Content = UiStrings.Close,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 88
        };
        var window = new Window
        {
            Title = UiStrings.CannotSaveProfileTitle,
            Width = 520,
            Height = 220,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap
                    },
                    closeButton
                }
            }
        };
        closeButton.Click += (_, _) => window.Close();
        desktop.MainWindow = window;
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _host?.Services.GetService<ApplicationStartupCoordinator>()?.Dispose();
        _host?.Services.GetService<IArchiveProvider>()?.CleanupExtractedFiles();
        _host?.Dispose();
        _host = null;
        CrashLogger.MarkCleanShutdown();
        _fileLoggerProvider?.Dispose();
        _fileLoggerProvider = null;
    }
}
