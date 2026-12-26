using HelixExplorer.Core.Archives;
using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;

namespace HelixExplorer.Core.Tests;

public sealed class SharpCompressArchiveProviderTests
{
    [Fact]
    public async Task ExtractArchiveToDirectoryAsync_ExistingFile_KeepsBoth()
    {
        var root = CreateTempDirectory();
        try
        {
            var outDir = Path.Combine(root, "out");
            Directory.CreateDirectory(outDir);
            var existing = Path.Combine(outDir, "report.txt");
            await File.WriteAllTextAsync(existing, "original");

            var archivePath = Path.Combine(root, "a.zip");
            CreateZip(archivePath, ("report.txt", "archive"));

            var provider = CreateProvider();
            await provider.ExtractArchiveToDirectoryAsync(archivePath, outDir);

            (await File.ReadAllTextAsync(existing)).Must().Be("original");
            var alternate = Path.Combine(outDir, "report (1).txt");
            File.Exists(alternate).Must().BeTrue();
            (await File.ReadAllTextAsync(alternate)).Must().Be("archive");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ExtractEntryAsync_SameBasenameDifferentFolders_DoNotClobber()
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "multi.zip");
            CreateZip(archivePath, ("one/readme.txt", "one"), ("two/readme.txt", "two"));

            var provider = CreateProvider();
            var first = await provider.ExtractEntryAsync(ArchivePath.Combine(archivePath, "one/readme.txt"));
            var second = await provider.ExtractEntryAsync(ArchivePath.Combine(archivePath, "two/readme.txt"));

            first.Must().NotBeNull();
            second.Must().NotBeNull();
            first!.Must().NotBe(second!);
            (await File.ReadAllTextAsync(first!)).Must().Be("one");
            (await File.ReadAllTextAsync(second!)).Must().Be("two");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task EnumerateAsync_shouldApplyTheHostArchiveCasePolicy()
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "mixed.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(archivePath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var first = new StreamWriter(archive.CreateEntry("Docs/Report.txt").Open()))
                    first.Write("first");
                using (var second = new StreamWriter(archive.CreateEntry("docs/report.txt").Open()))
                    second.Write("second");
            }
            var provider = CreateProvider();

            var entries = await provider.EnumerateAsync(ArchivePath.Mount(archivePath));

