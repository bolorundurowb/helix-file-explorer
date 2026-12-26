using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Preview;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Storage;
using HelixExplorer.Core.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.MacOS;

public static class MacServiceExtensions
{
    public static IServiceCollection AddHelixMacServices(this IServiceCollection services)
    {
        var identity = new MacPathIdentity();
        PathUtilities.Identity = identity;
        services.AddSingleton(identity);
        services.AddSingleton<IPathIdentity>(identity);
        services.AddSingleton<IStorageIdentityResolver, MacStorageIdentityResolver>();
        services.AddSingleton<IFileStorageInfoProvider, MacFileStorageInfoProvider>();
        services.AddSingleton<MacTrash>();
        services.AddSingleton<IShellFolderEnumerator, MacShellFolderEnumerator>();
        services.AddSingleton<IFileSystemProvider, MacFileSystemProvider>();
        services.AddSingleton<IMediaPreviewProvider, MacMediaPreviewProvider>();
        services.AddSingleton<IFilePreviewSource, MacFilePreviewSource>();
        services.AddSingleton<IStorageEntrySource, MacStorageEntrySource>();
        services.AddSingleton<IQuickAccessProvider, MacQuickAccessProvider>();
        services.AddSingleton<MacVolumeProvider>();
        services.AddSingleton<IVolumeProvider>(sp => sp.GetRequiredService<MacVolumeProvider>());
        services.AddSingleton<IVolumeChangeWatcher, MacVolumeChangeWatcher>();
        services.AddSingleton<MacNetworkDiscoveryAvailability>();
        services.AddSingleton<INetworkDiscoveryAvailability>(sp => sp.GetRequiredService<MacNetworkDiscoveryAvailability>());
        services.AddSingleton<INetworkLocationProvider, MacNetworkLocationProvider>();
        services.AddSingleton<INetworkConnectionService, MacNetworkConnectionService>();
        services.AddSingleton<IFileOperationService, MacFileOperationService>();
        services.AddSingleton<IShellContextMenuService, MacShellContextMenuService>();
        services.AddSingleton<IFileLauncher, MacFileLauncher>();
        services.AddSingleton<ITerminalLauncher, MacTerminalLauncher>();
        services.AddSingleton<IExternalFileDragService, MacExternalFileDragService>();
        services.AddSingleton<IFileVisualProvider, MacFileVisualProvider>();
        services.AddSingleton<IFileAssociationWatcher, MacFileAssociationWatcher>();
        services.AddSingleton<IStaTaskScheduler, MacBackgroundScheduler>();
        services.AddSingleton<MacTheme>();
        services.AddSingleton<ISystemThemeWatcher>(sp => sp.GetRequiredService<MacTheme>());
        services.AddSingleton<IAccentColorSource>(sp => sp.GetRequiredService<MacTheme>());
        services.AddSingleton<IHighContrastSource>(sp => sp.GetRequiredService<MacTheme>());
        services.AddSingleton<IPointerScreenPositionSource, MacPointerPositionSource>();
        services.AddSingleton<MacDockAttention>();
        services.AddScoped<IAttentionService, MacAttention>();
        return services;
    }
}
