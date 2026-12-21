using Avalonia.Controls;

namespace HelixExplorer.Views;

public sealed partial class MediaPreviewControl : UserControl
{
    private bool _sideBySide;

    public MediaPreviewControl() => InitializeComponent();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var sideBySide = e.NewSize.Height < 230 && e.NewSize.Width >= 290;
        if (sideBySide == _sideBySide)
            return;

        _sideBySide = sideBySide;
        if (sideBySide)
        {
            MediaLayout.ColumnDefinitions = new ColumnDefinitions("1.2*,2*");
            MediaLayout.RowDefinitions = new RowDefinitions("*");
            Grid.SetRow(TransportControls, 0);
            Grid.SetColumn(TransportControls, 1);
        }
        else
        {
            Grid.SetColumn(TransportControls, 0);
            Grid.SetRow(TransportControls, 1);
            MediaLayout.ColumnDefinitions = new ColumnDefinitions("*");
            MediaLayout.RowDefinitions = new RowDefinitions("*,Auto");
        }
    }
}
