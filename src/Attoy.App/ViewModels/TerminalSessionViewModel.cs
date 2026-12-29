using System.Text;
using Attoy.App.Services;
using Attoy.Core.Triggers;
using Attoy.Core.Identities;
using Attoy.Terminal;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.ViewModels;

public sealed partial class TerminalCommandBlock : ObservableObject
{
    private readonly int _outputLineCount;
    private readonly int _outputLength;

    public TerminalCommandBlock(string command, string output, int? exitCode, DateTimeOffset completedAt)
    {
        Command = command ?? string.Empty;
        Output = output ?? string.Empty;
        ExitCode = exitCode;
        CompletedAt = completedAt;
        _outputLength = Output.Length;
        _outputLineCount = Output.Length == 0 ? 0 : Output.Count(ch => ch == '\n') + 1;
    }

    public string Command { get; }
    public string Output { get; }
    public int? ExitCode { get; }
    public DateTimeOffset CompletedAt { get; }
    [ObservableProperty] private bool _isExpanded = true;

    public string ExitLabel => ExitCode is null ? string.Empty : ExitCode == 0 ? "成功" : $"退出码 {ExitCode}";
    public string TimeLabel => CompletedAt.ToLocalTime().ToString("HH:mm:ss");
    public string Header => string.IsNullOrEmpty(Command) ? TimeLabel : $"{Command}    {TimeLabel} {ExitLabel}";
    public string StatusGlyph => ExitCode is null ? "●" : ExitCode == 0 ? "✓" : "✗";
    public IBrush StatusBrush => ExitCode is null ? Brushes.Gray : ExitCode == 0 ? Brushes.ForestGreen : Brushes.Crimson;
    public string ToggleLabel => IsExpanded ? "折叠" : "展开";
    public bool HasOutput => _outputLength > 0;
    public string OutputSummary => _outputLength == 0 ? "无输出" : $"{_outputLength} 字符 · {_outputLineCount} 行";

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ToggleLabel));

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>Base for pages that render an interactive terminal session.</summary>
public abstract partial class TerminalSessionViewModel : PageViewModel
{
    private readonly SynchronizationContext? _ui;
    private readonly StringBuilder _inputLine = new();
    private readonly StringBuilder _currentBlockOutput = new();
    private readonly List<TerminalCommandBlock> _commandBlocks = [];
    private readonly object _blockSync = new();
    private string _lastSubmittedCommand = string.Empty;
    private string _activeCommand = string.Empty;
    private bool _capturingCommandBlock;
    private string? _pendingStartOutput;
    private readonly StringBuilder _outputTail = new();
    private bool _promptPending;
    private DateTimeOffset? _inputSentAt;
    private int? _latencyMs;
    private bool _hasReceivedOutput;
    [ObservableProperty] private bool _showLatency;
    private TerminalOutputLogger? _outputLogger;
    private AsciicastRecorder? _recorder;
    private readonly Decoder _outputDecoder = Encoding.UTF8.GetDecoder();

    protected TerminalSessionViewModel(TerminalPreferences? preferences = null)
    {
        _ui = SynchronizationContext.Current;
        _preferences = preferences ?? TerminalPreferences.Default;
        Engine = new TerminalEmulator(80, 24, _preferences.ScrollbackLines);
        Engine.Bell += () => BellRequested?.Invoke();
        Engine.DirectoryChanged += directory => DirectoryChanged?.Invoke(directory);
        Engine.CommandStarted += OnCommandBlockStarted;
        Engine.CommandFinished += OnCommandBlockFinished;
        Engine.InlineImagesChanged += NotifyRedraw;
    }

    public event Action? BellRequested;
    public event Action<string>? DirectoryChanged;

    /// <summary>Optional workspace input router used for split-pane broadcast.</summary>
    public Func<TerminalSessionViewModel, byte[], Task>? InputRouter { get; set; }

    public Task SendRoutedInputAsync(byte[] data) =>
        InputRouter is { } router ? router(this, data) : SendInputAsync(data);

