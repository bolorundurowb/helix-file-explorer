using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.FileSystem;

public interface IFileOperationService
{
    ValueTask<FileOperationResult> CopyAsync(
        IReadOnlyList<string> sources,
        string destination,
        IProgress<FileOperationProgress>? progress = null,
        IFileConflictResolver? conflicts = null,
        CancellationToken ct = default,
        IFileOperationControl? control = null);

    ValueTask<FileOperationResult> MoveAsync(
        IReadOnlyList<string> sources,
        string destination,
        IProgress<FileOperationProgress>? progress = null,
        IFileConflictResolver? conflicts = null,
        CancellationToken ct = default,
        IFileOperationControl? control = null);

    ValueTask<FileOperationResult> MoveToPathAsync(string source, string destinationPath, CancellationToken ct = default)
        => ValueTask.FromException<FileOperationResult>(new NotSupportedException());

    ValueTask<FileOperationResult> DeleteAsync(
        IReadOnlyList<string> paths,
        bool permanently,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken ct = default,
        IFileOperationControl? control = null);

    ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default);

    ValueTask<string> CreateFileAsync(string parentPath, ClipboardContent content,
        Func<string, Task<bool?>> chooseFormat, CancellationToken ct = default);

    ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default);

    /// <summary>Returns null if the requested name is already taken.</summary>
    ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default);

    ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// Dry-run via the Shell file operation engine; does not modify the item.
    /// </summary>
    ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default);
}
