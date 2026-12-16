using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Services;

internal static class BatchRenameExecutor
{
    public static async Task<IReadOnlyList<FileOperationChange>> RunStepsAsync(
        IFileOperationService fileOperations,
        IReadOnlyList<FileOperationChange> steps,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var applied = new List<FileOperationChange>(steps.Count);
        foreach (var step in steps)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            var result = await fileOperations.RenameAsync(step.SourcePath, Path.GetFileName(step.DestinationPath))
                .ConfigureAwait(false);
            if (result.Succeeded != 1)
                break;

            applied.Add(step);
        }

        if (applied.Count == steps.Count)
            return applied;

        // Reverse the exact completed steps. A failed rollback leaves a valid prefix for manual undo.
        while (applied.Count > 0)
        {
            var last = applied[^1];
            var rollback = await fileOperations.RenameAsync(last.DestinationPath, Path.GetFileName(last.SourcePath))
                .ConfigureAwait(false);
            if (rollback.Succeeded != 1)
                break;

            applied.RemoveAt(applied.Count - 1);
        }

        return applied;
    }
}
