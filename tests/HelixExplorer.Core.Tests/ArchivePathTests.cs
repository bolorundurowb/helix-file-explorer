using HelixExplorer.Core.Archives;

namespace HelixExplorer.Core.Tests;

public sealed class ArchivePathTests
{
    [Theory]
    [InlineData("archive://C:\\backup.zip!", true)]
    [InlineData("archive://C:\\backup.zip!docs/readme.txt", true)]
    [InlineData("C:\\backup.zip", false)]
    [InlineData("", false)]
    public void IsVirtual_DetectsScheme(string path, bool expected)
    {
        ArchivePath.IsVirtual(path).Must().Be(expected);
    }

    [Fact]
    public void Mount_WrapsPhysicalArchivePath()
    {
        ArchivePath.Mount(@"C:\backup.zip").Must().Be("archive://C:\\backup.zip!");
    }

    [Fact]
    public void TryParse_SplitsHostAndInner()
    {
        ArchivePath.TryParse(@"archive://C:\backup.zip!docs/readme.txt", out var host, out var inner).Must().BeTrue();
        host.Must().Be(@"C:\backup.zip");
        inner.Must().Be("docs/readme.txt");
    }

    [Fact]
    public void GetParent_AtRoot_ReturnsPhysicalArchiveFolder()
    {
        var host = Path.Combine(Path.GetTempPath(), "backup.zip");
        var parent = ArchivePath.GetParent(ArchivePath.Mount(host));
        parent.Must().Be(host + Path.DirectorySeparatorChar);
    }

    [Fact]
    public void GetParent_FromNestedInnerPath_TrimsSegment()
    {
        var parent = ArchivePath.GetParent("archive://C:\\backup.zip!docs/sub/file.txt");
        parent.Must().Be("archive://C:\\backup.zip!docs/sub/");
    }

    [Fact]
    public void GetBreadcrumbs_BuildsArchiveSegments()
    {
        var host = Path.Combine(Path.GetTempPath(), "backup.zip");
        var crumbs = ArchivePath.GetBreadcrumbs(ArchivePath.Combine(host, "docs/sub/"));
        crumbs.Count.Must().Be(3);
        crumbs[0].DisplayName.Must().Be("backup.zip");
        crumbs[1].DisplayName.Must().Be("docs");
        crumbs[2].DisplayName.Must().Be("sub");
        crumbs[2].IsLast.Must().BeTrue();
    }

    [Fact]
    public void GetBreadcrumbs_PathsHaveNoDoubleSlash()
    {
        var crumbs = ArchivePath.GetBreadcrumbs("archive://C:\\backup.zip!docs/sub/");
        crumbs.Count.Must().Be(3);
        crumbs[0].Path.Must().Be("archive://C:\\backup.zip!");
        crumbs[1].Path.Must().Be("archive://C:\\backup.zip!docs/");
        crumbs[2].Path.Must().Be("archive://C:\\backup.zip!docs/sub/");

        foreach (var crumb in crumbs)
        {
            var afterScheme = crumb.Path.StartsWith("archive://", StringComparison.OrdinalIgnoreCase)
                ? crumb.Path["archive://".Length..]
                : crumb.Path;
            afterScheme.Must().NotContain("//");
        }
    }

    [Fact]
    public void GetBreadcrumbs_FileAtLeaf_HasNoTrailingSlash()
    {
        var crumbs = ArchivePath.GetBreadcrumbs("archive://C:\\backup.zip!docs/file.txt");
        crumbs.Count.Must().Be(3);
        crumbs[2].IsLast.Must().BeTrue();
        crumbs[2].Path.Must().Be("archive://C:\\backup.zip!docs/file.txt");
    }

    [Fact]
    public void Mount_EscapesExclamationInHostPath()
    {
        var mounted = ArchivePath.Mount(@"C:\my!folder\archive.zip");
        mounted.Must().Be("archive://C:\\my%21folder\\archive.zip!");
    }

    [Fact]
    public void TryParse_UnescapesExclamationInHostPath()
    {
        ArchivePath.TryParse(
            @"archive://C:\my%21folder\archive.zip!inner/path",
            out var host,
            out var inner).Must().BeTrue();
        host.Must().Be(@"C:\my!folder\archive.zip");
        inner.Must().Be("inner/path");
    }

    [Fact]
    public void TryParse_AllowsLiteralExclamationInInnerPath()
    {
        ArchivePath.TryParse(
            @"archive://C:\backup.zip!docs/weird!name.txt",
            out var host,
            out var inner).Must().BeTrue();
        host.Must().Be(@"C:\backup.zip");
        inner.Must().Be("docs/weird!name.txt");
    }

    [Fact]
    public void Combine_HandlesExclamationInHostAndInner()
    {
        var path = ArchivePath.Combine(@"C:\my!archive\test.zip", "a!b/c.txt");
        ArchivePath.TryParse(path, out var host, out var inner).Must().BeTrue();
        host.Must().Be(@"C:\my!archive\test.zip");
        inner.Must().Be("a!b/c.txt");
    }

