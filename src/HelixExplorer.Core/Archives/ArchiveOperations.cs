namespace HelixExplorer.Core.Archives;

/// <param name="ReplaceExisting">
/// When false, an archive that already exists at the destination makes creation fail.
/// </param>
public sealed record ArchiveCreationRequest(
    IReadOnlyList<string> SourcePaths,
    string DestinationPath,
    ArchiveFormat Format = ArchiveFormat.Zip,
    ArchiveCompressionLevel Level = ArchiveCompressionLevel.Balanced,
    bool VerifyAfterCreation = false,
    bool ReplaceExisting = false);

/// <param name="ReplacedExisting">True when an earlier archive was overwritten and cannot be restored.</param>
/// <param name="Integrity">Null when verification was not requested.</param>
public sealed record ArchiveCreationResult(
    string ArchivePath,
    int FileCount,
    long SourceBytes,
    long ArchiveBytes,
    bool ReplacedExisting,
    ArchiveIntegrityReport? Integrity = null);

public enum ArchiveOperationPhase
{
    Compressing,
    Verifying,
}

public readonly record struct ArchiveOperationProgress(
    ArchiveOperationPhase Phase,
    long ProcessedBytes,
    long TotalBytes,
    string CurrentPath);

public enum ArchiveIntegrityStatus
{
    /// <summary>Every file was read and matched a checksum stored in the archive.</summary>
    Verified,

    /// <summary>No damage was found, but at least one file could not be confirmed.</summary>
    Incomplete,

    Damaged,
}

/// <param name="MemberPath">Null when the problem affects the whole archive.</param>
/// <param name="IsDamage">False when the member could not be checked, which does not mean it is damaged.</param>
public sealed record ArchiveIntegrityIssue(string? MemberPath, bool IsDamage, string Reason);

/// <param name="Issues">
/// Limited to <see cref="MaximumIssues"/> so a badly damaged archive cannot produce an unbounded list.
/// The counts always cover every file.
/// </param>
public sealed record ArchiveIntegrityReport(
    ArchiveIntegrityStatus Status,
    int VerifiedFiles,
    int DamagedFiles,
    int UncheckedFiles,
    IReadOnlyList<ArchiveIntegrityIssue> Issues)
{
    public const int MaximumIssues = 200;

    public int TotalFiles => VerifiedFiles + DamagedFiles + UncheckedFiles;
}

/// <summary>
/// The new archive did not pass its integrity check, so it was discarded before reaching the destination.
/// </summary>
public sealed class ArchiveVerificationException(ArchiveIntegrityReport report)
    : InvalidOperationException("The new archive did not pass its integrity check, so it was not saved.")
{
    public ArchiveIntegrityReport Report { get; } = report;
}

/// <param name="Path">Uses forward slashes and has no leading or trailing separator.</param>
public readonly record struct ArchiveMember(string Path, bool IsDirectory, long SizeBytes, DateTime ModifiedUtc);
