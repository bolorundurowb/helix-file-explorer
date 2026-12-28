using HelixExplorer.Core.Infrastructure;

namespace HelixExplorer.Core.Tests;

public sealed class ReleaseNotesTests
{
    [Theory]
    [InlineData("3.1.0", "Added\n\n- New settings (#195)")]
    [InlineData("3.0.0-preview.2", "- Preview improvements")]
    [InlineData("2.0.0", null)]
    public void Select_shouldReturnOnlyTheRequestedVersion(string tag, string? expected)
    {
        const string changelog = """
            # Changelog
            ## Unreleased
            - Future change
            ## [3.1.0](https://example.test) (2026-12-28)
            ### Added

            - New settings ([#195](https://example.test/195))
            ## [3.0.0-preview.2](https://example.test) (2026-12-27)
            - Preview improvements
            """;
        HelixVersion.TryParse(tag, out var version);

        var notes = ReleaseNotes.Select(changelog, version);

        notes.Must().Be(expected);
    }
}
