using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Attoy.App.Views;

/// <summary>In-panel rendered Markdown preview used by the notes split view.</summary>
public partial class MarkdownPreviewView : UserControl
{
    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.Parse("#2563EB"));
    private MarkdownPreviewViewModel? _viewModel;

    public MarkdownPreviewView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
    }

    public ScrollViewer Scroll => PreviewScroll;

    private void AttachViewModel()
    {
        if (_viewModel is not null) _viewModel.Rendered -= Render;
        _viewModel = DataContext as MarkdownPreviewViewModel;
        if (_viewModel is null) return;
        _viewModel.Rendered += Render;
        Render();
    }

    public void Render()
    {
        PreviewPanel.Children.Clear();
        if (_viewModel is null) return;
        if (!_viewModel.HasBlocks)
        {
            PreviewPanel.Children.Add(new TextBlock
            {
                Text = Localization.TCurrent("markdown.preview_empty"),
                Opacity = 0.55,
                FontSize = 13,
            });
            return;
        }
        foreach (var block in _viewModel.Blocks)
        {
            switch (block)
            {
                case MarkdownHeading heading:
                    PreviewPanel.Children.Add(CreateInlineText(heading.Text, heading.Level switch { 1 => 22, 2 => 18, 3 => 16, _ => 14 }, bold: true));
                    break;
                case MarkdownParagraph paragraph:
                    PreviewPanel.Children.Add(CreateInlineText(paragraph.Text, 13));
                    break;
                case MarkdownImage image:
                    PreviewPanel.Children.Add(CreateImageBlock(image));
                    break;
                case MarkdownHtmlBlock html:
                    if (html.Sections is { Count: > 0 } sections)
                        foreach (var section in sections) PreviewPanel.Children.Add(CreateHtmlSection(section));
                    else
                        PreviewPanel.Children.Add(CreateInlineText(html.Text, 13, preParsed: html.Inlines));
                    break;
                case MarkdownTable table:
                    PreviewPanel.Children.Add(CreateTable(table));
                    break;
                case MarkdownCodeBlock code:
                    PreviewPanel.Children.Add(CreateCodeBlock(code));
                    break;
                case MarkdownListItem item:
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(item.Indent * 16, 0, 0, 0) };
                    var marker = new TextBlock
                    {
                        Text = item.IsTask ? item.IsChecked ? "☑ " : "☐ " : item.Ordered ? $"{item.Number}. " : "• ",
                        Margin = new Thickness(0, 0, 6, 0),
                        FontSize = 13,
                    };
                    var content = CreateInlineText(item.Text, 13);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(marker);
                    row.Children.Add(content);
                    PreviewPanel.Children.Add(row);
                    break;
                }
                case MarkdownQuote quote:
                    PreviewPanel.Children.Add(new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.Parse("#66888888")),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 2, 0, 2),
                        Child = CreateInlineText(quote.Text, 12, 0.78),
                    });
                    break;
                case MarkdownRule:
                    PreviewPanel.Children.Add(new Border
                    {
                        Height = 1,
                        Background = new SolidColorBrush(Color.Parse("#55888888")),
                        Margin = new Thickness(0, 4),
                    });
                    break;
                case MarkdownFootnotes footnotes:
                {
                    var panel = new StackPanel { Spacing = 3 };
                    foreach (var footnote in footnotes.Items)
                        panel.Children.Add(CreateInlineText($"[^{footnote.Id}] {footnote.Text}", 11, 0.8));
                    PreviewPanel.Children.Add(panel);
                    break;
                }
            }
        }
    }

    private SelectableTextBlock CreateInlineText(string text, double fontSize, double opacity = 1, bool bold = false,
        bool compactImages = false, IReadOnlyList<MarkdownInline>? preParsed = null)
    {
        var block = new SelectableTextBlock { FontSize = fontSize, TextWrapping = TextWrapping.Wrap, Opacity = opacity };
        foreach (var inline in preParsed ?? MarkdownParser.ParseInlines(text))
        {
            if (!string.IsNullOrEmpty(inline.ImageUrl))
            {
                block.Inlines!.Add(CreateInlineImage(inline.ImageUrl, inline.Text, compactImages ? 72 : 130));
                continue;
            }
            if (string.IsNullOrEmpty(inline.Text)) continue;
            var run = new Run(inline.Text)
            {
                FontWeight = inline.Bold || bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = inline.Italic ? FontStyle.Italic : FontStyle.Normal,
            };
            if (inline.Code) run.FontFamily = new FontFamily("monospace");
            if (!string.IsNullOrEmpty(inline.LinkUrl) || !string.IsNullOrEmpty(inline.FootnoteId))
            {
                run.Foreground = LinkBrush;
                run.TextDecorations = TextDecorations.Underline;
            }
            block.Inlines!.Add(run);
        }
        return block;
    }

    private Control CreateHtmlSection(MarkdownHtmlSection section)
    {
        if (section.Tag == "hr")
            return new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#55888888")), Margin = new Thickness(0, 4) };
        var fontSize = section.HeadingLevel switch { 1 => 22, 2 => 18, 3 => 16, 4 => 15, _ => 13 };
        return CreateInlineText(string.Empty, fontSize, bold: section.HeadingLevel > 0, preParsed: section.Inlines);
    }

    private Control CreateInlineImage(string url, string alt, double maxHeight)
    {
        var container = new Border
        {
            Margin = new Thickness(2, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(alt) ? Localization.TCurrent("i18n.view.markdown_image_placeholder") : Localization.FormatCurrent("i18n.view.markdown_image_label_format", alt),
                FontSize = 11,
                Opacity = 0.65,
                Foreground = LinkBrush,
            },
        };
        _ = LoadImageAsync(container, url, alt, maxHeight, inline: true);
        return container;
    }

    private async Task LoadImageAsync(Border container, string url, string alt, double maxHeight, bool inline)
    {
        var vm = _viewModel;
        if (vm is null) return;
        try
        {
            var data = await vm.LoadImageAsync(url);
            if (!ReferenceEquals(_viewModel, vm) || data is null) return;
            using var stream = new MemoryStream(data.Bytes);
            var bitmap = new Bitmap(stream);
            container.Child = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxHeight = maxHeight,
                MaxWidth = inline ? 320 : 640,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_viewModel, vm)) return;
            container.Child = new TextBlock
            {
                Text = Localization.FormatCurrent("i18n.view.markdown_image_load_failed_format", string.IsNullOrWhiteSpace(alt) ? url : alt, ex.Message),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
                TextWrapping = TextWrapping.Wrap,
            };
        }
    }

    private Control CreateImageBlock(MarkdownImage image)
    {
        var panel = new StackPanel { Spacing = 3 };
        var container = new Border
        {
            Child = new TextBlock
            {
                Text = Localization.FormatCurrent("i18n.view.markdown_image_loading_format", image.Url),
                Opacity = 0.6,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        panel.Children.Add(container);
        if (!string.IsNullOrWhiteSpace(image.Alt))
            panel.Children.Add(new SelectableTextBlock { Text = image.Alt, FontSize = 11, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        _ = LoadImageAsync(container, image.Url, image.Alt, 380, inline: false);
        return panel;
    }

    private Control CreateCodeBlock(MarkdownCodeBlock code)
    {
        var block = new SelectableTextBlock
        {
            FontFamily = new FontFamily("monospace"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
        };
        var lines = CodeSyntaxHighlighter.HighlightLines(code.Code, code.Language);
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            foreach (var token in lines[lineIndex])
            {
                var run = new Run(token.Text);
                var brush = token.Kind switch
                {
                    CodeTokenKind.Comment => new SolidColorBrush(Color.Parse("#6B7280")),
                    CodeTokenKind.String => new SolidColorBrush(Color.Parse("#B45309")),
                    CodeTokenKind.Keyword => new SolidColorBrush(Color.Parse("#7C3AED")),
                    CodeTokenKind.Number => new SolidColorBrush(Color.Parse("#0F766E")),
                    CodeTokenKind.Type => new SolidColorBrush(Color.Parse("#0369A1")),
                    CodeTokenKind.Tag => new SolidColorBrush(Color.Parse("#BE123C")),
                    CodeTokenKind.Attribute => new SolidColorBrush(Color.Parse("#1D4ED8")),
                    _ => null,
                };
                if (brush is not null) run.Foreground = brush;
                block.Inlines!.Add(run);
            }
            if (lineIndex < lines.Count - 1) block.Inlines!.Add(new LineBreak());
        }
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#14808080")),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = block,
            },
        };
    }

    private Control CreateTable(MarkdownTable table)
    {
        var columns = Math.Max(1, table.Headers.Count);
        var rows = Math.Max(1, table.Rows.Count + 1);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", columns))),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows))),
        };
        for (var column = 0; column < columns; column++)
        {
            var cell = CreateTableCell(table.Headers.ElementAtOrDefault(column) ?? string.Empty,
                table.Alignments.ElementAtOrDefault(column), isHeader: true);
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        for (var row = 0; row < table.Rows.Count; row++)
        {
            var values = table.Rows[row];
            for (var column = 0; column < columns; column++)
            {
                var cell = CreateTableCell(values.ElementAtOrDefault(column) ?? string.Empty,
                    table.Alignments.ElementAtOrDefault(column), isHeader: false);
                Grid.SetRow(cell, row + 1);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }
        return new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#55888888")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = grid,
            },
        };
    }

    private Border CreateTableCell(string text, MarkdownTableAlignment alignment, bool isHeader)
    {
        var content = CreateInlineText(text, 12, bold: isHeader, compactImages: true);
        content.TextAlignment = alignment switch
        {
            MarkdownTableAlignment.Center => TextAlignment.Center,
            MarkdownTableAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        return new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#33888888")),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(7, 4),
            MinWidth = 70,
            Background = isHeader ? new SolidColorBrush(Color.Parse("#14808080")) : null,
            Child = content,
        };
    }
}
