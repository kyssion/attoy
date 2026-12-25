using System.Security.Cryptography;
using System.Text;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Built-in text editor over a local/SFTP backend with encoding preservation and conflict detection.</summary>
public sealed partial class FileEditorViewModel : ObservableObject
{
    public const int DefaultMaxBytes = 20 * 1024 * 1024;
    private readonly IFileBackend _backend;
    private readonly FileEntry _entry;
    private readonly int _maxBytes;
    private byte[] _originalBytes = [];
    private string _originalHash = string.Empty;
    private DetectedTextFile _detected = new(new UTF8Encoding(false), 0, "UTF-8", "\n", false, false);
    private string _savedText = string.Empty;
    private bool _loading;

    public FileEditorViewModel(IFileBackend backend, FileEntry entry, int maxBytes = DefaultMaxBytes)
    {
        _backend = backend;
        _entry = entry;
        _maxBytes = Math.Max(1024, maxBytes);
    }

    public string FilePath => _entry.FullPath;
    public string FileName => _entry.Name;
    public string Title => "编辑 · " + FileName + (_backend.IsRemote ? "（远程）" : "（本地）");

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _isReadOnly;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private string _encodingName = "UTF-8";
    [ObservableProperty] private string _newLineLabel = "LF";
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public string LineCountText => $"{Text.Count(ch => ch == '\n') + 1} 行 · {EncodingName} · {NewLineLabel}";
    public event Action? CloseRequested;

    partial void OnTextChanged(string value)
    {
        IsDirty = !IsReadOnly && !string.Equals(value, _savedText, StringComparison.Ordinal);
        OnPropertyChanged(nameof(LineCountText));
    }
    partial void OnEncodingNameChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnNewLineLabelChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    [RelayCommand]
    public async Task LoadAsync()
    {
        _loading = true;
        ErrorMessage = string.Empty;
        StatusMessage = "正在读取文件…";
        HasConflict = false;
        try
        {
            var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-" + Guid.NewGuid().ToString("N"));
            try
            {
                await _backend.DownloadAsync(_entry.FullPath, temp, null);
                var info = new FileInfo(temp);
                if (info.Length > _maxBytes)
                {
                    IsReadOnly = true;
                    Text = string.Empty;
                    _savedText = string.Empty;
                    IsDirty = false;
                    ErrorMessage = $"文件过大（{info.Length / 1024.0 / 1024.0:0.#} MB），超过编辑上限 {_maxBytes / 1024 / 1024} MB。";
                    StatusMessage = string.Empty;
                    return;
                }
                var bytes = await File.ReadAllBytesAsync(temp);
                _originalBytes = bytes;
                _originalHash = Convert.ToHexString(SHA256.HashData(bytes));
                _detected = TextFileCodec.Detect(bytes);
                EncodingName = _detected.EncodingName;
                NewLineLabel = _detected.NewLine == "\r\n" ? "CRLF" : _detected.NewLine == "\r" ? "CR" : "LF";
                if (_detected.IsBinary)
                {
                    IsReadOnly = true;
                    Text = string.Empty;
                    _savedText = string.Empty;
                    IsDirty = false;
                    StatusMessage = "二进制文件仅支持只读/下载，不提供文本编辑。";
                    ErrorMessage = string.Empty;
                    return;
                }
                Text = TextFileCodec.DecodeText(bytes, _detected);
                _savedText = Text;
                IsReadOnly = false;
                IsDirty = false;
                HasConflict = false;
                StatusMessage = $"已加载 {bytes.Length} 字节（{EncodingName}，{NewLineLabel}）。";
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }
        catch (Exception ex)
        {
            ErrorMessage = "读取文件失败：" + ex.Message;
            StatusMessage = string.Empty;
        }
        finally
        {
            _loading = false;
            OnPropertyChanged(nameof(LineCountText));
        }
    }

    [RelayCommand]
    public async Task SaveAsync() => await SaveCoreAsync(force: false);

    [RelayCommand]
    public async Task ForceSaveAsync() => await SaveCoreAsync(force: true);

    private async Task SaveCoreAsync(bool force)
    {
        if (IsReadOnly) { ErrorMessage = "当前文件为只读，无法保存。"; return; }
        if (_loading) return;
        ErrorMessage = string.Empty;
        var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (!force && _originalHash.Length > 0)
            {
                var current = Path.Combine(Path.GetTempPath(), "attoy-editor-check-" + Guid.NewGuid().ToString("N"));
                try
                {
                    await _backend.DownloadAsync(_entry.FullPath, current, null);
                    var currentBytes = await File.ReadAllBytesAsync(current);
                    var currentHash = Convert.ToHexString(SHA256.HashData(currentBytes));
                    if (!string.Equals(currentHash, _originalHash, StringComparison.Ordinal))
                    {
                        HasConflict = true;
                        ErrorMessage = "保存冲突：文件已被其他程序修改。可重新载入或选择强制覆盖。";
                        return;
                    }
                }
                finally { try { if (File.Exists(current)) File.Delete(current); } catch (IOException) { } }
            }
            var bytes = TextFileCodec.EncodeText(Text, _detected, _detected.NewLine);
            await File.WriteAllBytesAsync(temp, bytes);
            await _backend.UploadAsync(temp, _entry.FullPath, null);
            _originalBytes = bytes;
            _originalHash = Convert.ToHexString(SHA256.HashData(bytes));
            _savedText = Text;
            IsDirty = false;
            HasConflict = false;
            StatusMessage = $"已保存 {bytes.Length} 字节（{EncodingName}，{NewLineLabel}）。";
        }
        catch (Exception ex)
        {
            ErrorMessage = "保存失败：" + ex.Message;
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
