using HelixExplorer.Core.Archives;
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

    [Theory]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionLevel.Store)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionLevel.Fastest)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionLevel.Balanced)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionLevel.Smallest)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompressionLevel.Fastest)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompressionLevel.Balanced)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompressionLevel.Smallest)]
    [InlineData(ArchiveFormat.Tar, ArchiveCompressionLevel.Store)]
    public async Task CreateArchiveAsync_shouldRoundTripFilesAndEmptyFolders(ArchiveFormat format, ArchiveCompressionLevel level)
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var provider = CreateProvider();
            var info = provider.Formats.Single(item => item.Format == format);
            var archive = Path.Combine(root, "Package" + info.Extension);
            var restored = Path.Combine(root, "restored");

            var result = await provider.CreateArchiveAsync(new([source], archive, format, level, VerifyAfterCreation: info.CanVerify));
            await provider.ExtractArchiveToDirectoryAsync(archive, restored);

            result.FileCount.Must().Be(3);
            (result.Integrity?.Status).Must().Be(info.CanVerify ? ArchiveIntegrityStatus.Verified : (ArchiveIntegrityStatus?)null);
            (await File.ReadAllTextAsync(Path.Combine(restored, "Package", "Résumé.txt"))).Must().Be(PackageText);
            File.ReadAllBytes(Path.Combine(restored, "Package", "data", "blob.bin")).SequenceEqual(PackageBytes).Must().BeTrue();
            new FileInfo(Path.Combine(restored, "Package", "data", "empty.txt")).Length.Must().Be(0L);
            Directory.Exists(Path.Combine(restored, "Package", "empty folder")).Must().BeTrue();
            StagedFiles(root).Must().BeEmpty();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.TarGZip)]
    public async Task CreateArchiveAsync_shouldProduceSmallerArchive_whenCompressionIsStronger(ArchiveFormat format)
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "log.txt");
            await File.WriteAllLinesAsync(source, Enumerable.Range(0, 20_000).Select(line => $"{(line * 7919) % 10007} request completed in {line % 97} ms"));
            var provider = CreateProvider();

            var fastest = await provider.CreateArchiveAsync(new([source], Path.Combine(root, "fast"), format, ArchiveCompressionLevel.Fastest));
            var smallest = await provider.CreateArchiveAsync(new([source], Path.Combine(root, "small"), format, ArchiveCompressionLevel.Smallest));

            smallest.ArchiveBytes.Must().BeLessThan(fastest.ArchiveBytes);
            fastest.ArchiveBytes.Must().BeLessThan(fastest.SourceBytes);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(ArchiveFormat.SevenZip)]
    [InlineData(ArchiveFormat.Rar)]
    public async Task CreateArchiveAsync_shouldRefuse_whenFormatCannotBeCreated(ArchiveFormat format)
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var provider = CreateProvider();
            var destination = Path.Combine(root, "output");

            await Ensure.ThrowsAsync<NotSupportedException>(() => provider.CreateArchiveAsync(new([source], destination, format)));

            provider.Formats.Single(item => item.Format == format).CreationLimitation.Must().NotBeNull();
            File.Exists(destination).Must().BeFalse();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldKeepExistingDestination_whenSourceCannotBeRead()
    {
        var root = CreateTempDirectory();
        try
        {
            var readable = Path.Combine(root, "first.txt");
            await File.WriteAllTextAsync(readable, "first");
            var missing = Path.Combine(root, "missing.txt");
            var destination = Path.Combine(root, "package.zip");
            await File.WriteAllTextAsync(destination, "earlier archive");
            var provider = CreateProvider();

            await Ensure.ThrowsAsync<FileNotFoundException>(() => provider.CreateArchiveAsync(new([readable, missing], destination, ReplaceExisting: true)));

            (await File.ReadAllTextAsync(destination)).Must().Be("earlier archive");
            StagedFiles(root).Must().BeEmpty();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldKeepExistingDestination_whenCancelledPartWay()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var destination = Path.Combine(root, "package.zip");
            await File.WriteAllTextAsync(destination, "earlier archive");
            using var cancellation = new CancellationTokenSource();
            var progress = new ImmediateProgress(_ => cancellation.Cancel());
            var provider = CreateProvider();

            await Ensure.ThrowsAsync<OperationCanceledException>(() => provider.CreateArchiveAsync(
                new([source], destination, ReplaceExisting: true), progress, token: cancellation.Token));

            (await File.ReadAllTextAsync(destination)).Must().Be("earlier archive");
            StagedFiles(root).Must().BeEmpty();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldKeepExistingDestination_whenReplacementWasNotConfirmed()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var destination = Path.Combine(root, "package.zip");
            await File.WriteAllTextAsync(destination, "earlier archive");
            var provider = CreateProvider();

            await Ensure.ThrowsAsync<InvalidOperationException>(() => provider.CreateArchiveAsync(new([source], destination)));

            (await File.ReadAllTextAsync(destination)).Must().Be("earlier archive");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldReplaceDestination_whenReplacementWasConfirmed()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var destination = Path.Combine(root, "package.zip");
            await File.WriteAllTextAsync(destination, "earlier archive");
            var provider = CreateProvider();

            var result = await provider.CreateArchiveAsync(new([source], destination, VerifyAfterCreation: true, ReplaceExisting: true));

            result.ReplacedExisting.Must().BeTrue();
            (await provider.TestIntegrityAsync(destination)).Status.Must().Be(ArchiveIntegrityStatus.Verified);
            (File.GetAttributes(destination) & (FileAttributes.Hidden | FileAttributes.Temporary)).Must().Be((FileAttributes)0);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldRefuse_whenDestinationIsASource()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "package.zip");
            await File.WriteAllTextAsync(source, "source");
            var provider = CreateProvider();

            await Ensure.ThrowsAsync<InvalidOperationException>(() => provider.CreateArchiveAsync(new([source], source, ReplaceExisting: true)));

            (await File.ReadAllTextAsync(source)).Must().Be("source");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldKeepDuplicateNamesApart_whenSourcesShareAName()
    {
        var root = CreateTempDirectory();
        try
        {
            var first = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "a")).FullName, "notes.txt");
            var second = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "b")).FullName, "notes.txt");
            await File.WriteAllTextAsync(first, "first");
            await File.WriteAllTextAsync(second, "second");
            var archive = Path.Combine(root, "notes.zip");
            var provider = CreateProvider();

            await provider.CreateArchiveAsync(new([first, second], archive));
            var members = await provider.ListMembersAsync(archive);

            string.Join(",", members.Select(member => member.Path)).Must().Be("notes.txt,notes (2).txt");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CreateArchiveAsync_shouldClampDate_whenZipCannotStoreIt()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "old.txt");
            await File.WriteAllTextAsync(source, "old");
            File.SetLastWriteTime(source, new DateTime(1975, 6, 1));
            var archive = Path.Combine(root, "old.zip");
            var provider = CreateProvider();

            await provider.CreateArchiveAsync(new([source], archive));

            (await provider.ListMembersAsync(archive)).Single().ModifiedUtc.ToLocalTime().Year.Must().Be(1980);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task EnumerateAsync_shouldListMembers_whenTarIsGZipCompressed()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var archive = Path.Combine(root, "package.tar.gz");
            var provider = CreateProvider();
            await provider.CreateArchiveAsync(new([source], archive, ArchiveFormat.TarGZip));

            var entries = await provider.EnumerateAsync(ArchivePath.Combine(archive, "Package/"));
            var extracted = await provider.ExtractEntryAsync(ArchivePath.Combine(archive, "Package/Résumé.txt"));

            string.Join(",", entries.Select(entry => entry.Name).Order(StringComparer.Ordinal)).Must().Be("Résumé.txt,data,empty folder");
            (await File.ReadAllTextAsync(extracted!)).Must().Be(PackageText);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(ArchiveCompressionLevel.Store)]
    [InlineData(ArchiveCompressionLevel.Balanced)]
    public async Task TestIntegrityAsync_shouldNameTheDamagedFile_whenZipContentsWereAltered(ArchiveCompressionLevel level)
    {
        var root = CreateTempDirectory();
        try
        {
            var damaged = Path.Combine(root, "damaged.txt");
            var intact = Path.Combine(root, "intact.txt");
            await File.WriteAllTextAsync(damaged, PackageText);
            await File.WriteAllTextAsync(intact, PackageText);
            var archive = Path.Combine(root, "package.zip");
            var provider = CreateProvider();
            await provider.CreateArchiveAsync(new([damaged, intact], archive, Level: level));
            FlipByte(archive, offset: 30 + "damaged.txt".Length + 40);

            var report = await provider.TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Damaged);
            report.DamagedFiles.Must().Be(1);
            report.VerifiedFiles.Must().Be(1);
            report.Issues.Single().MemberPath.Must().Be("damaged.txt");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.TarGZip)]
    [InlineData(ArchiveFormat.Tar)]
    public async Task TestIntegrityAsync_shouldReportDamage_whenArchiveIsCutShort(ArchiveFormat format)
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var provider = CreateProvider();
            var archive = Path.Combine(root, "package" + provider.Formats.Single(item => item.Format == format).Extension);
            await provider.CreateArchiveAsync(new([source], archive, format, format == ArchiveFormat.Tar ? ArchiveCompressionLevel.Store : ArchiveCompressionLevel.Balanced));
            using (var stream = File.OpenWrite(archive))
                stream.SetLength(stream.Length / 2);

            var report = await provider.TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Damaged);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldNotClaimSuccess_whenGZipTrailerIsMissing()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var archive = Path.Combine(root, "package.tar.gz");
            var provider = CreateProvider();
            await provider.CreateArchiveAsync(new([source], archive, ArchiveFormat.TarGZip));
            using (var stream = File.OpenWrite(archive))
                stream.SetLength(stream.Length - 8);

            var report = await provider.TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Incomplete);
            report.VerifiedFiles.Must().Be(0);
            report.UncheckedFiles.Must().Be(3);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldBeIncomplete_whenTarHasNoChecksums()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var archive = Path.Combine(root, "package.tar");
            var provider = CreateProvider();
            await provider.CreateArchiveAsync(new([source], archive, ArchiveFormat.Tar, ArchiveCompressionLevel.Store));

            var report = await provider.TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Incomplete);
            report.UncheckedFiles.Must().Be(3);
            report.Issues.Single().Reason.Must().Contain("checksums");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldBeIncomplete_whenMemberIsPasswordProtected()
    {
        var root = CreateTempDirectory();
        try
        {
            var archive = Path.Combine(root, "protected.zip");
            await File.WriteAllBytesAsync(archive, Convert.FromBase64String(ProtectedZip));

            var report = await CreateProvider().TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Incomplete);
            report.UncheckedFiles.Must().Be(1);
            report.Issues.Single().Reason.Must().Contain("password protected");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldBeIncomplete_whenArchiveCannotBeOpened()
    {
        var root = CreateTempDirectory();
        try
        {
            var report = await CreateProvider().TestIntegrityAsync(Path.Combine(root, "missing.zip"));

            report.Status.Must().Be(ArchiveIntegrityStatus.Incomplete);
            report.Issues.Single().IsDamage.Must().BeFalse();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldVerifySevenZipContents()
    {
        var root = CreateTempDirectory();
        try
        {
            var archive = CreateSevenZip(root);

            var report = await CreateProvider().TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Verified);
            report.VerifiedFiles.Must().Be(2);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task TestIntegrityAsync_shouldReportDamage_whenSevenZipContentsWereAltered()
    {
        var root = CreateTempDirectory();
        try
        {
            var archive = CreateSevenZip(root);
            FlipByte(archive, offset: 2000);

            var report = await CreateProvider().TestIntegrityAsync(archive);

            report.Status.Must().Be(ArchiveIntegrityStatus.Damaged);
            report.Issues[0].IsDamage.Must().BeTrue();
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }
    [Fact]
    public async Task TestIntegrityAsync_shouldStop_whenCancelled()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = CreatePackage(root);
            var archive = Path.Combine(root, "package.zip");
            var provider = CreateProvider();
            await provider.CreateArchiveAsync(new([source], archive));
            using var cancellation = new CancellationTokenSource();
            var progress = new ImmediateProgress(_ => cancellation.Cancel());

            await Ensure.ThrowsAsync<OperationCanceledException>(() => provider.TestIntegrityAsync(archive, progress, token: cancellation.Token));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("photos.zip", true, true)]
    [InlineData("photos.tar.gz", true, true)]
    [InlineData("photos.gz", true, false)]
    [InlineData("photos.tar.xz", false, false)]
    public void GetInspectionSupport_shouldExplainEachUnavailableCheck(string path, bool canTest, bool canCompare)
    {
        var support = CreateProvider().GetInspectionSupport(path);

        support.CanTestIntegrity.Must().Be(canTest);
        support.CanCompare.Must().Be(canCompare);
        (support.IntegrityLimitation is null).Must().Be(canTest);
        (support.ComparisonLimitation is null).Must().Be(canCompare);
    }

    private const string ProtectedZip = "UEsDBAoACQAAAE+elV3M+XgVGQAAAA0AAAAKAAAAc2VjcmV0LnR4dOYXJu7PAnC/Vchxn2eBvU4fdEDlb4OO9+1QSwcIzPl4FRkAAAANAAAAUEsBAh4DCgAJAAAAT56VXcz5eBUZAAAADQAAAAoAAAAAAAAAAQAAAKSBAAAAAHNlY3JldC50eHRQSwUGAAAAAAEAAQA4AAAAUQAAAAAA";

    private static readonly string PackageText = string.Join('\n', Enumerable.Range(0, 400).Select(line => $"Line {line}: quarterly figures"));

    // Random data stays large when compressed, so cutting or altering the archive always reaches a file.
    private static readonly byte[] PackageBytes = CreatePackageBytes();

    private static byte[] CreatePackageBytes()
    {
        var bytes = new byte[300_003];
        new Random(117).NextBytes(bytes);
        return bytes;
    }

    private static string CreatePackage(string root)
    {
        var package = Directory.CreateDirectory(Path.Combine(root, "Package")).FullName;
        Directory.CreateDirectory(Path.Combine(package, "empty folder"));
        var data = Directory.CreateDirectory(Path.Combine(package, "data")).FullName;
        File.WriteAllText(Path.Combine(package, "Résumé.txt"), PackageText);
        File.WriteAllBytes(Path.Combine(data, "blob.bin"), PackageBytes);
        File.WriteAllText(Path.Combine(data, "empty.txt"), string.Empty);
        return package;
    }

    private static string CreateSevenZip(string root)
    {
        var archive = Path.Combine(root, "package.7z");
        using var output = File.Create(archive);
        using var writer = new SharpCompress.Writers.SevenZip.SevenZipWriter(output, new SharpCompress.Writers.SevenZip.SevenZipWriterOptions());
        writer.Write("first.bin", new MemoryStream(PackageBytes), DateTime.UnixEpoch);
        writer.Write("second.bin", new MemoryStream(PackageBytes), DateTime.UnixEpoch);
        return archive;
    }

    private static string[] StagedFiles(string root) => Directory.GetFiles(root, "*.tmp", new EnumerationOptions { AttributesToSkip = 0 });

    private static void FlipByte(string path, int offset)
    {
        using var stream = File.Open(path, FileMode.Open);
        stream.Position = offset;
        var value = stream.ReadByte();
        stream.Position = offset;
        stream.WriteByte((byte)(value ^ 0xFF));
    }

    private sealed class ImmediateProgress(Action<ArchiveOperationProgress> report) : IProgress<ArchiveOperationProgress>
    {
        public void Report(ArchiveOperationProgress value) => report(value);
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
