using Avalonia.Controls;
using Avalonia.Threading;

namespace HelixExplorer.Views;

public sealed partial class ArchiveCreationView : UserControl
{
    public ArchiveCreationView()
    {
        InitializeComponent();
        ReplacePanel.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                MoveFocusForConfirmation();
        };
    }

    internal Control InitialFocus => NameField;

    // Focus starts on the button that keeps the existing archive, so pressing Enter twice cannot replace it.
    private void MoveFocusForConfirmation()
        => DispatcherTimer.RunOnce(() =>
        {
            if (IsEffectivelyVisible)
                (ReplacePanel.IsVisible ? (Control)BackButton : NameField).Focus();
        }, TimeSpan.Zero, DispatcherPriority.Loaded);
}