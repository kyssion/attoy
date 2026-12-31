using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Read-only Markdown source + rendered block preview with optional document-relative image loading and search.</summary>
public sealed partial class MarkdownPreviewViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, Task<ImagePreviewData>>? _imageLoader;
    private readonly Dictionary<string, ImagePreviewData> _imageCache = new(StringComparer.Ordinal);
    private int _currentMatchIndex = -1;

    public MarkdownPreviewViewModel(
        string fileName,
        string markdown,
        Func<string, CancellationToken, Task<ImagePreviewData>>? imageLoader = null)
    {
        FileName = fileName;
        _imageLoader = imageLoader;
        _markdownText = markdown ?? string.Empty;
        ParseBlocks(_markdownText);
    }

    private void ParseBlocks(string markdown)
    {
        var lines = new List<int>();
        Blocks = MarkdownParser.Parse(markdown, lines);
        BlockSourceLines = lines;
    }

    [ObservableProperty] private IReadOnlyList<int> _blockSourceLines = [];

    public string FileName { get; }
    public string Title => Localization.FormatCurrent("i18n.vm.markdown_preview.title_format", FileName);
    public bool HasImageLoader => _imageLoader is not null;
    public event Action? Rendered;
    public event Action? SearchChanged;

    [ObservableProperty] private string _markdownText;
    [ObservableProperty] private IReadOnlyList<MarkdownBlock> _blocks = [];
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _searchCaseSensitive;
    [ObservableProperty] private int _searchMatchCount;
    [ObservableProperty] private string _searchStatus = string.Empty;
    [ObservableProperty] private string _replaceText = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    public bool HasChanges { get; private set; }

    public bool HasBlocks => Blocks.Count > 0;
    public int ImageCount => MarkdownBlockText.CountImages(Blocks);
    public int TableCount => Blocks.OfType<MarkdownTable>().Count();
    public int TaskCount => Blocks.OfType<MarkdownListItem>().Count(item => item.IsTask);
    public int FootnoteCount => Blocks.OfType<MarkdownFootnotes>().Sum(group => group.Items.Count);
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);
    public int CurrentMatchIndex => _currentMatchIndex;
    public string Summary
    {
        get
        {
            var parts = new List<string> { Localization.FormatCurrent("i18n.vm.markdown_preview.summary_blocks_format", Blocks.Count) };
            if (ImageCount > 0) parts.Add(Localization.FormatCurrent("i18n.vm.markdown_preview.summary_images_format", ImageCount));
            if (TableCount > 0) parts.Add(Localization.FormatCurrent("i18n.vm.markdown_preview.summary_tables_format", TableCount));
            if (TaskCount > 0) parts.Add(Localization.FormatCurrent("i18n.vm.markdown_preview.summary_tasks_format", TaskCount));
            if (FootnoteCount > 0) parts.Add(Localization.FormatCurrent("i18n.vm.markdown_preview.summary_footnotes_format", FootnoteCount));
            parts.Add(Localization.FormatCurrent("i18n.vm.markdown_preview.summary_chars_format", MarkdownText.Length));
            return string.Join(" · ", parts);
        }
    }

    public async Task<ImagePreviewData?> LoadImageAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException(Localization.TCurrent("i18n.vm.markdown_preview.empty_image_url"), nameof(url));
        if (_imageLoader is null) return null;
        if (_imageCache.TryGetValue(url, out var cached)) return cached;
        var data = await _imageLoader(url, cancellationToken);
        _imageCache[url] = data;
        return data;
    }

    public string BuildPlainText() => MarkdownBlockText.BuildPlainText(Blocks);

    public bool ReplaceCurrent()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        if (query.Length == 0 || SearchMatchCount <= 0) return false;
        var updated = MarkdownText;
        var comparison = MarkdownSearch.Comparison(SearchCaseSensitive);
        var matchIndex = 0;
        var replaced = false;
        foreach (var block in Blocks)
        {
            foreach (var segment in MarkdownBlockText.GetSearchSegments([block]))
            {
                // Replace by exact visible segment match occurrences, mapped back to raw text where possible.
                var segmentMatches = MarkdownSearch.FindMatches(segment, query, SearchCaseSensitive).ToList();
                if (segmentMatches.Count == 0) continue;
                // Only raw-identical segments are safely replaceable; otherwise fall back to first raw occurrence.
                if (updated.Contains(segment, StringComparison.Ordinal))
                {
                    foreach (var offset in segmentMatches)
                    {
                        if (matchIndex++ != CurrentMatchIndex) continue;
                        var newSegment = segment[..offset] + (ReplaceText ?? string.Empty) + segment[(offset + query.Length)..];
                        var rawIndex = updated.IndexOf(segment, StringComparison.Ordinal);
                        if (rawIndex >= 0)
                        {
                            updated = updated[..rawIndex] + newSegment + updated[(rawIndex + segment.Length)..];
                            replaced = true;
                            break;
                        }
                    }
                }
                if (replaced) break;
            }
            if (replaced) break;
        }
        if (!replaced)
        {
            var index = updated.IndexOf(query, comparison);
            if (index < 0) return false;
            updated = updated[..index] + (ReplaceText ?? string.Empty) + updated[(index + query.Length)..];
        }
        HasChanges = true;
        UpdateMarkdownInternal(updated);
        return true;
    }

    public int ReplaceAllMatches()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        if (query.Length == 0) return 0;
        var comparison = MarkdownSearch.Comparison(SearchCaseSensitive);
        var builder = new System.Text.StringBuilder();
        var index = 0;
        var count = 0;
        while (index < MarkdownText.Length)
        {
            var found = MarkdownText.IndexOf(query, index, comparison);
            if (found < 0) { builder.Append(MarkdownText, index, MarkdownText.Length - index); break; }
            builder.Append(MarkdownText, index, found - index);
            builder.Append(ReplaceText ?? string.Empty);
            index = found + query.Length;
            count++;
        }
        if (count == 0) return 0;
        HasChanges = true;
        UpdateMarkdownInternal(builder.ToString());
        return count;
    }

    private void UpdateMarkdownInternal(string markdown)
    {
        MarkdownText = markdown;
        ParseBlocks(MarkdownText);
        RecomputeSearch(resetIndex: true);
        OnPropertyChanged(nameof(HasBlocks));
        OnPropertyChanged(nameof(ImageCount));
        OnPropertyChanged(nameof(TableCount));
        OnPropertyChanged(nameof(TaskCount));
        OnPropertyChanged(nameof(FootnoteCount));
        OnPropertyChanged(nameof(Summary));
        Rendered?.Invoke();
    }

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchQuery));
        RecomputeSearch(resetIndex: true);
        SearchChanged?.Invoke();
    }

    partial void OnSearchCaseSensitiveChanged(bool value)
    {
        RecomputeSearch(resetIndex: true);
        SearchChanged?.Invoke();
    }

    [RelayCommand]
    private void NextMatch()
    {
        if (SearchMatchCount <= 0) return;
        _currentMatchIndex = (_currentMatchIndex + 1) % SearchMatchCount;
        UpdateSearchStatus();
        SearchChanged?.Invoke();
    }

    [RelayCommand]
    private void PreviousMatch()
    {
        if (SearchMatchCount <= 0) return;
        _currentMatchIndex = (_currentMatchIndex - 1 + SearchMatchCount) % SearchMatchCount;
        UpdateSearchStatus();
        SearchChanged?.Invoke();
    }

    private void RecomputeSearch(bool resetIndex)
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        SearchMatchCount = query.Length == 0 ? 0 : MarkdownSearch.CountMatches(Blocks, query, SearchCaseSensitive);
        if (SearchMatchCount == 0) _currentMatchIndex = -1;
        else if (resetIndex || _currentMatchIndex < 0 || _currentMatchIndex >= SearchMatchCount) _currentMatchIndex = 0;
        UpdateSearchStatus();
    }

    private void UpdateSearchStatus()
    {
        SearchStatus = !HasSearchQuery
            ? string.Empty
            : SearchMatchCount == 0
                ? Localization.TCurrent("i18n.vm.markdown_preview.search_no_match")
                : Localization.FormatCurrent("i18n.vm.markdown_preview.search_match_status_format", _currentMatchIndex + 1, SearchMatchCount);
    }

    public void UpdateMarkdown(string markdown)
    {
        _imageCache.Clear();
        MarkdownText = markdown ?? string.Empty;
        ParseBlocks(MarkdownText);
        RecomputeSearch(resetIndex: true);
        OnPropertyChanged(nameof(HasBlocks));
        OnPropertyChanged(nameof(ImageCount));
        OnPropertyChanged(nameof(TableCount));
        OnPropertyChanged(nameof(TaskCount));
        OnPropertyChanged(nameof(FootnoteCount));
        OnPropertyChanged(nameof(Summary));
        Rendered?.Invoke();
    }
}
