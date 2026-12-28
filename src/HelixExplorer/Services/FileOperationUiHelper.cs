using HelixExplorer.Localization;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

public static class FileOperationUiHelper
{
    public static IFileConflictResolver CreateConflictResolver(IUserDialogService dialogs)
        => new FileConflictResolver(dialogs);

    public static async Task ReportResultAsync(
        IUserDialogService dialogs,
        FileOperationResult result,
        string operationName,
        Action<string> setStatusText)
    {
        if (result.Failed > 0)
        {
            var first = result.Failures[0];
            await dialogs.ShowErrorAsync(
                UiStrings.Format("Failed2", operationName),
                $"{Path.GetFileName(first.Path)}: {first.Message}").ConfigureAwait(true);
        }

        if (result.HasIssues)
            await dialogs.ShowOperationSummaryAsync(result, operationName).ConfigureAwait(true);

        if (result.Succeeded > 0 && !result.HasIssues)
            setStatusText(UiStrings.Format("CompletedItemS", operationName, result.Succeeded));
        else if (result.Failed > 0 && result.Succeeded == 0)
            setStatusText(UiStrings.Format("Failed2", operationName));
    }
}
