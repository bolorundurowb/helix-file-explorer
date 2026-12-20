namespace HelixExplorer.Core.FileSystem;

/// <summary>
/// Establishes authenticated SMB/UNC connections when browsing requires credentials.
/// </summary>
public interface INetworkConnectionService
{
    /// <summary>
    /// Ensures <paramref name="uncPath"/> is reachable, prompting for credentials when required.
    /// Returns <c>true</c> when a connection was established or the path is already accessible.
    /// </summary>
    ValueTask<bool> EnsureConnectedAsync(string uncPath, CancellationToken cancellationToken = default);

    /// <summary>Returns the connected physical path, including a mount path when the input is a remote URL.</summary>
    async ValueTask<string?> ResolveConnectedPathAsync(string path, CancellationToken cancellationToken = default)
        => await EnsureConnectedAsync(path, cancellationToken).ConfigureAwait(false) ? path : null;
}
