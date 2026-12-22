using Avalonia;
using Avalonia.Controls;

namespace HelixExplorer.Views;

public sealed partial class ArchivePreviewControl : UserControl
{
    private bool _isWide;

    public ArchivePreviewControl() => InitializeComponent();

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= 570;
        if (_isWide == isWide)
            return;

        _isWide = isWide;
        LayoutRoot.ColumnDefinitions = new ColumnDefinitions(isWide ? "0.9*,1.1*" : "*");
        LayoutRoot.RowDefinitions = new RowDefinitions(isWide ? "Auto,*" : "Auto,*,*");
        Grid.SetColumnSpan(Header, isWide ? 2 : 1);
        Grid.SetColumn(MemberPanel, isWide ? 1 : 0);
        Grid.SetRow(MemberPanel, isWide ? 1 : 2);
        MemberPanel.BorderThickness = isWide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
    }
}
