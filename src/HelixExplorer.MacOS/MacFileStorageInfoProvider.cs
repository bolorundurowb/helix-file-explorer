using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.MacOS;

public sealed class MacFileStorageInfoProvider : IFileStorageInfoProvider
{
    public FileStorageInfo? GetStorageInfo(string filePath)
    {
        var stat = MacNative.Read(filePath);
        return stat.IsRegular && stat.Inode != 0
            ? new FileStorageInfo((uint)stat.Device, stat.Inode, stat.LinkCount, stat.IsDataless)
            : null;
    }
}
