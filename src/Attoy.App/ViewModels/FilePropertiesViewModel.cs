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
        if (entries.Count == 0) throw new ArgumentException(Localization.TCurrent("i18n.vm.file_properties.no_entries"), nameof(entries));
        _backend = backend;
        _entries = entries;
        var single = entries.Count == 1 ? entries[0] : null;
        Title = single is null
            ? Localization.FormatCurrent("i18n.vm.file_properties.title_multi_format", entries.Count)
            : Localization.FormatCurrent("i18n.vm.file_properties.title_single_format", single.Name);
        NameText = single?.Name ?? Localization.FormatCurrent("i18n.vm.file_properties.items_count_format", entries.Count);
        PathText = single?.FullPath ?? backend.Parent(entries[0].FullPath);
        TypeText = single is null ? Localization.TCurrent("i18n.vm.file_properties.multi_type") : KindText(single.Kind);
        ModifiedText = single?.Modified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
        PermissionsText = single is not null && !string.IsNullOrWhiteSpace(single.Permissions) ? single.Permissions : "—";
        var hasDirectory = entries.Any(entry => entry.Kind == FileEntryKind.Directory);
        _sizeText = hasDirectory
            ? Localization.TCurrent("i18n.vm.file_properties.calculating")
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
        StatusMessage = Localization.TCurrent("i18n.vm.file_properties.reading_status");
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
                var summary = Localization.FormatCurrent(
                    "i18n.vm.file_properties.summary_folders_format",
                    fileCount,
                    directoryCount,
                    TransferItem.FormatBytes(totalBytes));
                if (skippedLinks > 0)
                    summary += Localization.FormatCurrent("i18n.vm.file_properties.summary_skipped_links_suffix_format", skippedLinks);
                if (readErrors > 0)
                    summary += Localization.FormatCurrent("i18n.vm.file_properties.summary_unreadable_dirs_suffix_format", readErrors);
                FolderSummary = summary;
            }
            else if (_entries.Count > 1)
            {
                FolderSummary = Localization.FormatCurrent(
                    "i18n.vm.file_properties.summary_files_format",
                    fileCount,
                    TransferItem.FormatBytes(totalBytes));
            }
            else
            {
                FolderSummary = string.Empty;
            }
            if (limitReason is not null)
            {
                ErrorMessage = Localization.FormatCurrent("i18n.vm.file_properties.limit_reason_suffix_format", limitReason);
                StatusMessage = string.Empty;
            }
            else
            {
                ErrorMessage = string.Empty;
                StatusMessage = hasDirectory
                    ? Localization.TCurrent("i18n.vm.file_properties.folder_size_done_status")
                    : Localization.TCurrent("i18n.vm.file_properties.properties_updated_status");
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.vm.file_properties.read_properties_failed_format", ex.Message);
            StatusMessage = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string KindText(FileEntryKind kind) => kind switch
    {
        FileEntryKind.Directory => Localization.TCurrent("i18n.vm.file_properties.kind_directory"),
        FileEntryKind.Link => Localization.TCurrent("i18n.vm.file_properties.kind_link"),
        FileEntryKind.File => Localization.TCurrent("i18n.vm.file_properties.kind_file"),
        _ => Localization.TCurrent("i18n.vm.file_properties.kind_other"),
    };
}