            entries.Count.Must().Be(OperatingSystem.IsWindows() ? 1 : 2);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ExtractEntryAsync_shouldRespectTheHostArchiveCasePolicy()
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "mixed.zip");
            CreateZip(archivePath, ("Docs/Report.txt", "contents"));
            var provider = CreateProvider();

            var result = await provider.ExtractEntryAsync(ArchivePath.Combine(archivePath, "docs/report.txt"));

            (result is not null).Must().Be(OperatingSystem.IsWindows());
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("../../outside/file.txt")]
    [InlineData("sub/../../escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\evil.txt")]
    public async Task ExtractEntryAsync_shouldReturnNull_whenEntryPathEscapesArchiveRoot(string maliciousInner)
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "traversal.zip");
            var entryKey = maliciousInner.Replace('\\', '/');
            CreateZip(archivePath, (entryKey, "payload"));
            var provider = CreateProvider();

            var result = await provider.ExtractEntryAsync(ArchivePath.Combine(archivePath, entryKey));

            result.Must().BeNull();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void InspectPreview_shouldBuildTreeAndReadMemberWithoutExtracting()
    {
        var root = CreateTempDirectory();
        try
        {
            var path = Path.Combine(root, "preview.zip");
            CreateZip(path, ("Documentation/Notes.md", "# Notes"), ("../outside.txt", "Untrusted name"));
            var provider = CreateProvider();
            var bytes = File.ReadAllBytes(path);

            var listing = provider.InspectPreview(bytes, path);
            var member = listing.Entries.Single(node => node.Name == "Documentation").Children.Single();
            var preview = provider.ReadPreviewMember(bytes, path, member.EntryIndex, 2048);

            listing.Notice.Must().BeNull();
            listing.EntryCount.Must().Be(2);
            member.Name.Must().Be("Notes.md");
            member.Size.Must().Be(7L);
            System.Text.Encoding.UTF8.GetString(preview.Bytes!).Must().Be("# Notes");
            listing.Entries.Single(node => node.Name == "..").Children.Single().Name.Must().Be("outside.txt");
            Directory.GetFileSystemEntries(root).Must().HaveCount(1);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void InspectPreview_shouldIdentifyEncryptedMemberWithoutExtracting()
    {
        // ZipCrypto member generated using zip -P fixture.
        var bytes = Convert.FromBase64String("UEsDBAoACQAAAE+elV3M+XgVGQAAAA0AAAAKAAAAc2VjcmV0LnR4dOYXJu7PAnC/Vchxn2eBvU4fdEDlb4OO9+1QSwcIzPl4FRkAAAANAAAAUEsBAh4DCgAJAAAAT56VXcz5eBUZAAAADQAAAAoAAAAAAAAAAQAAAKSBAAAAAHNlY3JldC50eHRQSwUGAAAAAAEAAQA4AAAAUQAAAAAA");
        var provider = CreateProvider();

        var listing = provider.InspectPreview(bytes, "protected.zip");
        var member = listing.Entries.Single();
        var preview = provider.ReadPreviewMember(bytes, "protected.zip", member.EntryIndex, 2048);

        member.IsEncrypted.Must().BeTrue();
        (preview.Bytes is null).Must().BeTrue();
        preview.Notice!.Must().Contain("password protected");
    }

    [Fact]
    public void InspectPreview_shouldRejectInvalidArchive()
    {
        var provider = CreateProvider();
        byte[] malformed = [1, 2, 3, 4];

        var result = provider.InspectPreview(malformed, "invalid.zip");

        result.Entries.Must().BeEmpty();
        result.Notice!.Must().Contain("invalid");
    }

    [Fact]
    public void InspectPreview_shouldRejectArchiveWhenEntryCountExceedsBudget()
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index <= 512; index++)
                zip.CreateEntry($"entry-{index}.txt");
        }
        var provider = CreateProvider();

        var result = provider.InspectPreview(stream.ToArray(), "large.zip");

        result.Entries.Must().BeEmpty();
        result.Notice!.Must().Contain("safe preview limits");
    }

    [Fact]
    public void InspectPreview_shouldRejectArchiveWhenExpandedSizeExceedsBudget()
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("expanded.bin").Open();
            var block = new byte[1024 * 1024];
            for (var index = 0; index < 65; index++)
                entry.Write(block);
        }
        var provider = CreateProvider();

        var result = provider.InspectPreview(stream.ToArray(), "expanded.zip");

        result.Entries.Must().BeEmpty();
        result.Notice!.Must().Contain("safe preview limits");
    }

    [Fact]
    public void InspectPreview_shouldRejectArchiveWhenDepthExceedsBudget()
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry(string.Join("/", Enumerable.Repeat("folder", 13)) + "/file.txt");
        var provider = CreateProvider();

        var result = provider.InspectPreview(stream.ToArray(), "deep.zip");

        result.Entries.Must().BeEmpty();
        result.Notice!.Must().Contain("safe preview limits");
    }

    [Fact]
    public void ReadPreviewMember_shouldDeclineMemberLargerThanPreviewBudget()
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("notes.txt").Open());
            writer.Write("member contents");
        }
        var provider = CreateProvider();

        var result = provider.ReadPreviewMember(stream.ToArray(), "large-member.zip", 0, 3);

        (result.Bytes is null).Must().BeTrue();
        result.Notice!.Must().Contain("too large");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InspectPreview_shouldReadTarMembersSafely(bool compressed)
    {
        using var tarStream = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tarStream, leaveOpen: true))
        {
            var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "folder/notes.txt")
            {
                DataStream = new MemoryStream("notes"u8.ToArray()),
            };
            writer.WriteEntry(entry);
        }

        var bytes = tarStream.ToArray();
        var path = "notes.tar";
        if (compressed)
        {
            using var output = new MemoryStream();
            using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
                gzip.Write(bytes);
            bytes = output.ToArray();
            path += ".gz";
        }
        var provider = CreateProvider();

        var listing = provider.InspectPreview(bytes, path);
        var member = listing.Entries.Single().Children.Single();
        var preview = provider.ReadPreviewMember(bytes, path, member.EntryIndex, 64);

        listing.Notice.Must().BeNull();
        member.Name.Must().Be("notes.txt");
        System.Text.Encoding.UTF8.GetString(preview.Bytes!).Must().Be("notes");
    }

    [Fact]
    public async Task EnumerateAsync_shouldListMembers_whenBrowsingNestedArchive()
    {
        var root = CreateTempDirectory();
        try
        {
            var innerZip = Path.Combine(root, "inner.zip");
            CreateZip(innerZip, ("docs/readme.txt", "nested hello"), ("docs/other.txt", "other"));
            var outerZip = Path.Combine(root, "outer.zip");
            CreateZipFromFiles(outerZip, ("sub/inner.zip", innerZip));
            var provider = CreateProvider();
            var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(outerZip, "sub/inner.zip"));

            var rootEntries = await provider.EnumerateAsync(nestedRoot);
            var docsEntries = await provider.EnumerateAsync(ArchivePath.Combine(nestedRoot, "docs/"));

            rootEntries.Count.Must().Be(1);
            rootEntries[0].Name.Must().Be("docs");
            rootEntries[0].IsDirectory.Must().BeTrue();
            docsEntries.Count.Must().Be(2);
            docsEntries.Any(e => e.Name == "readme.txt").Must().BeTrue();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task EnumerateAsync_shouldThrowArchiveBudgetExceededException_whenNestingDepthExceedsBudget()
    {
        var root = CreateTempDirectory();
        try
        {
            var innerZip = Path.Combine(root, "inner.zip");
            CreateZip(innerZip, ("a.txt", "a"));
            var outerZip = Path.Combine(root, "outer.zip");
            CreateZipFromFiles(outerZip, ("inner.zip", innerZip));
            var provider = CreateProvider();
            var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(outerZip, "inner.zip"));
            var tightBudgets = new ArchiveBudgets(MaxNestingDepth: 0);

            await Ensure.ThrowsAsync<ArchiveBudgetExceededException>(
                async () => await provider.EnumerateAsync(nestedRoot, new ArchiveOperationOptions(tightBudgets)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ExtractEntryAsync_shouldThrowArchiveBudgetExceededException_whenDecompressionExceedsBudget()
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "budget.zip");
            CreateZip(archivePath, ("big.txt", new string('A', 4096)));
            var provider = CreateProvider();
            var tightBudgets = new ArchiveBudgets(MaxDecompressedBytes: 512);

            await Ensure.ThrowsAsync<ArchiveBudgetExceededException>(
                async () => await provider.ExtractEntryAsync(
                    ArchivePath.Combine(archivePath, "big.txt"),
                    new ArchiveOperationOptions(tightBudgets)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ExtractVirtualEntriesAsync_shouldWriteOnlySelectedSafeEntries_whenArchiveContainsUnsafePaths()
    {
        var root = CreateTempDirectory();
        try
        {
            var innerZip = Path.Combine(root, "inner.zip");
            CreateZip(
                innerZip,
                ("safe/keep.txt", "safe content"),
                ("safe/skip.txt", "unselected content"),
                ("../escape.txt", "evil content"));
            var outerZip = Path.Combine(root, "outer.zip");
            CreateZipFromFiles(outerZip, ("bundle/inner.zip", innerZip));
            var destination = Path.Combine(root, "out");
            var provider = CreateProvider();
            var nestedRoot = ArchivePath.Mount(ArchivePath.Combine(outerZip, "bundle/inner.zip"));

            var result = await provider.ExtractVirtualEntriesAsync(
                [
                    ArchivePath.Combine(nestedRoot, "safe/keep.txt"),
                    ArchivePath.Combine(nestedRoot, "../escape.txt")
                ],
                destination,
                new ArchiveOperationOptions());

            result.ExtractedPaths.Count.Must().Be(1);
            result.SkippedUnsafeCount.Must().BeGreaterThanOrEqualTo(1);
            File.Exists(Path.Combine(destination, "safe", "keep.txt")).Must().BeTrue();
            File.Exists(Path.Combine(destination, "safe", "skip.txt")).Must().BeFalse();
            File.Exists(Path.Combine(root, "escape.txt")).Must().BeFalse();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task SearchAsync_shouldMatchMemberNamesAndContents_acrossNestedArchives()
    {
        var root = CreateTempDirectory();
        try
        {
            var innerZip = Path.Combine(root, "inner.zip");
            CreateZip(
                innerZip,
                ("docs/guide.txt", "line one\ncontains needle-token here\nline three"),
                ("docs/needle-file.md", "plain text"));
            var outerZip = Path.Combine(root, "outer.zip");
            CreateZipFromFiles(outerZip, ("nested/inner.zip", innerZip));
            var provider = CreateProvider();

            var result = await provider.SearchAsync(
                ArchivePath.Mount(outerZip),
                "needle",
                new ArchiveSearchOptions(SearchContents: true, SearchNestedArchives: true));

            result.Items.Count.Must().Be(2);
            result.Items.Any(i => i.Entry.Name == "needle-file.md").Must().BeTrue();
            var contentHit = result.Items.FirstOrDefault(i => i.Entry.Name == "guide.txt");
            contentHit.Must().NotBeNull();
            contentHit!.Context.LineNumber.Must().Be(2);
            contentHit.Context.ContentSnippet!.Must().Contain("needle-token");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ExtractVirtualEntriesAsync_shouldCleanUpPartialOutput_whenCancelled()
    {
        var root = CreateTempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "cancel.zip");
            CreateZip(archivePath, ("docs/a.txt", "hello"));
            var destination = Path.Combine(root, "out");
            var provider = CreateProvider();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Ensure.ThrowsAsync<OperationCanceledException>(
                async () => await provider.ExtractVirtualEntriesAsync(
                    [ArchivePath.Combine(archivePath, "docs/a.txt")],
                    destination,
                    new ArchiveOperationOptions(),
                    cts.Token));

            Directory.Exists(destination).Must().BeFalse();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static void CreateZipFromFiles(string archivePath, params (string Key, string SourceFilePath)[] files)
    {
        using var archive = ZipArchive.CreateArchive();
        foreach (var (key, sourceFilePath) in files)
            archive.AddEntry(key, sourceFilePath);

        archive.SaveTo(archivePath, CompressionType.Deflate);
    }

    private static SharpCompressArchiveProvider CreateProvider()
        => new(NullLogger<SharpCompressArchiveProvider>.Instance);

    private static void CreateZip(string archivePath, params (string Key, string Content)[] entries)
    {
        using var archive = ZipArchive.CreateArchive();
        foreach (var (key, content) in entries)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            archive.AddEntry(key, new MemoryStream(bytes), closeStream: true);
        }

        archive.SaveTo(archivePath, CompressionType.Deflate);
    }

    private static string CreateTempDirectory()
        => Directory.CreateTempSubdirectory("helix-archive-tests-").FullName;

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for CI temp files.
        }
    }
}
