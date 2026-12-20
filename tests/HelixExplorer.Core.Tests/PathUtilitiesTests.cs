using HelixExplorer.Core.FileSystem;

namespace HelixExplorer.Core.Tests;

[Collection("Path identity policy")]
public sealed class PathUtilitiesTests
{
    [Theory]
    [InlineData("", PathKind.Empty)]
    [InlineData("__home__", PathKind.Home)]
    [InlineData(@"C:\Users", PathKind.Physical)]
    [InlineData(@"C:\Users\", PathKind.Physical)]
    [InlineData(@"C:/Users", PathKind.Physical)]
    [InlineData(@"\\", PathKind.Unc)]
    [InlineData(@"\\server", PathKind.Unc)]
    [InlineData(@"\\server\share", PathKind.Unc)]
    [InlineData(@"\\server\share\folder", PathKind.Unc)]
    [InlineData("shell:RecycleBinFolder", PathKind.RecycleBin)]
    [InlineData("shell:Downloads", PathKind.Shell)]
    [InlineData("archive://C:\\backup.zip!", PathKind.Archive)]
    [InlineData("archive://C:\\backup.zip!docs/readme.txt", PathKind.Archive)]
    public void Classify_IdentifiesPathKind(string path, PathKind expected)
    {
        PathUtilities.Classify(path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"C:\foo", @"C:\foo", true)]
    [InlineData(@"C:\foo", @"C:\foo\bar", true)]
    [InlineData(@"C:\foo", @"C:\foo\bar\baz", true)]
    [InlineData(@"C:\foo", @"C:\foobar", false)]
    [InlineData(@"C:\foo", @"C:\bar", false)]
    [InlineData(@"C:\foo", @"D:\foo\bar", false)]
    [InlineData(@"C:\foo\", @"C:\foo\bar", true)]
    [InlineData(@"C:/foo", @"C:\foo\bar", true)]
    [InlineData(@"C:\foo\bar", @"C:\foo", false)]
    [InlineData(@"C:\foo", @"C:\foo\..\bar", false)]
    [InlineData(@"C:\foo", @"C:\foo\bar\..", true)]
    public void IsSameOrChildPath_PhysicalPaths(string directory, string path, bool expected)
    {
        PathUtilities.IsSameOrChildPath(directory, path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"\\server\share", @"\\server\share", true)]
    [InlineData(@"\\server\share", @"\\server\share\folder", true)]
    [InlineData(@"\\server\share", @"\\server\sharefolder", false)]
    [InlineData(@"\\server\share", @"\\other\share\folder", false)]
    public void IsSameOrChildPath_UncPaths(string directory, string path, bool expected)
    {
        PathUtilities.IsSameOrChildPath(directory, path).Must().Be(expected);
    }

    [Theory]
    [InlineData("archive://C:\\backup.zip!", "archive://C:\\backup.zip!", true)]
    [InlineData("archive://C:\\backup.zip!", "archive://C:\\backup.zip!docs/", true)]
    [InlineData("archive://C:\\backup.zip!", "archive://C:\\backup.zip!docs/readme.txt", true)]
    [InlineData("archive://C:\\backup.zip!docs/", "archive://C:\\backup.zip!docs/readme.txt", true)]
    [InlineData("archive://C:\\backup.zip!", "archive://C:\\other.zip!docs/", false)]
    public void IsSameOrChildPath_ArchivePaths(string directory, string path, bool expected)
    {
        PathUtilities.IsSameOrChildPath(directory, path).Must().Be(expected);
    }

    [Fact]
    public void IsSameOrChildPath_DifferentPathKinds_ReturnsFalse()
    {
        PathUtilities.IsSameOrChildPath(@"C:\folder", "archive://C:\\folder.zip!").Must().BeFalse();
        PathUtilities.IsSameOrChildPath(@"C:\folder", "shell:Downloads").Must().BeFalse();
    }

    [Theory]
    [InlineData(@"C:\", @"C:\", true)]
    [InlineData(@"C:\", @"C:\folder", true)]
    [InlineData(@"C:", @"C:\folder", true)]
    [InlineData(@"C:\", @"C:\foo", true)]
    public void IsSameOrChildPath_DriveRoot(string directory, string path, bool expected)
    {
        PathUtilities.IsSameOrChildPath(directory, path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"C:\foo", @"C:\foo", true)]
    [InlineData(@"C:\foo\", @"C:/foo", true)]
    [InlineData(@"C:\foo\bar", @"C:\foo\bar\baz\..", true)]
    [InlineData(@"C:\foo\bar", @"C:\foo\bar\\baz\\..", true)]
    public void PathsEqual_PhysicalPaths(string a, string b, bool expected)
    {
        PathUtilities.PathsEqual(a, b).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"\\server\share\", @"\\server\share", true)]
    [InlineData(@"\\server\", @"\\server", true)]
    [InlineData(@"//server/share", @"\\server\share", true)]
    [InlineData(@"\\", @"\\", true)]
    [InlineData(@"\\", @"\\server", false)]
    [InlineData(@"\\server", @"\\server\share", false)]
    public void PathsEqual_UncPaths(string a, string b, bool expected)
    {
        PathUtilities.PathsEqual(a, b).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"\\", @"\\")]
    [InlineData(@"\\server", @"\\server")]
    [InlineData(@"\\server\", @"\\server")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    public void NormalizePath_KeepsUncShape(string path, string expected)
    {
        // A bare "\\" once collapsed to "", which no longer matched the network root.
        PathUtilities.NormalizePath(path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"\\", @"\\server", true)]
    [InlineData(@"\\server", @"\\server\share", true)]
    [InlineData(@"\\server\", @"\\server\share\folder", true)]
    [InlineData(@"\\server", @"\\serverx\share", false)]
    public void IsSameOrChildPath_UncRoots(string directory, string path, bool expected)
    {
        PathUtilities.IsSameOrChildPath(directory, path).Must().Be(expected);
    }

    [Fact]
    public void NormalizePath_ResolvesRelativeSegments()
    {
        var normalized = PathUtilities.NormalizePath(@"C:\foo\bar\..\baz");
        normalized.Must().Be(@"C:\foo\baz");
    }

    [Fact]
    public void NormalizePath_PreservesDriveRoot()
    {
        var normalized = PathUtilities.NormalizePath(@"C:\");
        normalized.Must().Be(@"C:\");
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:", true)]
    [InlineData(@"C:\folder", false)]
    [InlineData(@"\\server\share", false)]
    public void IsDriveRoot_IdentifiesDriveRoots(string path, bool expected)
    {
        PathUtilities.IsDriveRoot(path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server", true)]
    [InlineData(@"\\", true)]
    [InlineData(@"C:\folder", false)]
    public void IsUncPath_IdentifiesUncPaths(string path, bool expected)
    {
        PathUtilities.IsUncPath(path).Must().Be(expected);
    }

    [Theory]
    [InlineData(@"C:\a", @"C:\b", true)]
    [InlineData(@"C:\a", @"D:\b", false)]
    [InlineData(@"C:\a", @"\\server\share\folder", false)]
    [InlineData(@"\\server\share\a", @"\\server\share\b", true)]
    public void IsSameVolume_ComparesPathRoots(string source, string destination, bool expected)
    {
        PathUtilities.IsSameVolume(source, destination).Must().Be(expected);
    }

    [Fact]
    public void IsSameVolume_Empty_ReturnsFalse()
    {
        PathUtilities.IsSameVolume("", @"C:\").Must().BeFalse();
        PathUtilities.IsSameVolume(@"C:\", "").Must().BeFalse();
    }

    [Fact]
    public void OrderDeepestFirst_PutsNestedPathsBeforeTheirContainer()
    {
        // Undo recycles children first: removing the parent first would take the child with it, and
        // the child's own removal would then fail on a path that no longer exists.
        var ordered = PathUtilities.OrderDeepestFirst(
            [@"C:\a", @"C:\a\b\c", @"C:\a\b"]);

        ordered[0].Must().Be(@"C:\a\b\c");
        ordered[1].Must().Be(@"C:\a\b");
        ordered[2].Must().Be(@"C:\a");
    }

    [Fact]
    public void OrderDeepestFirst_KeepsUnrelatedSiblingsInInputOrder()
    {
        var ordered = PathUtilities.OrderDeepestFirst(
            [@"C:\one\x", @"C:\two\y", @"C:\three\z"]);

        ordered[0].Must().Be(@"C:\one\x");
        ordered[1].Must().Be(@"C:\two\y");
        ordered[2].Must().Be(@"C:\three\z");
    }

    [Fact]
    public void OrderShallowestFirst_PutsContainerBeforeNestedPaths()
    {
        // Restoring runs the other way: a child cannot go back into a parent that is not there yet.
        var ordered = PathUtilities.OrderShallowestFirst(
            [@"C:\a\b\c", @"C:\a", @"C:\a\b"]);

        ordered[0].Must().Be(@"C:\a");
        ordered[1].Must().Be(@"C:\a\b");
        ordered[2].Must().Be(@"C:\a\b\c");
    }

    [Fact]
    public void OrderDeepestFirst_ReturnsShortInputsUnchanged()
    {
        PathUtilities.OrderDeepestFirst([]).Count.Must().Be(0);
        PathUtilities.OrderDeepestFirst([@"C:\only"]).Count.Must().Be(1);
    }
    [Fact]
    public void NormalizePath_shouldPreserveRoot()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;

        PathUtilities.NormalizePath(root).Must().Be(root);
    }

    [Fact]
    public void Classify_shouldReturnRemote_whenPathIsSmbUrl()
    {
        PathUtilities.Classify("smb://server/share").Must().Be(PathKind.Remote);
    }

    [Theory]
    [InlineData(@"C:\Backup.zip")]
    [InlineData(@"\\server\share\Backup.zip")]
    public void PathsEqual_shouldPreserveWindowsArchiveCaseInsensitivity(string archive)
    {
        var first = HelixExplorer.Core.Archives.ArchivePath.Combine(archive, "Docs/File.txt");
        var second = HelixExplorer.Core.Archives.ArchivePath.Combine(archive, "docs/file.txt");

        PathUtilities.PathsEqual(first, second).Must().BeTrue();
        PathUtilities.PathComparer.GetHashCode(first).Must().Be(PathUtilities.PathComparer.GetHashCode(second));
        PathUtilities.IsSameOrChildPath(
            HelixExplorer.Core.Archives.ArchivePath.Combine(archive, "DOCS"), second).Must().BeTrue();
    }

    [Fact]
    public void PathsEqual_shouldApplyTheHostArchiveCasePolicy()
    {
        var archive = Path.Combine(Path.GetTempPath(), "example.zip");
        var first = HelixExplorer.Core.Archives.ArchivePath.Combine(archive, "File.txt");
        var second = HelixExplorer.Core.Archives.ArchivePath.Combine(archive, "file.txt");

        PathUtilities.PathsEqual(first, second).Must().Be(OperatingSystem.IsWindows());
    }

    [Theory]
    [InlineData(@"C:\Projects\Report.txt", @"c:/projects/report.txt")]
    [InlineData(@"\\SERVER\Share\Folder", @"//server/share/folder/")]
    public void PathComparer_shouldTreatWindowsPathsCaseInsensitively(string first, string second)
    {
        var comparer = PathUtilities.PathComparer;

        comparer.Equals(first, second).Must().BeTrue();
        comparer.GetHashCode(first).Must().Be(comparer.GetHashCode(second));
    }

    [Fact]
    public void PathComparer_shouldKeepHashesStable_whenVolumePolicyChanges()
    {
        var before = PathUtilities.Identity;
        var first = "/mounted/Caf\u00e9";
        var second = "/mounted/cafe\u0301";
        var comparer = PathUtilities.PathComparer;

        try
        {
            PathUtilities.Identity = new TestIdentity(caseSensitive: true);
            var firstHash = comparer.GetHashCode(first);
            comparer.Equals(first, second).Must().BeFalse();

            PathUtilities.Identity = new TestIdentity(caseSensitive: false);

            comparer.Equals(first, second).Must().BeTrue();
            comparer.GetHashCode(first).Must().Be(firstHash);
            comparer.GetHashCode(second).Must().Be(firstHash);
        }
        finally
        {
            PathUtilities.Identity = before;
        }
    }
}

[CollectionDefinition("Path identity policy", DisableParallelization = true)]
public sealed class PathIdentityPolicyCollection;

internal sealed class TestIdentity(bool caseSensitive) : IPathIdentity
{
    public string GetKey(string path)
    {
        var normalized = path.Normalize(System.Text.NormalizationForm.FormD);
        return caseSensitive ? normalized : normalized.ToUpperInvariant();
    }

    public StringComparison GetComparison(string path) =>
        caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public bool IsSameVolume(string source, string destination) => true;
}
