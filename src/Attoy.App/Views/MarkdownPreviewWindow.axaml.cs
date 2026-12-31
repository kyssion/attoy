using Attoy.App.Services;
using Attoy.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Attoy.App.Views;

public partial class MarkdownPreviewWindow : Window
{
    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush SearchMatchBrush = new SolidColorBrush(Color.Parse("#55FACC15"));
    private static readonly IBrush CurrentSearchMatchBrush = new SolidColorBrush(Color.Parse("#CCF97316"));
    private static readonly IBrush CodeCommentBrush = new SolidColorBrush(Color.Parse("#6B7280"));
    private static readonly IBrush CodeStringBrush = new SolidColorBrush(Color.Parse("#B45309"));
    private static readonly IBrush CodeKeywordBrush = new SolidColorBrush(Color.Parse("#7C3AED"));
    private static readonly IBrush CodeNumberBrush = new SolidColorBrush(Color.Parse("#0F766E"));
    private static readonly IBrush CodeTypeBrush = new SolidColorBrush(Color.Parse("#0369A1"));
    private static readonly IBrush CodeTagBrush = new SolidColorBrush(Color.Parse("#BE123C"));
    private static readonly IBrush CodeAttributeBrush = new SolidColorBrush(Color.Parse("#1D4ED8"));

