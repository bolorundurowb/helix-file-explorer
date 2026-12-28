using System.Formats.Tar;
using System.IO.Compression;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Localization;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// Writes an archive to a temporary file beside the destination and only moves it into place once it is
/// complete, so a failure or cancellation leaves whatever was already at the destination untouched.
/// </summary>
internal static class ArchiveWriter
{
    private const int BufferSize = 128 * 1024;
    private static readonly DateTime EarliestZipTime = new(1980, 1, 1);
    private static readonly DateTime LatestZipTime = new(2107, 12, 31, 23, 59, 58);

    private readonly record struct SourceItem(string FullPath, string EntryName, bool IsDirectory);

    public static ArchiveCreationResult Create(
        ArchiveCreationRequest request,
        IProgress<ArchiveOperationProgress>? progress,
        IFileOperationControl? control,
        ILogger logger,
        CancellationToken token)
    {
        var format = ArchiveFormats.Get(request.Format);
        if (!format.CanCreate)
            throw new NotSupportedException(format.CreationLimitation);
        if (!format.Levels.Contains(request.Level))
            throw new ArgumentException(DomainStrings.Format("ArchiveUnsupportedCompressionLevel", format.DisplayName), nameof(request));
        if (request.SourcePaths.Count == 0)
            throw new ArgumentException(DomainStrings.Get("ArchiveChooseAtLeastOneItem"), nameof(request));

        token.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(request.DestinationPath);
        var directory = Path.GetDirectoryName(destination)!;
        EnsureDestinationIsAvailable(request, destination);
        Directory.CreateDirectory(directory);

        var staged = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            var (items, fileCount, totalBytes) = Scan(request.SourcePaths, token);
            var tracker = new ArchiveProgressTracker(ArchiveOperationPhase.Compressing, progress, control, token)
            {
                TotalBytes = totalBytes,
            };

            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize))
            {
                HideStagedFile(staged);
                WriteItems(output, items, request, tracker);
                output.Flush(flushToDisk: true);
            }

            ArchiveIntegrityReport? integrity = null;
            if (request.VerifyAfterCreation && format.CanVerify)
            {
                integrity = ArchiveIntegrityTester.Test(staged, ArchiveFormats.GetKind(request.Format), progress, control, token);
                if (integrity.Status != ArchiveIntegrityStatus.Verified)
                    throw new ArchiveVerificationException(integrity);
            }

            token.ThrowIfCancellationRequested();
            var replaced = File.Exists(destination);
            var archiveBytes = new FileInfo(staged).Length;
            if (OperatingSystem.IsWindows())
                File.SetAttributes(staged, FileAttributes.Archive);
            File.Move(staged, destination, request.ReplaceExisting);
            return new ArchiveCreationResult(destination, fileCount, totalBytes, archiveBytes, replaced, integrity);
        }
        finally
        {
            DeleteStagedFile(staged, logger);
        }
    }

    private static void EnsureDestinationIsAvailable(ArchiveCreationRequest request, string destination)
    {
        if (request.SourcePaths.Any(source => PathUtilities.PathsEqual(source, destination)))
            throw new InvalidOperationException(DomainStrings.Get("ArchiveCannotReplaceSource"));
        if (Directory.Exists(destination))
            throw new InvalidOperationException(DomainStrings.Get("ArchiveFolderNameExists"));
        if (!request.ReplaceExisting && File.Exists(destination))
            throw new InvalidOperationException(DomainStrings.Get("ArchiveFileNameExists"));
    }

    // A long compression would otherwise show the temporary file in the folder being browsed. The
    // leading dot already hides it on other platforms.
    private static void HideStagedFile(string staged)
    {
        if (OperatingSystem.IsWindows())
            File.SetAttributes(staged, FileAttributes.Hidden | FileAttributes.Temporary);
    }

    private static void DeleteStagedFile(string staged, ILogger logger)
    {
        try
        {
            File.Delete(staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not clean up the temporary archive '{Path}'", staged);
        }
    }

    private static (List<SourceItem> Items, int FileCount, long TotalBytes) Scan(IReadOnlyList<string> sources, CancellationToken token)
    {
        var items = new List<SourceItem>();
        // Names that differ only by case would overwrite each other when extracted on Windows or macOS.
        var rootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeFolders = new HashSet<string>(PathUtilities.PathComparer);
        var fileCount = 0;
        var totalBytes = 0L;

        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(source);
            if (file.Exists)
            {
                AddFile(file, GetRootName(source, isFile: true, rootNames));
                continue;
            }

            var folder = new DirectoryInfo(source);
            if (!folder.Exists)
                throw new FileNotFoundException(DomainStrings.Get("ArchiveSourceUnavailable"), source);
            AddFolder(folder, GetRootName(source, isFile: false, rootNames), GetCanonicalPath(folder));
        }

        return (items, fileCount, totalBytes);

        void AddFile(FileInfo file, string entryName)
        {
            items.Add(new SourceItem(file.FullName, entryName, IsDirectory: false));
            fileCount++;
            totalBytes += file.Length;
        }

        void AddFolder(DirectoryInfo folder, string entryName, string canonicalPath)
        {
            // Linked folders are followed, so a link back to a parent would otherwise never end.
            if (!activeFolders.Add(canonicalPath))
                return;

            var isEmpty = true;
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                isEmpty = false;
                var childName = $"{entryName}/{child.Name}";
                if (child is DirectoryInfo childFolder)
                {
                    var isLink = (childFolder.Attributes & FileAttributes.ReparsePoint) != 0;
                    AddFolder(childFolder, childName,
                        isLink ? GetCanonicalPath(childFolder) : Path.Combine(canonicalPath, child.Name));
                }
                else
                {
                    AddFile((FileInfo)child, childName);
                }
            }

            if (isEmpty)
                items.Add(new SourceItem(folder.FullName, entryName + "/", IsDirectory: true));
            activeFolders.Remove(canonicalPath);
        }
    }

    private static string GetCanonicalPath(DirectoryInfo folder)
        => Path.TrimEndingDirectorySeparator(folder.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? folder.FullName);

    private static string GetRootName(string source, bool isFile, HashSet<string> usedNames)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        if (string.IsNullOrEmpty(name))
            name = "Volume";

        var extension = isFile ? Path.GetExtension(name) : string.Empty;
        var stem = name[..(name.Length - extension.Length)];
        var rootName = name;
        for (var suffix = 2; !usedNames.Add(rootName); suffix++)
            rootName = $"{stem} ({suffix}){extension}";

        return rootName;
    }

    private static void WriteItems(FileStream output, List<SourceItem> items, ArchiveCreationRequest request, ArchiveProgressTracker tracker)
    {
        switch (request.Format)
        {
            case ArchiveFormat.Zip:
                WriteZip(output, items, ToCompressionLevel(request.Level), tracker);
                break;
            case ArchiveFormat.TarGZip:
                using (var gzip = new GZipStream(output, ToCompressionLevel(request.Level), leaveOpen: true))
                    WriteTar(gzip, items, tracker);
                break;
            default:
                WriteTar(output, items, tracker);
                break;
        }
    }

    private static void WriteZip(FileStream output, List<SourceItem> items, CompressionLevel level, ArchiveProgressTracker tracker)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var item in items)
        {
            tracker.Checkpoint();
            tracker.CurrentPath = item.EntryName;
            var entry = archive.CreateEntry(item.EntryName, level);
            entry.LastWriteTime = GetZipTime(item.FullPath);
            if (item.IsDirectory)
                continue;

            // The high 16 bits carry the Unix file type and permissions, which keep scripts executable.
            if (!OperatingSystem.IsWindows())
                entry.ExternalAttributes = (0x8000 | (int)File.GetUnixFileMode(item.FullPath)) << 16;

            using var source = new ArchiveSourceStream(item.FullPath, tracker);
            using var target = entry.Open();
            source.CopyTo(target, BufferSize);
        }
    }

    private static void WriteTar(Stream output, List<SourceItem> items, ArchiveProgressTracker tracker)
    {
        using var writer = new TarWriter(output, TarEntryFormat.Pax, leaveOpen: true);
        foreach (var item in items)
        {
            tracker.Checkpoint();
            tracker.CurrentPath = item.EntryName;
            var entry = new PaxTarEntry(item.IsDirectory ? TarEntryType.Directory : TarEntryType.RegularFile, item.EntryName)
            {
                ModificationTime = File.GetLastWriteTimeUtc(item.FullPath),
            };
            if (!OperatingSystem.IsWindows())
                entry.Mode = File.GetUnixFileMode(item.FullPath);

            using var source = item.IsDirectory ? null : new ArchiveSourceStream(item.FullPath, tracker);
            if (source is not null)
                entry.DataStream = source;
            writer.WriteEntry(entry);
        }
    }

    private static DateTimeOffset GetZipTime(string path)
    {
        // ZIP cannot represent dates outside this range, and the base library throws for them.
        var modified = File.GetLastWriteTime(path);
        if (modified < EarliestZipTime)
            return EarliestZipTime;
        return modified > LatestZipTime ? LatestZipTime : modified;
    }

    private static CompressionLevel ToCompressionLevel(ArchiveCompressionLevel level) => level switch
    {
        ArchiveCompressionLevel.Store => CompressionLevel.NoCompression,
        ArchiveCompressionLevel.Fastest => CompressionLevel.Fastest,
        ArchiveCompressionLevel.Smallest => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal,
    };

    /// <summary>
    /// Presents exactly the bytes that existed when the file was opened. TAR writes the length before the
    /// data, so a file that grows or shrinks while being read would otherwise corrupt the archive.
    /// </summary>
    private sealed class ArchiveSourceStream : Stream
    {
        private readonly FileStream _file;
        private readonly ArchiveProgressTracker _tracker;

        public ArchiveSourceStream(string path, ArchiveProgressTracker tracker)
        {
            _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.SequentialScan);
            _tracker = tracker;
            Length = _file.Length;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length { get; }

        public override long Position
        {
            get => _file.Position;
            set => _file.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            _tracker.Checkpoint();
            var remaining = Length - _file.Position;
            if (remaining <= 0 || buffer.IsEmpty)
                return 0;

            var count = _file.Read(remaining < buffer.Length ? buffer[..(int)remaining] : buffer);
            if (count == 0)
                throw new InvalidOperationException($"'{Path.GetFileName(_file.Name)}' changed while it was being archived.");

            _tracker.Advance(count);
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
            => _file.Seek(origin == SeekOrigin.End ? Length + offset : offset, origin == SeekOrigin.End ? SeekOrigin.Begin : origin);

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _file.Dispose();
            base.Dispose(disposing);
        }
    }
}
