using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using HelixExplorer.Windows;
using HelixExplorer.Windows.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.Services;

/// <summary>
/// Shared composition root for Helix Explorer DI. Used by <see cref="App"/> and tests
/// so registration lifetime regressions are caught against the same wiring.
/// </summary>
public static class HelixServiceRegistration
{
    public static IServiceCollection AddHelixApplicationServices(this IServiceCollection services)
    {
        services.AddHelixWindowsServices();
        services.AddSingleton<IUiThreadDispatcher, AvaloniaUiThreadDispatcher>();
        services.AddSingleton<IDelayScheduler, AvaloniaDelayScheduler>();
        services.AddSingleton<Func<DateTimeOffset>>(() => DateTimeOffset.UtcNow);
        // Per-window messenger so cross-component messages (navigation, URL open) stay window-local
        // in a multi-window process; a WeakReferenceMessenger avoids leaking window-scoped recipients.
        services.AddScoped<IMessenger>(_ => new WeakReferenceMessenger());
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<IAppDatabase, SqliteAppDatabase>();
        services.AddSingleton<IFolderViewPreferencesStore, FolderViewPreferencesStore>();
        services.AddSingleton<IFolderColorStore, FolderColorStore>();
        services.AddSingleton<IFolderIconStore, FolderIconStore>();
        services.AddSingleton<ISearchLibraryStore, SearchLibraryStore>();
        services.AddSingleton<ISessionStore, JsonSessionStore>();
        services.AddSingleton<IThemeService, AvaloniaThemeService>();
        services.AddSingleton<IUiFontService, AvaloniaUiFontService>();
        services.AddSingleton<IAccentBrushService, AvaloniaAccentBrushService>();
        services.AddSingleton<IClipboardService, InternalClipboardService>();
        services.AddSingleton<IOsFileClipboard, AvaloniaOsFileClipboard>();
        services.AddSingleton<IExternalFileDragPayloadBuilder, AvaloniaExternalFileDragPayloadBuilder>();
        services.AddScoped<IWindowOwnerContext, WindowOwnerContext>();
        services.AddScoped<IUiHost, AvaloniaUiHost>();
        services.AddScoped<IUserDialogService, AvaloniaUserDialogService>();
        services.AddSingleton<IWindowHostService, WindowHostService>();
        services.AddSingleton<IGitProvider, CliGitProvider>();
        services.AddSingleton<IArchiveProvider, SharpCompressArchiveProvider>();
        services.AddSingleton<IFolderColorService, FolderColorService>();
        services.AddSingleton<IFolderIconService, FolderIconService>();
        services.AddSingleton<IFolderViewPreferencesService, FolderViewPreferencesService>();
        services.AddSingleton<FileVisualService>();
        services.AddSingleton<AvaloniaFilePreviewProvider>();
        services.AddSingleton(sp =>
        {
            var themes = sp.GetRequiredService<IThemeService>();
            var store = sp.GetRequiredService<ISettingsStore>();
            return new WinThemeWatcher(
                mode =>
                {
                    if (Dispatcher.UIThread.CheckAccess())
                        themes.ApplyTheme(mode);
                    else
                        Dispatcher.UIThread.Post(() => themes.ApplyTheme(mode));
                },
                () => store.Load().Theme,
                sp.GetRequiredService<IHighContrastSource>());
        });
        services.AddTransient<PaneRefreshCoordinator>();
        services.AddTransient<PaneFileOperationCoordinator>();
        services.AddTransient<PaneSearchCoordinator>();
        services.AddTransient<PaneShellActionCoordinator>();
        services.AddTransient<PaneThumbnailCoordinator>();
        services.AddTransient<PaneInlineRenameCoordinator>();
        services.AddScoped<IPaneCoordinatorFactory, PaneCoordinatorFactory>();
        services.AddScoped<IPaneViewModelFactory, PaneViewModelFactory>();
        services.AddScoped<AppSettingsCoordinator>();
        services.AddScoped<WindowLayoutCoordinator>();
        services.AddScoped<NetworkLocationCoordinator>();
        services.AddScoped<SidebarViewModel>();
        services.AddScoped<CommandPaletteService>();
        services.AddScoped<FileOpenCoordinator>();
        services.AddScoped<TabSessionCoordinator>();
        services.AddSingleton<ApplicationStartupCoordinator>();
        // Window-graph ViewModels are scoped per window (see WindowHostService), so each window gets its
        // own MainWindowViewModel and a single HomePageViewModel shared across that window's tabs.
        services.AddScoped<HomePageViewModel>();
        services.AddScoped<FileOperationReporter>();
        services.AddScoped<IFileOperationReporter>(sp => sp.GetRequiredService<FileOperationReporter>());

        // Singleton so undo is process-wide like Explorer's: an operation run in one window is
        // undoable from another, because they act on the same filesystem. The executor stays scoped so
        // progress appears in the window the user pressed the shortcut in.
        services.AddSingleton<IFileOperationHistory, FileOperationHistory>();
        services.AddSingleton<IStorageIdentityResolver>(PathRootStorageIdentityResolver.Instance);
        services.AddSingleton<IFileOperationQueueScheduler, FileOperationQueueScheduler>();
        services.AddSingleton<ITreeSyncFileAccessor>(LocalTreeSyncFileAccessor.Instance);
        services.AddSingleton<FolderTreeSyncEngine>();
        services.AddScoped<FileOperationUndoService>();
        services.AddScoped<FileShelfViewModel>();
        services.AddScoped<MainWindowViewModelDependencies>();
        services.AddScoped<MainWindowViewModel>();
        services.AddTransient<MainWindow>();
        return services;
    }
}
