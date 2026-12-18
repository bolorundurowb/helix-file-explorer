namespace HelixExplorer.Core.FileSystem;

public enum FileOperationKind
{
    Copy,
    Move,
    Delete
}

public sealed record FileOperationProgress(
    int CompletedItems,
    int TotalItems,
    string? CurrentPath,
    FileOperationKind Kind,
    long TransferredBytes = -1,
    long TotalBytes = -1,
    string? SourceSummary = null,
    string? DestinationPath = null);