    private MarkdownPreviewViewModel? _viewModel;
    private ScrollViewer? _sourceScroll;
    private bool _syncingScroll;
    private string _searchQuery = string.Empty;
    private bool _searchCaseSensitive;
    private int _searchCurrentIndex;
    private int _searchSerial;
    private Control? _currentMatchTarget;
    private readonly List<(int SourceLine, Control Control)> _blockAnchors = [];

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
            if (_viewModel is not null)
            {
                _viewModel.Rendered -= Render;
                _viewModel.SearchChanged -= Render;
            }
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
            var sourceRange = Math.Max(0, _sourceScroll.Extent.Height - _sourceScroll.Viewport.Height);
            var targetRange = Math.Max(0, PreviewScroll.Extent.Height - PreviewScroll.Viewport.Height);
            var anchors = new List<(double Source, double Target)>();
            foreach (var (line, control) in _blockAnchors)
            {
                var targetY = control.TranslatePoint(new Point(0, 0), PreviewPanel)?.Y ?? control.Bounds.Y;
                anchors.Add((Math.Min(sourceRange, line * 18.0), Math.Clamp(targetY, 0, targetRange)));
            }
            var y = MarkdownScrollSync.MapByAnchors(_sourceScroll.Offset.Y, anchors, sourceRange, targetRange);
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
            var sourceRange = Math.Max(0, PreviewScroll.Extent.Height - PreviewScroll.Viewport.Height);
            var targetRange = Math.Max(0, _sourceScroll.Extent.Height - _sourceScroll.Viewport.Height);
            var anchors = new List<(double Source, double Target)>();
            foreach (var (line, control) in _blockAnchors)
            {
                var targetY = control.TranslatePoint(new Point(0, 0), PreviewPanel)?.Y ?? control.Bounds.Y;
                anchors.Add((Math.Clamp(targetY, 0, sourceRange), Math.Min(targetRange, line * 18.0)));
            }
            var y = MarkdownScrollSync.MapByAnchors(PreviewScroll.Offset.Y, anchors, sourceRange, targetRange);
            _sourceScroll.Offset = new Vector(_sourceScroll.Offset.X, y);
        }
        finally { _syncingScroll = false; }
    }

    private void AttachViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.Rendered -= Render;
            _viewModel.SearchChanged -= Render;
        }
        _viewModel = DataContext as MarkdownPreviewViewModel;
        if (_viewModel is null) return;
        _viewModel.Rendered += Render;
        _viewModel.SearchChanged += Render;
        Render();
    }

    private void Render()
    {
        PreviewPanel.Children.Clear();
        _blockAnchors.Clear();
        if (_viewModel is null) return;
        _searchQuery = (_viewModel.SearchQuery ?? string.Empty).Trim();
        _searchCaseSensitive = _viewModel.SearchCaseSensitive;
        _searchCurrentIndex = _viewModel.CurrentMatchIndex;
        _searchSerial = 0;
        _currentMatchTarget = null;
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
        for (var blockIndex = 0; blockIndex < _viewModel.Blocks.Count; blockIndex++)
        {
            var block = _viewModel.Blocks[blockIndex];
            var childrenBefore = PreviewPanel.Children.Count;
            switch (block)
            {
                case MarkdownHeading heading:
                    PreviewPanel.Children.Add(CreateInlineText(
                        heading.Text, heading.Level switch { 1 => 24, 2 => 20, 3 => 17, _ => 15 }, bold: true));
                    break;
                case MarkdownParagraph paragraph:
                    PreviewPanel.Children.Add(CreateInlineText(paragraph.Text, 14));
                    break;
                case MarkdownImage image:
                    PreviewPanel.Children.Add(CreateImageBlock(image));
                    break;
                case MarkdownHtmlBlock html:
                    if (html.Sections is { Count: > 0 } sections)
                    {
                        foreach (var section in sections)
                            PreviewPanel.Children.Add(CreateHtmlSection(section));
                    }
                    else
                        PreviewPanel.Children.Add(CreateInlineText(html.Text, 14, preParsed: html.Inlines));
                    break;
                case MarkdownTable table:
                    PreviewPanel.Children.Add(CreateTable(table));
                    break;
                case MarkdownCodeBlock code:
                    PreviewPanel.Children.Add(CreateCodeBlock(code));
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
            if (PreviewPanel.Children.Count > childrenBefore &&
                blockIndex < _viewModel.BlockSourceLines.Count)
            {
                _blockAnchors.Add((_viewModel.BlockSourceLines[blockIndex], PreviewPanel.Children[childrenBefore]));
            }
        }
        if (_currentMatchTarget is { } target)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_currentMatchTarget, target) && target.IsAttachedToVisualTree())
                    target.BringIntoView();
            });
        }
    }

    private SelectableTextBlock CreateInlineText(
        string text, double fontSize, double opacity = 1, bool bold = false, bool compactImages = false,
        IReadOnlyList<MarkdownInline>? preParsed = null)
    {
        var block = new SelectableTextBlock
        {
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            Opacity = opacity,
        };
        var inlines = preParsed ?? MarkdownParser.ParseInlines(text);
        foreach (var inline in inlines)
        {
            if (!string.IsNullOrEmpty(inline.ImageUrl))
            {
                block.Inlines!.Add(CreateInlineImage(inline.ImageUrl, inline.Text, compactImages ? 80 : 140));
                continue;
            }
            if (string.IsNullOrEmpty(inline.Text)) continue;
            IBrush? foreground = null;
            var underline = false;
            if (!string.IsNullOrEmpty(inline.LinkUrl) || !string.IsNullOrEmpty(inline.FootnoteId))
            {
                foreground = LinkBrush;
                underline = true;
            }
            AppendRun(block, inline.Text, inline.Bold || bold, inline.Italic, inline.Code, foreground, underline);
        }
        return block;
    }

    private Control CreateHtmlSection(MarkdownHtmlSection section)
    {
        if (section.Tag == "hr")
            return new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.Parse("#55888888")),
                Margin = new Thickness(0, 4),
            };
        if (section.Tag == "pre")
        {
            var pre = CreateInlineText(string.Join("", section.Inlines.Select(run => run.Text)), 12, preParsed: section.Inlines);
            pre.FontFamily = new FontFamily("monospace");
            return new Border
            {
                Background = new SolidColorBrush(Color.Parse("#14808080")),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 8),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = pre,
                },
            };
        }
        if (section.Tag == "blockquote")
        {
            return new Border
            {
                BorderBrush = new SolidColorBrush(Color.Parse("#66888888")),
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(10, 2, 0, 2),
                Child = CreateInlineText(string.Empty, 13, 0.75, preParsed: section.Inlines),
            };
        }
        if (section.Tag == "li")
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(12, 0, 0, 0) };
            var marker = new TextBlock { Text = section.Ordered ? "• " : "• ", FontSize = 14, Margin = new Thickness(0, 0, 6, 0) };
            var content = CreateInlineText(string.Empty, 14, preParsed: section.Inlines);
            Grid.SetColumn(content, 1);
            row.Children.Add(marker);
            row.Children.Add(content);
            return row;
        }
        var fontSize = section.HeadingLevel switch { 1 => 24, 2 => 20, 3 => 17, 4 => 15, 5 => 14, 6 => 13, _ => 14 };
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
        _ = LoadInlineImageAsync(container, url, alt, maxHeight);
        return container;
    }

    private async Task LoadInlineImageAsync(Border container, string url, string alt, double maxHeight)
    {
        var vm = _viewModel;
        if (vm is null) return;
        try
        {
            var data = await vm.LoadImageAsync(url);
            if (!ReferenceEquals(_viewModel, vm)) return;
            if (data is null)
            {
                container.Child = CreateInlineImageError(url, alt, Localization.TCurrent("i18n.view.markdown_image_loader_missing"));
                return;
            }
            using var stream = new MemoryStream(data.Bytes);
            var bitmap = new Bitmap(stream);
            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxHeight = maxHeight,
                MaxWidth = 320,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(image, string.IsNullOrWhiteSpace(alt) ? url : alt + " — " + url);
            container.Child = image;
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_viewModel, vm)) return;
            container.Child = CreateInlineImageError(url, alt, ex.Message);
        }
    }

    private static Control CreateInlineImageError(string url, string alt, string message) => new TextBlock
    {
        Text = Localization.FormatCurrent("i18n.view.markdown_image_load_failed_format", string.IsNullOrWhiteSpace(alt) ? url : alt, message),
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
        TextWrapping = TextWrapping.Wrap,
    };

    private void AppendRun(
        TextBlock block, string text, bool bold, bool italic, bool code,
        IBrush? foreground = null, bool underline = false)
    {
        if (text.Length == 0) return;
        if (_searchQuery.Length > 0)
        {
            var position = 0;
            foreach (var index in MarkdownSearch.FindMatches(text, _searchQuery, _searchCaseSensitive))
            {
                if (index > position)
                    AddRun(block, text[position..index], bold, italic, code, foreground, underline, background: null);
                var current = _searchSerial == _searchCurrentIndex;
                AddRun(block, text.Substring(index, _searchQuery.Length), bold, italic, code, foreground, underline,
                    current ? CurrentSearchMatchBrush : SearchMatchBrush);
                if (current) _currentMatchTarget ??= block;
                _searchSerial++;
                position = index + _searchQuery.Length;
            }
            if (position < text.Length)
                AddRun(block, text[position..], bold, italic, code, foreground, underline, background: null);
            return;
        }
        AddRun(block, text, bold, italic, code, foreground, underline, background: null);
    }

    private static void AddRun(
        TextBlock block, string text, bool bold, bool italic, bool code,
        IBrush? foreground, bool underline, IBrush? background)
    {
        var run = new Run(text)
        {
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
        };
        if (code) run.FontFamily = new FontFamily("monospace");
        if (foreground is not null) run.Foreground = foreground;
        if (underline) run.TextDecorations = TextDecorations.Underline;
        if (background is not null) run.Background = background;
        block.Inlines!.Add(run);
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
                AppendRun(block, token.Text, bold: false, italic: false, code: true, foreground: CodeBrush(token.Kind));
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

    private static IBrush? CodeBrush(CodeTokenKind kind) => kind switch
    {
        CodeTokenKind.Comment => CodeCommentBrush,
        CodeTokenKind.String => CodeStringBrush,
        CodeTokenKind.Keyword => CodeKeywordBrush,
        CodeTokenKind.Number => CodeNumberBrush,
        CodeTokenKind.Type => CodeTypeBrush,
        CodeTokenKind.Tag => CodeTagBrush,
        CodeTokenKind.Attribute => CodeAttributeBrush,
        _ => null,
    };

    private Control CreateImageBlock(MarkdownImage image)
    {
        var panel = new StackPanel { Spacing = 4 };
        var status = new TextBlock
        {
            Text = Localization.FormatCurrent("i18n.view.markdown_image_loading_format", image.Url),
            Opacity = 0.6,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        var caption = new SelectableTextBlock
        {
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        };
        AppendRun(caption, MarkdownBlockText.ImageCaption(image), bold: false, italic: false, code: false);
        panel.Children.Add(status);
        panel.Children.Add(caption);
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
                ShowImageError(status, image, Localization.TCurrent("i18n.view.markdown_preview_image_loader_missing"));
                return;
            }
            using var stream = new MemoryStream(data.Bytes);
            var bitmap = new Bitmap(stream);
            panel.Children.Remove(status);
            panel.Children.Insert(0, new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxHeight = 420,
                MaxWidth = 640,
                HorizontalAlignment = HorizontalAlignment.Left,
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
        status.Text = Localization.FormatCurrent("i18n.view.markdown_image_load_failed_detail_format", label, image.Url, message);
        status.Opacity = 1;
        status.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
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

    private Border CreateTableCell(string text, MarkdownTableAlignment alignment, bool isHeader)
    {
        var content = CreateInlineText(text, 13, bold: isHeader, compactImages: true);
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

    private async void OnCopyAllClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try
        {
            await clipboard.SetTextAsync(_viewModel.BuildPlainText());
        }
        catch (Exception) { }
    }

    private void OnReplaceCurrentClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        _viewModel.StatusMessage = _viewModel.ReplaceCurrent() ? Localization.TCurrent("i18n.view.markdown_replaced_current") : Localization.TCurrent("i18n.view.markdown_no_matches_to_replace");
    }

    private void OnReplaceAllClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        var count = _viewModel.ReplaceAllMatches();
        _viewModel.StatusMessage = count > 0 ? Localization.FormatCurrent("i18n.view.markdown_replaced_count_format", count) : Localization.TCurrent("i18n.view.markdown_no_matches_to_replace");
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close(_viewModel is { HasChanges: true } ? _viewModel.MarkdownText : null);
}
