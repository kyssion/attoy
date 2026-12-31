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

    public string Title => Localization.FormatCurrent("i18n.vm.image_preview.title_format", _entry.Name);
    public string FilePath => _entry.FullPath;

    [ObservableProperty] private Bitmap? _image;
    [ObservableProperty] private bool _hasImage;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _infoText = string.Empty;
    [ObservableProperty] private string _statusMessage = Localization.TCurrent("i18n.vm.image_preview.loading_status");
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] private double _scaledWidth;
    [ObservableProperty] private double _scaledHeight;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasInfo => !string.IsNullOrWhiteSpace(InfoText);
    private double _pixelWidth;
    private double _pixelHeight;
    public double ZoomPercent => Math.Round(Zoom * 100);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ZoomIn() => SetZoom(Zoom * 1.25);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ZoomOut() => SetZoom(Zoom / 1.25);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ResetZoom() => SetZoom(1.0);

    public void SetZoom(double value)
    {
        Zoom = Math.Clamp(value, 0.25, 8.0);
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        ScaledWidth = Math.Max(1, _pixelWidth * Zoom);
        ScaledHeight = Math.Max(1, _pixelHeight * Zoom);
        OnPropertyChanged(nameof(ZoomPercent));
        OnPropertyChanged(nameof(ZoomLabel));
    }

    public string ZoomLabel => $"{ZoomPercent:0}%";
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnInfoTextChanged(string value) => OnPropertyChanged(nameof(HasInfo));

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        ErrorMessage = string.Empty;
        StatusMessage = Localization.TCurrent("i18n.vm.image_preview.loading_status");
        try
        {
            var data = await ImagePreviewService.LoadAsync(_backend, _entry);
            using var stream = new MemoryStream(data.Bytes, writable: false);
            Image = new Bitmap(stream);
            HasImage = true;
            _pixelWidth = data.Info.Width;
            _pixelHeight = data.Info.Height;
            ApplyZoom();
            InfoText = Localization.FormatCurrent(
                "i18n.vm.image_preview.info_format",
                data.Info.Format,
                data.Info.Width,
                data.Info.Height,
                TransferItem.FormatBytes(data.Info.ByteLength));
            StatusMessage = Localization.TCurrent("i18n.vm.image_preview.loaded_status");
        }
        catch (Exception ex)
        {
            Image = null;
            HasImage = false;
            InfoText = string.Empty;
            StatusMessage = string.Empty;
            ErrorMessage = Localization.FormatCurrent("i18n.vm.image_preview.load_failed_format", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }
}
