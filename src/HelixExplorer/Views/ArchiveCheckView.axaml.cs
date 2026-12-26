using Avalonia.Controls;
using Avalonia.Threading;

namespace HelixExplorer.Views;

public sealed partial class ArchiveCheckView : UserControl
{
    public ArchiveCheckView()
    {
        InitializeComponent();
        KeepFocusWhenSwapped(TestButton, StopTestButton);
        KeepFocusWhenSwapped(CompareButton, StopCompareButton);
    }

    internal Control InitialFocus => TestButton.IsEffectivelyEnabled ? TestButton : CloseButton;

    // Hiding or disabling the focused button drops keyboard focus from the dialogue. It moves to the
    // button that took its place, unless the user has already moved to another control.
    private void KeepFocusWhenSwapped(Button start, Button stop)
        => stop.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty)
                return;

            DispatcherTimer.RunOnce(() =>
            {
                if (IsEffectivelyVisible && !IsKeyboardFocusWithin)
                    (stop.IsVisible ? stop : start).Focus();
            }, TimeSpan.Zero, DispatcherPriority.Loaded);
        };
}