    [Fact]
    public void MountThenTryParse_RoundtripsExclamationInHost()
    {
        var hostFile = @"C:\my!archive\test.zip";
        var mounted = ArchivePath.Mount(hostFile);
        ArchivePath.TryParse(mounted + "docs/readme.txt", out var parsedHost, out var parsedInner).Must().BeTrue();
        parsedHost.Must().Be(hostFile);
        parsedInner.Must().Be("docs/readme.txt");
    }

    [Fact]
    public void EscapeHost_EncodesPercentBeforeExclamation()
    {
        ArchivePath.EscapeHost(@"C:\a%21b!c.zip").Must().Be(@"C:\a%2521b%21c.zip");
        ArchivePath.UnescapeHost(@"C:\a%2521b%21c.zip").Must().Be(@"C:\a%21b!c.zip");
    }

    [Fact]
    public void Mount_shouldAppendNestedSeparator_whenPathIsAlreadyVirtual()
    {
        var nestedEntry = ArchivePath.Combine(@"C:\outer.zip", "sub/inner.zip");

        var mounted = ArchivePath.Mount(nestedEntry);

        mounted.Must().Be(@"archive://C:\outer.zip!sub/inner.zip::");
        ArchivePath.GetNestingDepth(mounted).Must().Be(1);
        ArchivePath.IsNested(mounted).Must().BeTrue();
    }

    [Fact]
    public void TryParseLayers_shouldReturnHostAndNestedLayers_whenPathIsNested()
    {
        var virtualPath = @"archive://C:\outer.zip!sub/inner.zip::deep/leaf.tar::docs/readme.txt";

        var parsed = ArchivePath.TryParseLayers(virtualPath, out var host, out var layers, out var inner);

        parsed.Must().BeTrue();
        host.Must().Be(@"C:\outer.zip");
        layers.Count.Must().Be(2);
        layers[0].Must().Be("sub/inner.zip");
        layers[1].Must().Be("deep/leaf.tar");
        inner.Must().Be("docs/readme.txt");
    }

    [Fact]
    public void GetParent_shouldStepOutOfNestedArchive_whenAtNestedRoot()
    {
        var nestedRoot = @"archive://C:\outer.zip!sub/inner.zip::";

        var parent = ArchivePath.GetParent(nestedRoot);

        parent.Must().Be(@"archive://C:\outer.zip!sub/");
    }

    [Fact]
    public void GetBreadcrumbs_shouldIncludeNestedArchiveLayers_whenPathIsNested()
    {
        var nestedPath = @"archive://C:\outer.zip!sub/inner.zip::docs/notes.txt";

        var crumbs = ArchivePath.GetBreadcrumbs(nestedPath);

        crumbs.Count.Must().Be(5);
        crumbs[0].DisplayName.Must().Be("outer.zip");
        crumbs[0].Path.Must().Be(@"archive://C:\outer.zip!");
        crumbs[1].DisplayName.Must().Be("sub");
        crumbs[1].Path.Must().Be(@"archive://C:\outer.zip!sub/");
        crumbs[2].DisplayName.Must().Be("inner.zip");
        crumbs[2].Path.Must().Be(@"archive://C:\outer.zip!sub/inner.zip::");
        crumbs[3].DisplayName.Must().Be("docs");
        crumbs[3].Path.Must().Be(@"archive://C:\outer.zip!sub/inner.zip::docs/");
        crumbs[4].DisplayName.Must().Be("notes.txt");
        crumbs[4].IsLast.Must().BeTrue();
    }

    [Theory]
    [InlineData(@"archive://C:\outer.zip!docs/notes.txt", "outer.zip")]
    [InlineData(@"archive://\\server\share\outer.zip!docs/notes.txt", "outer.zip")]
    [InlineData("archive:///tmp/outer.zip!docs/notes.txt", "outer.zip")]
    public void GetBreadcrumbs_shouldUseArchiveFileName_whenHostUsesWindowsOrUnixSeparators(
        string virtualPath,
        string expectedDisplayName)
    {
        var crumbs = ArchivePath.GetBreadcrumbs(virtualPath);

        crumbs[0].DisplayName.Must().Be(expectedDisplayName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape.txt")]
    [InlineData("sub/../../escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\Windows\\System32\\evil.dll")]
    [InlineData("//server/share/file.txt")]
    [InlineData("C:\\evil.txt")]
    [InlineData("bad\0name.txt")]
    public void IsSafeInnerPath_shouldReturnFalse_whenPathEscapesOrIsInvalid(string rawKey)
    {
        var safe = ArchivePath.IsSafeInnerPath(rawKey, out _);

        safe.Must().BeFalse();
    }

    [Theory]
    [InlineData("docs/readme.txt", "docs/readme.txt")]
    [InlineData("docs\\sub\\file.txt", "docs/sub/file.txt")]
    [InlineData("./docs/file.txt", "docs/file.txt")]
    public void IsSafeInnerPath_shouldReturnNormalizedPath_whenPathIsSafe(string rawKey, string expected)
    {
        var safe = ArchivePath.IsSafeInnerPath(rawKey, out var normalized);

        safe.Must().BeTrue();
        normalized.Must().Be(expected);
    }
}
