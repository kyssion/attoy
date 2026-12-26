using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Read-only Markdown source + rendered block preview.</summary>
public sealed partial class MarkdownPreviewViewModel : ObservableObject
{
    public MarkdownPreviewViewModel(string fileName, string markdown)
    {
        FileName = fileName;
        _markdownText = markdown ?? string.Empty;
        _blocks = MarkdownParser.Parse(_markdownText);
    }

    public string FileName { get; }
    public string Title => "Markdown 预览 · " + FileName;
    public event Action? Rendered;

    [ObservableProperty] private string _markdownText;
    [ObservableProperty] private IReadOnlyList<MarkdownBlock> _blocks;

    public bool HasBlocks => Blocks.Count > 0;
    public string Summary => $"{Blocks.Count} 个块 · {MarkdownText.Length} 字符";

    public void UpdateMarkdown(string markdown)
    {
        MarkdownText = markdown ?? string.Empty;
        Blocks = MarkdownParser.Parse(MarkdownText);
        OnPropertyChanged(nameof(HasBlocks));
        OnPropertyChanged(nameof(Summary));
        Rendered?.Invoke();
    }
}
