using Avalonia.Controls;
using Avalonia.Threading;

namespace HelixExplorer.Views;

public sealed partial class UpdateDialog : UserControl
{
    public UpdateDialog()
    {
        InitializeComponent();
        CancelDownloadButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                DispatcherTimer.RunOnce(FocusCurrentAction, TimeSpan.Zero, DispatcherPriority.Loaded);
        };
    }

    internal Control InitialFocus => CloseButton;

    private void FocusCurrentAction()
    {
        if (IsEffectivelyVisible)
            (CancelDownloadButton.IsVisible ? CancelDownloadButton : CloseButton).Focus();
    }
}
