namespace HelixExplorer.Core.Storage;

/// <summary>Running totals for one scanned folder. Totals include every subfolder.</summary>
public sealed class StorageFolder
{
    private List<StorageFolder>? _children;

    internal StorageFolder(string name, StorageFolder? parent)
    {
        Name = name;
        Parent = parent;
        PendingFolders = 1;
    }

    /// <summary>The folder name, or the full path for the scan root.</summary>
    public string Name { get; }

    public StorageFolder? Parent { get; }

    public IReadOnlyList<StorageFolder> Children => _children ?? (IReadOnlyList<StorageFolder>)[];

    public long DirectBytes { get; private set; }

    public int DirectFileCount { get; private set; }

    public long TotalBytes { get; private set; }

    public int FileCount { get; private set; }

    public int FolderCount { get; private set; }

    /// <summary>Folders that could not be read to the end, including this one.</summary>
    public int UnreadableFolders { get; private set; }

    /// <summary>Links and repeated items that were left out of the total on purpose.</summary>
    public int ExcludedItems { get; private set; }

    /// <summary>Folders still waiting to be read, including this one.</summary>
    public int PendingFolders { get; private set; }

    public bool IsIncomplete => PendingFolders > 0 || UnreadableFolders > 0;

    /// <summary>True only when the whole subtree was read and holds nothing except folders.</summary>
    public bool IsEmpty => FileCount == 0 && ExcludedItems == 0 && !IsIncomplete;

    public string FullPath
    {
        get
        {
            if (Parent is null)
                return Name;

            var names = new Stack<string>();
            for (var folder = this; folder is not null; folder = folder.Parent)
                names.Push(folder.Name);
            return Path.Combine([.. names]);
        }
    }

    internal StorageFolder AddChild(string name)
    {
        var child = new StorageFolder(name, this);
        (_children ??= []).Add(child);
        return child;
    }

    internal void Commit(long bytes, int files, int folders, int excluded, bool readable)
    {
        DirectBytes = bytes;
        DirectFileCount = files;

        for (var folder = this; folder is not null; folder = folder.Parent)
        {
            folder.TotalBytes += bytes;
            folder.FileCount += files;
            folder.FolderCount += folders;
            folder.ExcludedItems += excluded;
            folder.PendingFolders += folders - 1;
            if (!readable)
                folder.UnreadableFolders++;
        }
    }
}
