using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Infrastructure;

public interface IFileOperationControl
{
    CancellationToken CancellationToken { get; }

    void WaitIfPaused(CancellationToken cancellationToken);
}

public interface IFileOperationReporter : IFileOperationControl
{
    /// <summary>
    /// True while an operation is in flight in this reporter's window.
    /// </summary>
    /// <remarks>
    /// On the interface rather than the concrete reporter because undo has to refuse to start while a
    /// forward operation is still running: applying an inverse against a half-written destination
    /// would act on paths the running batch is still changing.
    /// </remarks>
    bool IsBusy { get; }

    void Begin(FileOperationKind kind, int totalItems, string title);

    void Begin(
        FileOperationKind kind,
        int totalItems,
        string title,
        string? sourceSummary,
        string? destinationPath,
        long totalBytes = -1)
        => Begin(kind, totalItems, title);

    void Report(FileOperationProgress progress);

    void Complete(FileOperationKind kind, int itemCount, string message);

    void Complete(
        FileOperationKind kind,
        int itemCount,
        string message,
        string? destinationPath,
        bool canUndo = false,
        FileOperationRetryRequest? retryRequest = null)
        => Complete(kind, itemCount, message);

    void CompletePartial(
        FileOperationKind kind,
        int succeededCount,
        int failedCount,
        string message,
        IReadOnlyList<string> errorDetails,
        string? destinationPath = null,
        bool canUndo = false,
        FileOperationRetryRequest? retryRequest = null)
        => Fail(message);

    void Fail(string message);

    void Fail(
        string message,
        IReadOnlyList<string>? errorDetails,
        string? destinationPath = null,
        FileOperationRetryRequest? retryRequest = null)
        => Fail(message);

    void Cancelled(string message);

    /// <summary>
    /// Brief confirmation shown next to the status chip and then dropped. Not recorded in the
    /// status centre and does not affect <see cref="IsBusy"/>.
    /// </summary>
    void Note(string message);
}
