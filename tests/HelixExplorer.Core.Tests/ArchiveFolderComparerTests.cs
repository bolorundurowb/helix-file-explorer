using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.Core.Tests;

public sealed class ArchiveFolderComparerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("helix-archive-compare-").FullName;
    private readonly SharpCompressArchiveProvider _provider = new(NullLogger<SharpCompressArchiveProvider>.Instance);

    [Theory]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionLevel.Balanced)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompressionLevel.Balanced)]
    [InlineData(ArchiveFormat.Tar, ArchiveCompressionLevel.Store)]
    public async Task CompareAsync_shouldMatchEveryFile_whenFolderIsUnchanged(ArchiveFormat format, ArchiveCompressionLevel level)
    {
        var folder = CreatePackage();
        var archive = await CreateArchiveAsync(folder, format, level);

        var result = await new ArchiveFolderComparer(_provider).CompareAsync(archive, folder);

        result.ComparedInside.Must().Be("Package");
        result.Tree.MetadataEqualCount.Must().Be(3);
        result.Tree.Entries.Must().HaveCount(3);
    }

    [Fact]
    public async Task CompareAsync_shouldReportEachDifference_whenFolderWasModified()
    {
        var folder = CreatePackage();
        var archive = await CreateArchiveAsync(folder, ArchiveFormat.Zip, ArchiveCompressionLevel.Balanced);
        File.AppendAllText(Path.Combine(folder, "report.txt"), " and one more line");
        File.Delete(Path.Combine(folder, "data", "old.csv"));
        File.WriteAllText(Path.Combine(folder, "data", "new.csv"), "1,2,3");

        var result = await new ArchiveFolderComparer(_provider).CompareAsync(archive, folder);

        StatusOf(result, "report.txt").Must().Be(FolderTreeEntryStatus.SizeMismatch);
        StatusOf(result, Path.Combine("data", "old.csv")).Must().Be(FolderTreeEntryStatus.LeftOnly);
        StatusOf(result, Path.Combine("data", "new.csv")).Must().Be(FolderTreeEntryStatus.RightOnly);
        StatusOf(result, Path.Combine("data", "kept.csv")).Must().Be(FolderTreeEntryStatus.EqualMetadata);
    }

    [Fact]
    public async Task CompareAsync_shouldKeepTopLevelFolder_whenChosenFolderContainsIt()
    {
        var folder = CreatePackage();
        var archive = await CreateArchiveAsync(folder, ArchiveFormat.Zip, ArchiveCompressionLevel.Balanced);
        var parent = Path.GetDirectoryName(folder)!;

        var result = await new ArchiveFolderComparer(_provider).CompareAsync(archive, parent);

        (result.ComparedInside is null).Must().BeTrue();
        result.Tree.MetadataEqualCount.Must().Be(3);
        result.Tree.LeftOnlyCount.Must().Be(0);
    }

    [Fact]
    public async Task CompareAsync_shouldCountRepeatedPaths_whenMembersShareAPath()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(folder, "same.txt"), "one");
        var archive = Path.Combine(_root, "repeated.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var content in new[] { "one", "two" })
            {
                using var writer = new StreamWriter(zip.CreateEntry("same.txt").Open());
                writer.Write(content);
            }
        }

        var result = await new ArchiveFolderComparer(_provider).CompareAsync(archive, folder);

        result.RepeatedPaths.Must().Be(1);
    }

    [Fact]
    public async Task CompareAsync_shouldFail_whenArchiveCannotBeRead()
    {
        var folder = CreatePackage();
        var archive = await CreateArchiveAsync(folder, ArchiveFormat.TarGZip, ArchiveCompressionLevel.Balanced);
        using (var stream = File.OpenWrite(archive))
            stream.SetLength(stream.Length / 2);

        await Ensure.ThrowsAsync<EndOfStreamException>(() => new ArchiveFolderComparer(_provider).CompareAsync(archive, folder));
    }

    [Fact]
    public async Task CompareAsync_shouldFail_whenFoldersAreNestedTooDeeply()
    {
        var archive = Path.Combine(_root, "deep.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
            zip.CreateEntry(string.Join('/', Enumerable.Repeat("a", 5000)));

        await Ensure.ThrowsAsync<InvalidDataException>(() => new ArchiveFolderComparer(_provider).CompareAsync(archive, _root));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static FolderTreeEntryStatus StatusOf(ArchiveFolderComparison result, string path)
        => result.Tree.Entries.Single(entry => entry.RelativePath == path).Status;

    private string CreatePackage()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "work", "Package")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(folder, "data")).FullName;
        File.WriteAllText(Path.Combine(folder, "report.txt"), "report");
        File.WriteAllText(Path.Combine(data, "old.csv"), "1");
        File.WriteAllText(Path.Combine(data, "kept.csv"), "1,2");
        return folder;
    }

    private async Task<string> CreateArchiveAsync(string folder, ArchiveFormat format, ArchiveCompressionLevel level)
    {
        var archive = Path.Combine(_root, "Package" + _provider.Formats.Single(item => item.Format == format).Extension);
        await _provider.CreateArchiveAsync(new([folder], archive, format, level));
        return archive;
    }
}