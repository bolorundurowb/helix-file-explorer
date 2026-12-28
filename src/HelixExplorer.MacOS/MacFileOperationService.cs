using HelixExplorer.Core.Localization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.MacOS;

public sealed class MacFileOperationService(MacTrash trash, ILogger<MacFileOperationService> logger) : IFileOperationService
{
    public ValueTask<FileOperationResult> CopyAsync(IReadOnlyList<string> sources, string destination,
        IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null,
        CancellationToken ct = default, IFileOperationControl? control = null)
        => Transfer(sources, destination, false, false, progress, conflicts, ct, control);

    public ValueTask<FileOperationResult> MoveAsync(IReadOnlyList<string> sources, string destination,
        IProgress<FileOperationProgress>? progress = null, IFileConflictResolver? conflicts = null,
        CancellationToken ct = default, IFileOperationControl? control = null)
        => Transfer(sources, destination, true, false, progress, conflicts, ct, control);

    public ValueTask<FileOperationResult> MoveToPathAsync(string source, string destinationPath, CancellationToken ct = default)
        => Transfer([source], destinationPath, true, true, null, null, ct, null);

    public ValueTask<FileOperationResult> RenameAsync(string path, string newName, CancellationToken ct = default)
    {
        ValidateName(newName);
        return MoveToPathAsync(path, Path.Combine(Path.GetDirectoryName(path)!, newName), ct);
    }

    private async ValueTask<FileOperationResult> Transfer(IReadOnlyList<string> sources, string destination,
        bool move, bool exact, IProgress<FileOperationProgress>? progress, IFileConflictResolver? conflicts,
        CancellationToken ct, IFileOperationControl? control)
    {
        return await Task.Run(() =>
        {
            var changes = new List<FileOperationChange>();
            var failures = new List<FileOperationFailure>();
            var kind = move ? FileOperationKind.Move : FileOperationKind.Copy;
            var totalBytes = progress is not null && !move ? GetRegularFileTotal(sources, ct) : -1;
            var batch = new TransferState(changes, progress, kind, sources.Count, totalBytes);
            var skipped = 0;
            var succeeded = 0;
            for (var i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                var target = exact ? destination : Path.Combine(destination, Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
                try
                {
                    Check(ct, control);
                    batch.BeginItem(i, source);
                    var final = TransferOne(source, target, move, exact, conflicts, batch, ct, control);
                    if (final is null)
                        skipped++;
                    else
                    {
                        succeeded++;
                        if (!string.Equals(source, final, StringComparison.Ordinal))
                            changes.Add(new FileOperationChange(source, final));
                    }
                }
                catch (OperationCanceledException) when (i > 0 || batch.Changes.Count > 0)
                {
                    skipped += sources.Count - i;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not transfer '{Path}'", source);
                    failures.Add(new FileOperationFailure(source, FileSystemErrorMessages.DescribeFileOperation(ex, source)));
                }
                batch.EndItem();
            }
            return new FileOperationResult(succeeded, skipped, failures.Count, failures)
            {
                Changes = changes,
                UsedMerge = batch.Merge,
                UsedReplace = batch.Replace,
                ReplacedItemsRecycled = true
            };
        }, ct).ConfigureAwait(false);
    }

    private static long GetRegularFileTotal(IReadOnlyList<string> sources, CancellationToken ct)
    {
        long total = 0;
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (MacNative.LStat(source, out var stat) != 0 || !stat.IsRegular || stat.IsDataless
                || stat.Size < 0 || stat.Size > long.MaxValue - total)
                return -1;
            total += stat.Size;
        }
        return total;
    }

    private sealed class TransferState(List<FileOperationChange> changes, IProgress<FileOperationProgress>? progress,
        FileOperationKind kind, int itemCount, long totalBytes)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastReport;
        private long _transferred = kind == FileOperationKind.Copy ? 0 : -1;
        private long _totalBytes = totalBytes;
        private int _completedItems;
        private string? _currentPath;

        public List<FileOperationChange> Changes { get; } = changes;
        public bool Merge;
        public bool Replace;

