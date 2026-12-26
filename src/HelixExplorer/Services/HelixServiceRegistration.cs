using CommunityToolkit.Mvvm.Messaging;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Session;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
#if HELIX_WINDOWS
using HelixExplorer.Windows;
#elif HELIX_MACOS
using HelixExplorer.MacOS;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HelixExplorer.Services;

/// <summary>
/// Shared composition root for Helix Explorer DI. Used by <see cref="App"/> and tests
/// so registration lifetime regressions are caught against the same wiring.
/// </summary>
public static class HelixServiceRegistration
{
    public static IServiceCollection AddHelixApplicationServices(this IServiceCollection services)
    {
#if HELIX_WINDOWS
        services.AddHelixWindowsServices();
#elif HELIX_MACOS
        services.AddHelixMacServices();
#endif
        services.AddTransient<IFileChangeWatcher, FileChangeWatcherService>();
        services.AddScoped<Func<IFileChangeWatcher>>(sp => () => sp.GetRequiredService<IFileChangeWatcher>());
        services.AddSingleton<IUiThreadDispatcher, AvaloniaUiThreadDispatcher>();
        services.AddSingleton<IDelayScheduler, AvaloniaDelayScheduler>();
        services.AddSingleton<Func<DateTimeOffset>>(() => DateTimeOffset.UtcNow);
        // Per-window messenger so cross-component messages (navigation, URL open) stay window-local
        // in a multi-window process; a WeakReferenceMessenger avoids leaking window-scoped recipients.
        services.AddScoped<IMessenger>(_ => new WeakReferenceMessenger());
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<FilenameIndex>();
        services.AddSingleton<INetworkListingCache, BoundedNetworkListingCache>();
        services.AddSingleton<IAppDatabase, SqliteAppDatabase>();
        services.AddSingleton<IFolderViewPreferencesStore, FolderViewPreferencesStore>();
        services.AddSingleton<IFolderColorStore, FolderColorStore>();
        services.AddSingleton<IFolderIconStore, FolderIconStore>();
        services.AddSingleton<ISearchLibraryStore, SearchLibraryStore>();
        services.AddSingleton<IStorageSnapshotStore, StorageSnapshotStore>();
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
        services.TryAddSingleton<IStorageIdentityResolver>(PathRootStorageIdentityResolver.Instance);
        services.AddSingleton<IFileOperationQueueScheduler, FileOperationQueueScheduler>();
        services.AddSingleton<ITreeSyncFileAccessor>(LocalTreeSyncFileAccessor.Instance);
        services.AddSingleton<FolderTreeSyncEngine>();
        services.AddSingleton<DuplicateFileFinder>();
        services.AddScoped<FileOperationUndoService>();
        services.AddScoped<FileShelfViewModel>();
        services.AddScoped<MainWindowViewModelDependencies>();
        services.AddScoped<MainWindowViewModel>();
        services.AddTransient<MainWindow>();
        return services;
    }
}
