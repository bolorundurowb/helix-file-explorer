using System.Collections.Concurrent;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Search;
using HelixExplorer.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace HelixExplorer.Core.Tests.Search;

public sealed class FilenameIndexTests
{
    [Fact]
    public async Task SearchAsync_shouldTrackMutationsAndRecoverFromLostEvents()
    {
        using var fixture = new Fixture();
        var first = fixture.Add("first.txt");
        await fixture.StartAsync();
        await fixture.VerifyAsync(first);

        var second = fixture.Add("second.txt");
        fixture.Source.Signal(second);
        await fixture.VerifyAsync(first, second);

        var moved = fixture.Move(first, "moved.txt");
        fixture.Source.Signal(first);
        fixture.Source.Signal(moved);
        await fixture.VerifyAsync(moved, second);

        fixture.Source.Files.TryRemove(second, out _);
        fixture.Source.Signal(second);
        await fixture.VerifyAsync(moved);

        var missed = fixture.Add("missed.txt");
        fixture.Source.Signal(null);
        await fixture.VerifyAsync(moved, missed);
    }

    [Fact]
    public async Task SearchAsync_shouldUseDirectFallbackDuringInterruptedBuildAndRespectExclusions()
    {
        using var fixture = new Fixture();
        var first = fixture.Add("first.txt");
        var privateFolder = Path.Combine(fixture.Root, "private");
        var excluded = fixture.Add(Path.Combine("private", "secret.txt"));
        await fixture.StartAsync();
        await fixture.VerifyAsync(first, excluded);

        fixture.Source.HoldNextScan();
        await fixture.Index.RebuildAsync();
        await fixture.Source.ScanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var fallback = await fixture.Index.SearchAsync(fixture.Root, "*.txt", Fixture.Options, default);
        fallback.Must().BeNull();

        await fixture.Index.ConfigureAsync(fixture.Index.Configuration with { Exclusions = [privateFolder] });
        fixture.Source.ReleaseScan();
        await fixture.VerifyAsync(first);
        await fixture.Index.ConfigureAsync(fixture.Index.Configuration with { Exclusions = [] });
        await fixture.VerifyAsync(first, excluded);
    }

    [Fact]
    public async Task SearchAsync_shouldUseDirectFallbackWhenPausedDisconnectedOrRemoved()
    {
        using var fixture = new Fixture();
        var first = fixture.Add("first.txt");
        await fixture.StartAsync();
        await fixture.VerifyAsync(first);

        fixture.Source.Connected = false;
        (await fixture.Index.SearchAsync(fixture.Root, "*.txt", Fixture.Options, default)).Must().BeNull();
        fixture.Source.Connected = true;
        await fixture.Index.ConfigureAsync(fixture.Index.Configuration with { Paused = true });
        (await fixture.Index.SearchAsync(fixture.Root, "*.txt", Fixture.Options, default)).Must().BeNull();
        fixture.Index.Status.Single().State.Must().Be(FilenameIndexState.Paused);

        await fixture.Index.ConfigureAsync(fixture.Index.Configuration with { Paused = false });
        await fixture.VerifyAsync(first);
        await fixture.Index.ConfigureAsync(fixture.Index.Configuration with { Roots = [] });
        (await fixture.Index.SearchAsync(fixture.Root, "*.txt", Fixture.Options, default)).Must().BeNull();
        fixture.Index.Status.Count.Must().Be(0);
    }

    [Fact]
    public async Task SearchAsync_shouldReuseMetadataAndPersistOptInConfiguration()
    {
        using var fixture = new Fixture();
        var first = fixture.Add("first.txt");
        await fixture.StartAsync();
        await fixture.VerifyAsync(first);
        var scans = fixture.Source.ScanCount;

        var firstQuery = await fixture.Index.SearchAsync(fixture.Root, "*.txt", Fixture.Options, default);
        var secondQuery = await fixture.Index.SearchAsync(fixture.Root, "first", Fixture.Options, default);
        var contentQuery = await fixture.Index.SearchAsync(fixture.Root, "content:secret", Fixture.Options, default);
        var saved = fixture.Settings.Load().FilenameIndex;

        firstQuery!.Items.Single().Entry.FullPath.Must().Be(first);
        secondQuery!.Items.Single().Entry.FullPath.Must().Be(first);
        contentQuery.Must().BeNull();
        fixture.Source.ScanCount.Must().Be(scans);
        saved!.Enabled.Must().BeTrue();
        saved.Roots.Single().Must().Be(fixture.Root);
    }

