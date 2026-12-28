namespace HelixExplorer.Core.Infrastructure;

public enum DistributionKind
{
    Unknown,
    Installed,
    Portable
}

public static class DistributionType
{
    public const string MarkerName = "helix-distribution.txt";

    public static DistributionKind Detect(string baseDirectory, bool developmentProfile)
    {
        if (developmentProfile)
            return DistributionKind.Unknown;

        try
        {
            return File.ReadAllText(Path.Combine(baseDirectory, MarkerName)).Trim() switch
            {
                "installed" => DistributionKind.Installed,
                "portable" => DistributionKind.Portable,
                _ => DistributionKind.Unknown
            };
        }
        catch (IOException)
        {
            return DistributionKind.Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return DistributionKind.Unknown;
        }
    }

    public static IReadOnlyList<string> PackageSuffixes(string runtimeIdentifier, DistributionKind kind)
    {
        var (installed, portable) = runtimeIdentifier switch
        {
            "win-x64" => ("windows-x64.exe", "windows-x64-portable.zip"),
            "osx-arm64" => ("osx-arm64.dmg", "osx-arm64-portable.zip"),
            _ => (null, null)
        };
        if (installed is null || portable is null)
            return [];

        return kind switch
        {
            DistributionKind.Installed => [installed],
            DistributionKind.Portable => [portable],
            _ => [installed, portable]
        };
    }
}
