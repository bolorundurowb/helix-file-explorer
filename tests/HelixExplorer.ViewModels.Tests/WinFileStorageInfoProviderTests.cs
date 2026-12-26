using System.Runtime.InteropServices;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Windows.FileSystem;

namespace HelixExplorer.ViewModels.Tests;

public sealed class WinFileStorageInfoProviderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("helix-storage-").FullName;
    private readonly WinFileStorageInfoProvider _provider = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void GetStorageInfo_shouldReturnOneIdentityAndTheLinkCount_whenPathsAreHardLinks()
    {
        var file = Write("file.txt");
        var link = Path.Combine(_root, "link.txt");
        CreateHardLink(link, file, 0).Must().BeTrue();

        var fileInfo = _provider.GetStorageInfo(file)!.Value;
        var linkInfo = _provider.GetStorageInfo(link)!.Value;

        linkInfo.Must().Be(fileInfo);
        fileInfo.LinkCount.Must().Be(2u);
    }

    [Fact]
    public void GetStorageInfo_shouldReturnDifferentIdentities_whenFilesAreSeparate()
    {
        var first = _provider.GetStorageInfo(Write("a.txt"))!.Value;
        var second = _provider.GetStorageInfo(Write("b.txt"))!.Value;
        var isSameFile = first.FileId == second.FileId;

        isSameFile.Must().BeFalse();
        first.LinkCount.Must().Be(1u);
    }

    [Fact]
    public void GetStorageInfo_shouldReportOnlineOnly_whenTheFileIsOffline()
    {
        var file = Write("cloud.txt");
        File.SetAttributes(file, FileAttributes.Offline);

        var info = _provider.GetStorageInfo(file);

        info!.Value.IsOnlineOnly.Must().BeTrue();
    }

    [Fact]
    public async Task FindAsync_shouldNotFollowAJunction()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "Target")).FullName;
        File.WriteAllText(Path.Combine(target, "a.txt"), "same");
        Directory.CreateDirectory(Path.Combine(_root, "Scanned"));
        await CreateJunctionAsync(Path.Combine(_root, "Scanned", "Link"), target);
        var finder = new DuplicateFileFinder(LocalTreeSyncFileAccessor.Instance, _provider);

        var result = await finder.FindAsync(new DuplicateScanOptions([_root], []));

        result.FilesScanned.Must().Be(1);
        result.Groups.Count.Must().Be(0);
    }

    private string Write(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "same");
        return path;
    }

    private static async Task CreateJunctionAsync(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Directory.Exists(link).Must().BeTrue();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newPath, string existingPath, nint securityAttributes);
}
