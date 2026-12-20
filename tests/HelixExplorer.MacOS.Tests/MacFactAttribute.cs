using Xunit;

namespace HelixExplorer.MacOS.Tests;

public sealed class MacFactAttribute : FactAttribute
{
    public MacFactAttribute()
    {
        if (!OperatingSystem.IsMacOS())
            Skip = "Requires macOS filesystem APIs.";
    }
}
