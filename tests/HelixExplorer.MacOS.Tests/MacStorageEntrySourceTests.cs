using System.Diagnostics;
using System.Runtime.Versioning;
using HelixExplorer.Core.Storage;
using HelixExplorer.MacOS;
using OmniAssert;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacStorageEntrySourceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"helix-mac-storage-{Guid.NewGuid():N}");

    public MacStorageEntrySourceTests() => Directory.CreateDirectory(_root);

    [MacFact]
    public void Run_shouldCountHardLinksOnceAndNotFollowSymbolicLinks()
    {
        var data = Path.Combine(_root, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Combine(data, "disk.img"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(_root, ".hidden"), new byte[10]);
        using (var link = Process.Start("/bin/ln", [Path.Combine(data, "disk.img"), Path.Combine(_root, "same.img")]))
            link.WaitForExit();
        Directory.CreateSymbolicLink(Path.Combine(data, "loop"), _root);
        var scan = new StorageScan(new MacStorageEntrySource(), _root);

        scan.Run(progress: null, CancellationToken.None);

        scan.Root.TotalBytes.Must().Be(4106);
        scan.Root.IsIncomplete.Must().BeFalse();
        scan.GetSkippedCount(StorageSkipReason.AlreadyCounted).Must().Be(1);
        scan.GetSkippedCount(StorageSkipReason.Link).Must().Be(1);
    }

    [MacFact]
    [UnsupportedOSPlatform("windows")]
    public void Run_shouldReportAnIncompleteTotal_whenAFolderCannotBeRead()
    {
        var locked = Path.Combine(_root, "Locked");
        Directory.CreateDirectory(locked);
        File.WriteAllBytes(Path.Combine(_root, "open.bin"), new byte[5]);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        var scan = new StorageScan(new MacStorageEntrySource(), _root);

        scan.Run(progress: null, CancellationToken.None);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        scan.Root.TotalBytes.Must().Be(5);
        scan.Root.IsIncomplete.Must().BeTrue();
        scan.GetSkippedCount(StorageSkipReason.Unreadable).Must().Be(1);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
