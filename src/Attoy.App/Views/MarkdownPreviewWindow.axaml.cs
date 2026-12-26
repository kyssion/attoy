using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Attoy.App.Views;

public partial class MarkdownPreviewWindow : Window
{
    private MarkdownPreviewViewModel? _viewModel;

    public MarkdownPreviewWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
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
                        Text = item.Ordered ? $"{item.Number}. " : "• ",
                        Margin = new Thickness(0, 0, 6, 0),
                        FontSize = 14,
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
            }
        }
    }

    private static TextBlock CreateInlineText(string text, double fontSize, double opacity = 1)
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
                FontWeight = inline.Bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = inline.Italic ? FontStyle.Italic : FontStyle.Normal,
            };
            if (inline.Code) run.FontFamily = new FontFamily("monospace");
            if (!string.IsNullOrEmpty(inline.LinkUrl))
            {
                run.Foreground = new SolidColorBrush(Color.Parse("#2563EB"));
                run.TextDecorations = TextDecorations.Underline;
                if (!string.Equals(inline.Text, inline.LinkUrl, StringComparison.Ordinal))
                    run.Text = inline.Text + " (" + inline.LinkUrl + ")";
            }
            block.Inlines!.Add(run);
        }
        return block;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
