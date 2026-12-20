using HelixExplorer.Core.FileSystem;
using System.Text;

namespace HelixExplorer.MacOS;

public sealed class MacPathIdentity : IPathIdentity
{
    private sealed record Policy(string Root, StringComparison Comparison, StringComparison PrefixComparison, bool NormalizeUnicode);
    private readonly object _gate = new();
    private volatile Policy[]? _policies;
    private Policy[] _priorPolicies = [];

    public StringComparison GetComparison(string path) => FindPolicy(path)?.Comparison ?? StringComparison.Ordinal;

    public string GetKey(string normalizedPath)
    {
        var policy = FindPolicy(normalizedPath);
        if (policy is null)
            return normalizedPath;
        var canonical = policy.Root == "/" ? normalizedPath : policy.Root + normalizedPath[policy.Root.Length..];
        var key = policy.NormalizeUnicode ? canonical.Normalize(NormalizationForm.FormD) : canonical;
        return policy.Comparison == StringComparison.OrdinalIgnoreCase
            ? key.ToUpperInvariant() : key;
    }

    public bool IsSameVolume(string source, string destination)
        => OperatingSystem.IsMacOS()
           && MacNative.LStat(ExistingAncestor(source), out var first) == 0
           && MacNative.FollowStat(ExistingAncestor(destination), out var second) == 0
           && first.Device == second.Device;

    internal void Invalidate()
    {
        lock (_gate)
        {
            _priorPolicies = _policies ?? _priorPolicies;
            _policies = null;
        }
    }

    private Policy? FindPolicy(string path)
    {
        if (!OperatingSystem.IsMacOS() || !Path.IsPathRooted(path))
            return null;
        var policies = _policies;
        if (policies is null)
        {
            lock (_gate)
            {
                if (_policies is null)
                {
                    var active = MacMounts.Read()
                        .Select(mount => new Policy(mount.Root,
                            MacNative.PathConf(mount.Root, 11) == 0 // Darwin _PC_CASE_SENSITIVE
                                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal,
                            MacNative.PathConf(Path.GetDirectoryName(mount.Root) ?? "/", 11) == 0
                                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal,
                            mount.Format is "apfs" or "hfs"))
                        .ToArray();
                    // Keep disconnected roots' last-known semantics for existing cache keys and saved paths.
                    var activeRoots = active.Select(policy => policy.Root).ToHashSet(StringComparer.Ordinal);
                    _policies = active.Concat(_priorPolicies.Where(policy => !activeRoots.Contains(policy.Root)))
                        .OrderByDescending(policy => policy.Root.Length).ToArray();
                }
                policies = _policies;
            }
        }

        foreach (var policy in policies)
        {
            if (policy.Root == "/" || path.Equals(policy.Root, policy.PrefixComparison)
                || path.StartsWith(policy.Root + "/", policy.PrefixComparison))
                return policy;
        }
        return null;
    }

    private static string ExistingAncestor(string path)
    {
        while (!MacNative.Exists(path))
        {
            var parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent) || parent == path)
                return "/";
            path = parent;
        }
        return path;
    }
}
