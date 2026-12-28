using System.Globalization;
using HelixExplorer.Localization;

namespace HelixExplorer.ViewModels.Tests.Localization;

public sealed class UiStringsTests
{
    [Fact]
    public void MainSettings_shouldFallBackToEnglish_whenTheUiCultureHasNoResources()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");

            var label = UiStrings.MainSettings;

            label.Must().Be("Settings");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData(0, "Copied 0 items")]
    [InlineData(1, "Copied 1 item")]
    [InlineData(2, "Copied 2 items")]
    public void CopiedItems_shouldSelectTheMatchingEnglishForm(int count, string expected)
    {
        var message = UiStrings.CopiedItems(count);

        message.Must().Be(expected);
    }

    [Fact]
    public void ConfirmFileExtensionChange_shouldPreserveBracesInFileNames()
    {
        var message = UiStrings.ConfirmFileExtensionChange("{1}.txt", "{0}.csv");

        message.Must().Contain("‘{1}.txt’ to ‘{0}.csv’");
    }
}
