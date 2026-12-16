namespace HelixExplorer.Core.FileSystem;

public interface IFilePreviewSource
{
    Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken);
}
