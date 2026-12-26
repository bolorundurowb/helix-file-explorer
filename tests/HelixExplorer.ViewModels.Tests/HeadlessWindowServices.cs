using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Git;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Persistence;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;
using HelixExplorer.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Tests;

internal static class HeadlessWindowServices
{
    public static ServiceCollection Create(string root)
    {
        var settingsPath = Path.Combine(root, "settings.json");
        new JsonSettingsStore(settingsPath).Save(new AppSettings
        {
            RestoreSessionOnStartup = false,
            AutoCheckForUpdates = false,
        });

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());
        services.AddHelixApplicationServices();
        // Keep rendered colours independent of the host's desktop accent preference.
        services.AddSingleton<IAccentColorSource, FixedAccentColorSource>();
        // Listing, clipboard, and volume watches continue after the dispatcher job and bind
        // Dispatcher.UIThread to a pool thread for the rest of the suite.
        services.AddSingleton<IFileSystemProvider, ImmediateFileSystem>();
        services.AddSingleton<IArchiveProvider, ImmediateArchive>();
        services.AddSingleton<IGitProvider, IdleGit>();
        services.AddSingleton<IFileVisualProvider, EmptyVisuals>();
        services.AddSingleton<IOsFileClipboard, EmptyClipboard>();
        services.AddSingleton<IVolumeChangeWatcher, QuietVolumeWatcher>();
        services.AddTransient<IFileChangeWatcher, VirtualFileChangeWatcher>();
        services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(settingsPath));
        services.AddSingleton<IAppDatabase>(sp =>
        {
            var db = new SqliteAppDatabase(sp.GetRequiredService<ISettingsStore>(), ":memory:", settingsPath);
            db.Initialize();
            return db;
        });
        // Real network discovery finishes after this dispatcher job and then binds the UI thread to the wrong thread.
        services.AddSingleton<INetworkLocationProvider, EmptyNetworkLocations>();
        services.AddSingleton<INetworkDiscoveryAvailability, AvailableNetworkDiscovery>();

        return services;
    }

    private sealed class FixedAccentColorSource : IAccentColorSource
    {
        public uint? TryReadAccentColor() => AccentColorDefaults.Fallback;
    }

    private sealed class EmptyVisuals : IFileVisualProvider
    {
        public ValueTask<FileVisualData?> GetAsync(FileVisualRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<FileVisualData?>(null);
    }

    private sealed class EmptyClipboard : IOsFileClipboard
    {
        public Task SetFilesAsync(IReadOnlyList<string> paths, ClipboardOperation operation, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<ClipboardContent?> ReadAsync(bool formatsOnly, CancellationToken ct = default)
            => Task.FromResult<ClipboardContent?>(null);
    }

    private sealed class QuietVolumeWatcher : IVolumeChangeWatcher
    {
        public event EventHandler? VolumesChanged { add { } remove { } }

        public void Start() { }

        public void Dispose() { }
    }

    private sealed class ImmediateFileSystem : IFileSystemProvider
    {
        public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DirectoryListing(path, Array.Empty<FileSystemEntry>()));

        public ValueTask<SearchResult> SearchRecursiveAsync(
            string path,
            string query,
            SearchOptions options,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(SearchResult.Empty);

        public string ResolvePath(string path) => Path.GetFullPath(path);

        public bool DirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch (IOException) { return false; }
        }

        public bool FileExists(string path)
        {
            try { return File.Exists(path); }
            catch (IOException) { return false; }
        }
    }

    private sealed class ImmediateArchive : IArchiveProvider
    {
        public bool IsArchiveFile(string path) => ArchivePath.IsArchiveFile(path);

        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<IReadOnlyList<FileSystemEntry>>(Array.Empty<FileSystemEntry>());

        public ValueTask<string?> ExtractEntryAsync(string virtualPath, CancellationToken token = default)
            => ValueTask.FromResult<string?>(null);

        public ValueTask CreateZipAsync(IReadOnlyList<string> sourcePaths, string destinationZipPath, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractArchiveToDirectoryAsync(string archivePath, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public ValueTask ExtractVirtualEntriesAsync(IReadOnlyList<string> virtualPaths, string destinationDirectory, CancellationToken token = default)
            => ValueTask.CompletedTask;

        public void CleanupExtractedFiles() { }
    }

    private sealed class IdleGit : IGitProvider
    {
        public bool IsInsideRepository(string path) => false;

        public ValueTask<GitStatusSnapshot> GetStatusAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(GitStatusSnapshot.Empty);

        public ValueTask<IReadOnlyList<string>> ListBranchesAsync(string path, CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public ValueTask<bool> CheckoutBranchAsync(string path, string branch, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private sealed class EmptyNetworkLocations : INetworkLocationProvider
    {
        public ValueTask<NetworkDiscoveryResult> GetNetworkLocationsAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(NetworkDiscoveryResult.Empty);
    }

    private sealed class AvailableNetworkDiscovery : INetworkDiscoveryAvailability
    {
        public bool IsUnavailable => false;
        public event EventHandler? AvailabilityChanged;
        public void Refresh() => AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }
}
