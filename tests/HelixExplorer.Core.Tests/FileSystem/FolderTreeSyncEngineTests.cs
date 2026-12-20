using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.FileSystem.Undo;

namespace HelixExplorer.Core.Tests.FileSystem;

[Collection("Path identity policy")]
public sealed class FolderTreeSyncEngineTests
{
    private sealed class SyntheticCycleAndAccessAccessor(string blockedSubdir, string cycleDir, string cycleTarget)
        : ITreeSyncFileAccessor
    {
        private readonly LocalTreeSyncFileAccessor _inner = LocalTreeSyncFileAccessor.Instance;

        public IEnumerable<TreeScannedEntry> EnumerateChildren(string directoryPath, bool includeHidden)
        {
            if (string.Equals(directoryPath, blockedSubdir, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Access to the path is denied.");

            return _inner.EnumerateChildren(directoryPath, includeHidden);
        }

        public string? ResolveCanonicalDirectoryPath(string directoryPath)
        {
            if (string.Equals(directoryPath, cycleDir, StringComparison.OrdinalIgnoreCase))
                return _inner.ResolveCanonicalDirectoryPath(cycleTarget);

            return _inner.ResolveCanonicalDirectoryPath(directoryPath);
        }

        public Task<byte[]> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
            => _inner.ComputeSha256Async(filePath, cancellationToken);

        public FolderTreeEntrySide? TryStatFile(string filePath)
            => _inner.TryStatFile(filePath);

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
            => _inner.CopyFileAsync(sourcePath, destinationPath, cancellationToken);
    }

    [Theory]
    [InlineData("Report.txt", "report.txt")]
    [InlineData("Docs/first.txt", "docs/second.txt")]
    public void BuildPlan_shouldBlockWrites_whenDistinctSourceNamesCollideOnDestination(string first, string second)
    {
        var left = Path.Combine(Path.GetTempPath(), "case-sensitive");
        const string right = @"\\server\share";
        var stamp = new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc);
        var comparison = new FolderTreeCompareResult(left, right, new FolderTreeCompareOptions(),
        [
            new(first, false, FolderTreeEntryStatus.LeftOnly,
                new FolderTreeEntrySide(Path.Combine(left, first), false, 1, stamp), null),
            new(second, false, FolderTreeEntryStatus.LeftOnly,
                new FolderTreeEntrySide(Path.Combine(left, second), false, 1, stamp), null)
        ]);
        var original = PathUtilities.Identity;
        try
        {
            PathUtilities.Identity = new TestIdentity(caseSensitive: true);

            var plan = FolderTreeSyncEngine.BuildPlan(comparison, SyncDirection.LeftToRight);

            plan.ConflictCount.Must().Be(2);
            plan.CopyLeftToRightCount.Must().Be(0);
            plan.Items.All(item => item.Action == SyncAction.Skip && !item.DefaultIncluded).Must().BeTrue();
        }
        finally
        {
            PathUtilities.Identity = original;
        }
    }

    [Fact]
    public async Task CompareAsync_shouldDistinguishMetadataMatchesVerifiedMatchesAndEqualSizeDifferentContent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-tree-sync-{Guid.NewGuid():N}");
        var left = Path.Combine(root, "Left");
        var right = Path.Combine(root, "Right");
        Directory.CreateDirectory(Path.Combine(left, "Sub"));
        Directory.CreateDirectory(Path.Combine(right, "Sub"));

        var stamp = new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc);
        var leftSame = Path.Combine(left, "Sub", "Same.txt");
        var rightSame = Path.Combine(right, "Sub", "Same.txt");
        File.WriteAllText(leftSame, "AAAA");
        File.WriteAllText(rightSame, "AAAA");
        File.SetLastWriteTimeUtc(leftSame, stamp);
        File.SetLastWriteTimeUtc(rightSame, stamp);

        // Equal size and equal timestamp, different content bytes.
        var leftDiff = Path.Combine(left, "Sub", "Sneaky.txt");
        var rightDiff = Path.Combine(right, "Sub", "Sneaky.txt");
        File.WriteAllText(leftDiff, "1234");
        File.WriteAllText(rightDiff, "9876");
        File.SetLastWriteTimeUtc(leftDiff, stamp);
        File.SetLastWriteTimeUtc(rightDiff, stamp);

