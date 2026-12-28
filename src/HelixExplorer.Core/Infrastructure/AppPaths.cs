using HelixExplorer.Core.Localization;

namespace HelixExplorer.Core.Infrastructure;

public static class AppPaths
{
    internal const string PortableMarkerFileName = "helix.portable";
    private const string ProductionFolderName = "HelixExplorer";
    private const string DevelopmentFolderName = "HelixExplorer.Dev";

    /// <summary>
    /// Debug builds always use the development profile. Release builds do too when
    /// <c>HELIX_DEV_PROFILE</c> is <c>1</c>/<c>true</c>, so a local Release run cannot
    /// overwrite the installed app's <c>%AppData%\HelixExplorer</c> data.
    /// </summary>
    public static bool IsDevelopmentProfile { get; } = DetectDevelopmentProfile();

    private static readonly AppPathLayout Layout = Resolve(CreateLiveRequest());

    /// <summary>
    /// True when this process is a Release portable extract: <c>helix.portable</c> sits beside
    /// the application and the development profile is not active.
    /// </summary>
    public static bool IsPortable => Layout.IsPortable;

    public static string AppData => Layout.AppData;
    public static string SettingsFile => Path.Combine(Layout.AppData, "settings.json");
    public static string SessionFile => Path.Combine(Layout.AppData, "session.json");
    public static string AppDatabaseFile => Path.Combine(Layout.AppData, "helix.db");

    /// <summary>
    /// Storage for per-folder custom icon PNGs copied from user-selected image files.
    /// </summary>
    public static string FolderIconsDirectory => Path.Combine(Layout.AppData, "folder-icons");

    /// <summary>
    /// Scratch root for archive extraction and similar transient files. Durable profile
    /// data never lives here; shutdown cleanup deletes this folder only.
    /// </summary>
    public static string TempRoot => Layout.TempRoot;

    /// <summary>
    /// Root folder for application log files.
    /// </summary>
    public static string LogsRoot => Layout.LogsRoot;

    /// <summary>
    /// Version-specific log folder, e.g. <c>%TEMP%\HelixExplorer\logs\0.2.1</c>
    /// (or <c>HelixExplorer.Dev</c> in a development profile).
    /// </summary>
    public static string GetVersionedLogsDirectory(string? version = null)
        => Path.Combine(Layout.LogsRoot, AppVersion.SanitizeForPath(version ?? AppVersion.Current));

    public static void EnsureDirectoriesExist()
    {
        if (!TryPrepareStorage(out var error))
            throw new IOException(error);
    }

    /// <summary>
    /// Creates the profile, log and scratch folders and confirms they are writable.
    /// Returns false with a localised message when the location is read-only or otherwise unusable.
    /// </summary>
    public static bool TryPrepareStorage(out string? error)
        => TryPrepareStorage(Layout, out error);

    /// <summary>
    /// Deletes scratch files created under <see cref="TempRoot"/>. Leaves settings, session,
    /// database and logs untouched even if a mis-resolved layout pointed scratch at those folders.
    /// </summary>
    public static void CleanupScratch()
        => CleanupScratch(Layout);

    internal static AppPathLayout Resolve(AppPathRequest request)
    {
        if (request.IsDevelopmentProfile)
            return ResolveDevelopment(request);

        if (request.HasPortableMarker)
            return ResolvePortable(request.ApplicationDirectory);

        return ResolveInstalled(request);
    }

    internal static bool TryPrepareStorage(AppPathLayout layout, out string? error)
    {
        try
        {
            PrepareWritableDirectory(layout.AppData);
            PrepareWritableDirectory(layout.LogsRoot);
            PrepareWritableDirectory(layout.TempRoot);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = DomainStrings.Format("ProfileLocationIsNotWritable", layout.AppData);
            return false;
        }
    }

    internal static void CleanupScratch(AppPathLayout layout)
    {
        if (ScratchCleanupWouldEraseDurableData(layout))
            return;

        if (Directory.Exists(layout.TempRoot))
            Directory.Delete(layout.TempRoot, recursive: true);
    }

    internal static bool ScratchCleanupWouldEraseDurableData(AppPathLayout layout)
        => PathsOverlap(layout.TempRoot, layout.AppData) || PathsOverlap(layout.TempRoot, layout.LogsRoot);

