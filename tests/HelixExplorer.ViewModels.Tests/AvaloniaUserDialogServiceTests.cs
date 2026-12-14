using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using HelixExplorer.Services;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class AvaloniaUserDialogServiceTests(ITestOutputHelper output)
{
    [Fact]
    public void ChoosePasteFormatAsync_shouldCancelWithoutChoosingText_whenEscapeIsPressed()
    {
        var choice = HeadlessSession.RunOnUiThread(async () =>
        {
            var owner = new Window();
            var context = new WindowOwnerContext();
            context.SetOwner(owner);
            var service = new AvaloniaUserDialogService(context);
            owner.Show();
            try
            {
                var result = service.ChoosePasteFormatAsync(".json");
                var dialog = owner.OwnedWindows.Single();
                output.WriteLine(HeadlessScreenshot.SaveFrame(dialog, "PasteChoice"));
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                return await result;
            }
            finally
            {
                owner.Close();
            }
        });

        choice.HasValue.Must().BeFalse();
    }
}
