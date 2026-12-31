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
    public const long DefaultMaxBytes = 20L * 1024 * 1024;
    private readonly IFileBackend _backend;
    private readonly FileEntry _entry;
    private readonly long _maxBytes;
    private byte[] _originalBytes = [];
    private string _originalHash = string.Empty;
    private DetectedTextFile _detected = new(new UTF8Encoding(false, true), 0, "UTF-8", "\n", false, false);
    private string _savedText = string.Empty;
    private bool _loading;
    private bool _syncingEncoding;
    private int _findCursor;
    private readonly List<EditorFoldRange> _foldedRanges = [];
    private string _indentUnit = "    ";
    private bool _suppressDisplaySync;
    private ExternalEditorSession? _externalSession;
    private CancellationTokenSource? _externalCts;
    private CancellationTokenSource? _autoDiffCts;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    public const int AutoDiffDebounceMs = 600;

    public FileEditorViewModel(IFileBackend backend, FileEntry entry, long maxBytes = DefaultMaxBytes)
    {
        _backend = backend;
        _entry = entry;
        _maxBytes = maxBytes <= 0 ? long.MaxValue : Math.Max(1024, maxBytes);
    }

    /// <summary>Converts the user-facing MiB limit to bytes; 0 means unlimited (passed through as 0).</summary>
    public static long LimitBytesFromMiB(int megabytes) =>
        megabytes <= 0 ? 0 : Math.Min(10240L, megabytes) * 1024L * 1024L;

    public string FilePath => _entry.FullPath;
    public string FileName => _entry.Name;
    public string Title => _backend.IsRemote
        ? Localization.FormatCurrent("i18n.file_editor.title_remote", FileName)
        : Localization.FormatCurrent("i18n.file_editor.title_local", FileName);
    public IReadOnlyList<string> EncodingOptions => TextFileCodec.EncodingNames;

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string _displayText = string.Empty;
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
    [ObservableProperty] private string _languageId = "plain";
    [ObservableProperty] private bool _syntaxHighlightEnabled = true;
    [ObservableProperty] private bool _largeFileSyntaxDegraded;
    [ObservableProperty] private bool _canRetrySave;
    [ObservableProperty] private bool _showReplacePreview;
    [ObservableProperty] private string _replacePreviewText = string.Empty;
    [ObservableProperty] private int _replacePreviewCount;
    [ObservableProperty] private bool _hasDiskChanges;
    [ObservableProperty] private string _autoDiffStatus = string.Empty;
    [ObservableProperty] private bool _isAutoDiffChecking;
    public bool HasAutoDiffStatus => !string.IsNullOrWhiteSpace(AutoDiffStatus);
    partial void OnAutoDiffStatusChanged(string value) => OnPropertyChanged(nameof(HasAutoDiffStatus));
    [ObservableProperty] private string _saveRecoveryHint = string.Empty;
    [ObservableProperty] private string _jumpLineText = string.Empty;
    [ObservableProperty] private int _caretIndex;
    [ObservableProperty] private int _selectionStart;
    [ObservableProperty] private int _selectionEnd;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasFolds => _foldedRanges.Count > 0;
    public bool HasConflictMarkers => ConflictMergeService.HasConflicts(Text);
    public int FoldedRangeCount => _foldedRanges.Count;
    public bool IsEditorReadOnly => IsReadOnly || HasFolds;
    public string TabTitle => FileName + (IsDirty ? " *" : string.Empty);
    public bool IsMarkdown => Path.GetExtension(FileName).ToLowerInvariant() is ".md" or ".markdown";
    public bool IsJson => Path.GetExtension(FileName).ToLowerInvariant() is ".json" or ".jsonc";
    public bool IsXml => Path.GetExtension(FileName).ToLowerInvariant() is
        ".xml" or ".xaml" or ".axaml" or ".svg" or ".csproj" or ".props" or ".targets" or ".resx" or
        ".plist" or ".xsl" or ".xslt" or ".xhtml" or ".rss" or ".atom";
    public bool IsYaml => Path.GetExtension(FileName).ToLowerInvariant() is ".yaml" or ".yml";
    public bool IsToml => Path.GetExtension(FileName).ToLowerInvariant() is ".toml";
    public bool IsCss => Path.GetExtension(FileName).ToLowerInvariant() is ".css" or ".scss" or ".less";
    public bool IsSql => Path.GetExtension(FileName).ToLowerInvariant() is ".sql";
    public bool IsBraceFormattable => Path.GetExtension(FileName).ToLowerInvariant() is
        ".cs" or ".c" or ".h" or ".cc" or ".cpp" or ".hpp" or ".java" or
        ".js" or ".jsx" or ".ts" or ".tsx" or ".go" or ".rs" or ".kt" or ".kts" or
        ".swift" or ".scala" or ".dart" or ".css" or ".scss" or ".less" or ".php" or ".m" or ".mm" or ".groovy";
    public bool IsFormattable => IsJson || IsXml || IsYaml || IsToml || IsCss || IsSql || IsBraceFormattable;
    public string IndentUnit => _indentUnit;
    public string IndentStyleLabel => _indentUnit == "\t" ? "Tab" : Localization.FormatCurrent("i18n.file_editor.indent_spaces", _indentUnit.Length);
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(TabTitle));
    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(IsEditorReadOnly));
    public Avalonia.Media.TextWrapping TextWrappingMode => WordWrap
        ? Avalonia.Media.TextWrapping.Wrap
        : Avalonia.Media.TextWrapping.NoWrap;
    partial void OnWordWrapChanged(bool value) => OnPropertyChanged(nameof(TextWrappingMode));
    public string LineCountText => Localization.FormatCurrent("i18n.file_editor.line_count_format", Text.Count(ch => ch == '\n') + 1, EncodingName, NewLineLabel);
    public string CaretStatusText { get; private set; } = Localization.TCurrent("i18n.file_editor.caret_initial");
    public string CommentPrefix => Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".cs" or ".c" or ".h" or ".cpp" or ".hpp" or ".java" or ".js" or ".ts" or ".tsx" or ".jsx" or ".go" or ".rs" or ".kt" or ".swift" or ".json" => "//",
        ".sql" or ".lua" => "--",
        _ => "#",
    };

    public IReadOnlyList<EditorLanguageOption> LanguageOptions => EditorLanguageCatalog.All;
    public string LanguageLabel => EditorLanguageCatalog.Label(LanguageId);
    public bool IsSyntaxHighlightActive => SyntaxHighlightEnabled && !LargeFileSyntaxDegraded;
    public EditorLanguageOption SelectedLanguageOption
    {
        get => EditorLanguageCatalog.All.FirstOrDefault(option => option.Id == LanguageId) ?? EditorLanguageCatalog.All[0];
        set
        {
            if (value is not null && value.Id != LanguageId) LanguageId = value.Id;
        }
    }
    public event Action? CloseRequested;
    public event Action<int, int>? SelectRequested;
    public event Action<int>? CaretRequested;
    public event Action<DiffResult>? DiffRequested;

    partial void OnTextChanged(string value)
    {
        IsDirty = !IsReadOnly && !string.Equals(value, _savedText, StringComparison.Ordinal);
        OnPropertyChanged(nameof(LineCountText));
        UpdateSyntaxDegradation(value);
        if (HasFolds)
        {
            _foldedRanges.Clear();
            NotifyFoldState();
        }
        SyncDisplayText();
        UpdateCaretStatus();
        OnPropertyChanged(nameof(HasConflictMarkers));
        ShowReplacePreview = false;
        _findCursor = 0;
        if (!_loading && !_detected.IsBinary && _originalHash.Length > 0)
            ScheduleAutoDiffCheck();
    }

    partial void OnLanguageIdChanged(string value)
    {
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(SelectedLanguageOption));
        OnPropertyChanged(nameof(IsSyntaxHighlightActive));
    }

    partial void OnSyntaxHighlightEnabledChanged(bool value) => OnPropertyChanged(nameof(IsSyntaxHighlightActive));

    private void UpdateSyntaxDegradation(string value)
    {
        var degraded = value.Length > 500_000 || value.Count(ch => ch == '\n') > 20_000;
        if (degraded == LargeFileSyntaxDegraded) return;
        LargeFileSyntaxDegraded = degraded;
        OnPropertyChanged(nameof(IsSyntaxHighlightActive));
    }

    partial void OnLargeFileSyntaxDegradedChanged(bool value) => OnPropertyChanged(nameof(IsSyntaxHighlightActive));

    partial void OnDisplayTextChanged(string value)
    {
        if (_suppressDisplaySync) return;
        if (HasFolds)
        {
            SyncDisplayText();
            return;
        }
        Text = value;
    }

    private void SyncDisplayText()
    {
        var next = HasFolds ? BuildFoldDisplayText() : Text;
        if (string.Equals(DisplayText, next, StringComparison.Ordinal)) return;
        _suppressDisplaySync = true;
        try { DisplayText = next; }
        finally { _suppressDisplaySync = false; }
    }

    private void NotifyFoldState()
    {
        OnPropertyChanged(nameof(HasFolds));
        OnPropertyChanged(nameof(FoldedRangeCount));
        OnPropertyChanged(nameof(IsEditorReadOnly));
    }

    private string BuildFoldDisplayText()
    {
        if (_foldedRanges.Count == 0) return Text;
        var newLine = _detected.NewLine;
        var normalized = Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var hasTrailingNewLine = normalized.EndsWith('\n');
        var lines = normalized.Split('\n');
        var lineCount = hasTrailingNewLine ? lines.Length - 1 : lines.Length;
        var folded = _foldedRanges
            .Where(range => range.StartLine >= 1 && range.EndLine > range.StartLine && range.EndLine <= lineCount)
            .OrderBy(range => range.StartLine)
            .ThenByDescending(range => range.EndLine)
            .ToList();
        var output = new List<string>();
        var index = 0;
        while (index < lineCount)
        {
            var lineNumber = index + 1;
            var range = folded.FirstOrDefault(item => item.StartLine == lineNumber);
            if (range is not null)
            {
                var line = lines[index];
                output.Add(line);
                var indentLength = 0;
                while (indentLength < line.Length && (line[indentLength] == ' ' || line[indentLength] == '\t')) indentLength++;
                output.Add(line[..indentLength] + Localization.FormatCurrent("i18n.file_editor.folded_lines_marker", range.EndLine - range.StartLine));
                index = range.EndLine;
                continue;
            }
            output.Add(lines[index]);
            index++;
        }
        var result = string.Join(newLine, output);
        return hasTrailingNewLine ? result + newLine : result;
    }

    public bool ToggleFoldAtLine(int lineNumber)
    {
        var ranges = EditorTextOperations.FindAllFoldRanges(Text, LanguageId);
        var range = ranges.FirstOrDefault(r => r.StartLine == lineNumber);
        if (range is null) return false;
        var existing = _foldedRanges.FindIndex(r => r.StartLine == range.StartLine && r.EndLine == range.EndLine);
        if (existing >= 0) _foldedRanges.RemoveAt(existing);
        else
        {
            _foldedRanges.RemoveAll(r => r.StartLine >= range.StartLine && r.EndLine <= range.EndLine);
            _foldedRanges.Add(range);
        }
        ApplyFoldDisplay();
        return true;
    }

    [RelayCommand]
    private void ToggleFold()
    {
        ErrorMessage = string.Empty;
        if (HasFolds)
        {
            UnfoldAllCore();
            StatusMessage = Localization.TCurrent("i18n.file_editor.unfolded_all_status");
            return;
        }
        var ranges = EditorTextOperations.FindAllFoldRanges(Text, LanguageId);
        if (ranges.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.no_foldable_blocks");
            return;
        }
        var caretLine = EditorTextOperations.GetLineBounds(Text, CaretIndex).LineNumber;
        var candidate = ranges
            .Where(range => range.StartLine <= caretLine && range.EndLine >= caretLine)
            .OrderByDescending(range => range.StartLine)
            .ThenBy(range => range.Span)
            .FirstOrDefault();
        if (candidate is null)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.caret_not_in_foldable_block");
            return;
        }
        _foldedRanges.Add(candidate);
        ApplyFoldDisplay();
    }

    [RelayCommand]
    private void FoldAll()
    {
        ErrorMessage = string.Empty;
        var ranges = EditorTextOperations.FindAllFoldRanges(Text, LanguageId);
        if (ranges.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.no_foldable_blocks");
            return;
        }
        var outer = ranges
            .Where(range => !ranges.Any(other => other != range &&
                other.StartLine <= range.StartLine && other.EndLine >= range.EndLine &&
                (other.StartLine < range.StartLine || other.EndLine > range.EndLine)))
            .ToList();
        _foldedRanges.Clear();
        _foldedRanges.AddRange(outer);
        ApplyFoldDisplay();
    }

    [RelayCommand]
    private void UnfoldAll()
    {
        if (!HasFolds)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.no_folded_regions");
            return;
        }
        UnfoldAllCore();
        StatusMessage = Localization.TCurrent("i18n.file_editor.unfolded_all_status");
    }

    public bool InputReadyForFoldTest(int lineNumber) => _foldedRanges.Any(range => range.StartLine == lineNumber);

    private void ApplyFoldDisplay()
    {
        SyncDisplayText();
        NotifyFoldState();
        UpdateCaretStatus();
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.folded_regions_status_format", FoldedRangeCount);
    }

    private void UnfoldAllCore()
    {
        if (!HasFolds) return;
        _foldedRanges.Clear();
        SyncDisplayText();
        NotifyFoldState();
        UpdateCaretStatus();
    }
    partial void OnEncodingNameChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnNewLineLabelChanged(string value) => OnPropertyChanged(nameof(LineCountText));
    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnCaretIndexChanged(int value) => UpdateCaretStatus();
    partial void OnSelectionStartChanged(int value) => UpdateCaretStatus();
    partial void OnSelectionEndChanged(int value) => UpdateCaretStatus();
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
            _indentUnit = EditorTextOperations.DetectIndentUnit(text);
            OnPropertyChanged(nameof(IndentUnit));
            OnPropertyChanged(nameof(IndentStyleLabel));
            Text = text;
            IsDirty = false;
            HasConflict = false;
            ErrorMessage = string.Empty;
            StatusMessage = Localization.FormatCurrent("i18n.file_editor.redecoded_status_format", detected.EncodingName);
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.switch_encoding_failed_format", ex.Message);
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
        UpdateCaretStatus();
    }

    private void UpdateCaretStatus()
    {
        var sourceText = HasFolds ? DisplayText : Text;
        var line = EditorTextOperations.GetLineBounds(sourceText, CaretIndex);
        var column = Math.Clamp(CaretIndex - line.Start, 0, line.End - line.Start) + 1;
        var builder = new StringBuilder(Localization.FormatCurrent("i18n.file_editor.caret_position_format", line.LineNumber, column));
        var selectionLength = Math.Abs(SelectionEnd - SelectionStart);
        if (selectionLength > 0) builder.Append(Localization.FormatCurrent("i18n.file_editor.caret_selection_suffix_format", selectionLength));
        if (EditorTextOperations.TryFindMatchingBracket(sourceText, CaretIndex, out var open, out var close))
            builder.Append(Localization.FormatCurrent("i18n.file_editor.caret_match_suffix_format", sourceText[open], sourceText[close]));
        else if (EditorTextOperations.HasBracketAtCaret(sourceText, CaretIndex))
            builder.Append(Localization.TCurrent("i18n.file_editor.caret_unmatched_bracket_suffix"));
        var next = builder.ToString();
        if (next == CaretStatusText) return;
        CaretStatusText = next;
        OnPropertyChanged(nameof(CaretStatusText));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        _loading = true;
        ErrorMessage = string.Empty;
        StatusMessage = Localization.TCurrent("i18n.file_editor.loading_status");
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
                    ErrorMessage = Localization.FormatCurrent("i18n.file_editor.file_too_large_format", (info.Length / 1024.0 / 1024.0).ToString("0.#"), _maxBytes / 1024 / 1024);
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
                    var unsupported = TextFileCodec.DetectUnsupportedKind(bytes);
                    Text = string.Empty;
                    _savedText = string.Empty;
                    IsDirty = false;
                    StatusMessage = unsupported is not null
                        ? Localization.FormatCurrent("i18n.file_editor.unsupported_kind_status_format", unsupported)
                        : Localization.TCurrent("i18n.file_editor.binary_status");
                    ErrorMessage = string.Empty;
                    return;
                }
                LanguageId = EditorLanguageCatalog.Detect(FileName);
                var decoded = TextFileCodec.DecodeText(bytes, _detected);
                _savedText = decoded;
                _indentUnit = EditorTextOperations.DetectIndentUnit(decoded);
                OnPropertyChanged(nameof(IndentUnit));
                OnPropertyChanged(nameof(IndentStyleLabel));
                Text = decoded;
                IsReadOnly = false;
                IsDirty = false;
                HasConflict = false;
                StatusMessage = Localization.FormatCurrent("i18n.file_editor.loaded_status_format", bytes.Length, EncodingName, NewLineLabel);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.read_failed_format", ex.Message);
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
        if (IsReadOnly) { ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_save"); return; }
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
                        ErrorMessage = Localization.TCurrent("i18n.file_editor.save_conflict_error");
                        return;
                    }
                }
                finally { try { if (File.Exists(current)) File.Delete(current); } catch (IOException) { } }
            }
            var bytes = TextFileCodec.EncodeText(Text, _detected, _detected.NewLine);
            await File.WriteAllBytesAsync(temp, bytes);
            var uploadTarget = _entry.FullPath;
            UnixFileMode? preservedMode = null;
            if (!_backend.IsRemote && !OperatingSystem.IsWindows())
            {
                // Editing through a local symlink updates the target and keeps the link itself.
                try
                {
                    var resolved = File.ResolveLinkTarget(_entry.FullPath, returnFinalTarget: true);
                    if (resolved is { Exists: true } && !Directory.Exists(resolved.FullName))
                        uploadTarget = resolved.FullName;
                }
                catch (Exception) { }
                if (File.Exists(uploadTarget))
                {
                    try { preservedMode = File.GetUnixFileMode(uploadTarget); } catch (Exception) { }
                }
            }
            await _backend.UploadAtomicAsync(temp, uploadTarget, null);
            if (preservedMode is { } mode && !_backend.IsRemote && !OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(uploadTarget, mode); } catch (Exception) { }
            }
            _originalBytes = bytes;
            _originalHash = Convert.ToHexString(SHA256.HashData(bytes));
            _savedText = Text;
            IsDirty = false;
            HasConflict = false;
            CanRetrySave = false;
            SaveRecoveryHint = string.Empty;
            HasDiskChanges = false;
            AutoDiffStatus = string.Empty;
            StatusMessage = Localization.FormatCurrent("i18n.file_editor.saved_status_format", bytes.Length, EncodingName, NewLineLabel);
        }
        catch (EncoderFallbackException ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.save_failed_format", ex.Message);
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.save_failed_format", ex.Message);
            if (_backend.IsRemote)
            {
                CanRetrySave = true;
                SaveRecoveryHint = ClassifyRemoteSaveError(ex.Message);
            }
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    public static string ClassifyRemoteSaveError(string? message)
    {
        var text = message ?? string.Empty;
        if (text.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("read-only", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("readonly", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("只读", StringComparison.Ordinal) ||
            text.Contains("权限", StringComparison.Ordinal) ||
            text.Contains("拒绝", StringComparison.Ordinal))
            return Localization.TCurrent("i18n.file_editor.remote_permission_error");
        if (text.Contains("space", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("No space", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("空间", StringComparison.Ordinal))
            return Localization.TCurrent("i18n.file_editor.remote_disk_full_error");
        return Localization.TCurrent("i18n.file_editor.remote_connection_error");
    }

    [RelayCommand]
    public async Task RetrySaveAsync()
    {
        CanRetrySave = false;
        await SaveCoreAsync(force: false);
    }

    public sealed record ReplaceAllPreview(int Count, string Preview);
    public ReplaceAllPreview BuildReplaceAllPreview()
    {
        var matches = FindAllMatches();
        if (HasError || matches.Count == 0) return new ReplaceAllPreview(0, string.Empty);
        var preview = new StringBuilder();
        var last = 0;
        var shown = 0;
        foreach (var match in matches)
        {
            preview.Append(Text, last, match.Index - last);
            preview.Append(ReplaceText ?? string.Empty);
            last = match.Index + match.Length;
            if (shown++ < 200) break;
        }
        preview.Append(Text, last, Text.Length - last);
        var text = preview.ToString();
        return new ReplaceAllPreview(matches.Count, text.Length > 4000 ? text[..4000] + "…" : text);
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
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.invalid_find_expression_format", ex.Message);
            return [];
        }
    }

    public bool FindNextMatch()
    {
        ErrorMessage = string.Empty;
        if (HasFolds) UnfoldAllCore();
        if (string.IsNullOrEmpty(FindText))
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.find_required");
            return false;
        }
        var matches = FindAllMatches();
        if (HasError) return false;
        if (matches.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.no_matches");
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
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.match_status_format", nextIndex + 1, matches.Count, next.Line);
        SelectRequested?.Invoke(next.Index, next.Length);
        return true;
    }

    public int ReplaceAllMatches()
    {
        ErrorMessage = string.Empty;
        if (string.IsNullOrEmpty(FindText))
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.find_required");
            return 0;
        }
        var matches = FindAllMatches();
        if (HasError) return 0;
        if (matches.Count == 0)
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.no_matches");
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
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.invalid_replace_expression_format", ex.Message);
            return 0;
        }
        var count = matches.Count;
        Text = result;
        _findCursor = 0;
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.replaced_count_status_format", count);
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
    private void PreviewReplace()
    {
        ErrorMessage = string.Empty;
        var preview = BuildReplaceAllPreview();
        ReplacePreviewCount = preview.Count;
        ReplacePreviewText = preview.Count == 0 ? Localization.TCurrent("i18n.file_editor.no_matches_short") : preview.Preview;
        ShowReplacePreview = true;
        StatusMessage = preview.Count == 0 ? Localization.TCurrent("i18n.file_editor.no_matches_short") : Localization.FormatCurrent("i18n.file_editor.replace_preview_status_format", preview.Count);
    }

    [RelayCommand]
    private void CloseReplacePreview() => ShowReplacePreview = false;

    [RelayCommand]
    private void ReplaceAll()
    {
        var count = ReplaceAllMatches();
        if (count > 0) ShowReplacePreview = false;
    }

    [RelayCommand]
    private void ResolveConflictsLeft() => ResolveConflicts(ConflictMergeChoice.KeepLeft);

    [RelayCommand]
    private void ResolveConflictsRight() => ResolveConflicts(ConflictMergeChoice.KeepRight);

    [RelayCommand]
    private void ResolveConflictsBoth() => ResolveConflicts(ConflictMergeChoice.KeepBoth);

    private void ResolveConflicts(ConflictMergeChoice choice)
    {
        if (IsReadOnly) { ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_status"); return; }
        if (!ConflictMergeService.HasConflicts(Text)) { StatusMessage = Localization.TCurrent("i18n.file_editor.no_conflict_markers"); return; }
        Text = ConflictMergeService.Resolve(Text, choice);
        StatusMessage = choice switch
        {
            ConflictMergeChoice.KeepLeft => Localization.TCurrent("i18n.file_editor.conflict_kept_left"),
            ConflictMergeChoice.KeepRight => Localization.TCurrent("i18n.file_editor.conflict_kept_right"),
            _ => Localization.TCurrent("i18n.file_editor.conflict_kept_both"),
        };
    }

    public bool JumpToLineNumber(string? input = null)
    {
        ErrorMessage = string.Empty;
        if (HasFolds) UnfoldAllCore();
        var raw = (input ?? JumpLineText ?? string.Empty).Trim();
        var totalLines = EditorTextOperations.CountLines(Text);
        if (!int.TryParse(raw, out var line) || line < 1)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.invalid_line_number_format", totalLines);
            return false;
        }
        var index = EditorTextOperations.GetLineStartIndex(Text, line);
        if (index < 0)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.line_number_out_of_range_format", totalLines);
            return false;
        }
        CaretIndex = index;
        SelectionStart = index;
        SelectionEnd = index;
        CaretRequested?.Invoke(index);
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.jumped_to_line_status_format", line);
        return true;
    }

    [RelayCommand]
    private void JumpToLine() => JumpToLineNumber(JumpLineText);

    public void IndentSelection(bool outdent = false)
    {
        if (IsEditorReadOnly) return;
        var start = SelectionEnd > SelectionStart ? SelectionStart : CaretIndex;
        var end = SelectionEnd > SelectionStart ? SelectionEnd : CaretIndex;
        ApplyLineChange(EditorTextOperations.IndentSelection(Text, start, end, 4, outdent, _indentUnit),
            outdent ? Localization.TCurrent("i18n.file_editor.outdent_status") : Localization.TCurrent("i18n.file_editor.indent_status"));
    }

    public void OutdentSelection() => IndentSelection(outdent: true);

    public bool InsertNewLineWithAutoIndent()
    {
        if (IsEditorReadOnly) return false;
        var start = Math.Min(SelectionStart, SelectionEnd);
        var end = Math.Max(SelectionStart, SelectionEnd);
        if (start == end)
        {
            start = CaretIndex;
            end = CaretIndex;
        }
        ApplyLineChange(EditorTextOperations.InsertNewLineWithIndent(
            Text, start, end, 4, _detected.NewLine, IsJson, _indentUnit), string.Empty);
        return true;
    }

    public bool TryInsertPaired(char opening, char closing)
    {
        if (IsEditorReadOnly) return false;
        ErrorMessage = string.Empty;
        if (SelectionEnd > SelectionStart)
        {
            var start = Math.Clamp(SelectionStart, 0, Text.Length);
            var end = Math.Clamp(SelectionEnd, 0, Text.Length);
            if (end <= start) return false;
            var selected = Text[start..end];
            Text = Text[..start] + opening + selected + closing + Text[end..];
            var newStart = start + 1;
            var newEnd = newStart + selected.Length;
            CaretIndex = newEnd;
            SelectionStart = newStart;
            SelectionEnd = newEnd;
            SelectRequested?.Invoke(newStart, selected.Length);
            StatusMessage = Localization.FormatCurrent("i18n.file_editor.wrapped_selection_status_format", opening, closing);
            return true;
        }
        var index = Math.Clamp(CaretIndex, 0, Text.Length);
        Text = Text.Insert(index, new string([opening, closing]));
        var caret = index + 1;
        CaretIndex = caret;
        SelectionStart = caret;
        SelectionEnd = caret;
        CaretRequested?.Invoke(caret);
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.inserted_pair_status_format", opening, closing);
        return true;
    }

    public bool TrySkipClosing(char closing)
    {
        if (IsEditorReadOnly || SelectionStart != SelectionEnd) return false;
        var index = Math.Clamp(CaretIndex, 0, Text.Length);
        if (index >= Text.Length || Text[index] != closing) return false;
        var caret = index + 1;
        CaretIndex = caret;
        SelectionStart = caret;
        SelectionEnd = caret;
        CaretRequested?.Invoke(caret);
        return true;
    }

    public bool TryBackspacePair()
    {
        if (IsEditorReadOnly || SelectionStart != SelectionEnd) return false;
        var index = Math.Clamp(CaretIndex, 0, Text.Length);
        if (index <= 0 || index >= Text.Length) return false;
        var opening = Text[index - 1];
        var closing = Text[index];
        if (!EditorTextOperations.IsMatchingPair(opening, closing)) return false;
        Text = Text.Remove(index - 1, 2);
        var caret = index - 1;
        CaretIndex = caret;
        SelectionStart = caret;
        SelectionEnd = caret;
        CaretRequested?.Invoke(caret);
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.deleted_pair_status_format", opening, closing);
        return true;
    }

    [RelayCommand]
    private void FormatJson() => FormatJsonCore();

    [RelayCommand]
    private void FormatDocument()
    {
        if (IsJson)
        {
            FormatJsonCore();
            return;
        }
        if (IsXml)
        {
            FormatXmlCore();
            return;
        }
        if (IsYaml || IsToml || IsCss || IsSql)
        {
            FormatStructuredCore();
            return;
        }
        if (!IsBraceFormattable)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.format_unsupported");
            return;
        }
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_format");
            return;
        }
        ErrorMessage = string.Empty;
        var formatted = EditorTextOperations.FormatIndentation(Text, 4);
        if (string.Equals(formatted, Text, StringComparison.Ordinal))
        {
            StatusMessage = Localization.TCurrent("i18n.file_editor.indent_already_formatted");
            return;
        }
        Text = formatted;
        _findCursor = 0;
        StatusMessage = Localization.TCurrent("i18n.file_editor.indent_formatted_status");
    }

    private void FormatStructuredCore()
    {
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_format");
            return;
        }
        bool ok;
        string formatted, error;
        string label;
        if (IsYaml) { ok = EditorTextOperations.TryFormatYaml(Text, out formatted, out error); label = "YAML"; }
        else if (IsToml) { ok = EditorTextOperations.TryFormatToml(Text, out formatted, out error); label = "TOML"; }
        else if (IsCss) { ok = EditorTextOperations.TryFormatCss(Text, out formatted, out error); label = "CSS"; }
        else { ok = EditorTextOperations.TryFormatSql(Text, out formatted, out error); label = "SQL"; }
        if (!ok) { ErrorMessage = error; return; }
        ErrorMessage = string.Empty;
        if (string.Equals(formatted, Text, StringComparison.Ordinal)) { StatusMessage = Localization.FormatCurrent("i18n.file_editor.structured_format_normalized_format", label); return; }
        Text = formatted;
        _findCursor = 0;
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.structured_formatted_format", label);
    }

    private void FormatJsonCore()
    {
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_format");
            return;
        }
        if (!EditorTextOperations.TryFormatJson(Text, out var formatted, out var error))
        {
            ErrorMessage = error;
            return;
        }
        ErrorMessage = string.Empty;
        Text = formatted;
        _findCursor = 0;
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.structured_formatted_format", "JSON");
    }

    private void FormatXmlCore()
    {
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_format");
            return;
        }
        if (!EditorTextOperations.TryFormatXml(Text, out var formatted, out var error))
        {
            ErrorMessage = error;
            return;
        }
        ErrorMessage = string.Empty;
        Text = formatted;
        _findCursor = 0;
        StatusMessage = Localization.FormatCurrent("i18n.file_editor.structured_formatted_format", "XML");
    }

    [RelayCommand]
    private void DuplicateLine()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.DuplicateLine(Text, CaretIndex), Localization.TCurrent("i18n.file_editor.duplicated_line_status"));
    }

    [RelayCommand]
    private void DeleteLine()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.DeleteLine(Text, CaretIndex), Localization.TCurrent("i18n.file_editor.deleted_line_status"));
    }

    [RelayCommand]
    private void MoveLineUp()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.MoveLine(Text, CaretIndex, -1), Localization.TCurrent("i18n.file_editor.moved_line_up_status"));
    }

    [RelayCommand]
    private void MoveLineDown()
    {
        if (IsReadOnly) return;
        ApplyLineChange(EditorTextOperations.MoveLine(Text, CaretIndex, 1), Localization.TCurrent("i18n.file_editor.moved_line_down_status"));
    }

    [RelayCommand]
    private void ToggleComment()
    {
        if (IsReadOnly) return;
        var start = SelectionEnd > SelectionStart ? SelectionStart : CaretIndex;
        var end = SelectionEnd > SelectionStart ? SelectionEnd : CaretIndex;
        ApplyLineChange(EditorTextOperations.ToggleComment(Text, start, end, CommentPrefix), Localization.TCurrent("i18n.file_editor.toggled_comment_status"));
    }

    private void ApplyLineChange(EditorTextChange change, string status)
    {
        ErrorMessage = string.Empty;
        Text = change.Text;
        CaretIndex = Math.Clamp(change.CaretIndex, 0, Text.Length);
        SelectionStart = Math.Clamp(change.SelectionStart ?? change.CaretIndex, 0, Text.Length);
        SelectionEnd = Math.Clamp(change.SelectionEnd ?? change.CaretIndex, SelectionStart, Text.Length);
        if (SelectionStart != SelectionEnd)
            SelectRequested?.Invoke(SelectionStart, SelectionEnd - SelectionStart);
        else
            CaretRequested?.Invoke(CaretIndex);
        StatusMessage = status;
    }

    public string ResolveMarkdownResourcePath(string url) => MarkdownDocumentResources.ResolveImagePath(_backend, FilePath, url);

    public Task<ImagePreviewData> LoadMarkdownImageAsync(string url, CancellationToken cancellationToken = default) =>
        ImagePreviewService.LoadPathAsync(_backend, ResolveMarkdownResourcePath(url), cancellationToken);

    public Task<ExternalEditorSession> StageExternalAsync(CancellationToken cancellationToken = default) =>
        ExternalEditorSession.StageAsync(_backend, _entry, cancellationToken);

    public async Task<bool> StartExternalEditAsync(string choice, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_external_edit");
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
            StatusMessage = Localization.FormatCurrent("i18n.file_editor.external_editor_started_format", choice.Trim());
            _ = MonitorExternalAsync(session, _externalCts.Token);
            return true;
        }
        catch (Exception ex)
        {
            StopExternalEdit();
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.external_edit_start_failed_format", ex.Message);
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
                    ErrorMessage = Localization.FormatCurrent("i18n.file_editor.external_edit_conflict_format", result.Message);
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.external_edit_monitor_failed_format", ex.Message);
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

    private void ScheduleAutoDiffCheck()
    {
        try { _autoDiffCts?.Cancel(); _autoDiffCts?.Dispose(); } catch (Exception) { }
        var cts = new CancellationTokenSource();
        _autoDiffCts = cts;
        var context = _uiContext;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AutoDiffDebounceMs, cts.Token);
                if (cts.Token.IsCancellationRequested) return;
                if (context is not null)
                    context.Post(_ => _ = CheckDiskDiffAsync(cts.Token), null);
                else
                    await CheckDiskDiffAsync(cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        });
    }

    /// <summary>Compares the current draft with the file on disk (used by debounced auto diff and tests).</summary>
    public async Task CheckDiskDiffAsync(CancellationToken cancellationToken = default)
    {
        if (_detected.IsBinary || string.IsNullOrEmpty(_originalHash)) return;
        IsAutoDiffChecking = true;
        var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-autodiff-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _backend.DownloadAsync(_entry.FullPath, temp, null, cancellationToken);
            var bytes = await File.ReadAllBytesAsync(temp, cancellationToken);
            var detected = TextFileCodec.Detect(bytes);
            if (detected.IsBinary) return;
            var diskText = TextFileCodec.DecodeText(bytes, detected);
            if (string.Equals(diskText, _savedText, StringComparison.Ordinal))
            {
                HasDiskChanges = false;
                AutoDiffStatus = string.Empty;
                return;
            }
            var diff = TextDiffService.Compute(Text, diskText);
            HasDiskChanges = true;
            AutoDiffStatus = diff.Error is not null
                ? Localization.FormatCurrent("i18n.file_editor.disk_changed_with_error_format", diff.Error)
                : Localization.FormatCurrent("i18n.file_editor.disk_changed_status_format", diff.Added, diff.Removed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            HasDiskChanges = false;
            AutoDiffStatus = Localization.FormatCurrent("i18n.file_editor.auto_diff_failed_format", ex.Message);
        }
        finally
        {
            IsAutoDiffChecking = false;
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    [RelayCommand]
    public async Task AutoMergeFromDiskAsync()
    {
        ErrorMessage = string.Empty;
        if (_detected.IsBinary) { ErrorMessage = Localization.TCurrent("i18n.file_editor.binary_cannot_auto_merge"); return; }
        if (IsReadOnly) { ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_merge"); return; }
        var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-merge-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _backend.DownloadAsync(_entry.FullPath, temp, null);
            var bytes = await File.ReadAllBytesAsync(temp);
            var detected = TextFileCodec.Detect(bytes);
            if (detected.IsBinary) { ErrorMessage = Localization.TCurrent("i18n.file_editor.disk_binary_cannot_merge"); return; }
            var diskText = TextFileCodec.DecodeText(bytes, detected);
            var baseline = _savedText;
            var merge = ConflictMergeService.ThreeWayMerge(baseline, Text, diskText);
            _originalHash = Convert.ToHexString(SHA256.HashData(bytes));
            _savedText = diskText;
            Text = merge.Merged;
            HasDiskChanges = false;
            AutoDiffStatus = string.Empty;
            StatusMessage = merge.Conflicts > 0
                ? Localization.FormatCurrent("i18n.file_editor.auto_merge_conflicts_status_format", merge.Conflicts)
                : Localization.TCurrent("i18n.file_editor.auto_merged_clean_status");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.auto_merge_failed_format", ex.Message);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    [RelayCommand]
    public async Task CompareWithDiskAsync()
    {
        ErrorMessage = string.Empty;
        if (_detected.IsBinary)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.binary_cannot_compare_text");
            return;
        }
        if (IsReadOnly)
        {
            ErrorMessage = Localization.TCurrent("i18n.file_editor.read_only_cannot_compare");
            return;
        }
        var temp = Path.Combine(Path.GetTempPath(), "attoy-editor-diff-" + Guid.NewGuid().ToString("N"));
        try
        {
            await _backend.DownloadAsync(_entry.FullPath, temp, null);
            var length = new FileInfo(temp).Length;
            if (length > TextDiffService.MaxBytes)
            {
                ErrorMessage = Localization.FormatCurrent("i18n.file_editor.diff_too_large_kib_format", TextDiffService.MaxBytes / 1024);
                return;
            }
            var bytes = await File.ReadAllBytesAsync(temp);
            var detected = TextFileCodec.Detect(bytes);
            if (detected.IsBinary)
            {
                ErrorMessage = Localization.TCurrent("i18n.file_editor.disk_binary_cannot_compare");
                return;
            }
            var diskText = TextFileCodec.DecodeText(bytes, detected);
            var diff = TextDiffService.Compute(diskText, Text);
            if (diff.Truncated)
            {
                ErrorMessage = diff.Error ?? Localization.TCurrent("i18n.file_editor.diff_too_large");
                return;
            }
            StatusMessage = Localization.FormatCurrent("i18n.file_editor.compare_with_disk_status_format", diff.Added, diff.Removed);
            DiffRequested?.Invoke(diff);
        }
        catch (Exception ex)
        {
            ErrorMessage = Localization.FormatCurrent("i18n.file_editor.compare_diff_failed_format", ex.Message);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