        public void BeginItem(int completedItems, string source)
        {
            _completedItems = completedItems;
            _currentPath = source;
            Report();
        }

        public void EndItem()
        {
            _completedItems++;
            Report();
        }

        public void CopyRegularFile(string source, string target, uint flags, long length, CancellationToken ct,
            IFileOperationControl? control)
        {
            if (progress is null)
            {
                MacCopyFile.Copy(source, target, flags, ct, control);
                return;
            }

            long reportedForFile = 0;
            MacCopyFile.Copy(source, target, flags, ct, control, ReportNativeBytes);
            // Successful copyfile may omit progress callbacks for a short or sparse file.
            // Its completed logical payload is known independently from the source metadata.
            ReportNativeBytes(length);

            void ReportNativeBytes(long bytes)
            {
                bytes = Math.Clamp(bytes, 0, length);
                if (bytes <= reportedForFile)
                    return;
                var added = bytes - reportedForFile;
                reportedForFile = bytes;
                var previous = Math.Max(0, _transferred);
                _transferred = added > long.MaxValue - previous ? long.MaxValue : previous + added;
                if (_totalBytes >= 0 && _transferred > _totalBytes)
                    _totalBytes = -1; // One of the original sizes changed.
                if (_clock.ElapsedMilliseconds - _lastReport >= 100)
                    Report();
            }
        }

