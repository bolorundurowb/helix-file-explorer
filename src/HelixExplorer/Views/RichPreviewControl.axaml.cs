using HelixExplorer.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using HelixExplorer.Core.Preview;

namespace HelixExplorer.Views;

public sealed partial class RichPreviewControl : UserControl
{
    public static readonly StyledProperty<StructuredPreviewDocument?> DocumentProperty =
        AvaloniaProperty.Register<RichPreviewControl, StructuredPreviewDocument?>(nameof(Document));

    private bool _showStructuredMode = true;

    public RichPreviewControl()
    {
        InitializeComponent();
    }

    public StructuredPreviewDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public bool IsStructuredMode => _showStructuredMode;

    public void SetStructuredMode(bool structured)
    {
        _showStructuredMode = structured;
        RenderDocument();
    }

    public void SetSearchQuery(string query)
    {
        SearchBox.Text = query;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty)
        {
            _showStructuredMode = true;
            SearchBox.Text = string.Empty;
            RenderDocument();
        }
    }

    private void OnStructuredModeClick(object? sender, RoutedEventArgs e)
    {
        _showStructuredMode = true;
        RenderDocument();
    }

    private void OnSourceModeClick(object? sender, RoutedEventArgs e)
    {
        _showStructuredMode = false;
        RenderDocument();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (Document is not null && !IsUsingStructuredView(Document))
            RenderCodeLines(Document, SearchBox.Text ?? string.Empty);
    }

    private bool IsUsingStructuredView(StructuredPreviewDocument doc)
        => _showStructuredMode && doc.Kind is PreviewContentKind.Markdown or PreviewContentKind.Json or PreviewContentKind.Csv;

    private void RenderDocument()
    {
        var doc = Document;
        DocumentTextScroll.IsVisible = false;
        DocumentText.Text = null;
        MarkdownScroll.IsVisible = false;
        JsonTree.IsVisible = false;
        CsvScroll.IsVisible = false;
        CodeScroll.IsVisible = false;
        ModeSwitcher.IsVisible = false;
        NoticeBanner.IsVisible = false;
        SearchBar.IsVisible = false;
        SearchStatus.IsVisible = false;

        if (doc is null)
            return;

        LanguageBadge.Text = doc.LanguageLabel;
        EncodingBadge.Text = doc.EncodingName;

        if (!string.IsNullOrWhiteSpace(doc.FallbackNotice))
        {
            NoticeBanner.IsVisible = true;
            NoticeText.Text = doc.FallbackNotice;
        }

        if (doc.Kind == PreviewContentKind.DocumentText)
        {
            DocumentText.Text = doc.RawText;
            DocumentTextScroll.IsVisible = true;
            return;
        }

        if (doc.Kind == PreviewContentKind.Markdown)
        {
            ModeSwitcher.IsVisible = true;
            StructuredModeButton.Content = UiStrings.Get("Rendered");
            SourceModeButton.Content = UiStrings.Get("Source");
            UpdateModePills();
        }
        else if (doc.Kind == PreviewContentKind.Json)
        {
            ModeSwitcher.IsVisible = true;
            StructuredModeButton.Content = UiStrings.Get("Tree");
            SourceModeButton.Content = UiStrings.Get("Raw");
            UpdateModePills();
        }
        else if (doc.Kind == PreviewContentKind.Csv)
        {
            ModeSwitcher.IsVisible = true;
            StructuredModeButton.Content = UiStrings.Get("Table");
            SourceModeButton.Content = UiStrings.Get("Raw");
            UpdateModePills();
        }

        if (doc.Kind == PreviewContentKind.Markdown && _showStructuredMode && doc.MarkdownBlocks is { Count: > 0 })
        {
            RenderMarkdown(doc.MarkdownBlocks);
            MarkdownScroll.IsVisible = true;
            return;
        }

        if (doc.Kind == PreviewContentKind.Json && _showStructuredMode && doc.JsonNodes is { Count: > 0 })
        {
            JsonTree.ItemsSource = doc.JsonNodes;
            JsonTree.IsVisible = true;
            return;
        }

        if (doc.Kind == PreviewContentKind.Csv && _showStructuredMode && doc.CsvTable is not null)
        {
            RenderCsv(doc.CsvTable);
            CsvScroll.IsVisible = true;
            return;
        }

        SearchBar.IsVisible = true;
        RenderCodeLines(doc, SearchBox.Text ?? string.Empty);
        CodeScroll.IsVisible = true;
    }

    private void UpdateModePills()
    {
        StructuredModeButton.Classes.Set("active", _showStructuredMode);
        SourceModeButton.Classes.Set("active", !_showStructuredMode);
    }

    private void RenderMarkdown(IReadOnlyList<MarkdownBlock> blocks)
    {
        MarkdownHost.Children.Clear();
        var accent = ResolveBrush("HelixAccentBrush", Brushes.Teal);
        var border = ResolveBrush("HelixBorderColor", Brushes.Gray);
        var card = ResolveBrush("HelixToolbarBrush", Brushes.Transparent);
        var secondary = ResolveBrush("HelixSecondaryTextBrush", Brushes.Gray);

        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case MarkdownBlockKind.Heading1:
                    MarkdownHost.Children.Add(new SelectableTextBlock
                    {
                        Text = block.Text,
                        FontSize = 17,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 2),
                    });
                    break;
                case MarkdownBlockKind.Heading2:
                    MarkdownHost.Children.Add(new SelectableTextBlock
                    {
                        Text = block.Text,
                        FontSize = 14.5,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0),
                    });
                    break;
                case MarkdownBlockKind.Heading3:
                    MarkdownHost.Children.Add(new SelectableTextBlock
                    {
                        Text = block.Text,
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    });
                    break;
                case MarkdownBlockKind.BulletItem:
                {
                    var row = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("14,*"),
                        Margin = new Thickness(4, 0, 0, 0),
                    };
                    var dot = new TextBlock
                    {
                        Text = "•",
                        Foreground = accent,
                        FontWeight = FontWeight.Bold,
                        FontSize = 13,
                    };
                    var body = new SelectableTextBlock
                    {
                        Text = block.Text,
                        FontSize = 12,
                        LineHeight = 18,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    Grid.SetColumn(body, 1);
                    row.Children.Add(dot);
                    row.Children.Add(body);
                    MarkdownHost.Children.Add(row);
                    break;
                }
                case MarkdownBlockKind.Quote:
                    MarkdownHost.Children.Add(new Border
                    {
                        BorderBrush = accent,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 4),
                        Child = new SelectableTextBlock
                        {
                            Text = block.Text,
                            FontSize = 12,
                            FontStyle = FontStyle.Italic,
                            Foreground = secondary,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    });
                    break;
                case MarkdownBlockKind.CodeBlock:
                    MarkdownHost.Children.Add(new Border
                    {
                        Background = card,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 8),
                        Child = new SelectableTextBlock
                        {
                            Text = block.Text,
                            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                            FontSize = 11.5,
                            LineHeight = 18,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    });
                    break;
                case MarkdownBlockKind.HorizontalRule:
                    MarkdownHost.Children.Add(new Border
                    {
                        Height = 1,
                        Background = border,
                        Margin = new Thickness(0, 4),
                    });
                    break;
                default:
                    MarkdownHost.Children.Add(new SelectableTextBlock
                    {
                        Text = block.Text,
                        FontSize = 12,
                        LineHeight = 19,
                        TextWrapping = TextWrapping.Wrap,
                    });
                    break;
            }
        }
    }

    private void RenderCsv(CsvTableData table)
    {
        CsvHost.Children.Clear();
        var border = ResolveBrush("HelixBorderColor", Brushes.Gray);
        var headerBg = ResolveBrush("HelixToolbarBrush", Brushes.Transparent);
        var colCount = table.Headers.Count;

        Grid BuildRow(IReadOnlyList<string> cells, bool isHeader)
        {
            var grid = new Grid();
            for (var c = 0; c < colCount; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(120, GridUnitType.Pixel));

            for (var c = 0; c < colCount; c++)
            {
                var cellText = c < cells.Count ? cells[c] : string.Empty;
                var cell = new Border
                {
                    BorderBrush = border,
                    BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, 1),
                    Background = isHeader ? headerBg : Brushes.Transparent,
                    Padding = new Thickness(8, 5),
                    Child = new SelectableTextBlock
                    {
                        Text = cellText,
                        FontSize = 11.5,
                        FontWeight = isHeader ? FontWeight.SemiBold : FontWeight.Normal,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                };
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }

            return grid;
        }

        CsvHost.Children.Add(BuildRow(table.Headers, isHeader: true));
        foreach (var row in table.Rows)
            CsvHost.Children.Add(BuildRow(row, isHeader: false));
    }

    private void RenderCodeLines(StructuredPreviewDocument doc, string query)
    {
        CodeHost.Children.Clear();
        var isDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var secondary = ResolveBrush("HelixSecondaryTextBrush", Brushes.Gray);
        var matchBg = ResolveBrush("HelixSelectionFillBrush", Brushes.Transparent);
        var monoFont = new FontFamily("Cascadia Mono, Consolas, monospace");

        var matchingLines = string.IsNullOrWhiteSpace(query)
            ? []
            : new HashSet<int>(StructuredPreviewParser.FindMatchingLines(doc.Lines, query));

        if (!string.IsNullOrWhiteSpace(query))
        {
            SearchStatus.IsVisible = true;
            SearchStatus.Text = matchingLines.Count == 1 ? UiStrings.Get("1Line") : UiStrings.Format("Lines", matchingLines.Count);
        }
        else
        {
            SearchStatus.IsVisible = false;
        }

        foreach (var line in doc.Lines)
        {
            var isMatch = matchingLines.Contains(line.LineNumber);
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("34,*"),
                Background = isMatch ? matchBg : Brushes.Transparent,
            };

            var gutter = new TextBlock
            {
                Text = line.LineNumber.ToString(),
                FontFamily = monoFont,
                FontSize = 11,
                Foreground = secondary,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 1, 10, 1),
                VerticalAlignment = VerticalAlignment.Top,
            };

            var textBlock = new SelectableTextBlock
            {
                FontFamily = monoFont,
                FontSize = 11.5,
                LineHeight = 18,
                TextWrapping = TextWrapping.NoWrap,
            };

            if (line.Tokens.Count == 0)
            {
                textBlock.Text = " ";
            }
            else
            {
                textBlock.Inlines = new InlineCollection();
                foreach (var token in line.Tokens)
                {
                    var run = new Run(token.Text);
                    var brush = GetTokenBrush(token.Kind, isDark);
                    if (brush is not null)
                        run.Foreground = brush;
                    textBlock.Inlines.Add(run);
                }
            }

            Grid.SetColumn(textBlock, 1);
            row.Children.Add(gutter);
            row.Children.Add(textBlock);
            CodeHost.Children.Add(row);
        }
    }

    private static IBrush? GetTokenBrush(CodeTokenKind kind, bool isDark)
        => kind switch
        {
            CodeTokenKind.Keyword => isDark ? new SolidColorBrush(Color.FromRgb(0x56, 0x9C, 0xD6)) : new SolidColorBrush(Color.FromRgb(0x00, 0x5C, 0xC5)),
            CodeTokenKind.String => isDark ? new SolidColorBrush(Color.FromRgb(0xCE, 0x91, 0x78)) : new SolidColorBrush(Color.FromRgb(0xA3, 0x15, 0x15)),
            CodeTokenKind.Comment => isDark ? new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55)) : new SolidColorBrush(Color.FromRgb(0x00, 0x80, 0x00)),
            CodeTokenKind.Number => isDark ? new SolidColorBrush(Color.FromRgb(0xB5, 0xCE, 0xA8)) : new SolidColorBrush(Color.FromRgb(0x09, 0x86, 0x58)),
            CodeTokenKind.Tag => isDark ? new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0xB0)) : new SolidColorBrush(Color.FromRgb(0x80, 0x00, 0x00)),
            CodeTokenKind.Property => isDark ? new SolidColorBrush(Color.FromRgb(0x9C, 0xDC, 0xFE)) : new SolidColorBrush(Color.FromRgb(0x04, 0x51, 0xA5)),
            _ => null,
        };

    private IBrush ResolveBrush(string key, IBrush fallback)
        => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
}