    public TerminalEmulator Engine { get; }
    public string SessionKey { get; } = Guid.NewGuid().ToString("N");
    public string CurrentInputLine => _inputLine.ToString();
    public virtual string? HostLabelForAutofill => null;
    public virtual string? HostIdForTrigger => null;
    public virtual string? HostGroupForAutofill => null;
    public virtual string? HostUserForAutofill => null;
    public event Action<string>? PasswordPromptDetected;
    public event Action<TriggerFiring>? TriggerFired;
    [ObservableProperty] private TriggerEngine? _triggerEngine;
    public event Action<TerminalCommandBlock>? CommandBlockCompleted;
    public event Action? OutputProduced;
    public event Action<TerminalSessionViewModel>? SessionEnded;
    public int? LastExitCode { get; private set; }
    public event Action<int?>? CommandCompleted;
    public bool HasCommandBlocks
    {
        get { lock (_blockSync) return _commandBlocks.Count > 0; }
    }
    [ObservableProperty] private bool _isCommandBlockPanelOpen;
    [ObservableProperty] private TerminalCommandBlock? _selectedCommandBlock;
    public void ClearCommandBlocks()
    {
        lock (_blockSync) _commandBlocks.Clear();
        SelectedCommandBlock = null;
        OnPropertyChanged(nameof(CommandBlocks));
        OnPropertyChanged(nameof(HasCommandBlocks));
    }

    public void CollapseAllCommandBlocks()
    {
        foreach (var block in CommandBlocks) block.IsExpanded = false;
    }

    public void ExpandAllCommandBlocks()
    {
        foreach (var block in CommandBlocks) block.IsExpanded = true;
    }
    /// <summary>Raised when the user submits a command line (used for optional local input audit).</summary>
    public event Action<string>? CommandSubmitted;
    public IReadOnlyList<TerminalCommandBlock> CommandBlocks
    {
        get { lock (_blockSync) return _commandBlocks.ToList(); }
    }
    public TerminalCommandBlock? LastCommandBlock
    {
        get { lock (_blockSync) return _commandBlocks.Count == 0 ? null : _commandBlocks[^1]; }
    }

