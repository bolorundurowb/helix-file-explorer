using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Localization;
using HelixExplorer.Services;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.ViewModels.Pane;

public sealed class PaneFileOperationCoordinator(
    IFileOperationService fileOps,
    IClipboardService clipboard,
    IOsFileClipboard osClipboard,
    IUserDialogService dialogs,
    IFileOperationReporter operationReporter,
    IFileOperationHistory history,
    ILogger<PaneFileOperationCoordinator> logger)
{
    /// <summary>
    /// Records a completed operation on the undo stack when it left something reversible behind.
    /// </summary>
    /// <remarks>
    /// Merge is excluded outright: it destroys the information needed to tell the merged result apart
    /// from what the destination already held, so no inverse exists. Everything else is pushed on its
    /// recorded successes alone, which is why a partly failed batch still yields a usable undo.
    /// </remarks>
    private void PushHistory(FileOperationResult result, UndoableOperationKind kind, string description)
    {
        if (result.UsedMerge || result.Changes.Count == 0)
            return;

        history.Push(new FileOperationBatch(kind, description, result.Changes)
        {
            ReplacedItemsRecycled = result.ReplacedItemsRecycled
        });
    }

    public async Task<bool> HasPastePayloadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await ResolvePastePayloadAsync(true, cancellationToken) is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check clipboard formats");
            return false;
        }
    }

    public async Task PasteAsync(
        string currentPath,
        Func<Task> refreshAsync,
        Action<string> setStatusText,
        Action<string>? beginRename = null)
    {
        if (string.IsNullOrEmpty(currentPath))
            return;

        var reporting = false;
        try
        {
            var content = await ResolvePastePayloadAsync(false);
            if (content is null)
            {
                setStatusText(UiStrings.ClipboardHasNoFiles);
                return;
            }

            if (content is not ClipboardContent.Files payload)
            {
                var path = await fileOps.CreateFileAsync(currentPath, content, dialogs.ChoosePasteFormatAsync);
                history.Push(new FileOperationBatch(UndoableOperationKind.CreateFile,
                    UiStrings.Format("CreationOf", Path.GetFileName(path)), [new FileOperationChange(path, path)]));
                await refreshAsync();
                beginRename?.Invoke(path);
                return;
            }

            var kind = payload.Operation == ClipboardOperation.Cut
                ? FileOperationKind.Move
                : FileOperationKind.Copy;
            var title = kind == FileOperationKind.Move ? UiStrings.MovingItems : UiStrings.CopyingItems;
            operationReporter.Begin(
                kind,
                payload.Paths.Count,
                title,
                SummarizeSource(payload.Paths),
                currentPath);
            reporting = true;

            await PasteFilesAsync(payload, currentPath, kind, refreshAsync, setStatusText);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                setStatusText(UiStrings.OperationCancelled);
                if (reporting)
                    operationReporter.Cancelled(UiStrings.OperationCancelled);
                return;
            }

            logger.LogError(ex, "Paste failed");
            await dialogs.ShowErrorAsync(UiStrings.PasteFailed, FileSystemErrorMessages.Describe(ex, currentPath)).ConfigureAwait(true);
            setStatusText(UiStrings.PasteFailed);
            if (reporting)
                operationReporter.Fail(UiStrings.PasteFailed);
        }
    }

    private async Task PasteFilesAsync(ClipboardContent.Files payload, string currentPath,
        FileOperationKind kind, Func<Task> refreshAsync, Action<string> setStatusText)
    {
        var progress = new Progress<FileOperationProgress>(p => operationReporter.Report(p));
        var conflicts = FileOperationUiHelper.CreateConflictResolver(dialogs);
        FileOperationResult result;
        if (payload.Operation == ClipboardOperation.Cut)
        {
            result = await fileOps.MoveAsync(
                payload.Paths,
                currentPath,
                progress,
                conflicts,
                operationReporter.CancellationToken,
                operationReporter).ConfigureAwait(true);
            if (result.Succeeded > 0)
                clipboard.Clear();
        }
        else
        {
            result = await fileOps.CopyAsync(
                payload.Paths,
                currentPath,
                progress,
                conflicts,
                operationReporter.CancellationToken,
                operationReporter).ConfigureAwait(true);
        }

        PushHistory(
            result,
            kind == FileOperationKind.Move ? UndoableOperationKind.Move : UndoableOperationKind.Copy,
            kind == FileOperationKind.Move
                ? UiStrings.UndoMoveDescription(result.Changes.Count)
                : UiStrings.UndoCopyDescription(result.Changes.Count));

        await refreshAsync().ConfigureAwait(true);
        if (result.Failed > 0)
        {
            var errors = result.Failures.Select(f => $"{Path.GetFileName(f.Path)}: {f.Message}").ToList();
            var retryRequest = FileOperationRetryPlanner.BuildRequest(kind, payload.Paths, currentPath, result);
            if (result.Succeeded > 0)
            {
                operationReporter.CompletePartial(
                    kind,
                    result.Succeeded,
                    result.Failed,
                    UiStrings.Format("CompletedFailed", result.Succeeded, result.Failed),
                    errors,
                    currentPath,
                    canUndo: result.Changes.Count > 0,
                    retryRequest: retryRequest);
            }
            else
            {
                operationReporter.Fail(
                    UiStrings.Format(result.Failed == 1 ? "ItemsFailedOne" : "ItemsFailedOther", result.Failed),
                    errors,
                    currentPath,
                    retryRequest: retryRequest);
            }
        }
        else
        {
            operationReporter.Complete(
                kind,
                result.Succeeded,
                result.Succeeded > 0
                    ? (kind == FileOperationKind.Move
                        ? UiStrings.MovedItems(result.Succeeded)
                        : UiStrings.CopiedItems(result.Succeeded))
                    : UiStrings.NoItemsCopied,
                currentPath,
                canUndo: result.Changes.Count > 0);
        }

        await FileOperationUiHelper.ReportResultAsync(
            dialogs,
            result,
            kind == FileOperationKind.Move ? UiStrings.Get("Move") : UiStrings.Get("Copy"),
            setStatusText).ConfigureAwait(true);
    }

    public async Task<FileOperationResult> HandleDropAsync(
        string destinationPath,
        IReadOnlyList<string> paths,
        bool isCopy,
        Func<Task> refreshAsync,
        Action<string> setStatusText,
        bool reportPartialFailure = false)
    {
        if (string.IsNullOrEmpty(destinationPath) || paths.Count == 0)
            return FileOperationResult.Empty;

        var filtered = GetDroppablePaths(destinationPath, paths, isCopy);
        if (filtered.Count == 0)
            return FileOperationResult.Empty;

        try
        {
            var kind = isCopy ? FileOperationKind.Copy : FileOperationKind.Move;
            operationReporter.Begin(
                kind,
                filtered.Count,
                isCopy ? UiStrings.CopyingItems : UiStrings.MovingItems,
                SummarizeSource(filtered),
                destinationPath);

            var result = await TransferDroppedFilesAsync(filtered, destinationPath, isCopy).ConfigureAwait(true);
            await ReportDropResultAsync(filtered, result, kind, isCopy, reportPartialFailure, destinationPath, setStatusText).ConfigureAwait(true);
            await refreshAsync().ConfigureAwait(true);
            return result;
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                setStatusText(UiStrings.OperationCancelled);
                operationReporter.Cancelled(UiStrings.OperationCancelled);
                return FileOperationResult.Empty;
            }

            logger.LogError(ex, "Drop failed");
            await dialogs.ShowErrorAsync(UiStrings.DropFailed, ex.Message).ConfigureAwait(true);
            setStatusText(UiStrings.DropFailed);
            operationReporter.Fail(UiStrings.DropFailed);
            return FileOperationResult.Empty;
        }
    }

    private async Task<FileOperationResult> TransferDroppedFilesAsync(
        IReadOnlyList<string> paths, string destinationPath, bool isCopy)
    {
        var progress = new Progress<FileOperationProgress>(operationReporter.Report);
        var conflicts = FileOperationUiHelper.CreateConflictResolver(dialogs);
        var cancellationToken = operationReporter.CancellationToken;
        return isCopy
            ? await fileOps.CopyAsync(paths, destinationPath, progress, conflicts, cancellationToken, operationReporter).ConfigureAwait(true)
            : await fileOps.MoveAsync(paths, destinationPath, progress, conflicts, cancellationToken, operationReporter).ConfigureAwait(true);
    }

    private async Task ReportDropResultAsync(
        IReadOnlyList<string> submittedPaths,
        FileOperationResult result,
        FileOperationKind kind,
        bool isCopy,
        bool reportPartialFailure,
        string destinationPath,
        Action<string> setStatusText)
    {
        PushHistory(
            result,
            isCopy ? UndoableOperationKind.Copy : UndoableOperationKind.Move,
            isCopy ? UiStrings.UndoCopyDescription(result.Changes.Count) : UiStrings.UndoMoveDescription(result.Changes.Count));

        if (reportPartialFailure && result.Failed > 0)
        {
            var errors = result.Failures.Select(f => $"{Path.GetFileName(f.Path)}: {f.Message}").ToList();
            var retryRequest = FileOperationRetryPlanner.BuildRequest(kind, submittedPaths, destinationPath, result);
            operationReporter.CompletePartial(
                kind,
                result.Succeeded,
                result.Failed,
                UiStrings.Format("CompletedFailed", result.Succeeded, result.Failed),
                errors,
                destinationPath,
                canUndo: result.Changes.Count > 0,
                retryRequest: retryRequest);
        }
        else
        {
            operationReporter.Complete(
                kind,
                result.Succeeded,
                isCopy ? UiStrings.CopiedItems(result.Succeeded) : UiStrings.MovedItems(result.Succeeded),
                destinationPath,
                canUndo: result.Changes.Count > 0);
        }

        await FileOperationUiHelper.ReportResultAsync(dialogs, result, isCopy ? UiStrings.Get("Copy") : UiStrings.Get("Move"), setStatusText)
            .ConfigureAwait(true);
    }

    public async Task DeleteAsync(
        IReadOnlyList<string> paths,
        bool permanently,
        Func<Task> refreshAsync,
        Action<string> setStatusText)
    {
        if (paths.Count == 0)
            return;

        try
        {
            var kind = FileOperationKind.Delete;
            var title = permanently ? UiStrings.PermanentlyDeleteTitle : UiStrings.DeletingItems;
            operationReporter.Begin(kind, paths.Count, title);

            var progress = new Progress<FileOperationProgress>(p => operationReporter.Report(p));
            var result = await fileOps.DeleteAsync(
                paths,
                permanently,
                progress,
                operationReporter.CancellationToken,
                operationReporter).ConfigureAwait(true);

            // A permanent delete has no inverse, so only recycle deletes reach the history. Changes
            // whose bin entry could not be located are dropped: restoring needs the $R path.
            if (!permanently)
            {
                var restorable = result.Changes.Where(c => c.RecycleItemPath is not null).ToList();
                PushHistory(
                    result with { Changes = restorable },
                    UndoableOperationKind.RecycleDelete,
                    UiStrings.UndoDeleteDescription(restorable.Count));
            }

            await refreshAsync().ConfigureAwait(true);
            operationReporter.Complete(
                kind,
                result.Succeeded,
                result.Succeeded > 0
                    ? UiStrings.DeletedItems(result.Succeeded)
                    : UiStrings.NoItemsDeleted);

            await FileOperationUiHelper.ReportResultAsync(
                dialogs,
                result,
                UiStrings.Get("Delete"),
                setStatusText).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                setStatusText(UiStrings.OperationCancelled);
                operationReporter.Cancelled(UiStrings.OperationCancelled);
                return;
            }

            logger.LogError(ex, "Delete failed");
            await dialogs.ShowErrorAsync(UiStrings.DeleteFailed, ex.Message).ConfigureAwait(true);
            setStatusText(UiStrings.DeleteFailed);
            operationReporter.Fail(UiStrings.DeleteFailed);
        }
    }

    public async Task PublishToOsClipboardAsync(IReadOnlyList<string> paths, ClipboardOperation operation)
    {
        try
        {
            await osClipboard.SetFilesAsync(paths, operation).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "OS clipboard publish failed");
        }
    }

    public static string? GetPhysicalHostDirectory(string currentPath, bool isArchive)
    {
        if (ArchivePath.IsVirtual(currentPath)
            && ArchivePath.TryParse(currentPath, out var archiveFile, out _))
        {
            return Path.GetDirectoryName(archiveFile);
        }

        if (!isArchive && !string.IsNullOrEmpty(currentPath))
            return currentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return null;
    }

    public static string GetUniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return path;

        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);

        for (var i = 2; i < 100; i++)
        {
            var candidate = Path.Combine(directory, $"{fileName} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }

        return Path.Combine(directory, $"{fileName} ({Guid.NewGuid():N}){extension}");
    }

    public static string GetUniqueDirectory(string path)
    {
        if (!Directory.Exists(path))
            return path;

        for (var i = 2; i < 100; i++)
        {
            var candidate = $"{path} ({i})";
            if (!Directory.Exists(candidate))
                return candidate;
        }

        return $"{path} ({Guid.NewGuid():N})";
    }

    public static bool IsSameOrChildPath(string directory, string path)
        => PathUtilities.IsSameOrChildPath(directory, path);

    public static IReadOnlyList<string> GetDroppablePaths(
        string destinationPath,
        IReadOnlyList<string> paths,
        bool isCopy)
        => paths
            .Where(path => CanDropPath(destinationPath, path, isCopy))
            .ToList();

    public static bool CanDropPath(string destinationPath, string sourcePath, bool isCopy)
    {
        if (string.IsNullOrWhiteSpace(destinationPath) || string.IsNullOrWhiteSpace(sourcePath))
            return false;

        if (PathUtilities.PathsEqual(destinationPath, sourcePath))
            return false;

        if (PathUtilities.IsSameOrChildPath(sourcePath, destinationPath))
            return false;

        if (!isCopy
            && GetParentDirectory(sourcePath) is { } parent
            && PathUtilities.PathsEqual(parent, destinationPath))
        {
            return false;
        }

        return true;
    }

    private static string? GetParentDirectory(string path)
    {
        try
        {
            var normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.IsNullOrEmpty(normalized) ? null : Path.GetDirectoryName(normalized);
        }
        catch
        {
            return null;
        }
    }

    public async Task RenameAsync(
        string oldPath,
        string newName,
        bool isDirectory,
        Func<Task> refreshAsync,
        Action onClearRename,
        Action<string> setStatusText)
    {
        try
        {
            var oldName = Path.GetFileName(oldPath);
            if (!isDirectory && !string.Equals(
                    Path.GetExtension(oldName),
                    Path.GetExtension(newName),
                    StringComparison.OrdinalIgnoreCase))
            {
                var confirmed = await dialogs.ConfirmAsync(
                    UiStrings.ChangeFileExtension,
                    UiStrings.ConfirmFileExtensionChange(oldName, newName),
                    confirmLabel: UiStrings.ConfirmRename,
                    destructive: true).ConfigureAwait(true);
                if (!confirmed)
                {
                    onClearRename();
                    return;
                }
            }

            var result = await fileOps.RenameAsync(oldPath, newName).ConfigureAwait(true);
            if (result.Failed > 0)
            {
                await dialogs.ShowErrorAsync(UiStrings.RenameFailed, result.Failures[0].Message).ConfigureAwait(true);
                setStatusText(UiStrings.RenameFailed);
                onClearRename();
                return;
            }

            PushHistory(result, UndoableOperationKind.Rename, UiStrings.UndoRenameDescription(newName));

            onClearRename();
            await refreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Rename failed for '{Path}'", oldPath);
            setStatusText(UiStrings.RenameFailed);
            onClearRename();
        }
    }

    public async Task<(string? Folder, string? Error, string? Status)> MoveToNewFolderAsync(
        string parent, string name, IReadOnlyList<string> sources)
    {
        if (operationReporter.IsBusy)
            return (null, UiStrings.UndoBusy, null);

        operationReporter.Begin(FileOperationKind.Move, sources.Count, UiStrings.MovingItems);
        string? folder;
        try
        {
            folder = await fileOps.CreateExactFolderAsync(parent, name).ConfigureAwait(true);
        }
        catch (ArgumentException)
        {
            var error = UiStrings.Get("EnterAValidFolderName");
            operationReporter.Fail(error);
            return (null, error, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not create move destination in '{Path}'", parent);
            var error = FileSystemErrorMessages.DescribeFileOperation(ex);
            operationReporter.Fail(error);
            return (null, error, null);
        }

        if (folder is null)
        {
            var error = UiStrings.Get("AnItemWithThatNameAlreadyExists");
            operationReporter.Fail(error);
            return (null, error, null);
        }

        var cancellation = operationReporter.CancellationToken;
        var (changes, failures) = await MoveNewFolderItemsAsync(folder, sources, cancellation).ConfigureAwait(true);

        if (changes.Count > 0)
        {
            history.Push(new FileOperationBatch(UndoableOperationKind.Move,
                UiStrings.UndoMoveDescription(changes.Count), changes) { CreatedFolderPath = folder });
        }
        else if (await fileOps.TryRemoveEmptyFolderAsync(folder).ConfigureAwait(true))
        {
            folder = null;
        }

        var status = UiStrings.Format("MovedOfItems", changes.Count, sources.Count);
        if (cancellation.IsCancellationRequested)
            operationReporter.Cancelled(status);
        else if (changes.Count == 0)
            operationReporter.Fail(status);
        else
            operationReporter.Complete(FileOperationKind.Move, changes.Count, status);

        if (changes.Count != sources.Count)
            await ShowMoveToFolderSummaryAsync(status, changes, failures).ConfigureAwait(true);

        return (folder, null, status);
    }

    private async Task<(List<FileOperationChange> Changes, List<string> Failures)> MoveNewFolderItemsAsync(
        string folder, IReadOnlyList<string> sources, CancellationToken cancellation)
    {
        var changes = new List<FileOperationChange>(sources.Count);
        var failures = new List<string>();
        foreach (var source in sources)
        {
            if (cancellation.IsCancellationRequested)
                break;

            operationReporter.Report(new FileOperationProgress(changes.Count + failures.Count, sources.Count,
                source, FileOperationKind.Move));
            try
            {
                // Each item is a same-folder move. Observe cancellation between items so every applied
                // move is recorded even when the batch is cancelled.
                var result = await fileOps.MoveAsync([source], folder, ct: cancellation, control: operationReporter)
                    .ConfigureAwait(true);
                if (result.Changes.Count > 0)
                    changes.AddRange(result.Changes);
                else
                    failures.Add($"{Path.GetFileName(source)}: {result.Failures.FirstOrDefault()?.Message ?? UiStrings.Get("ItemUnavailable")}");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not move '{Path}' into the new folder", source);
                failures.Add($"{Path.GetFileName(source)}: {FileSystemErrorMessages.DescribeFileOperation(ex)}");
            }
        }
        return (changes, failures);
    }

    private Task ShowMoveToFolderSummaryAsync(
        string status, IReadOnlyList<FileOperationChange> changes, IReadOnlyList<string> failures)
    {
        var moved = changes.Count == 0 ? UiStrings.Get("NoItemsMoved") : UiStrings.Get("Moved") + Environment.NewLine
            + string.Join(Environment.NewLine, changes.Select(change => Path.GetFileName(change.SourcePath)));
        var detail = failures.Count == 0 ? moved : moved + Environment.NewLine + Environment.NewLine
            + UiStrings.Get("CouldNotMove") + Environment.NewLine + string.Join(Environment.NewLine, failures);
        return dialogs.ShowErrorAsync(status, detail);
    }

    public async Task<string?> CreateFolderAsync(
        string currentPath,
        Func<Task> refreshAsync,
        Action<string> setStatusText)
    {
        try
        {
            // The service uniquifies the name, so the folder that actually appeared may be
            // "New Folder (2)". Redo has to recreate that exact path rather than uniquifying again and
            // landing on a third name.
            var createdPath = await fileOps.CreateFolderAsync(currentPath, UiStrings.NewFolderDefaultName)
                .ConfigureAwait(true);

            history.Push(new FileOperationBatch(
                UndoableOperationKind.CreateFolder,
                UiStrings.UndoNewFolderDescription,
                [new FileOperationChange(currentPath, createdPath)]));

            await refreshAsync().ConfigureAwait(true);
            return createdPath;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "NewFolder failed in '{Path}'", currentPath);
            setStatusText(UiStrings.NewFolderFailed);
            return null;
        }
    }

    private async Task<ClipboardContent?> ResolvePastePayloadAsync(
        bool formatsOnly, CancellationToken cancellationToken = default)
    {
        var content = await osClipboard.ReadAsync(formatsOnly, cancellationToken);
        if (content is null && clipboard.Current is { } local)
            content = new ClipboardContent.Files(local.Paths, local.Operation);

        if (content is ClipboardContent.Files files &&
            !await Task.Run(() => HasValidLocalPaths(files.Paths), cancellationToken))
            return null;

        return content;
    }

    private static bool HasValidLocalPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return false;

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                return false;
        }

        return true;
    }

    private static string? SummarizeSource(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return null;

        var firstDir = Path.GetDirectoryName(paths[0]);
        if (string.IsNullOrWhiteSpace(firstDir))
            return Path.GetFileName(paths[0]);

        return paths.Count == 1
            ? Path.Combine(firstDir, Path.GetFileName(paths[0]))
            : firstDir;
    }
}
