using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.ViewModels;

internal static class FavouriteAvailability
{
    // A disconnected share can stall a probe. Publish the rows first and ignore superseded results.
    public static async Task RefreshAsync<T>(IEnumerable<T> items, Func<T, string> pathOf,
        Action<T, bool> setMissing, IFileSystemProvider? provider, CancellationToken token)
    {
        foreach (var item in items)
        {
            var path = pathOf(item);
            if (ShellPath.IsShellPath(path))
                continue;

            var exists = await Task.Run(() => provider?.DirectoryExists(path) ?? Directory.Exists(path), token);
            if (token.IsCancellationRequested)
                return;
            setMissing(item, !exists);
        }
    }
}
