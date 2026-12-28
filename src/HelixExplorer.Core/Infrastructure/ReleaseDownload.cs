using System.Security.Cryptography;
using System.Text.Json;

namespace HelixExplorer.Core.Infrastructure;

public readonly record struct ReleaseDownloadProgress(long ReceivedBytes, int Percentage, double? BytesPerSecond);

public sealed record ReleaseDownload(string Name, Uri Url, long Size, string? Digest)
{
    public static ReleaseDownload? Select(JsonElement release, HelixVersion version, string packageSuffix)
    {
        if (string.IsNullOrEmpty(packageSuffix) || !release.TryGetProperty("assets", out var assets))
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            if (name is null || !name.EndsWith($"-{version}-{packageSuffix}", StringComparison.OrdinalIgnoreCase)
                || name.IndexOfAny(['/', '\\', ':']) >= 0)
                continue;

            var expectedUrl = $"https://github.com/bolorundurowb/helix-file-explorer/releases/download/v{version}/{Uri.EscapeDataString(name)}";
            if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url)
                || url != new Uri(expectedUrl))
                continue;

            var size = asset.GetProperty("size").GetInt64();
            if (size <= 0)
                continue;

            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            return new ReleaseDownload(name, url, size, digest);
        }

        return null;
    }

    public async Task<string> SaveAsync(HttpClient client, string folder, IProgress<ReleaseDownloadProgress> progress, CancellationToken cancellationToken, TimeProvider? timeProvider = null)
    {
        var destination = Path.Combine(folder, Name);
        if (File.Exists(destination))
            throw new IOException("The update already exists in the selected folder.");
        var temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.partial");
        try
        {
            using var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var clock = timeProvider ?? TimeProvider.System;
                var lastSample = clock.GetTimestamp();
                long lastBytes = 0;
                double? speed = null;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                {
                    received += read;
                    if (received > Size)
                        throw new IOException("The update exceeds its published size.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    var percentage = (int)(received * 100d / Size);
                    var now = clock.GetTimestamp();
                    var elapsed = clock.GetElapsedTime(lastSample, now);
                    if (elapsed >= TimeSpan.FromMilliseconds(250) || received == Size)
                    {
                        if (elapsed >= TimeSpan.FromMilliseconds(250))
                            speed = (received - lastBytes) / elapsed.TotalSeconds;
                        progress.Report(new ReleaseDownloadProgress(received, percentage, speed));
                        lastBytes = received;
                        lastSample = now;
                    }
                }
                if (received != Size)
                    throw new IOException("The update is incomplete.");
            }
            if (Digest is not null && !string.Equals(Digest, $"sha256:{Convert.ToHexString(hash.GetHashAndReset())}", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The update checksum does not match.");

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
