using System.Buffers;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// Reads every member and compares it with the checksum stored in the archive. SharpCompress does not
/// report a ZIP checksum mismatch and <see cref="GZipStream"/> accepts a file that has been cut short,
/// so both checks are made here instead of relying on decompression to fail.
/// </summary>
internal static class ArchiveIntegrityTester
{
    private const int BufferSize = 128 * 1024;
    private const int GZipMinimumLength = 18;
    private const string DamagedMember = "The contents are damaged or do not match the stored checksum.";
    private const string DamagedArchive = "The archive is damaged, cut short or not in the expected format.";
    private const string PasswordProtected = "This file is password protected.";
    private const string UnsupportedMethod = "The compression method is not supported.";
    private const string NoChecksum = "The archive does not store a checksum for this file.";

    public static ArchiveIntegrityReport Test(
        string path,
        ArchiveKind kind,
        IProgress<ArchiveOperationProgress>? progress,
        IFileOperationControl? control,
        CancellationToken token)
    {
        var tracker = new ArchiveProgressTracker(ArchiveOperationPhase.Verifying, progress, control, token);
        var results = new ResultCollector();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            switch (kind)
            {
                case ArchiveKind.Zip or ArchiveKind.SevenZip or ArchiveKind.Rar:
                    TestIndexedArchive(path, kind, tracker, results, buffer);
                    break;
                case ArchiveKind.Tar:
                    TestTar(path, tracker, results, buffer);
                    break;
                case ArchiveKind.TarGZip or ArchiveKind.GZip:
                    TestGZip(path, containsTar: kind == ArchiveKind.TarGZip, tracker, results, buffer);
                    break;
                default:
                    results.AddArchiveIssue(isDamage: false, "This archive format cannot be tested.");
                    break;
            }
        }
        catch (Exception ex) when (IsReportable(ex))
        {
            var (isDamage, reason) = Classify(ex, DamagedArchive);
            results.AddArchiveIssue(isDamage, reason);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return results.ToReport();
    }

    private static void TestIndexedArchive(string path, ArchiveKind kind, ArchiveProgressTracker tracker, ResultCollector results, byte[] buffer)
    {
        using var archive = ArchiveFactory.OpenArchive(new FileInfo(path));
        var fileCount = 0;
        foreach (var entry in archive.Entries)
        {
            tracker.Checkpoint();
            if (entry.IsDirectory)
                continue;
            fileCount++;
            tracker.TotalBytes += Math.Max(0, entry.Size);
        }

        // Solid blocks have to be read in order. Opening their members one by one would decompress the
        // start of the block again for every file.
        if (kind == ArchiveKind.SevenZip || archive.IsSolid)
        {
            TestSequentially(archive, kind, fileCount, tracker, results, buffer);
            return;
        }

        foreach (var entry in archive.Entries)
        {
            if (!entry.IsDirectory)
                TestMember(entry, kind, entry.OpenEntryStream, tracker, results, buffer);
        }
    }

    private static void TestSequentially(IArchive archive, ArchiveKind kind, int fileCount, ArchiveProgressTracker tracker,
        ResultCollector results, byte[] buffer)
    {
        try
        {
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                // Later members share the same compressed block, so nothing after a failure can be trusted.
                if (!reader.Entry.IsDirectory
                    && !TestMember(reader.Entry, kind, reader.OpenEntryStream, tracker, results, buffer))
                    break;
            }
        }
        catch (Exception ex) when (IsReportable(ex))
        {
            var (isDamage, reason) = Classify(ex, DamagedArchive);
            results.AddArchiveIssue(isDamage, reason);
        }

