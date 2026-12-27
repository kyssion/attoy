using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Read-only Markdown source + rendered block preview with optional document-relative image loading.</summary>
public sealed partial class MarkdownPreviewViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<ImagePreviewData>>? _imageLoader;
    private readonly Dictionary<string, ImagePreviewData> _imageCache = new(StringComparer.Ordinal);

    public MarkdownPreviewViewModel(
        string fileName,
        string markdown,
        Func<string, CancellationToken, Task<ImagePreviewData>>? imageLoader = null)
    {
        FileName = fileName;
        _imageLoader = imageLoader;
        _markdownText = markdown ?? string.Empty;
        _blocks = MarkdownParser.Parse(_markdownText);
    }

    public string FileName { get; }
    public string Title => "Markdown 预览 · " + FileName;
    public bool HasImageLoader => _imageLoader is not null;
    public event Action? Rendered;

    [ObservableProperty] private string _markdownText;
    [ObservableProperty] private IReadOnlyList<MarkdownBlock> _blocks;

    public bool HasBlocks => Blocks.Count > 0;
    public int ImageCount => Blocks.OfType<MarkdownImage>().Count();
    public int TableCount => Blocks.OfType<MarkdownTable>().Count();
    public int TaskCount => Blocks.OfType<MarkdownListItem>().Count(item => item.IsTask);
    public int FootnoteCount => Blocks.OfType<MarkdownFootnotes>().Sum(group => group.Items.Count);
    public string Summary
    {
        get
        {
            var parts = new List<string> { $"{Blocks.Count} 个块" };
            if (ImageCount > 0) parts.Add($"{ImageCount} 张图片");
            if (TableCount > 0) parts.Add($"{TableCount} 个表格");
            if (TaskCount > 0) parts.Add($"{TaskCount} 个任务");
            if (FootnoteCount > 0) parts.Add($"{FootnoteCount} 条脚注");
            parts.Add($"{MarkdownText.Length} 字符");
            return string.Join(" · ", parts);
        }
    }

    public async Task<ImagePreviewData?> LoadImageAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("图片地址为空。", nameof(url));
        if (_imageLoader is null) return null;
        if (_imageCache.TryGetValue(url, out var cached)) return cached;
        var data = await _imageLoader(url, cancellationToken);
        _imageCache[url] = data;
        return data;
    }

    public void UpdateMarkdown(string markdown)
    {
        _imageCache.Clear();
        MarkdownText = markdown ?? string.Empty;
        Blocks = MarkdownParser.Parse(MarkdownText);
        OnPropertyChanged(nameof(HasBlocks));
        OnPropertyChanged(nameof(ImageCount));
        OnPropertyChanged(nameof(TableCount));
        OnPropertyChanged(nameof(TaskCount));
        OnPropertyChanged(nameof(FootnoteCount));
        OnPropertyChanged(nameof(Summary));
        Rendered?.Invoke();
    }
}
