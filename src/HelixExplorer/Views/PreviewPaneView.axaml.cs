using Avalonia;
using Avalonia.Controls;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class PreviewPaneView : UserControl
{
    public PreviewPaneView()
    {
        InitializeComponent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as PreviewPaneViewModel)?.Detach();
    }
}
