using HelixExplorer.MacOS;
using OmniAssert;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacPathIdentityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"helix-mac-path-{Guid.NewGuid():N}");

    public MacPathIdentityTests() => Directory.CreateDirectory(_root);

    [MacFact]
    public void GetKey_shouldMatchTheMountedVolumeCasePolicy()
    {
        var identity = new MacPathIdentity();
        var lower = Path.Combine(_root, "case-file");
        var upper = Path.Combine(_root, "CASE-FILE");
        File.WriteAllText(lower, "");

        var equal = identity.GetKey(lower) == identity.GetKey(upper);

        equal.Must().Be(File.Exists(upper));
    }

    [MacFact]
    public void IsSameVolume_shouldResolveAnExistingAncestorForAMissingTarget()
    {
        var identity = new MacPathIdentity();
        var source = Path.Combine(_root, "source");
        File.WriteAllText(source, "");

        var sameVolume = identity.IsSameVolume(source, Path.Combine(_root, "missing", "file"));

        sameVolume.Must().BeTrue();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
