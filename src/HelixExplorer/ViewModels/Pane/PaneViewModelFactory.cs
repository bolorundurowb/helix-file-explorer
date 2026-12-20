using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Pane;

public interface IPaneViewModelFactory
{
    PaneViewModel Create();
}

public sealed class PaneViewModelFactory(IServiceProvider serviceProvider) : IPaneViewModelFactory
{
    public PaneViewModel Create()
    {
        var watcherFactory = serviceProvider.GetRequiredService<Func<IFileChangeWatcher>>();
        return new PaneViewModel(new PaneViewModelDependencies(
            serviceProvider.GetRequiredService<IFileSystemProvider>(),
            serviceProvider.GetRequiredService<IArchiveProvider>(),
            serviceProvider.GetRequiredService<IFolderColorService>(),
            serviceProvider.GetRequiredService<IFolderIconService>(),
            serviceProvider.GetRequiredService<IFolderViewPreferencesService>(),
            serviceProvider.GetRequiredService<IClipboardService>(),
            serviceProvider.GetRequiredService<IUiHost>(),
            serviceProvider.GetRequiredService<IGitProvider>(),
            watcherFactory(),
            serviceProvider.GetRequiredService<IUiThreadDispatcher>(),
            serviceProvider.GetRequiredService<ISettingsStore>(),
            serviceProvider.GetRequiredService<IQuickAccessProvider>(),
            serviceProvider.GetRequiredService<IUserDialogService>(),
            serviceProvider.GetRequiredService<IWindowHostService>(),
            serviceProvider.GetRequiredService<IShellFolderEnumerator>(),
            serviceProvider.GetRequiredService<IFileOperationHistory>(),
            serviceProvider.GetRequiredService<IPaneCoordinatorFactory>(),
            serviceProvider.GetRequiredService<ILogger<PaneViewModel>>(),
            serviceProvider.GetRequiredService<IExternalFileDragService>(),
            serviceProvider.GetRequiredService<IExternalFileDragPayloadBuilder>(),
            serviceProvider.GetRequiredService<IFileOperationReporter>(),
            serviceProvider.GetRequiredService<ISearchLibraryStore>(),
            serviceProvider.GetRequiredService<INetworkConnectionService>()));
    }
}
