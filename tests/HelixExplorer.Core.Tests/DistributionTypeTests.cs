using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests;

public sealed class DistributionTypeTests
{
    [Theory]
    [InlineData("win-x64", DistributionKind.Installed, "windows-x64.exe", null)]
    [InlineData("win-x64", DistributionKind.Portable, "windows-x64-portable.zip", null)]
    [InlineData("win-x64", DistributionKind.Unknown, "windows-x64.exe", "windows-x64-portable.zip")]
    [InlineData("osx-arm64", DistributionKind.Installed, "osx-arm64.dmg", null)]
    [InlineData("osx-arm64", DistributionKind.Portable, "osx-arm64-portable.zip", null)]
    [InlineData("osx-arm64", DistributionKind.Unknown, "osx-arm64.dmg", "osx-arm64-portable.zip")]
    public void PackageSuffixes_shouldMatchTheDistribution(string runtime, DistributionKind kind, string first, string? second)
    {
        string[] expected = second is null ? [first] : [first, second];

        var suffixes = DistributionType.PackageSuffixes(runtime, kind);

        suffixes.SequenceEqual(expected).Must().BeTrue();
    }

    [Theory]
    [InlineData("installed", false, DistributionKind.Installed)]
    [InlineData("portable\n", false, DistributionKind.Portable)]
    [InlineData("portable", true, DistributionKind.Unknown)]
    [InlineData("invalid", false, DistributionKind.Unknown)]
    [InlineData(null, false, DistributionKind.Unknown)]
    public void Detect_shouldReadTheDistributionMarker(string? contents, bool development, DistributionKind expected)
    {
        var directory = Directory.CreateTempSubdirectory("helix-distribution-");
        try
        {
            if (contents is not null)
                File.WriteAllText(Path.Combine(directory.FullName, DistributionType.MarkerName), contents);

            var kind = DistributionType.Detect(directory.FullName, development);

            kind.Must().Be(expected);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
