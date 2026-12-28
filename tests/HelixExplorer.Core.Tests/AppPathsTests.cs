using System.Diagnostics;
using System.Security.Cryptography;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Settings;
using HelixExplorer.Core.Theming;

namespace HelixExplorer.Core.Tests;

public sealed class AppPathsTests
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
            ? Path.Combine(Path.GetTempPath(), ExpectedProfileFolderName, "scratch")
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

    [Fact]
    public void TempRoot_shouldStayOutsideDurableProfileFolders()
    {
        AppPaths.ScratchCleanupWouldEraseDurableData(
            new AppPathLayout(AppPaths.IsDevelopmentProfile, AppPaths.IsPortable, AppPaths.AppData, AppPaths.LogsRoot, AppPaths.TempRoot))
            .Must().BeFalse();
        AppPaths.LogsRoot.StartsWith(AppPaths.TempRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Must().BeFalse();
    }

    [Fact]
    public void HasPortableMarker_shouldReturnTrue_whenTheDistributionFileSaysPortable()
    {
        var directory = Directory.CreateTempSubdirectory("helix-distribution-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, DistributionType.MarkerName), "portable");

            AppPaths.HasPortableMarker(directory.FullName).Must().BeTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void HasPortableMarker_shouldReturnFalse_whenTheDistributionFileSaysInstalled()
    {
        var directory = Directory.CreateTempSubdirectory("helix-distribution-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, DistributionType.MarkerName), "installed");

            AppPaths.HasPortableMarker(directory.FullName).Must().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Resolve_shouldKeepPortableProfileBesideTheApplication_whenTheExtractPathContainsSpaces()
    {
        var applicationDirectory = Path.Combine(Path.GetTempPath(), "Helix Portable App");
        var request = InstalledRequest(applicationDirectory, hasPortableMarker: true);

        var layout = AppPaths.Resolve(request);

        layout.IsPortable.Must().BeTrue();
        layout.AppData.Must().Be(Path.Combine(Path.GetFullPath(applicationDirectory), "data"));
        layout.LogsRoot.Must().Be(Path.Combine(Path.GetFullPath(applicationDirectory), "logs"));
        layout.TempRoot.Must().Be(Path.Combine(Path.GetFullPath(applicationDirectory), "scratch"));
        layout.AppData.Contains(' ').Must().BeTrue();
    }

    [Fact]
    public void Resolve_shouldPreferTheDevelopmentProfile_whenAPortableMarkerIsPresent()
    {
        var root = Path.Combine(Path.GetTempPath(), "helix-dev-root");
        var request = InstalledRequest(Path.Combine(Path.GetTempPath(), "Helix Portable App"), hasPortableMarker: true) with
        {
            IsDevelopmentProfile = true,
            DevelopmentProfileRoot = root
        };

        var layout = AppPaths.Resolve(request);

        layout.IsDevelopmentProfile.Must().BeTrue();
        layout.IsPortable.Must().BeFalse();
        layout.AppData.Must().Be(Path.Combine(Path.GetFullPath(root), "data"));
    }

    [Fact]
    public void Resolve_shouldKeepTheInstalledProfile_whenThePortableMarkerIsAbsent()
    {
        var request = InstalledRequest(Path.Combine(Path.GetTempPath(), "Helix Portable App"), hasPortableMarker: false);

        var layout = AppPaths.Resolve(request);

        layout.IsPortable.Must().BeFalse();
        layout.AppData.Must().Be(Path.Combine(request.ApplicationDataDirectory, "HelixExplorer"));
        layout.LogsRoot.Must().Be(Path.Combine(request.TempDirectory, "HelixExplorer", "logs"));
        layout.TempRoot.Must().Be(Path.Combine(request.TempDirectory, "HelixExplorer", "scratch"));
    }

    [Fact]
    public void TryPrepareStorage_shouldLeaveTheInstalledProfileUnchanged_whenPortableSettingsAreSaved()
    {
        var root = Directory.CreateTempSubdirectory("helix-portable-");
        try
        {
            var installed = Path.Combine(root.FullName, "installed-profile");
            var portable = Path.Combine(root.FullName, "Helix Portable App");
            Directory.CreateDirectory(installed);
            Directory.CreateDirectory(portable);
            var installedSettings = Path.Combine(installed, "settings.json");
            File.WriteAllText(installedSettings, """{"Theme":"Light"}""");
            var installedHash = HashFile(installedSettings);

            var layout = AppPaths.Resolve(InstalledRequest(portable, hasPortableMarker: true));
            AppPaths.TryPrepareStorage(layout, out var error).Must().BeTrue();
            error.Must().BeNull();

            var store = new JsonSettingsStore(Path.Combine(layout.AppData, "settings.json"));
            store.Save(new AppSettings { Theme = ThemeMode.Dark, SidebarWidth = 320 });
            var reopened = new JsonSettingsStore(Path.Combine(layout.AppData, "settings.json")).Load();

            reopened.Theme.Must().Be(ThemeMode.Dark);
            reopened.SidebarWidth.Must().Be(320);
            HashFile(installedSettings).Must().Be(installedHash);
            File.Exists(Path.Combine(installed, "session.json")).Must().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void CleanupScratch_shouldLeavePortableDataAndLogsIntact()
    {
        var root = Directory.CreateTempSubdirectory("helix-portable-");
        try
        {
            var layout = AppPaths.Resolve(InstalledRequest(root.FullName, hasPortableMarker: true));
            AppPaths.TryPrepareStorage(layout, out _).Must().BeTrue();
            var settings = Path.Combine(layout.AppData, "settings.json");
            var log = Path.Combine(layout.LogsRoot, "helix.log");
            var scratchFile = Path.Combine(layout.TempRoot, "extract.bin");
            File.WriteAllText(settings, "settings");
            File.WriteAllText(log, "log");
            File.WriteAllText(scratchFile, "scratch");

            AppPaths.CleanupScratch(layout);

            File.ReadAllText(settings).Must().Be("settings");
            File.ReadAllText(log).Must().Be("log");
            Directory.Exists(layout.TempRoot).Must().BeFalse();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void CleanupScratch_shouldSkipDeletion_whenScratchOverlapsDurableData()
    {
        var root = Directory.CreateTempSubdirectory("helix-portable-");
        try
        {
            var data = Path.Combine(root.FullName, "data");
            Directory.CreateDirectory(data);
            var settings = Path.Combine(data, "settings.json");
            File.WriteAllText(settings, "keep");
            var layout = new AppPathLayout(false, true, data, Path.Combine(root.FullName, "logs"), data);

            AppPaths.CleanupScratch(layout);

            File.ReadAllText(settings).Must().Be("keep");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void TryPrepareStorage_shouldReportFailure_whenThePortableDataFolderCannotBeCreated()
    {
        var root = Directory.CreateTempSubdirectory("helix-portable-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "data"), "not-a-folder");
            var layout = AppPaths.Resolve(InstalledRequest(root.FullName, hasPortableMarker: true));

            var prepared = AppPaths.TryPrepareStorage(layout, out var error);

            prepared.Must().BeFalse();
            error.Must().NotBeNull();
            error!.Contains(layout.AppData).Must().BeTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void TryPrepareStorage_shouldReportFailure_whenThePortableDestinationIsReadOnly()
    {
        var root = Directory.CreateTempSubdirectory("helix-portable-ro-");
        try
        {
            MakeReadOnly(root.FullName);
            var layout = AppPaths.Resolve(InstalledRequest(root.FullName, hasPortableMarker: true));

            var prepared = AppPaths.TryPrepareStorage(layout, out var error);

            prepared.Must().BeFalse();
            error.Must().NotBeNull();
            error!.Contains(layout.AppData).Must().BeTrue();
        }
        finally
        {
            MakeWritable(root.FullName);
            root.Delete(recursive: true);
        }
    }

    private static AppPathRequest InstalledRequest(string applicationDirectory, bool hasPortableMarker)
        => new(
            IsDevelopmentProfile: false,
            DevelopmentProfileRoot: null,
            ApplicationDirectory: applicationDirectory,
            HasPortableMarker: hasPortableMarker,
            IsMacOS: false,
            ApplicationDataDirectory: Path.Combine(Path.GetTempPath(), "helix-installed-appdata"),
            UserProfileDirectory: Path.Combine(Path.GetTempPath(), "helix-installed-user"),
            TempDirectory: Path.Combine(Path.GetTempPath(), "helix-installed-temp"));

    private static string HashFile(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void MakeReadOnly(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            RunIcacls($"\"{directory}\" /deny {CurrentWindowsIdentity()}:(OI)(CI)(W,D,DC,WDAC,WO)");
            return;
        }

        File.SetUnixFileMode(
            directory,
            UnixFileMode.UserRead | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private static void MakeWritable(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            var identity = CurrentWindowsIdentity();
            RunIcacls($"\"{directory}\" /remove:d {identity}");
            RunIcacls($"\"{directory}\" /grant {identity}:(OI)(CI)F");
            return;
        }

        File.SetUnixFileMode(
            directory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private static string CurrentWindowsIdentity()
        => $"{Environment.UserDomainName}\\{Environment.UserName}";

    private static void RunIcacls(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "icacls",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Could not start icacls.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd());
    }
}
