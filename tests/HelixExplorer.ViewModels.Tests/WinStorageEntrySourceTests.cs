using System.Diagnostics;
using HelixExplorer.Core.Storage;
using HelixExplorer.Windows.FileSystem;

namespace HelixExplorer.ViewModels.Tests;

public sealed class WinStorageEntrySourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("helix-storage-win-").FullName;

    [Fact]
    public void ReadDirectory_shouldReturnSizesAndIncludeHiddenItems()
    {
        File.WriteAllBytes(Path.Combine(_root, "Ẹ̀kọ́.txt"), new byte[1234]);
        var hidden = Path.Combine(_root, "hidden.bin");
        File.WriteAllBytes(hidden, new byte[10]);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        Directory.CreateDirectory(Path.Combine(_root, "Folder"));

        var entries = Read(_root).ToDictionary(entry => entry.Name);

        entries.Count.Must().Be(3);
        entries["Ẹ̀kọ́.txt"].SizeBytes.Must().Be(1234);
        entries["hidden.bin"].SizeBytes.Must().Be(10);
        entries["Folder"].IsDirectory.Must().BeTrue();
    }

    [Fact]
    public void ReadDirectory_shouldReturnEveryItem_whenTheFolderNeedsSeveralReads()
    {
        for (var index = 0; index < 700; index++)
            File.WriteAllBytes(Path.Combine(_root, $"a file with a fairly long name {index:D4}.txt"), []);

        var entries = Read(_root);

        entries.Select(entry => entry.Name).Distinct().Count().Must().Be(700);
    }

    [Fact]
    public void ReadDirectory_shouldThrow_whenTheFolderDoesNotExist()
    {
        Action act = () => Read(Path.Combine(_root, "missing"));

        Ensure.Throws<IOException>(act);
    }

    [Fact]
    public void Run_shouldCountHardLinksOnceAndNotFollowJunctions()
    {
        var data = Path.Combine(_root, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllBytes(Path.Combine(data, "disk.img"), new byte[4096]);
        MakeLink("/H", Path.Combine(_root, "same.img"), Path.Combine(data, "disk.img"));
        MakeLink("/J", Path.Combine(data, "loop"), _root);
        var scan = new StorageScan(new WinStorageEntrySource(), _root);

        scan.Run(progress: null, CancellationToken.None);

        scan.Root.TotalBytes.Must().Be(4096);
        scan.Root.IsIncomplete.Must().BeFalse();
        scan.GetSkippedCount(StorageSkipReason.AlreadyCounted).Must().Be(1);
        scan.GetSkippedCount(StorageSkipReason.Link).Must().Be(1);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static List<StorageEntry> Read(string path)
    {
        var entries = new List<StorageEntry>();
        new WinStorageEntrySource().ReadDirectory(path, entries, CancellationToken.None);
        return entries;
    }

    // Hard links and junctions, unlike symbolic links, do not need Developer Mode or elevation.
    private static void MakeLink(string kind, string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink {kind} \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Must().Be(0);
    }
}
