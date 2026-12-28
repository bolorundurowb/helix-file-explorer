using HelixExplorer.Core.Localization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;

namespace HelixExplorer.MacOS;

internal static class MacOpen
{
    internal static Process Start(string tool, params string[] args)
    {
        var info = new ProcessStartInfo(tool) { UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Could not launch the requested application.");
    }

    internal static async Task Run(string tool, CancellationToken ct, params string[] args)
    {
        using var process = Start(tool, args);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException("The system could not complete the requested action.");
    }
}

internal sealed class MacFileLauncher : IFileLauncher
{
    public Task OpenUrlAsync(Uri url)
    {
        if (url.Scheme is not ("http" or "https"))
            throw new ArgumentException("Unsupported URL scheme.", nameof(url));
        return MacOpen.Run("/usr/bin/open", default, url.AbsoluteUri);
    }

    public Task OpenAsync(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.Exists(path))
            throw new FileNotFoundException("The item is unavailable.", path);
        return MacOpen.Run("/usr/bin/open", default, path);
    }
}

internal sealed class MacTerminalLauncher : ITerminalLauncher
{
    public bool TryOpenInDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath)) return false;
        try
        {
            using var process = MacOpen.Start("/usr/bin/open", "-a", "Terminal", Path.GetFullPath(directoryPath));
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return false; }
    }
}

internal sealed class MacFilePreviewSource : IFilePreviewSource
{
    public async Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken)
    {
        if (maximumBytes <= 0) return [];
        return await Task.Run(async () =>
        {
            if (MacNative.LStat(path, out var stat) != 0 || !stat.IsRegular || stat.IsDataless)
                return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var bytes = new byte[Math.Min(maximumBytes, stat.Size)];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
            return count == bytes.Length ? bytes : bytes[..count];
        }, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class MacQuickAccessProvider : IQuickAccessProvider
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string? GetPath(KnownFolderKind folder) => folder switch
    {
        KnownFolderKind.Home => Home,
        KnownFolderKind.RecycleBin => ShellPath.RecycleBin,
        KnownFolderKind.Videos => Path.Combine(Home, "Movies"),
        _ => Path.Combine(Home, folder.ToString())
    };
    public IReadOnlyList<(KnownFolderKind Kind, string Path, string DisplayName)> GetPinnedDefaults()
        => Enum.GetValues<KnownFolderKind>().Select(kind => (kind, GetPath(kind)!,
            kind switch
            {
                KnownFolderKind.RecycleBin => DomainStrings.Get("Trash"),
                KnownFolderKind.Videos => DomainStrings.Get("Movies"),
                _ => DomainStrings.Get(kind.ToString())
            })).ToArray();
}

internal sealed class MacShellContextMenuService : IShellContextMenuService
{
    public bool SupportsFinderActions => true;

    public async ValueTask QuickLookAsync(string path, CancellationToken cancellationToken = default)
        => await MacOpen.Run("/usr/bin/qlmanage", cancellationToken, "-p", Path.GetFullPath(path)).ConfigureAwait(false);

    public async ValueTask OpenWithAsync(string path, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add("POSIX path of (choose application with prompt \"Choose an application\" as alias)");
        using var process = Process.Start(start) ?? throw new IOException("Could not open the application chooser.");
        var application = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(application))
            throw new OperationCanceledException("Application selection was cancelled.");
        await MacOpen.Run("/usr/bin/open", cancellationToken, "-a", application.Trim(), Path.GetFullPath(path)).ConfigureAwait(false);
    }

    public async ValueTask ShowMoreOptionsAsync(string folderPath, IReadOnlyList<string> paths, nint ownerHwnd,
        int screenX, int screenY, CancellationToken cancellationToken = default)
        => await MacOpen.Run("/usr/bin/open", cancellationToken, ["-R", .. paths.DefaultIfEmpty(folderPath)]).ConfigureAwait(false);

    public async ValueTask ShowPropertiesAsync(string path, nint ownerHwnd, CancellationToken cancellationToken = default)
    {
        // Argument variables are passed separately to AppleScript to support filenames with quotes and backslashes.
        await MacOpen.Run("/usr/bin/osascript", cancellationToken,
            "-e", "on run argv", "-e", "tell application \"Finder\" to open information window of (POSIX file (item 1 of argv) as alias)",
            "-e", "end run", path).ConfigureAwait(false);
    }
}

internal sealed class MacExternalFileDragService : IExternalFileDragService
{
    public DragDropEffects DoDragDrop(IReadOnlyList<string> physicalPaths, DragDropEffects allowedEffects)
        => DragDropEffects.None;
}

internal sealed class MacBackgroundScheduler : IStaTaskScheduler
{
    public Task Run(Action action, CancellationToken cancellationToken = default) => Task.Run(action, cancellationToken);
    public Task<T> Run<T>(Func<T> func, CancellationToken cancellationToken = default) => Task.Run(func, cancellationToken);
}

internal sealed class MacFileAssociationWatcher : IFileAssociationWatcher
{
    public event EventHandler? AssociationsChanged { add { } remove { } }
    public void Start() { }
    public void Dispose() { }
}

internal sealed class MacStorageIdentityResolver : IStorageIdentityResolver
{
    public string ResolveStorageId(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if (MacNative.FollowStat(current, out var info) == 0)
                return $"device:{info.Device}";
        }
        return "unknown";
    }
}

internal sealed class MacPointerPositionSource : IPointerScreenPositionSource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public double X; public double Y; }

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern nint CGEventCreate(nint source);
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern Point CGEventGetLocation(nint ev);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);
    public bool TryGetPosition(out (int X, int Y) position)
    {
        var ev = CGEventCreate(0);
        if (ev == 0) { position = default; return false; }
        try
        {
            var point = CGEventGetLocation(ev);
            position = ((int)point.X, (int)point.Y);
            return true;
        }
        finally { CFRelease(ev); }
    }
}
