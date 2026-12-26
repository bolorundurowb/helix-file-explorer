using HelixExplorer.Core.Archives;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

/// <summary>
/// A temporary folder of sample files, listed without a background thread so that headless windows can
/// show it.
/// </summary>
internal sealed class ArchiveWorkspace : IFileSystemProvider, IDisposable
{
    private static readonly DateTime Modified = new(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("helix-").FullName;

    public ArchiveWorkspace()
    {
        Write("Coastal survey/Read me.txt", "Field notes collected in December.\n");
        Write("Coastal survey/Maps/Lagoon.svg", new string('m', 4_000));
        Write("Coastal survey/Maps/Dunes.svg", new string('d', 2_600));
        Write("Coastal survey/Results/Measurements.csv", new string('7', 9_000));
        Write("Budget.csv", "Item,Cost\nTransport,120\n");
    }

    public string Root => Path.Combine(_directory, "Field work");

    public SharpCompressArchiveProvider Archives { get; } = new(NullLogger<SharpCompressArchiveProvider>.Instance);

    public string PathTo(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public void Write(string relativePath, string text)
    {
        var path = PathTo(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public async Task<string> CreateArchiveAsync(string name = "Coastal survey.zip", ArchiveFormat format = ArchiveFormat.Zip,
        ArchiveCompressionLevel level = ArchiveCompressionLevel.Store)
    {
        var path = PathTo(name);
        await Archives.CreateArchiveAsync(new ArchiveCreationRequest([PathTo("Coastal survey")], path, format, level, false, false));
        return path;
    }

    /// <summary>Changes one stored byte of the measurements, leaving the archive's structure readable.</summary>
    public static void Corrupt(string archivePath)
    {
        var bytes = File.ReadAllBytes(archivePath);
        bytes[bytes.AsSpan().IndexOf("77777777"u8)] ^= 0xFF;
        File.WriteAllBytes(archivePath, bytes);
    }

    public ValueTask<DirectoryListing> GetDirectoryContentsAsync(string path, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new DirectoryListing(path,
        [
            .. new DirectoryInfo(path).GetFileSystemInfos().Select(item => new FileSystemEntry(item.FullName, item.Name,
                item is DirectoryInfo, item is FileInfo file ? file.Length : 0, Modified, item is DirectoryInfo ? string.Empty : item.Extension)),
        ]));

    public ValueTask<SearchResult> SearchRecursiveAsync(string path, string query, SearchOptions options, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(SearchResult.Empty);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool FileExists(string path) => File.Exists(path);

    public string ResolvePath(string path) => path;

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}

internal sealed class FolderPickerDialogs(string? folder = null) : IUserDialogService
{
    public Task<string?> PickFolderAsync(string title, string? initialPath = null, CancellationToken cancellationToken = default)
        => Task.FromResult(folder);

    public Task<bool?> ChoosePasteFormatAsync(string extension) => throw new NotSupportedException();

    public Task<bool> ConfirmAsync(string title, string message, string? confirmLabel = null, string? cancelLabel = null, bool destructive = false)
        => throw new NotSupportedException();

    public Task ShowErrorAsync(string title, string message) => throw new NotSupportedException();

    public Task ShowOperationSummaryAsync(FileOperationResult result, string operationName) => throw new NotSupportedException();

    public Task<FileConflictResolution?> ResolveConflictAsync(FileConflictInfo conflict, bool canApplyToAll) => throw new NotSupportedException();

    public Task<string?> PickFolderIconAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
}