    protected void TrackInput(byte[] data)
    {
        if (data.Length == 0) return;
        _promptPending = false;
        if (data.Any(b => b is (byte)'\r' or (byte)'\n')) _outputTail.Clear();
        if (data.Any(b => b == 0x1b)) return; // ignore escape sequences/arrows for the simple input line tracker
        var text = Encoding.UTF8.GetString(data);
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n')
            {
                if (_inputLine.Length > 0)
                {
                    _lastSubmittedCommand = _inputLine.ToString();
                    CommandSubmitted?.Invoke(_lastSubmittedCommand);
                    _inputLine.Clear();
                }
                continue;
            }
            if (ch == '\u0003' || ch == '\u0015') { _inputLine.Clear(); continue; }
            if (ch == '\b' || ch == '\u007f')
            {
                if (_inputLine.Length > 0) _inputLine.Length--;
                continue;
            }
            if (!char.IsControl(ch)) _inputLine.Append(ch);
        }
    }

    private void OnCommandBlockStarted()
    {
        _activeCommand = string.IsNullOrEmpty(_lastSubmittedCommand) ? _inputLine.ToString().Trim() : _lastSubmittedCommand.Trim();
        _lastSubmittedCommand = string.Empty;
        _currentBlockOutput.Clear();
        if (_pendingStartOutput is not null)
        {
            _currentBlockOutput.Append(_pendingStartOutput);
            _pendingStartOutput = null;
        }
        _capturingCommandBlock = true;
    }

    private void OnCommandBlockFinished(int? exitCode)
    {
        CommandCompleted?.Invoke(exitCode);
        if (!_capturingCommandBlock) return;
        _capturingCommandBlock = false;
        var output = TerminalOutputLogger.StripAnsi(_currentBlockOutput.ToString()).TrimEnd();
        _currentBlockOutput.Clear();
        var block = new TerminalCommandBlock(_activeCommand, output, exitCode, DateTimeOffset.Now);
        lock (_blockSync)
        {
            _commandBlocks.Add(block);
            if (_commandBlocks.Count > 100) _commandBlocks.RemoveAt(0);
        }
        _activeCommand = string.Empty;
        OnPropertyChanged(nameof(CommandBlocks));
        OnPropertyChanged(nameof(HasCommandBlocks));
        SelectedCommandBlock ??= block;
        CommandBlockCompleted?.Invoke(block);
    }

    public void StartOutputLogging(string path, long maxBytes = 4 * 1024 * 1024, bool timestamp = false, int keepFiles = 4)
    {
        if (IsSensitive) return;
        StopOutputLogging();
        _outputLogger = new TerminalOutputLogger(path, maxBytes, timestamp, keepFiles);
        OutputLogPath = path;
        IsOutputLogging = true;
    }

    public void StopOutputLogging()
    {
        try { _outputLogger?.Dispose(); } catch (Exception) { }
        _outputLogger = null;
        IsOutputLogging = false;
    }

    public void StartRecording(string path)
    {
        if (IsSensitive) return;
        StopRecording();
        _recorder = new AsciicastRecorder(path, Engine.Columns, Engine.Rows, Title);
        RecordingPath = path;
        IsRecording = true;
    }

    public void StopRecording()
    {
        try { _recorder?.Dispose(); } catch (Exception) { }
        _recorder = null;
        IsRecording = false;
    }

    protected void RecordResize(int columns, int rows)
    {
        try { _recorder?.WriteResize(columns, rows); } catch (Exception) { }
    }

    [ObservableProperty] private TerminalHighlighter? _highlighter;
    [ObservableProperty] private bool _isOutputLogging;
    [ObservableProperty] private string _outputLogPath = string.Empty;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _recordingPath = string.Empty;

    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;
    [ObservableProperty] private TerminalPreferences _preferences;
    [ObservableProperty] private string? _customTitle;

    partial void OnPreferencesChanged(TerminalPreferences value)
    {
        Engine.SetScrollbackLimit(value.ScrollbackLines);
        NotifyRedraw();
    }

    partial void OnCustomTitleChanged(string? value) => OnPropertyChanged(nameof(Title));

    public virtual bool IsSensitive => false;
    public virtual bool IsDisconnected => false;
    public bool HasReceivedOutput => _hasReceivedOutput;
    public bool IsWaitingForOutput => !_hasReceivedOutput;
    public int? LatencyMs => _latencyMs;
    public string LatencyText => ShowLatency && _latencyMs is { } ms ? $"{ms} ms" : string.Empty;
    public IBrush StatusLightBrush => IsDisconnected ? Brushes.Crimson : _hasReceivedOutput ? Brushes.ForestGreen : Brushes.Goldenrod;
    public string StatusLightTooltip => IsDisconnected ? "连接已断开" : _hasReceivedOutput ? "已收到输出" : "等待首输出";

    partial void OnShowLatencyChanged(bool value) => OnPropertyChanged(nameof(LatencyText));

    protected void NoteInputSent()
    {
        _inputSentAt = DateTimeOffset.UtcNow;
    }

    protected void NotifySessionEnded(int? exitCode = null)
    {
        LastExitCode = exitCode;
        SessionEnded?.Invoke(this);
    }
    public virtual bool CanReconnect => false;
    public virtual bool CanCancel => false;
    public virtual bool NeedsCloseConfirmation => false;
    public virtual string ConnectionLog => string.Empty;
    public virtual bool CanExportDiagnostics => false;
    public virtual Task ExportDiagnosticsAsync(string path) => Task.CompletedTask;
    public virtual Task ReconnectAsync() => Task.CompletedTask;
    public virtual void CancelConnect() { }
    public virtual void ReportFontSizeChanged(double size)
    {
        if (Math.Abs(Preferences.FontSize - size) < 0.01) return;
        UserFontSizeChanged?.Invoke(size);
    }
    public event Action<double>? UserFontSizeChanged;

    /// <summary>Creates another session with the same target/settings (used by duplicate/split).</summary>
    public virtual TerminalSessionViewModel? DuplicateSession() => null;

    public void Rename(string? name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        CustomTitle = trimmed;
    }

    protected void NotifyConnectionControls()
    {
        OnPropertyChanged(nameof(CanReconnect));
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>Raised on the UI thread after output was fed into the emulator.</summary>
    public event Action? RedrawRequested;

    public abstract Task StartAsync();
    public abstract Task SendInputAsync(byte[] data);
    public abstract void Resize(int columns, int rows);
    public abstract void Close();

    protected void Post(Action action)
    {
        if (_ui is null) action();
        else _ui.Post(_ => action(), null);
    }

    protected void FeedAndRedraw(byte[] chunk)
    {
        var wasCapturing = _capturingCommandBlock;
        var chunkText = chunk.Length > 0 ? Encoding.UTF8.GetString(chunk) : string.Empty;
        if (wasCapturing && chunkText.Length > 0)
            _currentBlockOutput.Append(chunkText);
        else if (!wasCapturing && chunkText.Length > 0)
        {
            var marker = chunkText.IndexOf("\x1b]133;C", StringComparison.Ordinal);
            if (marker >= 0)
            {
                var terminator = chunkText.IndexOf('\x07', marker);
                var stTerminator = chunkText.IndexOf("\x1b\\", marker, StringComparison.Ordinal);
                var end = terminator >= 0 && (stTerminator < 0 || terminator < stTerminator) ? terminator
                    : stTerminator >= 0 ? stTerminator + 1 : marker + 6;
                _pendingStartOutput = end + 1 <= chunkText.Length ? chunkText[(end + 1)..] : string.Empty;
            }
        }
        Engine.Feed(chunk);
        _pendingStartOutput = null;
        if (_outputLogger is not null && chunk.Length > 0)
        {
            try
            {
                var chars = new char[Encoding.UTF8.GetMaxCharCount(chunk.Length)];
                var count = _outputDecoder.GetChars(chunk, 0, chunk.Length, chars, 0);
                if (count > 0) _outputLogger.Append(new string(chars, 0, count));
            }
            catch (Exception) { }
        }
        if (_recorder is not null && chunk.Length > 0)
        {
            try { _recorder.WriteOutput(chunk); } catch (Exception) { }
        }
        if (chunkText.Length > 0)
        {
            if (!_hasReceivedOutput)
            {
                _hasReceivedOutput = true;
                OnPropertyChanged(nameof(HasReceivedOutput));
                OnPropertyChanged(nameof(IsWaitingForOutput));
                OnPropertyChanged(nameof(StatusLightBrush));
                OnPropertyChanged(nameof(StatusLightTooltip));
            }
            if (_inputSentAt is { } sent)
            {
                _inputSentAt = null;
                _latencyMs = (int)Math.Clamp((DateTimeOffset.UtcNow - sent).TotalMilliseconds, 0, 999999);
                OnPropertyChanged(nameof(LatencyMs));
                OnPropertyChanged(nameof(LatencyText));
            }
            OutputProduced?.Invoke();
            _outputTail.Append(chunkText);
            if (_outputTail.Length > 2000) _outputTail.Remove(0, _outputTail.Length - 2000);
            if (!_promptPending && LoginPromptText.IsPasswordPrompt(_outputTail.ToString()))
            {
                _promptPending = true;
                var promptLine = LoginPromptText.ExtractPromptLine(_outputTail.ToString()) ?? _outputTail.ToString();
                PasswordPromptDetected?.Invoke(promptLine);
            }
        }
        if (TriggerEngine is { HasRules: true } && chunkText.Length > 0)
        {
            try
            {
                var plain = TerminalOutputLogger.StripAnsi(chunkText);
                foreach (var firing in TriggerEngine.Process(SessionKey, plain, hostId: HostIdForTrigger, hostGroup: HostGroupForAutofill))
                    TriggerFired?.Invoke(firing);
            }
            catch (Exception) { }
        }
        var responses = Engine.TakeResponses();
        if (responses.Length > 0) _ = SendInputAsync(responses);
        NotifyRedraw();
    }

    protected void NotifyRedraw() => RedrawRequested?.Invoke();
}
