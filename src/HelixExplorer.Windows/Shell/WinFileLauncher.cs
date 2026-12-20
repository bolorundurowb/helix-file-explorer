using System.Diagnostics;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Windows.Shell;

public sealed class WinFileLauncher(IStaTaskScheduler scheduler) : IFileLauncher
{
    public Task OpenAsync(string path) => scheduler.Run(() =>
    {
        // Session data may be stale. Never pass a URI or command from history to the shell.
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException();

        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    });

    public Task OpenUrlAsync(Uri url) => scheduler.Run(() =>
    {
        if (!url.IsAbsoluteUri || url.Scheme is not ("https" or "http"))
            throw new ArgumentException("Invalid web address.", nameof(url));
        using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    });
}
