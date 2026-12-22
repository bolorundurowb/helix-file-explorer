using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using HelixExplorer.Core.Theming;
using Xunit.Abstractions;

namespace HelixExplorer.ViewModels.Tests;

public sealed class UiControlStyleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ThemeMode.Light, 1200)]
    [InlineData(ThemeMode.Dark, 840)]
    public void Capture_shouldRenderInputAndActionStates(ThemeMode theme, int width)
    {
        var name = $"UiControls-{theme}-{width}";
        var path = HeadlessScreenshot.Capture(name, new PixelSize(width, 680), theme, _ => { }, async (window, vm) =>
        {
            vm.ToggleTabOrientationCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var tabs = window.FindControl<TextBox>("VerticalTabSearchBox")!;
            tabs.IsEffectivelyVisible.Must().BeTrue();
            var placeholder = tabs.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PART_Placeholder");
            placeholder.Opacity.Must().Be(1d);
            ((ISolidColorBrush)placeholder.Foreground!).Color.Must().Be(theme == ThemeMode.Light
                ? Color.Parse("#6B6B6B") : Color.Parse("#A0A0A0"));
            tabs.VerticalContentAlignment.Must().Be(Avalonia.Layout.VerticalAlignment.Center);
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiTabSearch-{theme}-{width}"));
            tabs.Focus(NavigationMethod.Tab).Must().BeTrue();
            tabs.Text = "Home";
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiTabSearchFocused-{theme}-{width}"));

            vm.ToggleCommandPaletteCommand.Execute(null);
            await Task.Yield();
            window.UpdateLayout();
            var query = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "QueryBox");
            query.IsEffectivelyVisible.Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiPalette-{theme}-{width}"));
            query.Text = "settings";
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiPaletteTyped-{theme}-{width}"));
            vm.ToggleCommandPaletteCommand.Execute(null);

            vm.IsBatchRenameOpen = true;
            await Task.Yield();
            window.UpdateLayout();
            var preset = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == "Preset name");
            preset.IsEffectivelyVisible.Must().BeTrue();
            var combo = window.GetVisualDescendants().OfType<ComboBox>().Single(box => box.PlaceholderText == "Choose a preset");
            var comboPlaceholder = combo.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "PlaceholderTextBlock");
            comboPlaceholder.Opacity.Must().Be(1d);
            preset.VerticalContentAlignment.Must().Be(Avalonia.Layout.VerticalAlignment.Center);
            var cancel = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Equals(button.Content, "Cancel"));
            cancel.Classes.Contains("action").Must().BeTrue();
            output.WriteLine(HeadlessScreenshot.SaveFrame(window, $"UiBatch-{theme}-{width}"));
            preset.Focus(NavigationMethod.Tab).Must().BeTrue();
            preset.Text = "Project files";
        });
        output.WriteLine(path);
    }
}
