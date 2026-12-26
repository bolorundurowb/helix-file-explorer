using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using HelixExplorer.Windows.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public class WinSearchRecursiveTests : IDisposable
{
    private readonly string _root;
    private readonly WinFileSystemProvider _provider;

    public WinSearchRecursiveTests()
    {
        _root = Path.Combine(Environment.GetEnvironmentVariable("HELIX_INDEX_TEST_ROOT") ?? Path.GetTempPath(), "helix-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _provider = new WinFileSystemProvider(
            new StubShellEnumerator(),
            new NoopNetworkConnectionService(),
            NullLogger<WinFileSystemProvider>.Instance);
    }

    [Fact]
    public async Task Search_IsCaseInsensitive()
    {
        File.WriteAllText(Path.Combine(_root, "ReadMe.TXT"), "x");
        File.WriteAllText(Path.Combine(_root, "other.dat"), "x");

        var result = await _provider.SearchRecursiveAsync(_root, "readme", SearchOptions.Default);

        result.Entries.Must().Contain(e => e.Name == "ReadMe.TXT");
        result.Entries.Must().NotContain(e => e.Name == "other.dat");
    }

    [Fact]
    public async Task Search_CapsResultsAndReportsCapped()
    {
        for (var i = 0; i < 20; i++)
            File.WriteAllText(Path.Combine(_root, $"match-{i}.txt"), "x");

        var result = await _provider.SearchRecursiveAsync(_root, "match", new SearchOptions { MaxResults = 5 });

        result.Capped.Must().BeTrue();
        result.Entries.Count.Must().Be(5);
    }

    [Fact]
    public async Task Search_RespectsMaxDepth()
    {
        var deep = Path.Combine(_root, "a", "b", "c");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "target.txt"), "x");

        var shallow = await _provider.SearchRecursiveAsync(_root, "target", new SearchOptions { MaxDepth = 1 });
        shallow.Entries.Must().NotContain(e => e.Name == "target.txt");

        var deepEnough = await _provider.SearchRecursiveAsync(_root, "target", new SearchOptions { MaxDepth = 5 });
        deepEnough.Entries.Must().Contain(e => e.Name == "target.txt");
    }

    [Fact]
    public async Task Search_Cancellation_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Ensure.ThrowsAsync<OperationCanceledException>(
            async () => await _provider.SearchRecursiveAsync(_root, "x", SearchOptions.Default, cts.Token));
    }

    [Fact]
    public async Task Search_FindsTextFileByContent()
    {
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "unique-token-helix-42");
        File.WriteAllText(Path.Combine(_root, "other.txt"), "nothing here");

        var result = await _provider.SearchRecursiveAsync(_root, "unique-token-helix-42", SearchOptions.Default);

        result.Entries.Must().Contain(e => e.Name == "notes.txt");
        result.Entries.Must().NotContain(e => e.Name == "other.txt");
    }

    [Fact]
    public async Task Search_GlobQuery_DoesNotScanContent()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "*.cs appears in content");
        File.WriteAllText(Path.Combine(_root, "code.cs"), "class X {}");

        var result = await _provider.SearchRecursiveAsync(_root, "*.cs", SearchOptions.Default);

        result.Entries.Must().Contain(e => e.Name == "code.cs");
        result.Entries.Must().NotContain(e => e.Name == "a.txt");
    }

    [Fact]
    public async Task Search_SupportsNameGlobs()
    {
        File.WriteAllText(Path.Combine(_root, "alpha.pdf"), "x");
        File.WriteAllText(Path.Combine(_root, "beta.txt"), "x");

        var result = await _provider.SearchRecursiveAsync(_root, "*.pdf", SearchOptions.Default);

        result.Entries.Must().Contain(e => e.Name == "alpha.pdf");
        result.Entries.Must().NotContain(e => e.Name == "beta.txt");
    }

    [Fact]
    public async Task SearchRecursiveAsync_shouldAgreeWithNativeIndexAfterFileAndDirectoryMutations()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "original")).FullName;
        var first = Path.Combine(folder, "first.txt");
        File.WriteAllText(first, "data");
        using var index = new FilenameIndex(new JsonSettingsStore(Path.Combine(_root, "settings.json")),
            NullLogger<FilenameIndex>.Instance, new WinFilenameIndexSource());
        var options = new SearchOptions { SearchFileContents = false };
        var configuration = new FilenameIndexConfiguration(true, false, [_root], []);
        await index.ConfigureAsync(configuration);

        async Task CompareAsync()
        {
            var direct = await _provider.SearchRecursiveAsync(_root, "*.txt", options);
            var expected = direct.Entries.Select(entry => entry.FullPath).ToHashSet(PathUtilities.PathComparer);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            SearchBatch? indexed;
            do
            {
                indexed = await index.SearchAsync(_root, "*.txt", options, default);
                if (indexed is not null && indexed.Items.Select(item => item.Entry.FullPath).ToHashSet(PathUtilities.PathComparer).SetEquals(expected))
                    break;
                await Task.Delay(20);
            } while (DateTime.UtcNow < deadline);
            indexed.Must().NotBeNull();
            indexed!.Items.Select(item => item.Entry.FullPath).ToHashSet(PathUtilities.PathComparer).SetEquals(expected).Must().BeTrue();
        }

        await CompareAsync();
        var second = Path.Combine(_root, "second.txt");
        File.WriteAllText(second, "data");
        await CompareAsync();
        var moved = Path.Combine(_root, "moved");
        Directory.Move(folder, moved);
        await CompareAsync();
        File.Delete(second);
        await CompareAsync();
        options = options with { ExcludedDirectories = [moved] };
        await index.ConfigureAsync(configuration with { Exclusions = [moved] });
        await CompareAsync();
        options = options with { ExcludedDirectories = [] };
        await index.ConfigureAsync(configuration);
        await CompareAsync();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class NoopNetworkConnectionService : INetworkConnectionService
    {
        public ValueTask<bool> EnsureConnectedAsync(string uncPath, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private sealed class StubShellEnumerator : IShellFolderEnumerator
    {
        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string shellPath, CancellationToken ct = default)
            => ValueTask.FromResult<IReadOnlyList<FileSystemEntry>>(Array.Empty<FileSystemEntry>());

        public ValueTask<bool> RestoreAsync(string itemPath, string? destinationPath = null, CancellationToken ct = default) => ValueTask.FromResult(true);

        public ValueTask EmptyRecycleBinAsync(CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask<(long ItemCount, long TotalSize)> QueryRecycleBinAsync(CancellationToken ct = default)
            => ValueTask.FromResult((0L, 0L));

        public bool HasRecycleBinItems() => false;

#pragma warning disable CS0067
        public event EventHandler? RecycleBinChanged;
#pragma warning restore CS0067

        public void StartRecycleBinWatcher() { }

        public void StopRecycleBinWatcher() { }
    }
}
