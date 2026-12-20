using HelixExplorer.MacOS;
using OmniAssert;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacVolumeProviderTests
{
    [MacFact]
    public void GetVolumes_shouldIncludeSystemRootWithCapacity()
    {
        var provider = new MacVolumeProvider();

        var root = provider.GetVolumes().Single(volume => volume.RootPath == "/");

        root.IsReady.Must().BeTrue();
        root.TotalBytes.Must().BeGreaterThan(0);
    }
}
