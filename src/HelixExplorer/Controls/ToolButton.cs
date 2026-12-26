using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using HelixExplorer.ViewModels;

namespace HelixExplorer.Controls;

public sealed class ToolButton : Button
{
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<ToolButton, string?>(nameof(Label));

    public static readonly StyledProperty<string?> GestureProperty =
        AvaloniaProperty.Register<ToolButton, string?>(nameof(Gesture));

    public static readonly StyledProperty<string?> CommandIdProperty =
        AvaloniaProperty.Register<ToolButton, string?>(nameof(CommandId));

    private MainWindowViewModel? _subscribedWindow;

    // Without this, Avalonia keys styles on ToolButton and Button.toolButton (padding, hover, disabled) never applies.
    protected override Type StyleKeyOverride => typeof(Button);

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? Gesture
    {
        get => GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    public string? CommandId
    {
        get => GetValue(CommandIdProperty);
        set => SetValue(CommandIdProperty, value);
    }

    static ToolButton()
    {
        LabelProperty.Changed.AddClassHandler<ToolButton>((button, _) => button.ApplyAccessibility());
        GestureProperty.Changed.AddClassHandler<ToolButton>((button, _) => button.ApplyAccessibility());
        CommandIdProperty.Changed.AddClassHandler<ToolButton>((button, _) => button.ApplyAccessibility());
    }

    public ToolButton()
    {
        // Shares Button.toolButton so disabled chrome stays the one toolbar style.
        if (!Classes.Contains("toolButton"))
            Classes.Add("toolButton");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        UpdateWindowSubscription();
        ApplyAccessibility();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateWindowSubscription();
        ApplyAccessibility();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UnsubscribeWindow();
    }

    private void UpdateWindowSubscription()
    {
        var window = DataContext as MainWindowViewModel
            ?? (TopLevel.GetTopLevel(this) as Window)?.DataContext as MainWindowViewModel;
        if (ReferenceEquals(window, _subscribedWindow))
            return;

        UnsubscribeWindow();
        if (window is not null)
        {
            _subscribedWindow = window;
            _subscribedWindow.PropertyChanged += OnWindowPropertyChanged;
        }
    }

    private void UnsubscribeWindow()
    {
        if (_subscribedWindow is null)
            return;

        _subscribedWindow.PropertyChanged -= OnWindowPropertyChanged;
        _subscribedWindow = null;
    }

    private void OnWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.KeyboardShortcuts))
        {
            ApplyAccessibility();
        }
    }

    private void ApplyAccessibility()
    {
        if (string.IsNullOrEmpty(Label))
            ClearValue(AutomationProperties.NameProperty);
        else
            AutomationProperties.SetName(this, Label);

        var gesture = !string.IsNullOrEmpty(Gesture)
            ? Gesture
            : CommandRegistry.ResolveGesture(CommandId, _subscribedWindow ?? DataContext as MainWindowViewModel);

        if (string.IsNullOrEmpty(gesture))
        {
            ClearValue(AutomationProperties.AcceleratorKeyProperty);
            ToolTip.SetTip(this, string.IsNullOrEmpty(Label) ? null : Label);
            return;
        }

        AutomationProperties.SetAcceleratorKey(this, gesture);
        ToolTip.SetTip(this, string.IsNullOrEmpty(Label) ? gesture : CommandRegistry.FormatTooltip(Label, gesture));
    }
}