        private void Report()
        {
            _lastReport = _clock.ElapsedMilliseconds;
            progress?.Report(new FileOperationProgress(_completedItems, itemCount, _currentPath, kind,
                TransferredBytes: _transferred, TotalBytes: _totalBytes));
        }
    }

    private string? TransferOne(string source, string target, bool move, bool exact, IFileConflictResolver? conflicts,
        TransferState batch, CancellationToken ct, IFileOperationControl? control)
    {
        Check(ct, control);
        var original = MacNative.Read(source);
        var parent = Path.GetDirectoryName(target) ?? throw new IOException("Destination has no parent.");
        var actualParent = MacNative.Resolve(parent);
        if (original.IsDirectory && IsDescendant(MacNative.Resolve(source), actualParent))
            throw new InvalidOperationException("Cannot transfer a folder into itself or a subfolder.");
        var samePath = string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.Ordinal);
        if (move && samePath)
            return source;

        var targetExists = MacNative.LStat(target, out var targetInfo) == 0;
        var sameItem = targetExists && targetInfo.Device == original.Device && targetInfo.Inode == original.Inode;
        if (sameItem && move && exact && string.Equals(Path.GetDirectoryName(source), parent, StringComparison.Ordinal)
            && string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            // renamex_np allows a case-only rename on case-insensitive volumes without replacing another item.
            if (MacNative.RenameExclusive(source, target) != 0)
                throw MacNative.Error("Could not rename the item.");
            return target;
        }

        var replace = false;
        if (targetExists)
        {
            if (exact)
                throw new IOException("The destination already exists.");
            if (move && sameItem)
                return source;
            var choice = samePath || sameItem ? FileConflictChoice.KeepBoth
                : conflicts is null ? FileConflictChoice.KeepBoth
                : conflicts.ResolveSync(new FileConflictInfo(source, target, original.IsDirectory));
            switch (choice)
            {
                case FileConflictChoice.Skip:
                    return null;
                case null or FileConflictChoice.Cancel:
                    throw new OperationCanceledException();
                case FileConflictChoice.KeepBoth:
                    target = Unique(target, original.IsDirectory);
                    break;
                case FileConflictChoice.Merge when original.IsDirectory && targetInfo.IsDirectory:
                    return MergeDirectories(source, target, move, conflicts, batch, ct, control);
                default:
                    replace = true;
                    break;
            }
        }

        return TransferPreparedItem(source, target, parent, original, targetInfo, move, replace, batch, ct, control);
    }

    private string? MergeDirectories(string source, string target, bool move, IFileConflictResolver? conflicts,
        TransferState batch, CancellationToken ct, IFileOperationControl? control)
    {
        batch.Merge = true;
        var skipped = false;
        foreach (var child in Directory.EnumerateFileSystemEntries(source))
        {
            var transferred = TransferOne(child, Path.Combine(target, Path.GetFileName(child)), move, false, conflicts, batch, ct, control);
            if (transferred is null)
                skipped = true;
            else if (!string.Equals(child, transferred, StringComparison.Ordinal))
                batch.Changes.Add(new FileOperationChange(child, transferred));
        }
        if (move && !skipped)
            Directory.Delete(source, recursive: false);
        return skipped ? null : target;
    }

    // The conflict choice has been made; this scope owns the displaced destination and must
    // restore it if publication fails before a replacement becomes visible.
    private string TransferPreparedItem(string source, string target, string parent, MacNative.Stat original,
        MacNative.Stat targetInfo, bool move, bool replace, TransferState batch,
        CancellationToken ct, IFileOperationControl? control)
    {
        Check(ct, control);
        string? displaced = null;
        try
        {
            // Same-volume rename is atomic and keeps all native metadata. Move the displaced data to
            // Trash only after checking the selected identity; a late competitor must not be erased.
            if (move && MacNative.FollowStat(parent, out var parentStat) == 0 && parentStat.Device == original.Device)
            {
                if (replace)
                    displaced = Displace();
                if (MacNative.RenameExclusive(source, target) == 0)
                    return target;
                if (Marshal.GetLastPInvokeError() != 18) // EXDEV
                    throw MacNative.Error("Could not move the item.");
            }

            var staging = Path.Combine(parent, $".helix-copy-{Guid.NewGuid():N}");
            if (MacNative.Mkdir(staging, 448) != 0)
                throw MacNative.Error("Could not create the transfer staging directory.");
            try
            {
                var temporary = Path.Combine(staging, "item");
                var snapshots = move ? new Dictionary<string, MacNative.Stat>(StringComparer.Ordinal) : null;
                CopyTree(source, temporary, original.Device, ct, control, snapshots, batch);
                Check(ct, control);
                VerifyTree(source, temporary, original.Device, ct, snapshots);
                if (replace && displaced is null)
                    displaced = Displace();
                if (MacNative.RenameExclusive(temporary, target) != 0)
                    throw MacNative.Error("Could not publish the copied item.");
                if (move)
                {
                    // Verify each source snapshot and the completed destination after publication.
                    // Keep both copies when cancellation, concurrent edits or an I/O failure prevents deletion.
                    try
                    {
                        VerifyTree(source, target, original.Device, ct, snapshots);
                        if (!SameSnapshot(original, MacNative.Read(source)))
                            throw new IOException("The source changed during transfer. Both copies were retained.");
                        MacNative.Delete(source);
                    }
                    catch
                    {
                        // The copy landed, but the move did not complete. Do not mark this top-level item as
                        // moved or record reversible move history for a source that may still be present.
                        batch.Merge = true;
                        throw;
                    }
                }
                return target;
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.LogWarning(ex, "Could not clean transfer staging directory '{Path}'", staging); }
            }
        }
        catch
        {
            if (displaced is not null && !MacNative.Exists(target) && !trash.Restore(displaced, target))
                logger.LogWarning("The displaced destination '{Path}' remains in Trash at '{Item}'", target, displaced);
            throw;
        }

        string Displace()
        {
            if (!SameSnapshot(targetInfo, MacNative.Read(target)))
                throw new IOException("The existing destination changed before replacement.");
            var item = trash.Move(target);
            batch.Replace = true;
            return item;
        }
    }

    private static void CopyTree(string source, string target, int sourceDevice, CancellationToken ct, IFileOperationControl? control, Dictionary<string, MacNative.Stat>? snapshots, TransferState batch)
    {
        Check(ct, control);
        var stat = MacNative.Read(source);
        snapshots?.Add(source, stat);
        if (stat.Device != sourceDevice || stat.IsDataless || (!stat.IsDirectory && !stat.IsRegular && !stat.IsLink))
            throw new IOException("The item is on a nested mount, is not downloaded, or is a special file.");
        if (stat.IsDirectory)
        {
            if (MacNative.Mkdir(target, 448) != 0)
                throw MacNative.Error("Could not create the destination folder.");
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                CopyTree(child, Path.Combine(target, Path.GetFileName(child)), sourceDevice, ct, control, snapshots, batch);
            // Set directory metadata after its children so the source modification time is preserved.
            MacCopyFile.Copy(source, target, 7 | (1u << 18) | (1u << 19), ct, control);
        }
        else
        {
            const uint flags = 15 | (1u << 17) | (1u << 18) | (1u << 19);
            if (stat.IsRegular)
                batch.CopyRegularFile(source, target, flags, stat.Size, ct, control);
            else
                MacCopyFile.Copy(source, target, flags, ct, control);
        }
        if (!SameSnapshot(stat, MacNative.Read(source)))
            throw new IOException("The source changed during transfer.");
    }

    private static void VerifyTree(string source, string destination, int sourceDevice, CancellationToken ct, Dictionary<string, MacNative.Stat>? snapshots)
    {
        ct.ThrowIfCancellationRequested();
        var first = MacNative.Read(source);
        var second = MacNative.Read(destination);
        if (snapshots is not null && (!snapshots.TryGetValue(source, out var expected) || !SameSnapshot(expected, first)))
            throw new IOException("The source changed during transfer. Both copies were retained.");
        if (first.Device != sourceDevice || first.IsDirectory != second.IsDirectory || first.IsLink != second.IsLink
            || first.IsRegular != second.IsRegular || (first.IsRegular && first.Size != second.Size))
            throw new IOException("The copied item could not be verified.");
        if (first.IsLink && new FileInfo(source).LinkTarget != new FileInfo(destination).LinkTarget)
            throw new IOException("The copied link could not be verified.");
        if (!first.IsDirectory)
            return;
        foreach (var child in Directory.EnumerateFileSystemEntries(source))
            VerifyTree(child, Path.Combine(destination, Path.GetFileName(child)), sourceDevice, ct, snapshots);
    }

    private static bool SameSnapshot(MacNative.Stat a, MacNative.Stat b)
        => a.Device == b.Device && a.Inode == b.Inode && a.Size == b.Size
           && a.ModifiedSeconds == b.ModifiedSeconds && a.ModifiedNanoseconds == b.ModifiedNanoseconds;

    private static bool IsDescendant(string source, string target)
    {
        for (var current = target; current is not null; current = Path.GetDirectoryName(current))
        {
            var a = MacNative.Read(source);
            var b = MacNative.Read(current);
            if (a.Device == b.Device && a.Inode == b.Inode)
                return true;
        }
        return false;
    }

    private static void Check(CancellationToken ct, IFileOperationControl? control)
    {
        ct.ThrowIfCancellationRequested();
        control?.WaitIfPaused(ct);
    }

    private static string Unique(string path, bool directory)
    {
        var parent = Path.GetDirectoryName(path)!;
        var extension = directory ? "" : Path.GetExtension(path);
        var stem = directory ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        for (var index = 1; ; index++)
        {
            var candidate = Path.Combine(parent, $"{stem} ({index}){extension}");
            if (!MacNative.Exists(candidate))
                return candidate;
        }
    }

    public async ValueTask<FileOperationResult> DeleteAsync(IReadOnlyList<string> paths, bool permanently,
        IProgress<FileOperationProgress>? progress = null, CancellationToken ct = default, IFileOperationControl? control = null)
        => await Task.Run(() =>
        {
            var failures = new List<FileOperationFailure>();
            var changes = new List<FileOperationChange>();
            var succeeded = 0;
            var skipped = 0;
            for (var i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                try
                {
                    Check(ct, control);
                    progress?.Report(new FileOperationProgress(i, paths.Count, path, FileOperationKind.Delete));
                    if (permanently)
                        MacNative.Delete(path);
                    else
                        changes.Add(new FileOperationChange(path, path, trash.Move(path)));
                    succeeded++;
                }
                catch (OperationCanceledException) when (i > 0)
                {
                    skipped = paths.Count - i;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not delete '{Path}'", path);
                    failures.Add(new FileOperationFailure(path, FileSystemErrorMessages.DescribeFileOperation(ex, path)));
                }
                progress?.Report(new FileOperationProgress(i + 1, paths.Count, path, FileOperationKind.Delete));
            }

            return new FileOperationResult(succeeded, skipped, failures.Count, failures) { Changes = changes };
        }, ct).ConfigureAwait(false);

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/') || name.Contains('\0'))
            throw new ArgumentException("Invalid item name.", nameof(name));
    }

    public async ValueTask<string?> CreateExactFolderAsync(string parentPath, string name, CancellationToken ct = default)
    {
        ValidateName(name);
        return await Task.Run(() =>
        {
            var path = Path.Combine(parentPath, name);
            if (MacNative.Mkdir(path, 511) == 0)
                return path;
            if (Marshal.GetLastPInvokeError() == 17)
                return null;
            throw MacNative.Error("Could not create the folder.");
        }, ct).ConfigureAwait(false);
    }

    public async ValueTask<string> CreateFolderAsync(string parentPath, string name, CancellationToken ct = default)
    {
        ValidateName(name);
        for (var index = 0; ; index++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await CreateExactFolderAsync(parentPath, index == 0 ? name : $"{name} ({index})", ct).ConfigureAwait(false);
            if (result is not null)
                return result;
        }
    }

    public async ValueTask<bool> TryRemoveEmptyFolderAsync(string path, CancellationToken ct = default)
        => await Task.Run(() =>
        {
            try { Directory.Delete(path, recursive: false); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }, ct).ConfigureAwait(false);

    public async ValueTask<bool> CanMoveToRecycleBinAsync(string path, CancellationToken ct = default)
        => await Task.Run(() => trash.CanMove(path), ct).ConfigureAwait(false);
    public async ValueTask<string> CreateFileAsync(string parentPath, ClipboardContent content,
        Func<string, Task<bool?>> chooseFormat, CancellationToken ct = default)
    {
        if (content is ClipboardContent.Png { Bytes.Length: > 0 } image)
            return await Task.Run(() => WriteUnique(parentPath, DomainStrings.Get("Image"), ".png", image.Bytes), ct);

        if (content is not ClipboardContent.Text { Value.Length: > 0 } text)
            throw new InvalidDataException();

        var extension = await Task.Run(() => SuggestedExtension(text.Value), ct);
        if (extension is not null)
        {
            var useSuggestedFormat = await chooseFormat(extension) ?? throw new OperationCanceledException();
            if (!useSuggestedFormat)
                extension = null;
        }

        return await Task.Run(() =>
        {
            var value = extension == ".webloc"
                ?  $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>URL</key><string>{System.Security.SecurityElement.Escape(new Uri(text.Value).AbsoluteUri)}</string></dict></plist>"
                : text.Value;
            return WriteUnique(parentPath, DomainStrings.Get("Clipboard"), extension ?? ".txt", System.Text.Encoding.UTF8.GetBytes(value));
        }, ct);
    }

    private static string? SuggestedExtension(string value)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
        {
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(value);
                return ".json";
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        if ((trimmed.StartsWith("<html>", StringComparison.OrdinalIgnoreCase)
             || trimmed.StartsWith("<html ", StringComparison.OrdinalIgnoreCase)
             || trimmed.StartsWith("<!doctype html>", StringComparison.OrdinalIgnoreCase))
            && trimmed.EndsWith("</html>", StringComparison.OrdinalIgnoreCase))
            return ".html";

        if (!value.Any(char.IsControl) && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
            return ".webloc";

        return null;
    }

    private static string WriteUnique(string directory, string stem, string extension, byte[] bytes)
    {
        // Publish only complete files. A competing paste may win a name after enumeration.
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
                stream.Write(bytes);

            for (var index = 1; ; index++)
            {
                var name = index == 1 ? stem : $"{stem} ({index})";
                var path = Path.Combine(directory, name + extension);
                try
                {
                    File.Move(temporary, path);
                    return path;
                }
                catch (IOException) when (Path.Exists(path) && File.Exists(temporary)) { }
            }
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
