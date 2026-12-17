using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Tests.FileSystem;

public sealed class FolderMetadataComparerTests
{
    [Fact]
    public void Compare_shouldClassifyEqualLeftRightNewerSizeMismatchAndUnknownEntries()
    {
        var t1 = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        FileSystemEntry[] left =
        [
            new(@"C:\L\Equal.txt", "Equal.txt", false, 100, t1, ".txt"),
            new(@"C:\L\LeftOnly.txt", "LeftOnly.txt", false, 200, t1, ".txt"),
            new(@"C:\L\NewerLeft.txt", "NewerLeft.txt", false, 300, t2, ".txt"),
            new(@"C:\L\SizeDiff.txt", "SizeDiff.txt", false, 400, t1, ".txt"),
            new(@"C:\L\Inaccessible.dat", "Inaccessible.dat", false, -1, default, ".dat"),
        ];

        FileSystemEntry[] right =
        [
            new(@"C:\R\Equal.txt", "Equal.txt", false, 100, t1, ".txt"),
            new(@"C:\R\RightOnly.txt", "RightOnly.txt", false, 250, t1, ".txt"),
            new(@"C:\R\NewerLeft.txt", "NewerLeft.txt", false, 300, t1, ".txt"),
            new(@"C:\R\SizeDiff.txt", "SizeDiff.txt", false, 500, t1, ".txt"),
            new(@"C:\R\Inaccessible.dat", "Inaccessible.dat", false, 100, t1, ".dat"),
        ];

        var result = FolderMetadataComparer.Compare(left, right);

        result.LeftStatuses[@"C:\L\Equal.txt"].Must().Be(FolderComparisonStatus.EqualMetadata);
        result.RightStatuses[@"C:\R\Equal.txt"].Must().Be(FolderComparisonStatus.EqualMetadata);
        result.LeftStatuses[@"C:\L\LeftOnly.txt"].Must().Be(FolderComparisonStatus.LeftOnly);
        result.RightStatuses[@"C:\R\RightOnly.txt"].Must().Be(FolderComparisonStatus.RightOnly);
        result.LeftStatuses[@"C:\L\NewerLeft.txt"].Must().Be(FolderComparisonStatus.Newer);
        result.LeftStatuses[@"C:\L\SizeDiff.txt"].Must().Be(FolderComparisonStatus.SizeMismatch);
        result.RightStatuses[@"C:\R\SizeDiff.txt"].Must().Be(FolderComparisonStatus.SizeMismatch);
        result.LeftStatuses[@"C:\L\Inaccessible.dat"].Must().Be(FolderComparisonStatus.Unknown);
        result.RightStatuses[@"C:\R\Inaccessible.dat"].Must().Be(FolderComparisonStatus.Unknown);
        result.SummaryText.Contains("equal metadata (not byte-verified)").Must().BeTrue();
    }
}
