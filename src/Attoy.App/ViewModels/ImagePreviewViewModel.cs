using Attoy.App.Services;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Read-only image preview view model with strict format/pixel/size limits.</summary>
public sealed partial class ImagePreviewViewModel : ObservableObject
{
    private readonly IFileBackend _backend;
    private readonly FileEntry _entry;

    public ImagePreviewViewModel(IFileBackend backend, FileEntry entry)
    {
        _backend = backend;
        _entry = entry;
    }

    public string Title => "图片预览 · " + _entry.Name;
    public string FilePath => _entry.FullPath;

    [ObservableProperty] private Bitmap? _image;
    [ObservableProperty] private bool _hasImage;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _infoText = string.Empty;
    [ObservableProperty] private string _statusMessage = "正在加载图片…";
    [ObservableProperty] private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasInfo => !string.IsNullOrWhiteSpace(InfoText);
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnInfoTextChanged(string value) => OnPropertyChanged(nameof(HasInfo));

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        ErrorMessage = string.Empty;
        StatusMessage = "正在加载图片…";
        try
        {
            var data = await ImagePreviewService.LoadAsync(_backend, _entry);
            using var stream = new MemoryStream(data.Bytes, writable: false);
            Image = new Bitmap(stream);
            HasImage = true;
            InfoText = $"{data.Info.Format} · {data.Info.Width}×{data.Info.Height} · " +
                       $"{TransferItem.FormatBytes(data.Info.ByteLength)} · 只读预览（上限 1600 万像素 / 32 MiB）";
            StatusMessage = "已加载图片预览。";
        }
        catch (Exception ex)
        {
            Image = null;
            HasImage = false;
            InfoText = string.Empty;
            StatusMessage = string.Empty;
            ErrorMessage = "无法预览图片：" + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }
}
