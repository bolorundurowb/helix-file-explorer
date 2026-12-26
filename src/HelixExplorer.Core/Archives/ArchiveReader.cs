using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// Reads members one at a time. An item is only valid until the next one is requested, because a
/// compressed TAR is a single forward-only stream.
/// </summary>
internal static class ArchiveReader
{
    public static IEnumerable<ArchiveItem> Read(string archivePath)
    {
        // SharpCompress cannot open a gzip-compressed TAR as a random-access archive.
        if (ArchiveFormats.GetKind(archivePath) == ArchiveKind.TarGZip)
        {
            using var file = OpenSequential(archivePath);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                if (IsFile(entry) || entry.EntryType == TarEntryType.Directory)
                    yield return new ArchiveItem(entry);
            }

            yield break;
        }

        using var archive = ArchiveFactory.OpenArchive(new FileInfo(archivePath));
        foreach (var entry in archive.Entries)
            yield return new ArchiveItem(entry);
    }

    public static FileStream OpenSequential(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.SequentialScan);

    public static bool IsFile(TarEntry entry)
        => entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile;

    public static string NormalizeKey(string? key)
    {
        var normalized = (key ?? string.Empty).Replace('\\', '/').Trim('/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..].TrimStart('/');

        return normalized == "." ? string.Empty : normalized;
    }
}

internal readonly struct ArchiveItem
{
    private readonly IArchiveEntry? _entry;
    private readonly TarEntry? _tarEntry;

    public ArchiveItem(IArchiveEntry entry)
    {
        _entry = entry;
        Key = ArchiveReader.NormalizeKey(entry.Key);
    }

    public ArchiveItem(TarEntry entry)
    {
        _tarEntry = entry;
        Key = ArchiveReader.NormalizeKey(entry.Name);
    }

    public string Key { get; }

    public bool IsDirectory => _entry?.IsDirectory ?? _tarEntry!.EntryType == TarEntryType.Directory;

    public long Size => _entry?.Size ?? _tarEntry!.Length;

    public DateTime? LastModified => _entry is not null ? _entry.LastModifiedTime : _tarEntry!.ModificationTime.LocalDateTime;

    public Stream Open() => _entry is not null ? _entry.OpenEntryStream() : _tarEntry!.DataStream ?? Stream.Null;

    public void ExtractTo(string path)
    {
        if (_entry is not null)
            _entry.WriteToFile(path, new ExtractionOptions { Overwrite = false });
        else
            _tarEntry!.ExtractToFile(path, overwrite: false);
    }
}
