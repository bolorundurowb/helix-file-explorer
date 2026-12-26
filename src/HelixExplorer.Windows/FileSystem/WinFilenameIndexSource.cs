using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;

namespace HelixExplorer.Windows.FileSystem;

public sealed class WinFilenameIndexSource : IFilenameIndexSource
{
    public bool Supports(string root)
    {
        try
        {
            return PathUtilities.Classify(root) == PathKind.Physical &&
                Path.GetPathRoot(root) is { } volume &&
                new DriveInfo(volume).DriveType == DriveType.Fixed &&
                Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0;
        }
        catch (IOException) { return false; }
        catch (ArgumentException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public IDisposable Watch(string root, Action<string?> changed)
    {
        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
            InternalBufferSize = 64 * 1024
        };
        watcher.Created += (_, e) => changed(e.FullPath);
        watcher.Changed += (_, e) => changed(e.FullPath);
        watcher.Deleted += (_, e) => changed(e.FullPath);
        watcher.Renamed += (_, e) => { changed(e.OldFullPath); changed(e.FullPath); };
        watcher.Error += (_, _) => changed(null);
        try
        {
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    public IEnumerable<IndexedFile> Enumerate(string root, string path, bool includeSelf, Func<string, bool> excluded, CancellationToken token)
    {
        if (excluded(path) || !TryGetAttributes(path, out var attributes))
            yield break;
        if (!TryReadAncestors(root, path, out var hiddenAncestor))
            yield break;

        var isDirectory = (attributes & FileAttributes.Directory) != 0;
        var hidden = hiddenAncestor || (includeSelf && HiddenOrSystem(attributes));
        FileSystemInfo start = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
        if (includeSelf && start.Exists)
            yield return ReadEntry(start, hidden);
        if (!isDirectory || (attributes & FileAttributes.ReparsePoint) != 0)
            yield break;

        foreach (var entry in EnumerateDirectory((DirectoryInfo)start, hidden, excluded, token))
            yield return entry;
    }

    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            attributes = default;
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }

    private static bool TryReadAncestors(string root, string path, out bool hiddenAncestor)
    {
        hiddenAncestor = false;
        for (var parent = Path.GetDirectoryName(path); parent is not null && !PathUtilities.PathsEqual(parent, root) &&
             PathUtilities.IsSameOrChildPath(root, parent); parent = Path.GetDirectoryName(parent))
        {
            var parentAttributes = File.GetAttributes(parent);
            if ((parentAttributes & FileAttributes.ReparsePoint) != 0)
                return false;
            hiddenAncestor |= HiddenOrSystem(parentAttributes);
        }

        return true;
    }

    private static IEnumerable<IndexedFile> EnumerateDirectory(
        DirectoryInfo start,
        bool hidden,
        Func<string, bool> excluded,
        CancellationToken token)
    {
        var queue = new Queue<(DirectoryInfo Directory, bool Hidden)>();
        queue.Enqueue((start, hidden));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        while (queue.TryDequeue(out var item))
        {
            token.ThrowIfCancellationRequested();
            foreach (var child in item.Directory.EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (excluded(child.FullName))
                    continue;
                var childAttributes = child.Attributes;
                var childHidden = item.Hidden || HiddenOrSystem(childAttributes);
                yield return ReadEntry(child, childHidden);
                // Reparse-point traversal can escape the watched volume or form cycles.
                if (child is DirectoryInfo directory && (childAttributes & FileAttributes.ReparsePoint) == 0)
                    queue.Enqueue((directory, childHidden));
            }
        }
    }

    private static bool HiddenOrSystem(FileAttributes attributes)
        => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    private static IndexedFile ReadEntry(FileSystemInfo info, bool hidden)
    {
        var isDirectory = info is DirectoryInfo;
        return new IndexedFile(new FileSystemEntry(info.FullName, info.Name, isDirectory,
            info is FileInfo file ? file.Length : 0, info.LastWriteTimeUtc,
            isDirectory ? string.Empty : info.Extension, (info.Attributes & FileAttributes.Hidden) != 0), hidden);
    }
}