        results.AddUnchecked(fileCount - results.FileCount);
    }

    private static bool TestMember(IEntry entry, ArchiveKind kind, Func<Stream> open, ArchiveProgressTracker tracker,
        ResultCollector results, byte[] buffer)
    {
        tracker.Checkpoint();
        var name = ArchiveReader.NormalizeKey(entry.Key);
        tracker.CurrentPath = name;
        if (entry.IsEncrypted)
        {
            results.AddUnchecked(name, PasswordProtected);
            return true;
        }

        if (entry.CompressionType == CompressionType.Unknown)
        {
            results.AddUnchecked(name, UnsupportedMethod);
            return true;
        }

        try
        {
            var crc = new Crc32();
            var length = 0L;
            using (var stream = open())
            {
                int count;
                while ((count = stream.Read(buffer, 0, BufferSize)) > 0)
                {
                    tracker.Checkpoint();
                    crc.Append(buffer.AsSpan(0, count));
                    length += count;
                    tracker.Advance(count);
                }
            }

            // ZIP always records a checksum. The other formats leave it at zero when they do not store
            // one, or when a file split across volumes only has checksums for its parts.
            var hasChecksum = kind == ArchiveKind.Zip || (entry.Crc != 0 && !entry.IsSplitAfter) || length == 0;
            if (length != entry.Size || (hasChecksum && crc.Value != (uint)entry.Crc))
                results.AddDamaged(name, DamagedMember);
            else if (hasChecksum)
                results.AddVerified();
            else
                results.AddUnchecked(name, NoChecksum);

            return true;
        }
        catch (Exception ex) when (IsReportable(ex))
        {
            var (isDamage, reason) = Classify(ex, DamagedMember);
            if (isDamage)
                results.AddDamaged(name, reason);
            else
                results.AddUnchecked(name, reason);
            return false;
        }
    }

    private static void TestTar(string path, ArchiveProgressTracker tracker, ResultCollector results, byte[] buffer)
    {
        using var file = ArchiveReader.OpenSequential(path);
        tracker.TotalBytes = file.Length;
        var fileCount = ReadTarMembers(file, file, tracker, buffer);
        results.AddUnchecked(fileCount);
        results.AddArchiveIssue(isDamage: false,
            "TAR does not store checksums. The files could be read, but their contents cannot be confirmed.");
    }

    private static void TestGZip(string path, bool containsTar, ArchiveProgressTracker tracker, ResultCollector results, byte[] buffer)
    {
        using var file = ArchiveReader.OpenSequential(path);
        tracker.TotalBytes = file.Length;
        if (file.Length < GZipMinimumLength)
        {
            results.AddArchiveIssue(isDamage: true, DamagedArchive);
            return;
        }

        using var gzip = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
        using var checksum = new ChecksumStream(gzip);
        var fileCount = containsTar ? ReadTarMembers(checksum, file, tracker, buffer) : 1;
        while (checksum.Read(buffer, 0, BufferSize) > 0)
        {
            tracker.Checkpoint();
            tracker.MoveTo(file.Position);
        }

        Span<byte> trailer = stackalloc byte[8];
        file.Position = file.Length - trailer.Length;
        file.ReadExactly(trailer);
        if (BinaryPrimitives.ReadUInt32LittleEndian(trailer) == checksum.Checksum
            && BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]) == (uint)checksum.BytesRead)
        {
            results.AddVerified(fileCount);
            return;
        }

        // The end record also fails to match when several gzip files have been joined together, which is
        // valid. The two cases cannot be told apart here, so neither success nor damage is claimed.
        results.AddUnchecked(fileCount);
        results.AddArchiveIssue(isDamage: false,
            "The end of the compressed data could not be confirmed. The archive may have been cut short.");
    }

    private static int ReadTarMembers(Stream source, FileStream file, ArchiveProgressTracker tracker, byte[] buffer)
    {
        using var reader = new TarReader(source, leaveOpen: true);
        var fileCount = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            tracker.Checkpoint();
            if (!ArchiveReader.IsFile(entry))
                continue;

            fileCount++;
            tracker.CurrentPath = ArchiveReader.NormalizeKey(entry.Name);
            if (entry.DataStream is not { } data)
                continue;

            while (data.Read(buffer, 0, BufferSize) > 0)
            {
                tracker.Checkpoint();
                tracker.MoveTo(file.Position);
            }
        }

        return fileCount;
    }

    private static bool IsReportable(Exception ex) => ex is not OperationCanceledException and not OutOfMemoryException;

    private static (bool IsDamage, string Reason) Classify(Exception ex, string damageReason) => ex switch
    {
        CryptographicException => (false, PasswordProtected),
        MultiVolumeExtractionException or MultipartStreamRequiredException
            => (false, "The archive is split across several files, and some of them are missing."),
        NotSupportedException or NotImplementedException => (false, UnsupportedMethod),
        EndOfStreamException => (true, damageReason),
        IOException or UnauthorizedAccessException => (false, FileSystemErrorMessages.DescribeFileOperation(ex)),
        // Decoders fail in many different ways when they are given corrupt input.
        _ => (true, damageReason),
    };

    private sealed class ResultCollector
    {
        private readonly List<ArchiveIntegrityIssue> _issues = [];
        private int _verified;
        private int _damaged;
        private int _unchecked;
        private bool _archiveDamaged;
        private bool _archiveUnconfirmed;

        public int FileCount => _verified + _damaged + _unchecked;

        public void AddVerified(int count = 1) => _verified += count;

        public void AddDamaged(string name, string reason)
        {
            _damaged++;
            AddIssue(new(name, IsDamage: true, reason));
        }

        public void AddUnchecked(string name, string reason)
        {
            _unchecked++;
            AddIssue(new(name, IsDamage: false, reason));
        }

        public void AddUnchecked(int count) => _unchecked += Math.Max(0, count);

        public void AddArchiveIssue(bool isDamage, string reason)
        {
            _archiveDamaged |= isDamage;
            _archiveUnconfirmed |= !isDamage;
            // Archive-wide problems explain the whole result, so they are listed first and never dropped.
            _issues.Insert(0, new(null, isDamage, reason));
        }

        public ArchiveIntegrityReport ToReport()
        {
            var status = _damaged > 0 || _archiveDamaged ? ArchiveIntegrityStatus.Damaged
                : _unchecked > 0 || _archiveUnconfirmed ? ArchiveIntegrityStatus.Incomplete
                : ArchiveIntegrityStatus.Verified;
            return new(status, _verified, _damaged, _unchecked, _issues);
        }

        private void AddIssue(ArchiveIntegrityIssue issue)
        {
            if (_issues.Count < ArchiveIntegrityReport.MaximumIssues)
                _issues.Add(issue);
        }
    }

    private sealed class ChecksumStream(Stream inner) : Stream
    {
        private Crc32 _crc = new();

        public uint Checksum => _crc.Value;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = inner.Read(buffer);
            _crc.Append(buffer[..count]);
            BytesRead += count;
            return count;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
