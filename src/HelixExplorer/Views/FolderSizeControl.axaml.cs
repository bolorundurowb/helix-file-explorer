using Avalonia.Controls;

namespace HelixExplorer.Views;

public sealed partial class FolderSizeControl : UserControl
{
    public FolderSizeControl()
    {
        InitializeComponent();
        ButtonFocusHandover.Attach(this, ResumeFolderSizeButton, CancelFolderSizeButton, CalculateFolderSizeButton);
    }
}
