using HelixExplorer.Core.Session;

namespace HelixExplorer.Core.Tests.Session;

public sealed class TabSearchMatcherTests
{
    [Fact]
    public void Matches_shouldReturnTrue_whenQueryIsBlank()
    {
        var matched = TabSearchMatcher.Matches("   ", "src", null, "Alpha", @"C:\Projects\Alpha\src", null);

        matched.Must().BeTrue();
    }

    [Theory]
    [InlineData("alpha", true)]
    [InlineData("src", true)]
    [InlineData("projects beta", false)]
    [InlineData("alpha src", true)]
    [InlineData("custom", true)]
    [InlineData("right-side", true)]
    public void Matches_shouldEvaluateTokensAcrossTitleLabelGroupAndPaths(string query, bool expected)
    {
        var matched = TabSearchMatcher.Matches(
            query,
            title: "src",
            label: "Custom Workspace",
            groupName: "Alpha",
            leftPath: @"C:\Projects\Alpha\src",
            rightPath: @"C:\Projects\Right-Side");

        matched.Must().Be(expected);
    }
}
