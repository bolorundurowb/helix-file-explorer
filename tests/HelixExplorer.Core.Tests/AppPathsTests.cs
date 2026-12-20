using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests;

public class AppPathsTests
{
    private static string ExpectedProfileFolderName =>
        AppPaths.IsDevelopmentProfile ? "HelixExplorer.Dev" : "HelixExplorer";

    private static string? ExpectedOverrideRoot => AppPaths.IsDevelopmentProfile
        && Environment.GetEnvironmentVariable("HELIX_DEV_PROFILE_ROOT") is { Length: > 0 } root
            ? Path.GetFullPath(root) : null;

    [Fact]
    public void AppData_shouldUseProfileDirectory()
    {
        var expected = ExpectedOverrideRoot is null ? ExpectedProfileFolderName : "data";
        Path.GetFileName(AppPaths.AppData).Must().Be(expected);
    }

    [Fact]
    public void AppDatabaseFile_IsHelixDbUnderAppData()
    {
        AppPaths.AppDatabaseFile.Must().Be(Path.Combine(AppPaths.AppData, "helix.db"));
    }

    [Fact]
    public void TempRoot_shouldUseDedicatedScratchDirectory()
    {
        var expected = ExpectedOverrideRoot is null
            ? Path.Combine(Path.GetTempPath(), ExpectedProfileFolderName)
            : Path.Combine(ExpectedOverrideRoot, "scratch");
        AppPaths.TempRoot.Must().Be(expected);
    }

    [Fact]
    public void LogsRoot_shouldUsePlatformLogDirectory()
    {
        var expectedPrefix = ExpectedOverrideRoot is not null
            ? Path.Combine(ExpectedOverrideRoot, "logs")
            : OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", ExpectedProfileFolderName)
            : Path.Combine(Path.GetTempPath(), ExpectedProfileFolderName, "logs");
        AppPaths.LogsRoot.Must().Be(expectedPrefix);
    }

    [Fact]
    public void GetVersionedLogsDirectory_IncludesVersionSegment()
    {
        var directory = AppPaths.GetVersionedLogsDirectory("0.2.1");
        directory.Must().Be(Path.Combine(AppPaths.LogsRoot, "0.2.1"));
    }

    [Fact]
    public void GetVersionedLogsDirectory_SanitizesInvalidCharacters()
    {
        var directory = AppPaths.GetVersionedLogsDirectory("1.0.0/beta");
        directory.Must().Be(Path.Combine(AppPaths.LogsRoot, "1.0.0_beta"));
    }
}
