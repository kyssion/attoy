using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Attoy.App.Views;

public partial class MarkdownPreviewWindow : Window
{
    private MarkdownPreviewViewModel? _viewModel;
    private ScrollViewer? _sourceScroll;
    private bool _syncingScroll;

    public MarkdownPreviewWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        Opened += (_, _) => AttachScrollSync();
        LayoutUpdated += (_, _) =>
        {
            if (_sourceScroll is null) AttachScrollSync();
        };
        PreviewScroll.ScrollChanged += OnPreviewScrollChanged;
        Closed += (_, _) =>
        {
            if (_sourceScroll is not null) _sourceScroll.ScrollChanged -= OnSourceScrollChanged;
            PreviewScroll.ScrollChanged -= OnPreviewScrollChanged;
        };
    }

    private void AttachScrollSync()
    {
        if (_sourceScroll is not null) return;
        _sourceScroll = SourceBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_sourceScroll is not null) _sourceScroll.ScrollChanged += OnSourceScrollChanged;
    }

    private void OnSourceScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || _sourceScroll is null) return;
        _syncingScroll = true;
        try
        {
            var y = MarkdownScrollSync.MapOffset(
                _sourceScroll.Offset.Y, _sourceScroll.Extent.Height, _sourceScroll.Viewport.Height,
                PreviewScroll.Extent.Height, PreviewScroll.Viewport.Height);
            PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, y);
        }
        finally { _syncingScroll = false; }
    }

    private void OnPreviewScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || _sourceScroll is null) return;
        _syncingScroll = true;
        try
        {
            var y = MarkdownScrollSync.MapOffset(
                PreviewScroll.Offset.Y, PreviewScroll.Extent.Height, PreviewScroll.Viewport.Height,
                _sourceScroll.Extent.Height, _sourceScroll.Viewport.Height);
            _sourceScroll.Offset = new Vector(_sourceScroll.Offset.X, y);
        }
        finally { _syncingScroll = false; }
    }

    private void AttachViewModel()
    {
        if (_viewModel is not null) _viewModel.Rendered -= Render;
        _viewModel = DataContext as MarkdownPreviewViewModel;
        if (_viewModel is null) return;
        _viewModel.Rendered += Render;
        Render();
    }

    private void Render()
    {
        PreviewPanel.Children.Clear();
        if (_viewModel is null) return;
        if (!_viewModel.HasBlocks)
        {
            PreviewPanel.Children.Add(new TextBlock
            {
                Text = "（没有可预览的 Markdown 内容）",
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
                    PreviewPanel.Children.Add(new TextBlock
                    {
                        Text = heading.Text,
                        FontSize = heading.Level switch { 1 => 24, 2 => 20, 3 => 17, _ => 15 },
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    });
                    break;
                case MarkdownParagraph paragraph:
                    PreviewPanel.Children.Add(CreateInlineText(paragraph.Text, 14));
                    break;
                case MarkdownImage image:
                    PreviewPanel.Children.Add(CreateImageBlock(image));
                    break;
                case MarkdownTable table:
                    PreviewPanel.Children.Add(CreateTable(table));
                    break;
                case MarkdownCodeBlock code:
                    var codeText = new TextBlock
                    {
                        Text = code.Code,
                        FontFamily = new FontFamily("monospace"),
                        FontSize = 12,
                        TextWrapping = TextWrapping.NoWrap,
                    };
                    var codeBorder = new Border
                    {
                        Background = new SolidColorBrush(Color.Parse("#14808080")),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(10, 8),
                        Child = new ScrollViewer
                        {
                            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                            Content = codeText,
                        },
                    };
                    PreviewPanel.Children.Add(codeBorder);
                    break;
                case MarkdownListItem item:
                    var row = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                        Margin = new Thickness(item.Indent * 18, 0, 0, 0),
                    };
                    var marker = new TextBlock
                    {
                        Text = item.IsTask
                            ? item.IsChecked ? "☑ " : "☐ "
                            : item.Ordered ? $"{item.Number}. " : "• ",
                        Margin = new Thickness(0, 0, 6, 0),
                        FontSize = 14,
                        Foreground = item.IsTask && item.IsChecked
                            ? new SolidColorBrush(Color.Parse("#16A34A"))
                            : null,
                    };
                    var content = CreateInlineText(item.Text, 14);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(marker);
                    row.Children.Add(content);
                    PreviewPanel.Children.Add(row);
                    break;
                case MarkdownQuote quote:
                    PreviewPanel.Children.Add(new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.Parse("#66888888")),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 2, 0, 2),
                        Child = CreateInlineText(quote.Text, 13, 0.75),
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
                    var footnotePanel = new StackPanel { Spacing = 4 };
                    footnotePanel.Children.Add(new Border
                    {
                        Height = 1,
                        Background = new SolidColorBrush(Color.Parse("#55888888")),
                        Margin = new Thickness(0, 2, 0, 2),
                    });
                    foreach (var footnote in footnotes.Items)
                    {
                        var footnoteRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                        var idLabel = new TextBlock
                        {
                            Text = $"[^{footnote.Id}]",
                            FontSize = 12,
                            Opacity = 0.65,
                            Margin = new Thickness(0, 0, 8, 0),
                        };
                        var footnoteBody = CreateInlineText(footnote.Text, 12, 0.8);
                        Grid.SetColumn(footnoteBody, 1);
                        footnoteRow.Children.Add(idLabel);
                        footnoteRow.Children.Add(footnoteBody);
                        footnotePanel.Children.Add(footnoteRow);
                    }
                    PreviewPanel.Children.Add(footnotePanel);
                    break;
            }
        }
    }

    private static TextBlock CreateInlineText(string text, double fontSize, double opacity = 1, bool bold = false)
    {
        var block = new TextBlock
        {
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            Opacity = opacity,
        };
        foreach (var inline in MarkdownParser.ParseInlines(text))
        {
            var run = new Run(inline.Code ? inline.Text + " " : inline.Text)
            {
                FontWeight = inline.Bold || bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = inline.Italic ? FontStyle.Italic : FontStyle.Normal,
            };
            if (inline.Code) run.FontFamily = new FontFamily("monospace");
            if (!string.IsNullOrEmpty(inline.ImageUrl))
            {
                run.Foreground = new SolidColorBrush(Color.Parse("#2563EB"));
                run.TextDecorations = TextDecorations.Underline;
                var label = string.IsNullOrEmpty(inline.Text) ? "图片" : "图片：" + inline.Text;
                run.Text = label + " (" + inline.ImageUrl + ")";
            }
            else if (!string.IsNullOrEmpty(inline.LinkUrl))
            {
                run.Foreground = new SolidColorBrush(Color.Parse("#2563EB"));
                run.TextDecorations = TextDecorations.Underline;
                if (!string.Equals(inline.Text, inline.LinkUrl, StringComparison.Ordinal))
                    run.Text = inline.Text + " (" + inline.LinkUrl + ")";
            }
            else if (!string.IsNullOrEmpty(inline.FootnoteId))
            {
                run.Foreground = new SolidColorBrush(Color.Parse("#2563EB"));
                run.TextDecorations = TextDecorations.Underline;
                run.Text = "[^" + inline.FootnoteId + "]";
            }
            block.Inlines!.Add(run);
        }
        return block;
    }

    private Control CreateImageBlock(MarkdownImage image)
    {
        var panel = new StackPanel { Spacing = 4 };
        var status = new TextBlock
        {
            Text = $"正在加载图片：{image.Url}",
            Opacity = 0.6,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(status);
        _ = LoadImageIntoAsync(panel, status, image);
        return panel;
    }

    private async Task LoadImageIntoAsync(StackPanel panel, TextBlock status, MarkdownImage image)
    {
        var vm = _viewModel;
        if (vm is null) return;
        try
        {
            var data = await vm.LoadImageAsync(image.Url);
            if (!ReferenceEquals(_viewModel, vm)) return;
            if (data is null)
            {
                ShowImageError(status, image, "当前预览未配置图片加载器。");
                return;
            }
            using var stream = new MemoryStream(data.Bytes);
            var bitmap = new Bitmap(stream);
            panel.Children.Remove(status);
            panel.Children.Add(new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxHeight = 420,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            var caption = string.IsNullOrWhiteSpace(image.Alt) ? image.Url : image.Alt;
            if (!string.IsNullOrWhiteSpace(image.Title)) caption += " — " + image.Title;
            panel.Children.Add(new TextBlock
            {
                Text = caption,
                FontSize = 12,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_viewModel, vm)) return;
            ShowImageError(status, image, ex.Message);
        }
    }

    private static void ShowImageError(TextBlock status, MarkdownImage image, string message)
    {
        var label = string.IsNullOrWhiteSpace(image.Alt) ? image.Url : image.Alt;
        status.Text = $"无法加载图片：{label}（{image.Url}）：{message}";
        status.Opacity = 1;
        status.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
    }

    private static Control CreateTable(MarkdownTable table)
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
            var headerText = table.Headers.ElementAtOrDefault(column) ?? string.Empty;
            var alignment = table.Alignments.ElementAtOrDefault(column);
            var cell = CreateTableCell(headerText, alignment, isHeader: true);
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        for (var row = 0; row < table.Rows.Count; row++)
        {
            var values = table.Rows[row];
            for (var column = 0; column < columns; column++)
            {
                var text = values.ElementAtOrDefault(column) ?? string.Empty;
                var alignment = table.Alignments.ElementAtOrDefault(column);
                var cell = CreateTableCell(text, alignment, isHeader: false);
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

    private static Border CreateTableCell(string text, MarkdownTableAlignment alignment, bool isHeader)
    {
        var content = CreateInlineText(text, 13, bold: isHeader);
        content.TextAlignment = alignment switch
        {
            MarkdownTableAlignment.Center => TextAlignment.Center,
            MarkdownTableAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#33888888")),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(8, 5),
            MinWidth = 80,
            Background = isHeader ? new SolidColorBrush(Color.Parse("#14808080")) : null,
            Child = content,
        };
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
