using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinFilePreviewSource : IFilePreviewSource
{
    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x00440000;

    internal static bool IsAvailableLocally(FileAttributes attributes)
        => (attributes & (OnlineOnly | FileAttributes.Directory | FileAttributes.Device)) == 0;

    public async Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
    {
        if (!IsAvailableLocally(File.GetAttributes(path)))
            return null;

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > maximumBytes)
            return null;

        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }
}
