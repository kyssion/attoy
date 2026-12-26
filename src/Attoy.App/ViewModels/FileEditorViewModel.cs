using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record EditorMatch(int Index, int Length, int Line);

/// <summary>Built-in text editor over a local/SFTP backend with encoding preservation and conflict detection.</summary>
public sealed partial class FileEditorViewModel : ObservableObject
{
    public const int DefaultMaxBytes = 20 * 1024 * 1024;
    private readonly IFileBackend _backend;
    private readonly FileEntry _entry;
    private readonly int _maxBytes;
    private byte[] _originalBytes = [];
    private string _originalHash = string.Empty;
    private DetectedTextFile _detected = new(new UTF8Encoding(false, true), 0, "UTF-8", "\n", false, false);
    private string _savedText = string.Empty;
    private bool _loading;
    private bool _syncingEncoding;
    private int _findCursor;
    private ExternalEditorSession? _externalSession;
    private CancellationTokenSource? _externalCts;

    public FileEditorViewModel(IFileBackend backend, FileEntry entry, int maxBytes = DefaultMaxBytes)
    {
        _backend = backend;
        _entry = entry;
        _maxBytes = Math.Max(1024, maxBytes);
    }

    public string FilePath => _entry.FullPath;
    public string FileName => _entry.Name;
    public string Title => "编辑 · " + FileName + (_backend.IsRemote ? "（远程）" : "（本地）");
    public IReadOnlyList<string> EncodingOptions => TextFileCodec.EncodingNames;

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _isReadOnly;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private string _encodingName = "UTF-8";
    [ObservableProperty] private string _selectedEncoding = "UTF-8";
    [ObservableProperty] private string _newLineLabel = "LF";
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _findText = string.Empty;
    [ObservableProperty] private string _replaceText = string.Empty;
    [ObservableProperty] private bool _caseSensitive;
    [ObservableProperty] private bool _wholeWord;
    [ObservableProperty] private bool _useRegex;
    [ObservableProperty] private bool _wordWrap;
    [ObservableProperty] private string _jumpLineText = string.Empty;
    [ObservableProperty] private int _caretIndex;
    [ObservableProperty] private int _selectionStart;
    [ObservableProperty] private int _selectionEnd;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public string TabTitle => FileName + (IsDirty ? " *" : string.Empty);
    public bool IsMarkdown => Path.GetExtension(FileName).ToLowerInvariant() is ".md" or ".markdown";
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(TabTitle));
    public Avalonia.Media.TextWrapping TextWrappingMode => WordWrap
        ? Avalonia.Media.TextWrapping.Wrap
        : Avalonia.Media.TextWrapping.NoWrap;
    partial void OnWordWrapChanged(bool value) => OnPropertyChanged(nameof(TextWrappingMode));
    public string LineCountText => $"{Text.Count(ch => ch == '\n') + 1} 行 · {EncodingName} · {NewLineLabel}";
    public string CommentPrefix => Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".cs" or ".c" or ".h" or ".cpp" or ".hpp" or ".java" or ".js" or ".ts" or ".tsx" or ".jsx" or ".go" or ".rs" or ".kt" or ".swift" or ".json" => "//",
        ".sql" or ".lua" => "--",
        _ => "#",
    };

    public event Action? CloseRequested;
    public event Action<int, int>? SelectRequested;
    public event Action<int>? CaretRequested;
    public event Action<DiffResult>? DiffRequested;

    partial void OnTextChanged(string value)
    {
        IsDirty = !IsReadOnly && !string.Equals(value, _savedText, StringComparison.Ordinal);
        OnPropertyChanged(nameof(LineCountText));
        _findCursor = 0;
    }
    partial void OnEncodingNameChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnNewLineLabelChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnFindTextChanged(string value) => _findCursor = 0;
    partial void OnCaseSensitiveChanged(bool value) => _findCursor = 0;
    partial void OnWholeWordChanged(bool value) => _findCursor = 0;
    partial void OnUseRegexChanged(bool value) => _findCursor = 0;

    partial void OnSelectedEncodingChanged(string value)
    {
        if (_syncingEncoding || string.IsNullOrWhiteSpace(value) ||
            string.Equals(value, EncodingName, StringComparison.Ordinal)) return;
        if (_originalBytes.Length == 0 || _detected.IsBinary) return;
        try
        {
            var (detected, text) = TextFileCodec.DecodeAs(_originalBytes, value);
            _detected = detected;
            EncodingName = detected.EncodingName;
            NewLineLabel = detected.NewLine == "\r\n" ? "CRLF" : detected.NewLine == "\r" ? "CR" : "LF";
            _savedText = text;
            Text = text;
            IsDirty = false;
            HasConflict = false;
            ErrorMessage = string.Empty;
            StatusMessage = $"已按 {detected.EncodingName} 重新解码。";
        }
        catch (Exception ex)
        {
            ErrorMessage = "切换编码失败：" + ex.Message;
            _syncingEncoding = true;
            SelectedEncoding = EncodingName;
            _syncingEncoding = false;
        }
    }

    public void UpdateCaret(int caretIndex, int selectionStart, int selectionEnd)
    {
        CaretIndex = Math.Clamp(caretIndex, 0, Text.Length);
        SelectionStart = Math.Clamp(selectionStart, 0, Text.Length);
        SelectionEnd = Math.Clamp(selectionEnd, 0, Text.Length);
    }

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
                _syncingEncoding = true;
                EncodingName = _detected.EncodingName;
                SelectedEncoding = _detected.EncodingName;
                _syncingEncoding = false;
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
                var decoded = TextFileCodec.DecodeText(bytes, _detected);
                _savedText = decoded;
                Text = decoded;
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
        catch (EncoderFallbackException ex)
        {
            ErrorMessage = "保存失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = "保存失败：" + ex.Message;
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    public IReadOnlyList<EditorMatch> FindAllMatches()
    {
        var query = FindText ?? string.Empty;
        if (query.Length == 0) return [];
        try
        {
            var regex = BuildRegex(query);
            var result = new List<EditorMatch>();
            foreach (Match match in regex.Matches(Text))
            {
                if (match.Length == 0) continue;
                result.Add(new EditorMatch(match.Index, match.Length,
                    EditorTextOperations.GetLineBounds(Text, match.Index).LineNumber));
            }
            return result;
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = "查找表达式无效：" + ex.Message;
            return [];
        }
    }

    public bool FindNextMatch()
    {
        ErrorMessage = string.Empty;
        if (string.IsNullOrEmpty(FindText))
        {
            StatusMessage = "请输入查找内容。";
            return false;
        }
        var matches = FindAllMatches();
        if (HasError) return false;
        if (matches.Count == 0)
        {
            StatusMessage = "没有找到匹配项。";
            return false;
        }
        var nextIndex = -1;
        for (var i = 0; i < matches.Count; i++)
        {
            if (matches[i].Index < _findCursor) continue;
            nextIndex = i;
            break;
        }
        if (nextIndex < 0) nextIndex = 0;
        var next = matches[nextIndex];
        _findCursor = next.Index + next.Length;
        if (_findCursor >= Text.Length) _findCursor = 0;
        StatusMessage = $"匹配 {nextIndex + 1}/{matches.Count}（第 {next.Line} 行）";
        SelectRequested?.Invoke(next.Index, next.Length);
        return true;
    }

    public int ReplaceAllMatches()
    {
        ErrorMessage = string.Empty;
        if (string.IsNullOrEmpty(FindText))
        {
            StatusMessage = "请输入查找内容。";
            return 0;
        }
        var matches = FindAllMatches();
        if (HasError) return 0;
        if (matches.Count == 0)
        {
            StatusMessage = "没有找到匹配项。";
            return 0;
        }
        string result;
        try
        {
            if (UseRegex)
            {
                var regex = BuildRegex(FindText);
                result = regex.Replace(Text, ReplaceText ?? string.Empty);
            }
            else
            {
                var builder = new StringBuilder(Text.Length);
                var last = 0;
                foreach (var match in matches)
                {
                    builder.Append(Text, last, match.Index - last);
                    builder.Append(ReplaceText ?? string.Empty);
                    last = match.Index + match.Length;
                }
                builder.Append(Text, last, Text.Length - last);
                result = builder.ToString();
            }
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = "替换表达式无效：" + ex.Message;
            return 0;
        }
        var count = matches.Count;
        Text = result;
        _findCursor = 0;
        StatusMessage = $"已替换 {count} 处。";
        return count;
    }

    private Regex BuildRegex(string pattern)
    {
        var expression = UseRegex ? pattern : Regex.Escape(pattern);
        if (WholeWord) expression = $@"(?<![\p{{L}}\p{{N}}_]){expression}(?![\p{{L}}\p{{N}}_])";
        var options = RegexOptions.CultureInvariant | (CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex(expression, options);
    }

    [RelayCommand]
    private void FindNext() => FindNextMatch();

    [RelayCommand]
    private void ReplaceAll() => ReplaceAllMatches();

    public bool JumpToLineNumber(string? input = null)
    {
        ErrorMessage = string.Empty;
        var raw = (input ?? JumpLineText ?? string.Empty).Trim();
        var totalLines = EditorTextOperations.CountLines(Text);
        if (!int.TryParse(raw, out var line) || line < 1)
        {
            ErrorMessage = $"行号无效（当前共 {totalLines} 行）。";
            return false;
        }
        var index = EditorTextOperations.GetLineStartIndex(Text, line);
        if (index < 0)
        {
            ErrorMessage = $"行号超出范围（当前共 {totalLines} 行）。";
            return false;
        }
        CaretIndex = index;
        SelectionStart = index;
        SelectionEnd = index;
        CaretRequested?.Invoke(index);
        StatusMessage = $"已跳转到第 {line} 行。";
        return true;
    }

    [RelayCommand]
    private void JumpToLine() => JumpToLineNumber(JumpLineText);

    [RelayCommand]
    private void DuplicateLine()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.DuplicateLine(Text, CaretIndex), "已复制当前行。");
    }

    [RelayCommand]
    private void DeleteLine()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.DeleteLine(Text, CaretIndex), "已删除当前行。");
    }

    [RelayCommand]
    private void MoveLineUp()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.MoveLine(Text, CaretIndex, -1), "已上移当前行。");
    }

    [RelayCommand]
    private void MoveLineDown()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.MoveLine(Text, CaretIndex, 1), "已下移当前行。");
    }

    [RelayCommand]
    private void ToggleComment()
    {
        if (IsReadOnly) return;
        var start = SelectionEnd > SelectionStart ? SelectionStart : CaretIndex;
        var end = SelectionEnd > SelectionStart ? SelectionEnd : CaretIndex;
        ApplyLineChange(EditorTextOperations.ToggleComment(Text, start, end, CommentPrefix), "已切换行注释。");
    }

    private void ApplyLineChange(EditorTextChange change, string status)
    {
        ErrorMessage = string.Empty;
        Text = change.Text;
        CaretIndex = Math.Clamp(change.CaretIndex, 0, Text.Length);
        SelectionStart = CaretIndex;
        SelectionEnd = CaretIndex;
        CaretRequested?.Invoke(CaretIndex);
        StatusMessage = status;
    }

    public Task<ExternalEditorSession> StageExternalAsync(CancellationToken cancellationToken = default) =>
        ExternalEditorSession.StageAsync(_backend, _entry, cancellationToken);

    public async Task<bool> StartExternalEditAsync(string choice, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly)
        {
            ErrorMessage = "当前文件为只读，无法外部编辑。";
            return false;
        }
        if (IsDirty)
        {
            await SaveAsync();
            if (HasError) return false;
        }
        StopExternalEdit();
        try
        {
            var session = await StageExternalAsync(cancellationToken);
            _externalSession = session;
            _externalCts = new CancellationTokenSource();
            await ExternalEditorService.LaunchAsync(choice, session.TempFilePath, cancellationToken);
            ErrorMessage = string.Empty;
            StatusMessage = $"外部编辑器已启动（{choice.Trim()}），正在监视临时文件…";
            _ = MonitorExternalAsync(session, _externalCts.Token);
            return true;
        }
        catch (Exception ex)
        {
            StopExternalEdit();
            ErrorMessage = "启动外部编辑失败：" + ex.Message;
            return false;
        }
    }

    private async Task MonitorExternalAsync(ExternalEditorSession session, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await session.WaitForChangeAsync(TimeSpan.FromMilliseconds(300), token)) continue;
                var result = await session.ApplyAsync(force: false, token);
                if (result.Kind == ExternalApplyKind.Applied)
                {
                    await LoadAsync();
                    StatusMessage = result.Message;
                }
                else if (result.Kind == ExternalApplyKind.Conflict)
                {
                    ErrorMessage = "外部编辑冲突：" + result.Message + " 可使用“重新载入”或“强制覆盖”处理。";
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            ErrorMessage = "外部编辑监视失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_externalSession, session))
            {
                session.Dispose();
                _externalSession = null;
                _externalCts?.Dispose();
                _externalCts = null;
            }
        }
    }

    public void StopExternalEdit()
    {
        try { _externalCts?.Cancel(); } catch (Exception) { }
        _externalCts?.Dispose();
        _externalCts = null;
        _externalSession?.Dispose();
        _externalSession = null;
    }

    public void Dispose() => StopExternalEdit();

    [RelayCommand]
    public async Task CompareWithDiskAsync()
    {
        ErrorMessage = string.Empty;
        if (_detected.IsBinary)
        {
            ErrorMessage = "二进制文件不支持文本差异比较。";
            return;
        }
        if (IsReadOnly)
        {
            ErrorMessage = "当前文件为只读，无法比较。";
            return;
        }
        var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-diff-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _backend.DownloadAsync(_entry.FullPath, temp, null);
            var length = new FileInfo(temp).Length;
            if (length > TextDiffService.MaxBytes)
            {
                ErrorMessage = $"差异内容超过 {TextDiffService.MaxBytes / 1024} KiB 上限。";
                return;
            }
            var bytes = await File.ReadAllBytesAsync(temp);
            var detected = TextFileCodec.Detect(bytes);
            if (detected.IsBinary)
            {
                ErrorMessage = "磁盘文件是二进制内容，不支持文本差异比较。";
                return;
            }
            var diskText = TextFileCodec.DecodeText(bytes, detected);
            var diff = TextDiffService.Compute(diskText, Text);
            if (diff.Truncated)
            {
                ErrorMessage = diff.Error ?? "差异内容超过上限。";
                return;
            }
            StatusMessage = $"与磁盘比较：新增 {diff.Added} 行，删除 {diff.Removed} 行。";
            DiffRequested?.Invoke(diff);
        }
        catch (Exception ex)
        {
            ErrorMessage = "比较差异失败：" + ex.Message;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
