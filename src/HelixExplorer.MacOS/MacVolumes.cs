using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.MacOS;

public sealed class MacVolumeProvider : IVolumeProvider
{
    public IReadOnlyList<VolumeInfo> GetVolumes()
    {
        var volumes = new List<VolumeInfo>();
        foreach (var mount in MacMounts.Read())
        {
            if (mount.Root != "/" && mount.IsHidden)
                continue;
            var label = mount.Root == "/" ? "Macintosh HD" : Path.GetFileName(Path.TrimEndingDirectorySeparator(mount.Root));
            var type = mount.IsNetwork ? DriveType.Network : DriveType.Fixed;
            volumes.Add(new VolumeInfo(mount.Root, label, label, type, true, mount.Total, mount.Free));
        }
        return volumes;
    }
}

public sealed class MacVolumeChangeWatcher(MacPathIdentity identity,
    ILogger<MacVolumeChangeWatcher> logger) : IVolumeChangeWatcher
{
    private readonly object _gate = new();
    private Timer? _timer;
    private string? _snapshot;
    public event EventHandler? VolumesChanged;
    public void Start()
    {
        lock (_gate) _timer ??= new Timer(Poll, null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }
    private void Poll(object? _)
    {
        try
        {
            lock (_gate)
            {
                if (_timer is null) return;
                var snapshot = string.Join('\n', MacMounts.Read()
                    .Select(mount => $"{mount.Root}\t{mount.Source}\t{mount.Format}")
                    .Order(StringComparer.Ordinal));
                if (snapshot == _snapshot) return;
                _snapshot = snapshot;
                identity.Invalidate();
            }
            VolumesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not refresh mounted volumes"); }
    }
    public void Dispose()
    {
        lock (_gate) { _timer?.Dispose(); _timer = null; }
    }
}
