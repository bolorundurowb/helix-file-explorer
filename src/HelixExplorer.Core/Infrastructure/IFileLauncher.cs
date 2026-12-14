namespace HelixExplorer.Core.Infrastructure;

public interface IFileLauncher
{
    Task OpenAsync(string path);
}
