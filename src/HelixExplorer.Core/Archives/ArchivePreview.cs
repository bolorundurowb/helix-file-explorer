using HelixExplorer.Core.Localization;
using System.Buffers.Binary;
using System.IO.Compression;
using HelixExplorer.Core.Formatting;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;

namespace HelixExplorer.Core.Archives;

public sealed class ArchivePreviewNode
{
    internal ArchivePreviewNode(string name, int entryIndex, long size, bool isDirectory, bool isEncrypted)
    {
        Name = name;
        EntryIndex = entryIndex;
        Size = size;
        IsDirectory = isDirectory;
        IsEncrypted = isEncrypted;
    }

    public string Name { get; }
    public int EntryIndex { get; }
    public long Size { get; }
    public bool IsDirectory { get; }
    public bool IsEncrypted { get; }
    public string SizeLabel => IsDirectory ? string.Empty : FileSizeFormatter.FormatBinary(Size);
    public IReadOnlyList<ArchivePreviewNode> Children => MutableChildren;
    internal List<ArchivePreviewNode> MutableChildren { get; } = [];
}

public sealed record ArchivePreviewListing(
    IReadOnlyList<ArchivePreviewNode> Entries,
    int EntryCount,
    long ExpandedBytes,
    string? Notice = null)
{
    public const int MaximumArchiveBytes = 8 * 1024 * 1024;
}

public sealed record ArchiveMemberPreview(byte[]? Bytes, string? Notice = null);

internal static class ArchivePreview
{
    internal const int MaximumEntryCount = 512;
    private const int MaximumDepth = 12;
    private const int MaximumNodes = 1024;
    private const int MaximumMemberBytes = 2 * 1024 * 1024;
    private const long MaximumExpandedBytes = 64L * 1024 * 1024;
    internal static string LimitNotice => DomainStrings.Get("ThisArchiveExceedsTheSafePreviewLimitsOpen");
    private static string UnsupportedNotice => DomainStrings.Get("SafePreviewIsUnavailableForThisArchiveFormat");

    public static ArchivePreviewListing Inspect(byte[] bytes, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length >= ArchivePreviewListing.MaximumArchiveBytes)
            return new([], 0, 0, LimitNotice);

        var prepared = Prepare(bytes, path, token);
        if (prepared.Bytes is not { } data)
            return new([], 0, 0, prepared.Notice);

        using var stream = new MemoryStream(data, writable: false);
        using var archive = OpenPreparedArchive(stream, path);
        var roots = new List<ArchivePreviewNode>();
        var directories = new Dictionary<string, ArchivePreviewNode>(StringComparer.Ordinal);
        var nodeCount = 0;
        var index = 0;
        long expandedBytes = 0;

        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (index >= MaximumEntryCount || entry.Size < 0 || entry.Size > MaximumExpandedBytes - expandedBytes)
                return new([], 0, 0, LimitNotice);

            expandedBytes += entry.Size;
            if (!TryAddEntry(roots, directories, entry, index, ref nodeCount))
                return new([], 0, 0, LimitNotice);

