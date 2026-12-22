using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Views;

public sealed partial class PdfPreviewControl : UserControl
{
    private PdfPreviewViewModel? _model;

    public PdfPreviewControl()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachModel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachModel();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
            AttachModel();
    }

    private void AttachModel()
    {
        DetachModel();
        _model = DataContext as PdfPreviewViewModel;
        if (_model is null) return;
        _model.PropertyChanged += OnModelPropertyChanged;
        FitPage();
    }

    private void DetachModel()
    {
        if (_model is not null) _model.PropertyChanged -= OnModelPropertyChanged;
        _model = null;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PdfPreviewViewModel.Image) or nameof(PdfPreviewViewModel.Zoom))
            FitPage();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || _model is null) return;
        if (e.Key == Key.PageUp && _model.CanGoBack)
        {
            _model.PreviousPageCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.PageDown && _model.CanGoForward)
        {
            _model.NextPageCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e) => FitPage();

    private void FitPage()
    {
        if (_model?.Image is not { } image) return;
        var viewport = PageScroll.Bounds.Size;
        var scale = Math.Min(Math.Max(1, viewport.Width - 24) / image.Size.Width,
            Math.Max(1, viewport.Height - 24) / image.Size.Height);
        PageImage.Width = image.Size.Width * scale * _model.Zoom;
        PageImage.Height = image.Size.Height * scale * _model.Zoom;
    }
}
