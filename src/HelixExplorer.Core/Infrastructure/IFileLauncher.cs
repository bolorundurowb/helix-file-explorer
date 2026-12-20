namespace HelixExplorer.Core.Infrastructure;

public interface IFileLauncher
{
    Task OpenAsync(string path);
    Task OpenUrlAsync(Uri url) => Task.FromException(new NotSupportedException());
}
