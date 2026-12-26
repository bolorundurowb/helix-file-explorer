using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Storage;
using HelixExplorer.Core.Theming;
using HelixExplorer.Windows.Shell;
using HelixExplorer.Windows.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.Windows;

public static class WindowsServiceExtensions
{
    public static IServiceCollection AddHelixWindowsServices(this IServiceCollection services)
    {
        services.AddSingleton<IFilenameIndexSource, FileSystem.WinFilenameIndexSource>();
        services.AddSingleton<IShellFolderEnumerator, Shell.WinShellFolderEnumerator>();
        services.AddSingleton<IFileSystemProvider, FileSystem.WinFileSystemProvider>();
        services.AddSingleton<IMediaPreviewProvider, FileSystem.WinMediaPreviewProvider>();
        services.AddSingleton<IFilePreviewSource, FileSystem.WinFilePreviewSource>();
        services.AddSingleton<IStorageEntrySource, FileSystem.WinStorageEntrySource>();
        services.AddSingleton<IQuickAccessProvider, FileSystem.WinQuickAccessProvider>();
        services.AddSingleton<IVolumeProvider, FileSystem.WinVolumeProvider>();
        services.AddSingleton<IVolumeChangeWatcher, FileSystem.WinVolumeChangeWatcher>();
        services.AddSingleton<INetworkDiscoveryAvailability, FileSystem.WinNetworkDiscoveryAvailability>();
        services.AddSingleton<INetworkLocationProvider, FileSystem.WinNetworkLocationProvider>();
        services.AddSingleton<INetworkConnectionService, FileSystem.WinNetworkConnectionService>();
        services.AddSingleton<IFileOperationService, FileSystem.WinFileOperationService>();
        services.AddSingleton<IFileStorageInfoProvider, FileSystem.WinFileStorageInfoProvider>();
        services.AddSingleton<IShellContextMenuService, Shell.WinShellContextMenuService>();
        services.AddSingleton<IFileLauncher, WinFileLauncher>();
        services.AddSingleton<ITerminalLauncher, WinTerminalLauncher>();
        services.AddSingleton<IExternalFileDragService, WinFormsExternalFileDragService>();
        services.AddSingleton<IFileVisualProvider, Shell.WinFileVisualProvider>();
        services.AddSingleton<IFileAssociationWatcher, Shell.WinFileAssociationWatcher>();
        services.AddSingleton<IStaTaskScheduler, Shell.StaTaskScheduler>();
        services.AddSingleton<IAccentColorSource, WinAccentColorSource>();
        services.AddSingleton<IHighContrastSource, WinHighContrastSource>();
        services.AddSingleton<ISystemThemeWatcher, WinThemeWatcher>();
        services.AddSingleton<IPointerScreenPositionSource, WinPointerScreenPositionSource>();
        // Scoped like IUiHost, which it reads the window handle from: taskbar state is per window.
        services.AddScoped<IAttentionService, Shell.WinAttentionService>();
        return services;
    }
}
