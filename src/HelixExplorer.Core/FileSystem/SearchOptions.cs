using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

/// <summary>Bounds for a recursive search so a large tree cannot produce unbounded work or results.</summary>
public sealed record SearchOptions
{
    public int MaxResults { get; init; } = 500;

    public int MaxDepth { get; init; } = 16;

    public bool IncludeHiddenAndSystem { get; init; }

    /// <summary>When true, scan text-file contents for a literal (non-glob) query.</summary>
    public bool SearchFileContents { get; init; } = true;

    /// <summary>Use the configured filename index when available, with equivalent direct traversal otherwise.</summary>
    public bool UseFilenameIndex { get; init; }
    /// <summary>Directory roots and descendants to omit from the search.</summary>
    public IReadOnlyList<string> ExcludedDirectories { get; init; } = [];
    public long MaxContentBytes { get; init; } = Search.TextFileClassifier.DefaultMaxBytes;

    /// <summary>Maximum number of matched items buffered before flushing a streamed UI batch.</summary>
    public int StreamBatchSize { get; init; } = 24;

    /// <summary>Maximum characters returned in an extracted content match snippet.</summary>
    public int MaxSnippetLength { get; init; } = Search.FileContentSearcher.DefaultMaxSnippetLength;

    public static readonly SearchOptions Default = new();
}

public sealed record SearchResult(IReadOnlyList<FileSystemEntry> Entries, bool Capped)
{
    public static readonly SearchResult Empty = new(Array.Empty<FileSystemEntry>(), false);
}
