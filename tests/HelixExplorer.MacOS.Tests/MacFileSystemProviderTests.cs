using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Search;
using HelixExplorer.MacOS;
using Microsoft.Extensions.Logging.Abstractions;
using HelixExplorer.Core.Models;
using OmniAssert;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacFileSystemProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"helix-mac-listing-{Guid.NewGuid():N}");
    private readonly MacFileSystemProvider _provider = new(new EmptyShell(), NullLogger<MacFileSystemProvider>.Instance);

    public MacFileSystemProviderTests() => Directory.CreateDirectory(_root);

    [MacFact]
    public async Task GetDirectoryContentsAsync_shouldPreserveHiddenNamesAndBundles()
    {
        File.WriteAllText(Path.Combine(_root, ".hidden"), "");
        File.WriteAllText(Path.Combine(_root, "literal\\backslash"), "");
        var bundle = Path.Combine(_root, "Demo.app");
        Directory.CreateDirectory(bundle);
        var provider = _provider;

        var listing = await provider.GetDirectoryContentsAsync(_root);

        listing.Entries.Single(entry => entry.Name == ".hidden").IsHidden.Must().BeTrue();
        listing.Entries.Any(entry => entry.Name == "literal\\backslash").Must().BeTrue();
        listing.Entries.Single(entry => entry.Name == "Demo.app").Extension.Must().Be(".app");
        provider.IsApplicationBundle(bundle).Must().BeTrue();
    }

    [MacFact]
    public async Task StreamSearchRecursiveAsync_shouldYieldIncrementalBatchesWithoutTraversingPackagesOrLinks()
    {
        File.WriteAllText(Path.Combine(_root, "match-one.txt"), "");
        File.WriteAllText(Path.Combine(_root, "match-two.txt"), "");
        var bundle = Directory.CreateDirectory(Path.Combine(_root, "App.app")).FullName;
        File.WriteAllText(Path.Combine(bundle, "match-in-bundle.txt"), "");
        Directory.CreateSymbolicLink(Path.Combine(_root, "loop"), _root);
        var provider = _provider;
        var batches = new List<SearchBatch>();

        await foreach (var batch in provider.StreamSearchRecursiveAsync(_root, "match", new SearchOptions
                       { StreamBatchSize = 1, SearchFileContents = false }))
            batches.Add(batch);

        batches.Count(batch => !batch.IsFinal).Must().Be(2);
        batches.SelectMany(batch => batch.Items).Count().Must().Be(2);
        batches.Last().IsFinal.Must().BeTrue();
    }

    [MacFact]
    public async Task StreamSearchRecursiveAsync_shouldRequireAllExplicitContentPredicates()
    {
        File.WriteAllText(Path.Combine(_root, "both.txt"), "alpha and beta");
        File.WriteAllText(Path.Combine(_root, "partial.txt"), "alpha only");
        var matches = new List<SearchMatchItem>();

        await foreach (var batch in _provider.StreamSearchRecursiveAsync(_root, "content:alpha content:beta", SearchOptions.Default))
            matches.AddRange(batch.Items);

        matches.Select(match => match.Entry.Name).Must().BeSequenceEqual(["both.txt"]);
        matches.Single().Context.ContentSnippet.Must().NotBeNull();
    }

    [MacFact]
    public async Task StreamSearchRecursiveAsync_shouldUseContentFallbackOnlyForNonMatchingNames()
    {
        File.WriteAllText(Path.Combine(_root, "rare-needle.txt"), "ordinary contents");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "contains rare-needle");
        File.WriteAllText(Path.Combine(_root, "unrelated.txt"), "unrelated contents");
        var matches = new List<SearchMatchItem>();
        var options = new SearchOptions { SearchFileContents = true };

        await foreach (var batch in _provider.StreamSearchRecursiveAsync(_root, "rare-needle", options))
            matches.AddRange(batch.Items);

        matches.Count.Must().Be(2);
        matches.Single(match => match.Entry.Name == "rare-needle.txt").Context.ContentSnippet.Must().BeNull();
        matches.Single(match => match.Entry.Name == "notes.txt").Context.ContentSnippet.Must().NotBeNull();
    }

    [MacFact]
    public async Task StreamSearchRecursiveAsync_shouldObserveCancellation()
    {
        File.WriteAllText(Path.Combine(_root, "match.txt"), "");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var provider = _provider;

        await Ensure.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in provider.StreamSearchRecursiveAsync(_root, "match", SearchOptions.Default, cancellation.Token))
            {
            }
        });
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }
    private sealed class EmptyShell : IShellFolderEnumerator
    {
        public ValueTask<IReadOnlyList<FileSystemEntry>> EnumerateAsync(string shellPath, CancellationToken ct = default)
            => ValueTask.FromResult<IReadOnlyList<FileSystemEntry>>([]);
        public ValueTask<bool> RestoreAsync(string itemPath, string? destinationPath = null, CancellationToken ct = default)
            => ValueTask.FromResult(false);
        public ValueTask EmptyRecycleBinAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask<(long ItemCount, long TotalSize)> QueryRecycleBinAsync(CancellationToken ct = default)
            => ValueTask.FromResult((0L, 0L));
        public bool HasRecycleBinItems() => false;
        public event EventHandler? RecycleBinChanged { add { } remove { } }
        public void StartRecycleBinWatcher() { }
        public void StopRecycleBinWatcher() { }
    }
}
