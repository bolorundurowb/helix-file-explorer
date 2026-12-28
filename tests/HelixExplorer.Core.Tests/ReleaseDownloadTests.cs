using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests;

public sealed class ReleaseDownloadTests
{
    [Theory]
    [InlineData("windows-x64.exe", "Helix.Explorer-3.0.0-windows-x64.exe")]
    [InlineData("osx-arm64.dmg", "Helix-Explorer-3.0.0-osx-arm64.dmg")]
    public void Select_shouldReturnTheMatchingPublishedPackage(string suffix, string expectedName)
    {
        using var json = JsonDocument.Parse("""
            {"assets":[
              {"name":"Helix.Explorer-3.0.0-windows-x64.exe","size":10,"browser_download_url":"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v3.0.0/Helix.Explorer-3.0.0-windows-x64.exe"},
              {"name":"Helix-Explorer-3.0.0-osx-arm64.dmg","size":20,"browser_download_url":"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v3.0.0/Helix-Explorer-3.0.0-osx-arm64.dmg"}
            ]}
            """);
        HelixVersion.TryParse("3.0.0", out var version);

        var selected = ReleaseDownload.Select(json.RootElement, version, suffix);

        selected.Must().NotBeNull();
        selected!.Name.Must().Be(expectedName);
    }

    [Fact]
    public void Select_shouldRejectAnUntrustedAssetUrl()
    {
        using var json = JsonDocument.Parse("""
            {"assets":[{"name":"Helix-3.0.0-windows-x64.exe","size":10,"browser_download_url":"https://example.test/Helix-3.0.0-windows-x64.exe"}]}
            """);
        HelixVersion.TryParse("3.0.0", out var version);

        var selected = ReleaseDownload.Select(json.RootElement, version, "windows-x64.exe");

        selected.Must().BeNull();
    }

    [Fact]
    public async Task SaveAsync_shouldPublishTheVerifiedFile()
    {
        using var folder = new TemporaryFolder();
        var contents = new byte[] { 1, 2, 3 };
        using var client = new HttpClient(new AssetHandler(contents));
        var download = CreateDownload(contents.Length, $"sha256:{Convert.ToHexString(SHA256.HashData(contents))}");

        var path = await download.SaveAsync(client, folder.Path, new Progress<ReleaseDownloadProgress>(), CancellationToken.None);

        File.ReadAllBytes(path).SequenceEqual(contents).Must().BeTrue();
        Directory.GetFiles(folder.Path).Length.Must().Be(1);
    }

    [Theory]
    [InlineData(4, null)]
    [InlineData(3, "sha256:incorrect")]
    public async Task SaveAsync_shouldRemovePartialFiles_whenVerificationFails(long size, string? digest)
    {
        using var folder = new TemporaryFolder();
        using var client = new HttpClient(new AssetHandler([1, 2, 3]));
        var download = CreateDownload(size, digest);

        await Ensure.ThrowsAsync<IOException>(() => download.SaveAsync(client, folder.Path, new Progress<ReleaseDownloadProgress>(), CancellationToken.None));

        Directory.GetFiles(folder.Path).Length.Must().Be(0);
    }

    [Fact]
    public async Task SaveAsync_shouldPreserveAnExistingFile()
    {
        using var folder = new TemporaryFolder();
        using var client = new HttpClient(new AssetHandler([1, 2, 3]));
        var download = CreateDownload(3, null);
        var path = Path.Combine(folder.Path, download.Name);
        await File.WriteAllTextAsync(path, "existing");

        await Ensure.ThrowsAsync<IOException>(() => download.SaveAsync(client, folder.Path, new Progress<ReleaseDownloadProgress>(), CancellationToken.None));

        File.ReadAllText(path).Must().Be("existing");
    }

    [Fact]
    public async Task SaveAsync_shouldRemovePartialFiles_whenCancelled()
    {
        using var folder = new TemporaryFolder();
        using var client = new HttpClient(new AssetHandler([1, 2, 3]));
        using var cancellation = new CancellationTokenSource();
        var download = CreateDownload(3, null);

        await Ensure.ThrowsAsync<OperationCanceledException>(() =>
            download.SaveAsync(client, folder.Path, new CancellingProgress(cancellation), cancellation.Token));

        Directory.GetFiles(folder.Path).Length.Must().Be(0);
    }

    [Fact]
    public async Task SaveAsync_shouldReportReceivedBytesAndSpeed()
    {
        using var folder = new TemporaryFolder();
        var contents = new byte[163840];
        using var client = new HttpClient(new AssetHandler(contents));
        var download = CreateDownload(contents.Length, null);
        var progress = new RecordingProgress();

        await download.SaveAsync(client, folder.Path, progress, CancellationToken.None, new SampleClock());

        progress.Samples[0].Must().Be(new ReleaseDownloadProgress(81920, 50, 81920));
        progress.Samples[^1].Must().Be(new ReleaseDownloadProgress(163840, 100, 81920));
    }

    private sealed class SampleClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => _timestamp++;
    }

    private sealed class RecordingProgress : IProgress<ReleaseDownloadProgress>
    {
        public List<ReleaseDownloadProgress> Samples { get; } = [];
        public void Report(ReleaseDownloadProgress value) => Samples.Add(value);
    }

    private sealed class CancellingProgress(CancellationTokenSource cancellation) : IProgress<ReleaseDownloadProgress>
    {
        public void Report(ReleaseDownloadProgress value) => cancellation.Cancel();
    }

    private static ReleaseDownload CreateDownload(long size, string? digest) =>
        new("update.exe", new Uri("https://example.test/update.exe"), size, digest);

    private sealed class AssetHandler(byte[] contents) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) });
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("helix-update-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
