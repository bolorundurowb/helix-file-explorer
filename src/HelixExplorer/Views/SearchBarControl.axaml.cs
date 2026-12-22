using Avalonia.Controls;

namespace HelixExplorer.Views;

public sealed partial class SearchBarControl : UserControl
{
    public SearchBarControl()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 760;
            Grid.SetColumnSpan(ScopeChoices, compact ? 2 : 1);
            Grid.SetRow(ScopeActions, compact ? 1 : 0);
            Grid.SetColumn(ScopeActions, compact ? 0 : 1);
            Grid.SetColumnSpan(ScopeActions, compact ? 2 : 1);
            ScopeActions.HorizontalAlignment = compact ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right;
        };
    }
}
