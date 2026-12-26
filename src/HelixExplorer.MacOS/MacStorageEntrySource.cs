using HelixExplorer.Core.Storage;

namespace HelixExplorer.MacOS;

public sealed class MacStorageEntrySource : IStorageEntrySource
{
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        MatchType = MatchType.Simple,
    };

    public void ReadDirectory(string path, List<StorageEntry> entries, CancellationToken cancellationToken)
    {
        foreach (var child in Directory.EnumerateFileSystemEntries(path, "*", Options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The item was removed after it was listed.
            if (MacNative.LStat(child, out var stat) != 0)
                continue;

            // A file with one name cannot be reached twice, so leave it out of the set the scan remembers.
            // Folders always need an identity because macOS exposes some of them at two paths (firmlinks).
            StorageItemIdentity? identity = stat.IsDirectory || stat.LinkCount > 1
                ? new StorageItemIdentity(unchecked((uint)stat.Device), stat.Inode)
                : null;
            entries.Add(new StorageEntry(
                Path.GetFileName(child),
                stat.IsDirectory,
                stat.IsRegular ? stat.Size : 0,
                stat.IsLink,
                identity));
        }
    }
}
