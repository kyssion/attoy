using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Properties panel with recursive folder size (bounded, symlink-safe).</summary>
public sealed partial class FilePropertiesViewModel : ObservableObject
{
    private readonly IFileBackend _backend;
    private readonly IReadOnlyList<FileEntry> _entries;

    public FilePropertiesViewModel(IFileBackend backend, IReadOnlyList<FileEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (entries.Count == 0) throw new ArgumentException("没有可查看属性的条目", nameof(entries));
        _backend = backend;
        _entries = entries;
        var single = entries.Count == 1 ? entries[0] : null;
        Title = single is null ? $"属性（{entries.Count} 项）" : "属性 · " + single.Name;
        NameText = single?.Name ?? $"{entries.Count} 项";
        PathText = single?.FullPath ?? backend.Parent(entries[0].FullPath);
        TypeText = single is null ? "多项" : KindText(single.Kind);
        ModifiedText = single?.Modified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
        PermissionsText = single is not null && !string.IsNullOrWhiteSpace(single.Permissions) ? single.Permissions : "—";
        var hasDirectory = entries.Any(entry => entry.Kind == FileEntryKind.Directory);
        _sizeText = hasDirectory
            ? "正在计算…"
            : TransferItem.FormatBytes(entries.Sum(entry => Math.Max(0, entry.Size)));
    }

    public string Title { get; }
    public string NameText { get; }
    public string PathText { get; }
    public string TypeText { get; }
    public string ModifiedText { get; }
    public string PermissionsText { get; }

    [ObservableProperty] private string _sizeText = string.Empty;
    [ObservableProperty] private string _folderSummary = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;

    public bool HasFolderSummary => !string.IsNullOrWhiteSpace(FolderSummary);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnFolderSummaryChanged(string value) => OnPropertyChanged(nameof(HasFolderSummary));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    [RelayCommand]
    private async Task RefreshAsync() => await LoadAsync();

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = "正在读取属性…";
        try
        {
            long totalBytes = 0;
            var fileCount = 0;
            var directoryCount = 0;
            var skippedLinks = 0;
            string? limitReason = null;
            var readErrors = 0;
            var hasDirectory = false;
            foreach (var entry in _entries)
            {
                if (entry.Kind == FileEntryKind.Directory)
                {
                    hasDirectory = true;
                    var scan = await FolderTransferScanner.ScanAsync(_backend, entry);
                    totalBytes += scan.TotalBytes;
                    fileCount += scan.FileCount;
                    directoryCount += scan.DirectoryCount + 1;
                    skippedLinks += scan.SkippedLinks;
                    readErrors += scan.Errors.Count;
                    if (scan.LimitReached) limitReason ??= scan.LimitReason;
                }
                else if (entry.Kind == FileEntryKind.File)
                {
                    totalBytes += Math.Max(0, entry.Size);
                    fileCount++;
                }
                else if (entry.Kind == FileEntryKind.Link)
                {
                    skippedLinks++;
                }
            }
            SizeText = TransferItem.FormatBytes(totalBytes);
            if (hasDirectory)
            {
                var summary = $"{fileCount} 个文件 / {directoryCount} 个目录 · 共 {TransferItem.FormatBytes(totalBytes)}";
                if (skippedLinks > 0) summary += $" · 跳过 {skippedLinks} 个符号链接";
                if (readErrors > 0) summary += $" · {readErrors} 个目录无法读取";
                FolderSummary = summary;
            }
            else if (_entries.Count > 1)
            {
                FolderSummary = $"{fileCount} 个文件 · 共 {TransferItem.FormatBytes(totalBytes)}";
            }
            else
            {
                FolderSummary = string.Empty;
            }
            if (limitReason is not null)
            {
                ErrorMessage = limitReason + "，文件夹大小仅统计已扫描部分。";
                StatusMessage = string.Empty;
            }
            else
            {
                ErrorMessage = string.Empty;
                StatusMessage = hasDirectory ? "已计算文件夹大小（不跟随符号链接）。" : "属性已更新。";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = "读取属性失败：" + ex.Message;
            StatusMessage = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string KindText(FileEntryKind kind) => kind switch
    {
        FileEntryKind.Directory => "目录",
        FileEntryKind.Link => "符号链接",
        FileEntryKind.File => "文件",
        _ => "其他",
    };
}
