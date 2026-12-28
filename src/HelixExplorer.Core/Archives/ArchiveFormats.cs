using HelixExplorer.Core.Localization;

namespace HelixExplorer.Core.Archives;

public enum ArchiveFormat
{
    Zip,
    TarGZip,
    Tar,
    SevenZip,
    Rar,
}

public enum ArchiveCompressionLevel
{
    Store,
    Fastest,
    Balanced,
    Smallest,
}

/// <summary>
/// What a provider can do with one archive format. A limitation is user-facing text that explains why
/// an option is unavailable, and is null when the option is available.
/// </summary>
public sealed record ArchiveFormatInfo(
    ArchiveFormat Format,
    string DisplayName,
    string Extension,
    IReadOnlyList<ArchiveCompressionLevel> Levels,
    string? CreationLimitation = null,
    string? LevelLimitation = null,
    string? VerificationLimitation = null)
{
    public bool CanCreate => CreationLimitation is null;

    public bool CanChooseLevel => Levels.Count > 1;

    public bool CanVerify => VerificationLimitation is null;
}

/// <summary>
/// Which checks are available for an existing archive. A null limitation means the check can run.
/// </summary>
public sealed record ArchiveInspectionSupport(string? IntegrityLimitation = null, string? ComparisonLimitation = null)
{
    public bool CanTestIntegrity => IntegrityLimitation is null;

    public bool CanCompare => ComparisonLimitation is null;
}

internal enum ArchiveKind
{
    Zip,
    SevenZip,
    Rar,
    Tar,
    TarGZip,
    GZip,
    Other,
}

internal static class ArchiveFormats
{
    internal static IReadOnlyList<ArchiveFormatInfo> All { get; } =
    [
        new(ArchiveFormat.Zip, "ZIP", ".zip",
            [ArchiveCompressionLevel.Store, ArchiveCompressionLevel.Fastest, ArchiveCompressionLevel.Balanced, ArchiveCompressionLevel.Smallest]),
        new(ArchiveFormat.TarGZip, "TAR.GZ", ".tar.gz",
            [ArchiveCompressionLevel.Fastest, ArchiveCompressionLevel.Balanced, ArchiveCompressionLevel.Smallest]),
        new(ArchiveFormat.Tar, "TAR", ".tar", [ArchiveCompressionLevel.Store],
            LevelLimitation: DomainStrings.Get("ArchiveTarNoCompression"),
            VerificationLimitation: DomainStrings.Get("ArchiveTarNoChecksums")),
        new(ArchiveFormat.SevenZip, "7z", ".7z", [],
            CreationLimitation: DomainStrings.Get("ArchiveCannotCreate7z")),
        new(ArchiveFormat.Rar, "RAR", ".rar", [],
            CreationLimitation: DomainStrings.Get("ArchiveCannotCreateRar")),
    ];

    internal static ArchiveFormatInfo Get(ArchiveFormat format) => All.First(info => info.Format == format);

    internal static ArchiveKind GetKind(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => ArchiveKind.Zip,
        ArchiveFormat.TarGZip => ArchiveKind.TarGZip,
        ArchiveFormat.Tar => ArchiveKind.Tar,
        ArchiveFormat.SevenZip => ArchiveKind.SevenZip,
        ArchiveFormat.Rar => ArchiveKind.Rar,
        _ => ArchiveKind.Other,
    };

    internal static ArchiveKind GetKind(string path)
    {
        if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            return ArchiveKind.TarGZip;

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".zip" => ArchiveKind.Zip,
            ".7z" => ArchiveKind.SevenZip,
            ".rar" => ArchiveKind.Rar,
            ".tar" => ArchiveKind.Tar,
            ".tgz" => ArchiveKind.TarGZip,
            ".gz" => ArchiveKind.GZip,
            _ => ArchiveKind.Other,
        };
    }

    internal static ArchiveInspectionSupport GetInspectionSupport(string path) => GetKind(path) switch
    {
        ArchiveKind.Other => new(
            DomainStrings.Format("ArchiveCannotTestExtension", Path.GetExtension(path)),
            DomainStrings.Format("ArchiveCannotListExtension", Path.GetExtension(path))),
        ArchiveKind.GZip => new(ComparisonLimitation: DomainStrings.Get("ArchiveGzipNoFolders")),
        _ => new(),
    };
}