    internal static string ResolveApplicationDirectory()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath))
        {
            var name = Path.GetFileNameWithoutExtension(processPath);
            if (name.Equals("HelixExplorer", StringComparison.OrdinalIgnoreCase))
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(processPath));
                if (!string.IsNullOrEmpty(directory))
                    return directory;
            }
        }

        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    internal static bool HasPortableMarker(string applicationDirectory)
        => File.Exists(Path.Combine(applicationDirectory, PortableMarkerFileName));

    private static AppPathRequest CreateLiveRequest()
    {
        var applicationDirectory = ResolveApplicationDirectory();
        return new AppPathRequest(
            IsDevelopmentProfile,
            GetDevelopmentProfileRoot(),
            applicationDirectory,
            HasPortableMarker(applicationDirectory),
            OperatingSystem.IsMacOS(),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.GetTempPath());
    }

    private static AppPathLayout ResolveDevelopment(AppPathRequest request)
    {
        if (request.DevelopmentProfileRoot is { Length: > 0 } root)
        {
            return new AppPathLayout(
                IsDevelopmentProfile: true,
                IsPortable: false,
                AppData: Path.Combine(root, "data"),
                LogsRoot: Path.Combine(root, "logs"),
                TempRoot: Path.Combine(root, "scratch"));
        }

        return ResolveProfileFolders(request, DevelopmentFolderName, isDevelopmentProfile: true);
    }

    private static AppPathLayout ResolvePortable(string applicationDirectory)
    {
        var root = Path.GetFullPath(applicationDirectory);
        return new AppPathLayout(
            IsDevelopmentProfile: false,
            IsPortable: true,
            AppData: Path.Combine(root, "data"),
            LogsRoot: Path.Combine(root, "logs"),
            TempRoot: Path.Combine(root, "scratch"));
    }

    private static AppPathLayout ResolveInstalled(AppPathRequest request)
        => ResolveProfileFolders(request, ProductionFolderName, isDevelopmentProfile: false);

    private static AppPathLayout ResolveProfileFolders(
        AppPathRequest request,
        string profileFolderName,
        bool isDevelopmentProfile)
    {
        var appData = Path.Combine(
            request.IsMacOS
                ? Path.Combine(request.UserProfileDirectory, "Library", "Application Support")
                : request.ApplicationDataDirectory,
            profileFolderName);

        var logsRoot = request.IsMacOS
            ? Path.Combine(request.UserProfileDirectory, "Library", "Logs", profileFolderName)
            : Path.Combine(request.TempDirectory, profileFolderName, "logs");

        // Keep scratch beside logs on Windows so shutdown cleanup cannot delete durable log files.
        var tempRoot = Path.Combine(request.TempDirectory, profileFolderName, "scratch");

        return new AppPathLayout(isDevelopmentProfile, IsPortable: false, appData, logsRoot, tempRoot);
    }

    private static void PrepareWritableDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        var probe = Path.Combine(directory, $".helix-write-{Guid.NewGuid():N}");
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
    }

    private static bool PathsOverlap(string left, string right)
    {
        var leftFull = Path.GetFullPath(left)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rightFull = Path.GetFullPath(right)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (leftFull.Equals(rightFull, comparison))
            return true;

        var leftPrefix = leftFull + Path.DirectorySeparatorChar;
        var rightPrefix = rightFull + Path.DirectorySeparatorChar;
        return leftFull.StartsWith(rightPrefix, comparison) || rightFull.StartsWith(leftPrefix, comparison);
    }

    private static string? GetDevelopmentProfileRoot()
    {
        if (!IsDevelopmentProfile)
            return null;

        var path = Environment.GetEnvironmentVariable("HELIX_DEV_PROFILE_ROOT");
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    private static bool DetectDevelopmentProfile()
    {
        if (IsTruthy(Environment.GetEnvironmentVariable("HELIX_DEV_PROFILE")))
            return true;
#if DEBUG
        return true;
#else
        return false;
#endif
    }

    private static bool IsTruthy(string? value)
        => value is "1" or "true" or "TRUE" or "True" or "yes" or "YES";
}

internal readonly record struct AppPathRequest(
    bool IsDevelopmentProfile,
    string? DevelopmentProfileRoot,
    string ApplicationDirectory,
    bool HasPortableMarker,
    bool IsMacOS,
    string ApplicationDataDirectory,
    string UserProfileDirectory,
    string TempDirectory);

internal readonly record struct AppPathLayout(
    bool IsDevelopmentProfile,
    bool IsPortable,
    string AppData,
    string LogsRoot,
    string TempRoot);
