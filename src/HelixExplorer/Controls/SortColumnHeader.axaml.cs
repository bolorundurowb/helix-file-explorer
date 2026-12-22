using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using HelixExplorer.Core.Models;
using HelixExplorer.Core.Sorting;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Controls;

public sealed partial class SortColumnHeader : UserControl
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<SortColumnHeader, string>(nameof(Title));

    public static readonly StyledProperty<SortColumn> ColumnProperty =
        AvaloniaProperty.Register<SortColumnHeader, SortColumn>(nameof(Column));

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public SortColumn Column
    {
        get => GetValue(ColumnProperty);
        set => SetValue(ColumnProperty, value);
    }

    public SortColumnHeader()
    {
        InitializeComponent();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        // Leave the edges to DataGrid's native column resize handling.
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || point.X < 5 || point.X > Bounds.Width - 5)
            return;

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Captured != this)
            return;

        e.Pointer.Capture(null);
        if (e.InitialPressMouseButton == MouseButton.Left && new Rect(Bounds.Size).Contains(e.GetPosition(this)))
            ToggleSort();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers == KeyModifiers.None && (e.Key is Key.Enter or Key.Space) && ToggleSort())
            e.Handled = true;
    }

    private bool ToggleSort()
    {
        if (DataContext is not PaneViewModel pane)
            return false;

        var (nextColumn, nextDescending) = SortSelection.Toggle(pane.SortColumn, pane.SortDescending, Column);
        pane.SortColumn = nextColumn;
        pane.SortDescending = nextDescending;
        return true;
    }
}
