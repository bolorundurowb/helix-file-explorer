using HelixExplorer.Core.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using OmniAssert;
using Xunit;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacMountedVolumeTests
{
    [MacMountedVolumeFact]
    public async Task MoveToPathAsync_shouldPreserveTheFile_whenMovingToACaseSensitiveVolume()
    {
        var mount = Environment.GetEnvironmentVariable("HELIX_TEST_CASE_SENSITIVE_VOLUME")!;
        using var source = new TemporaryDirectory(Path.GetTempPath());
        using var target = new TemporaryDirectory(mount);
        var original = Path.Combine(source.Path, "source.txt");
        var moved = Path.Combine(target.Path, "File.txt");
        var distinct = Path.Combine(target.Path, "file.txt");
        File.WriteAllText(original, "cross-volume contents");
        File.WriteAllText(distinct, "distinct file");
        var identity = new MacPathIdentity();
        var service = new MacFileOperationService(new MacTrash(new MacVolumeProvider(), NullLogger<MacTrash>.Instance),
            NullLogger<MacFileOperationService>.Instance);

        var result = await service.MoveToPathAsync(original, moved);

        identity.IsSameVolume(source.Path, target.Path).Must().BeFalse();
        identity.GetComparison(target.Path).Must().Be(StringComparison.Ordinal);
        result.Succeeded.Must().Be(1);
        File.Exists(original).Must().BeFalse();
        File.ReadAllText(moved).Must().Be("cross-volume contents");
        File.ReadAllText(distinct).Must().Be("distinct file");
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory(string parent)
            => Path = Directory.CreateDirectory(System.IO.Path.Combine(parent, $"helix-volume-test-{Guid.NewGuid():N}")).FullName;

        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class MacMountedVolumeFactAttribute : FactAttribute
    {
        public MacMountedVolumeFactAttribute()
        {
            if (!OperatingSystem.IsMacOS() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HELIX_TEST_CASE_SENSITIVE_VOLUME")))
                Skip = "Requires a temporary case-sensitive macOS volume (HELIX_TEST_CASE_SENSITIVE_VOLUME).";
        }
    }
}
