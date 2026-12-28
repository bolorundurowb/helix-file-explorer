using HelixExplorer.Localization;
using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels;

public sealed class FileOpenCoordinator(
    IFileLauncher launcher,
    IArchiveProvider archive,
    ILogger<FileOpenCoordinator> logger)
{
    public event EventHandler<string>? FileOpened;

    public void Open(string path, Action<string> reportFailure)
        => FireAndForgetSafe.Run(OpenAsync(path, reportFailure), logger);

    public void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            FireAndForgetSafe.Run(launcher.OpenUrlAsync(uri), logger);
    }

    public async Task OpenAsync(string path, Action<string> reportFailure)
    {
        var isMember = ArchivePath.IsVirtual(path);
        try
        {
            var target = isMember ? await archive.ExtractEntryAsync(path) : path;
            if (string.IsNullOrEmpty(target))
            {
                reportFailure(UiStrings.Format("CouldNotExtract", Path.GetFileName(path)));
                return;
            }

            await launcher.OpenAsync(target);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to open a file");
            reportFailure(UiStrings.Format("CouldNotOpen", Path.GetFileName(path)));
            return;
        }

        // Extracted members only live until shutdown.
        if (!isMember)
            FileOpened?.Invoke(this, path);
    }
}
