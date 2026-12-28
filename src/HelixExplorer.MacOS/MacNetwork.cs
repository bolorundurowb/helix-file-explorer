using HelixExplorer.Core.Localization;
using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;

namespace HelixExplorer.MacOS;

internal sealed class MacNetworkLocationProvider(MacVolumeProvider volumes, MacNetworkDiscoveryAvailability availability) : INetworkLocationProvider
{
    public async ValueTask<NetworkDiscoveryResult> GetNetworkLocationsAsync(CancellationToken cancellationToken = default)
    {
        var locations = await Task.Run(() => volumes.GetVolumes()
            .Where(v => v.DriveType == DriveType.Network && v.IsReady)
            .Select(v => new NetworkLocationInfo(v.RootPath, v.DisplayName)).ToList(), cancellationToken).ConfigureAwait(false);
        var (servers, success) = await MacBonjour.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        availability.Report(success);
        foreach (var server in servers)
        {
            var url = new UriBuilder("smb", server.Host, server.Port == 445 ? -1 : server.Port).Uri.AbsoluteUri;
            locations.Add(new NetworkLocationInfo(url, server.Name, DomainStrings.Get("SMBServer")));
        }

        return success ? NetworkDiscoveryResult.From(locations) : NetworkDiscoveryResult.Failed(locations);
    }
}

internal sealed class MacNetworkConnectionService : INetworkConnectionService
{
    public async ValueTask<bool> EnsureConnectedAsync(string uncPath, CancellationToken cancellationToken = default)
        => await ResolveConnectedPathAsync(uncPath, cancellationToken).ConfigureAwait(false) is not null;

    public async ValueTask<string?> ResolveConnectedPathAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(path, UriKind.Absolute, out var url) || url.Scheme is not ("smb" or "afp"))
            return await Task.Run(() => Directory.Exists(path) ? path : null, cancellationToken).ConfigureAwait(false);
        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        if (segments.Any(s => s is "." or ".." || s.Contains('/')))
            return null;
        var priorMounts = MacMounts.Read().Select(m => m.Root).ToHashSet(StringComparer.Ordinal);
        var existing = segments.Length == 0 ? null : await Task.Run(() => ResolveMount(url, segments, null), cancellationToken).ConfigureAwait(false);
        if (existing is not null) return existing;

        // Finder owns credential prompting. Resolve the newly mounted share independently of its display name.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var shareUrl = new UriBuilder(url) { Path = segments.Length == 0 ? "" : Uri.EscapeDataString(segments[0]), Query = "", Fragment = "", UserName = "", Password = "" }.Uri;
            await MacOpen.Run("/usr/bin/open", deadline.Token, shareUrl.AbsoluteUri).ConfigureAwait(false);
            while (!deadline.IsCancellationRequested)
            {
                existing = await Task.Run(() => ResolveMount(url, segments, segments.Length == 0 ? priorMounts : null), deadline.Token).ConfigureAwait(false);
                if (existing is not null) return existing;
                await Task.Delay(500, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (IOException) { }
        return null;
    }

    private static string? ResolveMount(Uri url, string[] segments, HashSet<string>? excludedMounts)
    {
        foreach (var mount in MacMounts.Read())
        {
            if (!mount.IsNetwork || !Uri.TryCreate($"{url.Scheme}:{mount.Source}", UriKind.Absolute, out var source))
                continue;
            if (!string.Equals(source.Host.TrimEnd('.'), url.Host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
                continue;
            if (excludedMounts?.Contains(mount.Root) == true)
                continue;
            if (segments.Length > 0 && !string.Equals(Uri.UnescapeDataString(source.AbsolutePath.Trim('/')), segments[0], StringComparison.OrdinalIgnoreCase))
                continue;
            var resolved = Path.Combine([mount.Root, .. segments.Skip(1)]);
            if (Directory.Exists(resolved)) return resolved;
        }
        return null;
    }
}

internal sealed class MacNetworkDiscoveryAvailability : INetworkDiscoveryAvailability
{
    private volatile bool _unavailable;
    public bool IsUnavailable => _unavailable;
    public event EventHandler? AvailabilityChanged;

    internal void Report(bool success)
    {
        if (_unavailable == !success) return;
        _unavailable = !success;
        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Refresh() { }
}
