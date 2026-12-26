using System.Runtime.InteropServices;
using HelixExplorer.MacOS;
using OmniAssert;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacFileStorageInfoProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"helix-mac-storage-{Guid.NewGuid():N}");

    public MacFileStorageInfoProviderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [MacFact]
    public void GetStorageInfo_shouldReturnOneIdentityAndTheLinkCount_whenPathsAreHardLinks()
    {
        var file = Path.Combine(_root, "file");
        var link = Path.Combine(_root, "link");
        File.WriteAllText(file, "same");
        Link(file, link).Must().Be(0);
        var provider = new MacFileStorageInfoProvider();

        var fileInfo = provider.GetStorageInfo(file)!.Value;
        var linkInfo = provider.GetStorageInfo(link)!.Value;

        linkInfo.Must().Be(fileInfo);
        fileInfo.LinkCount.Must().Be(2u);
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "link")]
    private static extern int Link(string existingPath, string newPath);
}