        try
        {
            var engine = new FolderTreeSyncEngine();

            var metaOnly = await engine.CompareAsync(left, right, new FolderTreeCompareOptions(Recursive: true, VerifyContent: false));
            metaOnly.MetadataEqualCount.Must().Be(2);
            metaOnly.VerifiedEqualCount.Must().Be(0);
            metaOnly.ContentMismatchCount.Must().Be(0);

            var verified = await engine.CompareAsync(left, right, new FolderTreeCompareOptions(Recursive: true, VerifyContent: true));
            verified.VerifiedEqualCount.Must().Be(1);
            verified.ContentMismatchCount.Must().Be(1);
            verified.Entries.Single(e => e.RelativePath.EndsWith("Same.txt")).Status.Must().Be(FolderTreeEntryStatus.VerifiedEqual);
            verified.Entries.Single(e => e.RelativePath.EndsWith("Sneaky.txt")).Status.Must().Be(FolderTreeEntryStatus.ContentMismatch);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CompareAsync_shouldReportInaccessibleChildAndSkipDirectoryCycle_withoutAborting()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-tree-cycle-{Guid.NewGuid():N}");
        var left = Path.Combine(root, "Left");
        var right = Path.Combine(root, "Right");
        var blocked = Path.Combine(left, "Restricted");
        var loopDir = Path.Combine(left, "LoopBack");
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(loopDir);
        Directory.CreateDirectory(right);
        File.WriteAllText(Path.Combine(left, "Healthy.txt"), "ok");

        try
        {
            var engine = new FolderTreeSyncEngine(new SyntheticCycleAndAccessAccessor(blocked, loopDir, left));
            var result = await engine.CompareAsync(left, right, new FolderTreeCompareOptions(Recursive: true));

            result.InaccessibleCount.Must().Be(1);
            result.CycleSkippedCount.Must().Be(1);
            result.LeftOnlyCount.Must().Be(1);
            result.Entries.Single(e => e.RelativePath == "Healthy.txt").Status.Must().Be(FolderTreeEntryStatus.LeftOnly);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExecutePlanAsync_shouldRevalidateChangedSourceNeverDeleteImplicitlyAndRecordUndoHistory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"helix-tree-exec-{Guid.NewGuid():N}");
        var left = Path.Combine(root, "Left");
        var right = Path.Combine(root, "Right");
        Directory.CreateDirectory(Path.Combine(left, "Docs"));
        Directory.CreateDirectory(right);

        var stableSource = Path.Combine(left, "Docs", "Guide.md");
        var changingSource = Path.Combine(left, "Docs", "Live.md");
        var rightOnly = Path.Combine(right, "KeepMe.txt");
        File.WriteAllText(stableSource, "stable content");
        File.WriteAllText(changingSource, "initial");
        File.WriteAllText(rightOnly, "must never be deleted");

        try
        {
            var engine = new FolderTreeSyncEngine();
            var comparison = await engine.CompareAsync(left, right, new FolderTreeCompareOptions(Recursive: true));
            var plan = FolderTreeSyncEngine.BuildPlan(comparison, SyncDirection.LeftToRight);

            // Right-only file is always skipped (no implicit deletes).
            var keepItem = plan.Items.Single(i => i.RelativePath == "KeepMe.txt");
            keepItem.Action.Must().Be(SyncAction.Skip);
            keepItem.DefaultIncluded.Must().BeFalse();

            // Cancelling (empty approved set) writes nothing.
            var cancelled = await engine.ExecutePlanAsync(plan, new HashSet<string>());
            cancelled.CopiedCount.Must().Be(0);
            File.Exists(Path.Combine(right, "Docs", "Guide.md")).Must().BeFalse();

            // Mutate one source file after comparison to trigger revalidation skip.
            File.WriteAllText(changingSource, "edited after comparison!");
            File.SetLastWriteTimeUtc(changingSource, DateTime.UtcNow.AddMinutes(5));

            var history = new FileOperationHistory();
            var approved = plan.Items
                .Where(i => i.Action == SyncAction.CopyLeftToRight)
                .Select(i => i.RelativePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var outcome = await engine.ExecutePlanAsync(plan, approved, history);

            outcome.CopiedCount.Must().Be(1);
            outcome.SourceChangedCount.Must().Be(1);
            outcome.FailedCount.Must().Be(0);
            File.Exists(Path.Combine(right, "Docs", "Guide.md")).Must().BeTrue();
            File.Exists(Path.Combine(right, "Docs", "Live.md")).Must().BeFalse();
            File.Exists(rightOnly).Must().BeTrue();
            history.CanUndo.Must().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