    private sealed class Fixture : IDisposable
    {
        public static SearchOptions Options { get; } = new() { SearchFileContents = false };
        private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("helix-index-");
        public string Root => Path.Combine(_scratch.FullName, "files");
        public FakeSource Source { get; } = new();
        public ISettingsStore Settings { get; }
        public FilenameIndex Index { get; }

        public Fixture()
        {
            Settings = new JsonSettingsStore(Path.Combine(_scratch.FullName, "settings.json"));
            Index = new FilenameIndex(Settings, NullLogger<FilenameIndex>.Instance, Source);
        }

        public string Add(string name)
        {
            var path = Path.Combine(Root, name);
            Source.Files[path] = new IndexedFile(new FileSystemEntry(path, Path.GetFileName(path), false, 1, DateTime.UnixEpoch, ".txt"), false);
            return path;
        }

        public string Move(string path, string name)
        {
            Source.Files.TryRemove(path, out _);
            return Add(name);
        }

        public Task StartAsync() => Index.ConfigureAsync(new FilenameIndexConfiguration(true, false, [Root], []));

        public async Task VerifyAsync(params string[] expected)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            SearchBatch? result;
            do
            {
                result = await Index.SearchAsync(Root, "*.txt", Options, default);
                if (result is not null && result.Items.Select(item => item.Entry.FullPath).ToHashSet().SetEquals(expected))
                    break;
                await Task.Yield();
            } while (DateTime.UtcNow < deadline);

            var direct = Source.Files.Values.Where(item => !Index.Configuration.Exclusions.Any(
                exclusion => PathUtilities.IsSameOrChildPath(exclusion, item.Entry.FullPath)))
                .Select(item => item.Entry.FullPath).ToHashSet();
            result.Must().NotBeNull();
            result!.Items.Select(item => item.Entry.FullPath).ToHashSet().SetEquals(direct).Must().BeTrue();
            result.Items.Select(item => item.Entry.FullPath).ToHashSet().SetEquals(expected).Must().BeTrue();
        }

        public void Dispose()
        {
            Index.Dispose();
            _scratch.Delete(true);
        }
    }

    private sealed class FakeSource : IFilenameIndexSource
    {
        public ConcurrentDictionary<string, IndexedFile> Files { get; } = new();
        public volatile bool Connected = true;
        private Action<string?>? _changed;
        private int _hold;
        private int _scanCount;
        public int ScanCount => Volatile.Read(ref _scanCount);
        private readonly ManualResetEventSlim _release = new(false);
        public TaskCompletionSource ScanStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void HoldNextScan() => Interlocked.Exchange(ref _hold, 1);
        public void ReleaseScan() => _release.Set();
        public bool Supports(string root) => Connected;
        public IDisposable Watch(string root, Action<string?> changed)
        {
            _changed = changed;
            return new Registration();
        }

        public void Signal(string? path) => _changed?.Invoke(path);

        public IEnumerable<IndexedFile> Enumerate(string root, string path, bool includeSelf,
            Func<string, bool> excluded, CancellationToken token)
        {
            Interlocked.Increment(ref _scanCount);
            if (Interlocked.Exchange(ref _hold, 0) == 1)
            {
                ScanStarted.TrySetResult();
                _release.Wait(token);
            }
            foreach (var file in Files.Values)
            {
                token.ThrowIfCancellationRequested();
                if (PathUtilities.IsSameOrChildPath(path, file.Entry.FullPath) && !excluded(file.Entry.FullPath))
                    yield return file;
            }
        }

        private sealed class Registration : IDisposable { public void Dispose() { } }
    }
}
