namespace HelixExplorer.Core.Models;

public sealed class DirectoryListing(string path, IReadOnlyList<FileSystemEntry> entries, bool isPartial = false)
{
    public static DirectoryListing Empty { get; } = new(string.Empty, Array.Empty<FileSystemEntry>());

    public string Path { get; } = path;
    public IReadOnlyList<FileSystemEntry> Entries { get; } = entries;
    public int Count => Entries.Count;
    public bool IsPartial { get; } = isPartial;
}
