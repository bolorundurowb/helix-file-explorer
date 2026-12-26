using HelixExplorer.Core.Search;

namespace HelixExplorer.Core.Archives;

public sealed record ArchiveBudgets(
    int MaxNestingDepth = 4,
    long MaxDecompressedBytes = 256L * 1024 * 1024,
    int MaxEntryCount = 10_000,
    int MaxContentSearchBytesPerFile = 1024 * 1024,
    int MaxSearchMatches = 1_000)
{
    public static ArchiveBudgets Default { get; } = new();
}

public sealed record ArchivePasswordRequest(
    string ArchiveName,
    string VirtualPath,
    bool IsRetry);

public sealed record ArchiveOperationOptions(
    ArchiveBudgets? Budgets = null,
    Func<ArchivePasswordRequest, CancellationToken, ValueTask<string?>>? PasswordProvider = null)
{
    public ArchiveBudgets EffectiveBudgets => Budgets ?? ArchiveBudgets.Default;
}

public sealed record ArchiveSearchOptions(
    bool SearchContents = true,
    bool SearchNestedArchives = true,
    ArchiveBudgets? Budgets = null,
    Func<ArchivePasswordRequest, CancellationToken, ValueTask<string?>>? PasswordProvider = null)
{
    public ArchiveBudgets EffectiveBudgets => Budgets ?? ArchiveBudgets.Default;
}

public sealed record ArchiveSearchResult(
    IReadOnlyList<SearchMatchItem> Items,
    int ScannedCount,
    int UnreadableCount,
    bool Capped,
    string? Notice = null)
{
    public static ArchiveSearchResult Empty { get; } = new([], 0, 0, false);
}

public sealed record ArchiveExtractionResult(
    IReadOnlyList<string> ExtractedPaths,
    int SkippedUnsafeCount,
    int SkippedCount,
    string? Notice = null)
{
    public static ArchiveExtractionResult Empty { get; } = new([], 0, 0);
}

public sealed class ArchiveBudgetExceededException(string message) : InvalidOperationException(message);

public sealed class ArchivePasswordRequiredException(string message) : UnauthorizedAccessException(message);