            index++;
        }

        SortNodes(roots);
        return new(roots, index, expandedBytes);
    }

    private static bool TryAddEntry(List<ArchivePreviewNode> roots,
        Dictionary<string, ArchivePreviewNode> directories, IArchiveEntry entry, int index, ref int nodeCount)
    {
        var key = entry.Key ?? string.Empty;
        if (key.Length > 1024)
            return false;

        string[] segments = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > MaximumDepth)
            return false;

        var current = roots;
        var prefix = string.Empty;
        for (var part = 0; part < segments.Length; part++)
        {
            var isDirectory = part < segments.Length - 1 || entry.IsDirectory;
            var segment = segments[part];
            prefix += "/" + segment;
            if (isDirectory && directories.TryGetValue(prefix, out var existing))
            {
                current = existing.MutableChildren;
                continue;
            }

            if (++nodeCount > MaximumNodes)
                return false;

            var node = new ArchivePreviewNode(SafeDisplayName(segment), isDirectory ? -1 : index,
                isDirectory ? 0 : entry.Size, isDirectory, !isDirectory && entry.IsEncrypted);
            current.Add(node);
            if (isDirectory)
            {
                directories.Add(prefix, node);
                current = node.MutableChildren;
            }
        }

        return true;
    }

    public static ArchiveMemberPreview ReadMember(byte[] bytes, string path, int entryIndex, int maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entryIndex is < 0 or >= MaximumEntryCount || maximumBytes <= 0 || bytes.Length >= ArchivePreviewListing.MaximumArchiveBytes)
            return new(null, LimitNotice);

        maximumBytes = Math.Min(maximumBytes, MaximumMemberBytes);
        var prepared = Prepare(bytes, path, token);
        if (prepared.Bytes is not { } data)
            return prepared;

        using var archiveStream = new MemoryStream(data, writable: false);
        using var archive = OpenPreparedArchive(archiveStream, path);
        var currentIndex = 0;
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Size < 0 || entry.Size > MaximumExpandedBytes - expandedBytes)
                return new(null, LimitNotice);
            expandedBytes += entry.Size;
            if (currentIndex++ != entryIndex)
                continue;

            return ReadSelectedEntry(archive, entry, maximumBytes, token);
        }

        return new(null, DomainStrings.Get("ThisMemberIsNoLongerAvailable"));
    }

    private static ArchiveMemberPreview ReadSelectedEntry(IArchive archive, IArchiveEntry entry, int maximumBytes, CancellationToken token)
    {
        if (entry.IsEncrypted)
            return new(null, DomainStrings.Get("ThisMemberIsPasswordProtectedUseAnArchive"));
        if (entry.IsDirectory || entry.LinkTarget is not null)
            return new(null, DomainStrings.Get("ThisMemberDoesNotContainPreviewableFileData"));
        if (entry.Size > maximumBytes)
            return new(null, DomainStrings.Get("ThisMemberIsTooLargeToPreviewSafely"));
        if (archive.IsSolid)
            return new(null, DomainStrings.Get("MembersOfSolidArchivesNeedToBeOpened"));

        using var source = entry.OpenEntryStream();
        using var output = new MemoryStream((int)entry.Size);
        return CopyBounded(source, output, maximumBytes, token)
            ? new(output.ToArray())
            : new(null, DomainStrings.Get("ThisMemberExceedsTheSafePreviewSize"));
    }

    private static IArchive OpenPreparedArchive(Stream stream, string path)
        => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream)
            : TarArchive.OpenArchive(stream);

    private static ArchiveMemberPreview Prepare(byte[] bytes, string path, CancellationToken token)
    {
        // ZIP central directory metadata is uncompressed; TAR metadata is bounded by the data stream.
        // Other archive families may decompress headers before reporting their declared sizes.
        var extension = Path.GetExtension(path);
        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return IsBoundedZip(bytes) ? new(bytes) : new(null, DomainStrings.Get("TheZIPIsInvalidOrExceedsTheSafe"));
        if (extension.Equals(".tar", StringComparison.OrdinalIgnoreCase))
            return IsTarHeader(bytes) ? new(bytes) : new(null, DomainStrings.Get("ThisTARArchiveIsInvalidOpenTheArchive"));
        if (extension.Equals(".tgz", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            if (!CopyBounded(gzip, output, (int)MaximumExpandedBytes, token))
                return new(null, LimitNotice);

            var tarBytes = output.ToArray();
            return IsTarHeader(tarBytes) ? new(tarBytes) : new(null, DomainStrings.Get("ThisCompressedTARArchiveIsInvalid"));
        }

        return new(null, UnsupportedNotice);
    }

    private static bool IsTarHeader(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 512)
            return false;
        var header = bytes[..512];
        if (header.IndexOfAnyExcept((byte)0) < 0)
            return true;

        var checksum = 0;
        foreach (var digit in header[148..156])
        {
            if (digit is 0 or (byte)' ')
                continue;
            if (digit is < (byte)'0' or > (byte)'7')
                return false;
            checksum = (checksum * 8) + (digit - '0');
        }

        var computed = 0;
        for (var index = 0; index < header.Length; index++)
            computed += index is >= 148 and < 156 ? (byte)' ' : header[index];

        return computed == checksum;
    }

    private static bool IsBoundedZip(ReadOnlySpan<byte> bytes)
    {
        // Check the end record before SharpCompress allocates the central directory; ZIP64 and split
        // archives require a different metadata budget. No ZIP64 archive can fit this preview policy.
        const uint signature = 0x06054b50;
        var limit = Math.Max(0, bytes.Length - 22 - ushort.MaxValue);
        for (var position = bytes.Length - 22; position >= limit; position--)
        {
            var end = bytes[position..];
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != signature
                || BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length - 22)
                continue;

            var entries = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            return BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) == 0
                && BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) == entries
                && entries <= MaximumEntryCount && (long)offset + size == position
                && IsBoundedCentralDirectory(bytes.Slice((int)offset, (int)size), entries);
        }

        return false;
    }

    private static bool IsBoundedCentralDirectory(ReadOnlySpan<byte> directory, int count)
    {
        for (var entry = 0; entry < count; entry++)
        {
            if (directory.Length < 46 || BinaryPrimitives.ReadUInt32LittleEndian(directory) != 0x02014b50)
                return false;

            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[28..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[30..]);
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(directory[32..]);
            var headerLength = 46 + nameLength + extraLength + commentLength;
            if (nameLength > 1024 || headerLength > directory.Length)
                return false;

            directory = directory[headerLength..];
        }
        return directory.IsEmpty;
    }

    private static bool CopyBounded(Stream source, MemoryStream output, int limit, CancellationToken token)
    {
        Span<byte> buffer = stackalloc byte[8192];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = source.Read(buffer);
            if (count == 0)
                return true;
            if (count > limit - output.Length)
                return false;
            output.Write(buffer[..count]);
        }
    }

    private static string SafeDisplayName(string name)
        => string.Concat(name.Select(character => char.IsControl(character)
            || character is '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E' or '\u2066' or '\u2067' or '\u2068' or '\u2069'
            ? '\uFFFD' : character));

    private static void SortNodes(List<ArchivePreviewNode> nodes)
    {
        nodes.Sort((left, right) =>
        {
            var folderComparison = right.IsDirectory.CompareTo(left.IsDirectory);
            return folderComparison != 0 ? folderComparison : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        });
        foreach (var node in nodes)
            SortNodes(node.MutableChildren);
    }
}
