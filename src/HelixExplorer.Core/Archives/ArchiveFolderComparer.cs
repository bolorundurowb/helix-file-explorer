using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Localization;

namespace HelixExplorer.Core.Archives;

/// <param name="ComparedInside">
/// The archive's only top-level folder when its contents were compared directly, otherwise null.
/// </param>
/// <param name="RepeatedPaths">
/// Members that share a path with another member. Only one of them can be compared, so a result that
/// contains any cannot be described as a full match.
/// </param>
public sealed record ArchiveFolderComparison(FolderTreeCompareResult Tree, string? ComparedInside, int RepeatedPaths);

/// <summary>
/// Compares member paths and sizes with a folder by presenting the archive to
/// <see cref="FolderTreeSyncEngine"/> as its left-hand tree. Nothing is extracted. Timestamps are ignored
/// because ZIP rounds them and does not record a time zone.
/// </summary>
public sealed class ArchiveFolderComparer(IArchiveProvider archives)
{
    public async Task<ArchiveFolderComparison> CompareAsync(
        string archivePath,
        string folderPath,
        IProgress<FolderTreeCompareProgress>? progress = null,
        CancellationToken token = default)
    {
        if (!Directory.Exists(folderPath))
            throw new DirectoryNotFoundException();

        var members = await archives.ListMembersAsync(archivePath, token).ConfigureAwait(false);
        return await Task.Run(async () =>
        {
            var tree = new ArchiveTree(archivePath, members);
            var inside = tree.SingleRootFolder is { } root && !Directory.Exists(Path.Combine(folderPath, root)) ? root : null;
            var archiveRoot = inside is null ? ArchivePath.Mount(archivePath) : ArchivePath.Combine(archivePath, inside + "/");
            var result = await new FolderTreeSyncEngine(tree).CompareAsync(
                archiveRoot,
                folderPath,
                new FolderTreeCompareOptions(IncludeHidden: true, CompareTimestamps: false),
                progress,
                token).ConfigureAwait(false);
            // The engine lists an unreadable root as one entry, which would leave every archive member
            // looking as if it were missing from the folder.
            if (result.Entries.Any(entry => entry.Status == FolderTreeEntryStatus.Inaccessible && entry.RelativePath == folderPath))
                throw new UnauthorizedAccessException();

            return new ArchiveFolderComparison(result, inside, tree.RepeatedPaths);
        }, token).ConfigureAwait(false);
    }

    private sealed class ArchiveTree : ITreeSyncFileAccessor
    {
        private const int MaximumDepth = 256;

        private readonly Dictionary<string, List<TreeScannedEntry>> _children;
        private readonly HashSet<string> _paths;
        private readonly string _archivePath;

        public ArchiveTree(string archivePath, IReadOnlyList<ArchiveMember> members)
        {
            _archivePath = archivePath;
            var comparer = ArchivePath.GetEntryComparer(archivePath);
            _children = new(comparer) { [string.Empty] = [] };
            _paths = new(comparer);
            foreach (var member in members)
                Add(member);
        }

        public int RepeatedPaths { get; private set; }

        public string? SingleRootFolder => _children[string.Empty] is [{ IsDirectory: true } only] ? only.Name : null;

        public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
        {
            if (!ArchivePath.TryParse(directoryPath, out _, out var inner))
                return LocalTreeSyncFileAccessor.Instance.EnumerateChildren(directoryPath, includeHidden);

            return _children.TryGetValue(inner.Trim('/'), out var children) ? children : [];
        }

        public string? ResolveCanonicalDirectoryPath(string directoryPath)
            => ArchivePath.IsVirtual(directoryPath)
                ? directoryPath
                : LocalTreeSyncFileAccessor.Instance.ResolveCanonicalDirectoryPath(directoryPath);

        public Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public FolderTreeEntrySide? TryStatFile(string filePath) => throw new NotSupportedException();

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        private void Add(ArchiveMember member)
        {
            // Folders are visited recursively, so a crafted path must not be able to exhaust the stack.
            if (member.Path.AsSpan().Count('/') > MaximumDepth)
                throw new InvalidDataException(DomainStrings.Get("ArchiveFoldersNestedTooDeeply"));

            var slash = member.Path.LastIndexOf('/');
            var parent = slash < 0 ? string.Empty : member.Path[..slash];
            EnsureFolder(parent);
            if (member.IsDirectory)
            {
                EnsureFolder(member.Path);
                return;
            }

            if (!_paths.Add(member.Path))
            {
                RepeatedPaths++;
                return;
            }

            _children[parent].Add(new TreeScannedEntry(member.Path[(slash + 1)..], ArchivePath.Combine(_archivePath, member.Path),
                IsDirectory: false, member.SizeBytes, member.ModifiedUtc, IsReparsePoint: false));
        }

        private void EnsureFolder(string path)
        {
            if (_children.ContainsKey(path))
                return;

            var slash = path.LastIndexOf('/');
            var parent = slash < 0 ? string.Empty : path[..slash];
            EnsureFolder(parent);
            if (!_paths.Add(path))
                RepeatedPaths++;
            _children[path] = [];
            _children[parent].Add(new TreeScannedEntry(path[(slash + 1)..], ArchivePath.Combine(_archivePath, path + "/"),
                IsDirectory: true, 0, default, IsReparsePoint: false));
        }
    }
}
