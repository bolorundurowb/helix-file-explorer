using Avalonia.Input;
using HelixExplorer.Input;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PlatformGestureTests
{
    [Fact]
    public void Default_shouldUseThePlatformPrimaryModifier()
    {
        var expected = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        var gesture = KeyGesture.Parse(PlatformGestures.Default("Ctrl+C"));

        gesture.KeyModifiers.Must().Be(expected);
        gesture.Key.Must().Be(Key.C);
    }

    [Fact]
    public void Default_shouldUseTheNativeTrashGesture()
    {
        var expectedKey = OperatingSystem.IsMacOS() ? Key.Back : Key.Delete;
        var expectedModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.None;

        var gesture = KeyGesture.Parse(PlatformGestures.Default("Delete"));

        gesture.Key.Must().Be(expectedKey);
        gesture.KeyModifiers.Must().Be(expectedModifier);
    }

    [Fact]
    public void Default_shouldRetainControl_whenSwitchingTabs()
    {
        var gesture = KeyGesture.Parse(PlatformGestures.Default("Ctrl+Tab"));

        gesture.KeyModifiers.Must().Be(KeyModifiers.Control);
        gesture.Key.Must().Be(Key.Tab);
    }
}
