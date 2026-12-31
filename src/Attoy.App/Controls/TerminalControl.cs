using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Automation.Peers;
using Avalonia.Automation;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Attoy.App.Views;
using Attoy.App.Services;
using Attoy.Terminal;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.Controls;

/// <summary>
/// Self-drawn terminal surface: renders the emulator grid with styles/colors,
/// scrollback viewport, text selection, clipboard copy/paste and keyboard input.
/// </summary>
public sealed class TerminalControl : Control
{
    private const int WheelLinesPerNotch = 3;
    private static readonly FontFamily MonoFamily =
        new("Menlo, Monaco, Consolas, DejaVu Sans Mono, Liberation Mono, monospace");
    private double _fontSize = 13;
    private string _fontFamilyName = string.Empty;
    private FontFamily _fontFamily = MonoFamily;
    private Typeface _regularTypeface = new(MonoFamily, FontStyle.Normal, FontWeight.Normal);
    private Typeface _boldTypeface = new(MonoFamily, FontStyle.Normal, FontWeight.Bold);
    private Typeface _italicTypeface = new(MonoFamily, FontStyle.Italic, FontWeight.Normal);
    private Typeface _boldItalicTypeface = new(MonoFamily, FontStyle.Italic, FontWeight.Bold);
    private bool _copyOnSelect;
    private bool _rightClickPaste;
    private string _clipboardPolicy = "ask";

    private static readonly Dictionary<uint, IBrush> BrushCache = [];
    private static readonly HashSet<char> DefaultWordDelimiters = [' ', '\t', '(', ')', '[', ']', '{', '}', '\'', '"', ',', ';', '|'];
    private HashSet<char> _wordDelimiters = new(DefaultWordDelimiters);
    private bool _ligatures = true;
    private string _cursorTrail = "off";
    private readonly List<(int Row, int Col, int Alpha)> _trail = [];
    private int _lastCursorRow = -1, _lastCursorCol = -1;
    private string _inlineSuggestion = string.Empty;
    private string _predictedText = string.Empty;
    private int _contextBlockIndex = -1;
    private MenuItem? _collapseBlockItem;
    private MenuItem? _copyBlockCommandItem;
    private MenuItem? _copyBlockOutputItem;
    public Func<int, string?>? BlockCommandProvider { get; set; }
    public Func<int, string?>? BlockOutputProvider { get; set; }

    private TerminalEmulator? _terminal;
    private double _cellWidth;
    private double _cellHeight;
    private double _textOffsetY;
    private int _lastCols;
    private int _lastRows;
    private int _scrollOffset;
    private TerminalSelection? _selection;
    private bool _selecting;
    private int _anchorRow;
    private int _anchorColumn;
    private bool _lastAlternateScreen;
    private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;
    private IReadOnlyList<TerminalMatch> _searchMatches = [];
    private int _searchIndex = -1;
    private bool _searchCaseSensitive;
    private bool _searchRegex;
    private bool _searchWholeWord;
    private string _searchQuery = string.Empty;
    private bool _mouseButtonDown;
    private int _mouseButton;
    private (int Col, int Row) _lastMouseCell = (-1, -1);
    private readonly TerminalTextInputClient _imeClient;
    private string _preeditText = string.Empty;
    private double _padding = 4;
    private double _lineHeightFactor = 1.0;
    private string _cursorShape = "block";
    private bool _cursorBlink;
    private bool _intenseBold = true;
    private bool _cursorOn = true;
    private DispatcherTimer? _blinkTimer;
    private double _backgroundOpacity = 1.0;
    private double _backgroundBlur;
    private string _backgroundImagePath = string.Empty;
    private Bitmap? _backgroundImage;
    private bool _forceCursorStyle;
    private string? _contextLink;
    private MenuItem? _openLinkItem;
    private MenuItem? _locateLinkItem;
    private MenuItem? _downloadLinkItem;
    private MenuItem? _encodingMenu;
    private readonly List<(string Text, int? Row)> _triggerHighlights = [];
    private TerminalHighlighter _highlighter = TerminalHighlighter.Empty;
    private bool _inputCompatibilityEnabled = true;
    private bool _autoDetectLinks = true;

    public TerminalControl()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusAdorner = null;
        AutomationProperties.SetName(this, "Terminal");
        _imeClient = new TerminalTextInputClient(this);
        TextInputMethodClientRequested += (_, args) => args.Client = _imeClient;
    }

    private void RefreshEncodingMenu()
    {
        if (_encodingMenu is null) return;
        var setter = EncodingSetter;
        var options = EncodingOptionsProvider?.Invoke() ?? [];
        _encodingMenu.IsVisible = setter is not null && options.Count > 0;
        _encodingMenu.Items.Clear();
        if (!_encodingMenu.IsVisible) return;
        var current = EncodingNameProvider?.Invoke() ?? string.Empty;
        foreach (var option in options)
        {
            var name = option;
            var item = new MenuItem { Header = name, IsChecked = string.Equals(name, current, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => setter!(name);
            _encodingMenu.Items.Add(item);
        }
    }

    private void EnsureContextMenu()
    {
        var menu = new ContextMenu();
        var copyItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.copy") };
        copyItem.Click += (_, _) => _ = CopySelectionAsync();
        var pasteItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.paste") };
        pasteItem.Click += (_, _) => _ = PasteFromClipboardAsync();
        var selectAllItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.select_all") };
        selectAllItem.Click += (_, _) => SelectAll();
        var clearItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.clear_selection") };
        clearItem.Click += (_, _) => ClearSelection();
        _openLinkItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.open_link"), IsVisible = false };
        _openLinkItem.Click += (_, _) => { if (_contextLink is { } link) _ = OpenLinkAsync(link); };
        _locateLinkItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.locate_in_files"), IsVisible = false };
        _locateLinkItem.Click += (_, _) => { if (_contextLink is { } link && RemoteFileLocator is not null) _ = RemoteFileLocator(link); };
        _downloadLinkItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.download_remote"), IsVisible = false };
        _downloadLinkItem.Click += (_, _) => { if (_contextLink is { } link && DownloadLinkHandler is not null) _ = DownloadLinkHandler(link); };
        _encodingMenu = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.encoding_menu"), IsVisible = false };
        menu.Items.Add(_openLinkItem);
        menu.Items.Add(_locateLinkItem);
        menu.Items.Add(_downloadLinkItem);
        menu.Items.Add(_encodingMenu);
        _collapseBlockItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.toggle_block"), IsVisible = false };
        _collapseBlockItem.Click += (_, _) =>
        {
            if (_terminal is null || _contextBlockIndex < 0) return;
            var collapsed = !_terminal.IsCommandBlockCollapsed(_contextBlockIndex);
            _terminal.CollapseCommandBlock(_contextBlockIndex, collapsed);
            if (_searchQuery.Length > 0)
                SetSearch(_searchQuery, _searchCaseSensitive, _searchRegex, _searchWholeWord);
            InvalidateVisual();
        };
        _copyBlockCommandItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.copy_block_command"), IsVisible = false };
        _copyBlockCommandItem.Click += (_, _) =>
        {
            if (_contextBlockIndex < 0 || BlockCommandProvider?.Invoke(_contextBlockIndex) is not { Length: > 0 } command) return;
            _ = SetClipboardTextAsync(command);
        };
        _copyBlockOutputItem = new MenuItem { Header = Attoy.App.Services.Localization.TCurrent("terminal.menu.copy_block_output"), IsVisible = false };
        _copyBlockOutputItem.Click += (_, _) =>
        {
            if (_contextBlockIndex < 0 || BlockOutputProvider?.Invoke(_contextBlockIndex) is not { Length: > 0 } output) return;
            _ = SetClipboardTextAsync(output);
        };
        menu.Items.Add(_collapseBlockItem);
        menu.Items.Add(_copyBlockCommandItem);
        menu.Items.Add(_copyBlockOutputItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(copyItem);
        menu.Items.Add(pasteItem);
        menu.Items.Add(selectAllItem);
        menu.Items.Add(clearItem);
        ContextMenu = menu;
    }

    public event Action<byte[]>? Input;
    public event Action<int, int>? Resized;
    public event Action? SearchRequested;
    public event Action<string>? SearchStatusChanged;
    public event Action<double>? FontSizeChanged;
    public event Action<int, int>? ScrollChanged;

    /// <summary>Resolves fullwidth/smart-quote input warnings; null disables prompting.</summary>
    public Func<string, IReadOnlyList<InputCompatibilityIssue>, Task<InputCompatibilityChoice>>? CompatibilityResolver { get; set; }
    public bool InputCompatibilityEnabled
    {
        get => _inputCompatibilityEnabled;
        set => _inputCompatibilityEnabled = value;
    }

    /// <summary>Detect HTTP/HTTPS/URI/file-path links under the pointer; OSC 8 links remain active when false.</summary>
    public bool AutoDetectLinks
    {
        get => _autoDetectLinks;
        set
        {
            if (_autoDetectLinks == value) return;
            _autoDetectLinks = value;
            InvalidateVisual();
        }
    }

    /// <summary>Optional workspace hook: returns true when the link was handled (e.g. remote file panel).</summary>
    public Func<string, Task<bool>>? LinkHandler { get; set; }
    public Func<string, Task<bool>>? RemoteFileLocator { get; set; }
    public Func<string, Task>? DownloadLinkHandler { get; set; }
    public Func<IReadOnlyList<string>>? EncodingOptionsProvider { get; set; }
    public Func<string?>? EncodingNameProvider { get; set; }
    public Action<string>? EncodingSetter { get; set; }

    public double FontSize
    {
        get => _fontSize;
        set
        {
            var next = Math.Clamp(value, 6, 48);
            if (Math.Abs(_fontSize - next) < 0.001) return;
            _fontSize = next;
            ResetMetrics();
            FontSizeChanged?.Invoke(next);
        }
    }

    public string FontFamilyName
    {
        get => _fontFamilyName;
        set
        {
            value ??= string.Empty;
            if (_fontFamilyName == value) return;
            _fontFamilyName = value;
            UpdateTypefaces();
            ResetMetrics();
        }
    }

    public bool CopyOnSelect { get => _copyOnSelect; set => _copyOnSelect = value; }
    public bool RightClickPaste { get => _rightClickPaste; set => _rightClickPaste = value; }
    public string WordDelimiterCharacters
    {
        get => new string(_wordDelimiters.OrderBy(ch => ch).ToArray());
        set
        {
            var parsed = new HashSet<char>(DefaultWordDelimiters);
            foreach (var ch in value ?? string.Empty)
                if (!char.IsControl(ch) && ch != '\t') parsed.Add(ch);
            _wordDelimiters = parsed;
        }
    }

    public bool Ligatures
    {
        get => _ligatures;
        set
        {
            if (_ligatures == value) return;
            _ligatures = value;
            ResetMetrics();
            InvalidateVisual();
        }
    }

    public string CursorTrail
    {
        get => _cursorTrail;
        set
        {
            var next = value is "fast" or "smooth" ? value : "off";
            if (_cursorTrail == next) return;
            _cursorTrail = next;
            _trail.Clear();
            InvalidateVisual();
        }
    }

    public string InlineSuggestion
    {
        get => _inlineSuggestion;
        set
        {
            var next = value ?? string.Empty;
            if (_inlineSuggestion == next) return;
            _inlineSuggestion = next;
            InvalidateVisual();
        }
    }

    public string PredictedText
    {
        get => _predictedText;
        set
        {
            var next = value ?? string.Empty;
            if (_predictedText == next) return;
            _predictedText = next;
            InvalidateVisual();
        }
    }

    public double Padding
    {
        get => _padding;
        set
        {
            var next = Math.Clamp(value, 0, 32);
            if (Math.Abs(_padding - next) < 0.001) return;
            _padding = next;
            ResetMetrics();
            _imeClient.NotifyCursorRectangleChanged();
        }
    }

    public double LineHeightFactor
    {
        get => _lineHeightFactor;
        set
        {
            var next = Math.Clamp(value, 0.8, 2.0);
            if (Math.Abs(_lineHeightFactor - next) < 0.001) return;
            _lineHeightFactor = next;
            ResetMetrics();
            _imeClient.NotifyCursorRectangleChanged();
        }
    }

    public string CursorShape
    {
        get => _cursorShape;
        set
        {
            var next = value is "bar" or "underline" ? value : "block";
            if (_cursorShape == next) return;
            _cursorShape = next;
            InvalidateVisual();
        }
    }

    public bool CursorBlink
    {
        get => _cursorBlink;
        set
        {
            if (_cursorBlink == value) return;
            _cursorBlink = value;
            UpdateBlinkTimer();
            InvalidateVisual();
        }
    }

    public bool IntenseBold
    {
        get => _intenseBold;
        set
        {
            if (_intenseBold == value) return;
            _intenseBold = value;
            InvalidateVisual();
        }
    }

    public string ClipboardPolicy
    {
        get => _clipboardPolicy;
        set => _clipboardPolicy = value is "block" or "ask" or "allow" ? value : "ask";
    }

    public double BackgroundOpacity
    {
        get => _backgroundOpacity;
        set
        {
            var next = Math.Clamp(value, 0.2, 1.0);
            if (Math.Abs(_backgroundOpacity - next) < 0.001) return;
            _backgroundOpacity = next;
            InvalidateVisual();
        }
    }

    public string BackgroundImagePath
    {
        get => _backgroundImagePath;
        set
        {
            var next = (value ?? string.Empty).Trim();
            if (_backgroundImagePath == next) return;
            _backgroundImagePath = next;
            ReloadBackgroundImage();
        }
    }

    public double BackgroundBlur
    {
        get => _backgroundBlur;
        set
        {
            var next = Math.Clamp(value, 0, 30);
            if (Math.Abs(_backgroundBlur - next) < 0.001) return;
            _backgroundBlur = next;
            ReloadBackgroundImage();
        }
    }

    public bool ForceCursorStyle
    {
        get => _forceCursorStyle;
        set
        {
            if (_forceCursorStyle == value) return;
            _forceCursorStyle = value;
            UpdateBlinkTimer();
            InvalidateVisual();
        }
    }

    private void ReloadBackgroundImage()
    {
        _backgroundImage?.Dispose();
        _backgroundImage = null;
        if (_backgroundImagePath.Length > 0)
        {
            try
            {
                var source = new Bitmap(_backgroundImagePath);
                if (_backgroundBlur > 0)
                {
                    var width = source.PixelSize.Width;
                    var height = source.PixelSize.Height;
                    var blurred = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                    using (var fb = blurred.Lock())
                    {
                        source.CopyPixels(fb);
                        var bytes = new byte[fb.RowBytes * height];
                        Marshal.Copy(fb.Address, bytes, 0, bytes.Length);
                        ImageBlur.BoxBlurBgra(bytes, width, height, fb.RowBytes, (int)Math.Round(_backgroundBlur));
                        Marshal.Copy(bytes, 0, fb.Address, bytes.Length);
                    }
                    source.Dispose();
                    _backgroundImage = blurred;
                }
                else _backgroundImage = source;
            }
            catch (Exception) { _backgroundImage = null; }
        }
        InvalidateVisual();
    }

    public bool TryAcceptInlineSuggestion()
    {
        if (string.IsNullOrEmpty(_inlineSuggestion) || _terminal is null) return false;
        var suffix = _inlineSuggestion;
        _inlineSuggestion = string.Empty;
        Send(Encoding.UTF8.GetBytes(suffix));
        InvalidateVisual();
        return true;
    }

    public void AddTriggerHighlight(string? text, bool wholeLine)
    {
        if (string.IsNullOrEmpty(text)) return;
        var row = wholeLine && _terminal is not null ? (_scrollOffset == 0 ? _terminal.ScrollbackCount + _terminal.CursorRow : (int?)null) : (int?)null;
        _triggerHighlights.Add((text, row));
        if (_triggerHighlights.Count > 64) _triggerHighlights.RemoveAt(0);
        InvalidateVisual();
    }

    public void ClearTriggerHighlights()
    {
        _triggerHighlights.Clear();
        InvalidateVisual();
    }

    public TerminalHighlighter Highlighter
    {
        get => _highlighter;
        set
        {
            _highlighter = value ?? TerminalHighlighter.Empty;
            InvalidateVisual();
        }
    }

    public int ScrollbackCount => _terminal?.ScrollbackCount ?? 0;
    public int ScrollOffset
    {
        get => _scrollOffset;
        set
        {
            var term = _terminal;
            if (term is null) return;
            var next = Math.Clamp(value, 0, term.ScrollbackCount);
            if (_scrollOffset == next) return;
            _scrollOffset = next;
            ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount);
            InvalidateVisual();
        }
    }

    public TerminalColorScheme ColorScheme
    {
        get => _colorScheme;
        set
        {
            if (ReferenceEquals(_colorScheme, value) || _colorScheme == value) return;
            _colorScheme = value;
            InvalidateVisual();
        }
    }

    public Rect GetImeCursorRect()
    {
        var term = _terminal;
        if (term is null) return default;
        EnsureMetrics();
        var x = _scrollOffset == 0 ? _padding + term.CursorColumn * _cellWidth : _padding;
        var y = _scrollOffset == 0 ? _padding + term.CursorRow * _cellHeight : _padding;
        return new Rect(x, y, Math.Max(1, _cellWidth), Math.Max(1, _cellHeight));
    }

    public void SetPreeditText(string preeditText, int? cursorOffset)
    {
        _preeditText = preeditText ?? string.Empty;
        _imeClient.NotifyCursorRectangleChanged();
        InvalidateVisual();
    }

    public TerminalEmulator? Terminal
    {
        get => _terminal;
        set
        {
            if (ReferenceEquals(_terminal, value)) return;
            if (_terminal is not null) _terminal.ClipboardWriteRequested -= OnClipboardWriteRequested;
            _terminal = value;
            if (_terminal is not null) _terminal.ClipboardWriteRequested += OnClipboardWriteRequested;
            _triggerHighlights.Clear();
            _scrollOffset = 0;
            _selection = null;
            _preeditText = string.Empty;
            _lastAlternateScreen = value?.IsAlternateScreen ?? false;
            UpdateBlinkTimer();
            InvalidateVisual();
        }
    }

    private void UpdateTypefaces()
    {
        _fontFamily = string.IsNullOrWhiteSpace(_fontFamilyName)
            ? MonoFamily
            : new FontFamily(_fontFamilyName + ", Menlo, Monaco, Consolas, DejaVu Sans Mono, monospace");
        _regularTypeface = new(_fontFamily, FontStyle.Normal, FontWeight.Normal);
        _boldTypeface = new(_fontFamily, FontStyle.Normal, FontWeight.Bold);
        _italicTypeface = new(_fontFamily, FontStyle.Italic, FontWeight.Normal);
        _boldItalicTypeface = new(_fontFamily, FontStyle.Italic, FontWeight.Bold);
    }

    private void ResetMetrics()
    {
        _cellWidth = 0;
        _cellHeight = 0;
        _lastCols = 0;
        _lastRows = 0;
        InvalidateVisual();
    }

    private void UpdateBlinkTimer()
    {
        ResolveCursorShape(_terminal?.CursorStyle ?? 0, _forceCursorStyle, _cursorShape, out var decscusrBlink);
        if ((_cursorBlink || decscusrBlink) && IsFocused && _terminal is not null)
        {
            if (_blinkTimer is null)
            {
                _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
                _blinkTimer.Tick += (_, _) =>
                {
                    _cursorOn = !_cursorOn;
                    InvalidateVisual();
                };
            }
            _cursorOn = true;
            _blinkTimer.Start();
        }
        else
        {
            _blinkTimer?.Stop();
            _cursorOn = true;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        UpdateBlinkTimer();
        if (_terminal is { FocusReporting: true }) Send("\x1b[I"u8.ToArray());
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TerminalAutomationPeer(this);

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        UpdateBlinkTimer();
        if (_terminal is { FocusReporting: true }) Send("\x1b[O"u8.ToArray());
        InvalidateVisual();
    }

    private void OnClipboardWriteRequested(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnClipboardWriteRequested(text));
            return;
        }
        switch (Attoy.App.Services.TerminalClipboardPolicy.Decide(_clipboardPolicy))
        {
            case Attoy.App.Services.TerminalClipboardAction.Block:
                return;
            case Attoy.App.Services.TerminalClipboardAction.Allow:
                _ = SetClipboardTextAsync(text);
                return;
            default:
                if (TopLevel.GetTopLevel(this) is Window owner)
                    _ = ConfirmClipboardWriteAsync(owner, text);
                return;
        }
    }

    private async Task ConfirmClipboardWriteAsync(Window owner, string text)
    {
        var preview = text.Length > 120 ? text[..120] + "…" : text;
        var dialog = new ConfirmDialog(
            Localization.TCurrent("i18n.vm.terminal.clipboard_write_title"),
            Localization.FormatCurrent("i18n.vm.terminal.clipboard_write_message_format", text.Length, preview),
            Localization.TCurrent("i18n.vm.terminal.clipboard_write_allow"),
            Localization.TCurrent("i18n.vm.terminal.clipboard_write_deny"));
        if (await dialog.ShowDialog<bool>(owner)) await SetClipboardTextAsync(text);
    }

    private async Task SetClipboardTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception) { }
    }

    /// <summary>Called on the UI thread after new output was fed into the emulator.</summary>
    public void NotifyOutput()
    {
        var term = _terminal;
        if (term is not null)
        {
            if (term.IsAlternateScreen != _lastAlternateScreen)
            {
                _lastAlternateScreen = term.IsAlternateScreen;
                _selection = null;
                _scrollOffset = 0;
            }
            _scrollOffset = Math.Clamp(_scrollOffset, 0, term.ScrollbackCount);
            ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount);
            if (term.SynchronizedOutput) return;
        }
        _imeClient.NotifyCursorRectangleChanged();
        InvalidateVisual();
    }

    public string SearchStatus { get; private set; } = string.Empty;

    public void SetSearch(string? query, bool caseSensitive = false, bool regex = false, bool wholeWord = false)
    {
        _searchQuery = query ?? string.Empty;
        _searchCaseSensitive = caseSensitive;
        _searchRegex = regex;
        _searchWholeWord = wholeWord;
        _searchMatches = _terminal is null || _searchQuery.Length == 0
            ? []
            : TerminalSearch.FindMatches(_terminal, _searchQuery, caseSensitive, regex, wholeWord, IsRowHiddenByCollapsedBlock);
        _searchIndex = _searchMatches.Count > 0 ? 0 : -1;
        if (_searchIndex >= 0) ScrollToMatch(_searchMatches[_searchIndex]);
        UpdateSearchStatus();
        InvalidateVisual();
    }

    public void FindNext(bool forward = true)
    {
        if (_searchMatches.Count == 0) return;
        _searchIndex = forward
            ? (_searchIndex + 1) % _searchMatches.Count
            : (_searchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
        ScrollToMatch(_searchMatches[_searchIndex]);
        UpdateSearchStatus();
        InvalidateVisual();
    }

    public void ClearSearch()
    {
        _searchQuery = string.Empty;
        _searchMatches = [];
        _searchIndex = -1;
        SearchStatus = string.Empty;
        SearchStatusChanged?.Invoke(SearchStatus);
        InvalidateVisual();
    }

    private void UpdateSearchStatus()
    {
        SearchStatus = _searchMatches.Count == 0
            ? (_searchQuery.Length == 0 ? string.Empty : Localization.TCurrent("i18n.vm.terminal.search_no_match"))
            : $"{_searchIndex + 1}/{_searchMatches.Count}";
        SearchStatusChanged?.Invoke(SearchStatus);
    }

    private void ScrollToMatch(TerminalMatch match)
    {
        var term = _terminal;
        if (term is null) return;
        if (match.Row >= term.ScrollbackCount) { _scrollOffset = 0; ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount); return; }
        var top = Math.Clamp(match.Row - term.Rows / 2, 0, term.ScrollbackCount);
        _scrollOffset = Math.Clamp(term.ScrollbackCount - top, 0, term.ScrollbackCount);
        ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount);
    }

    public void ZoomBy(double delta) => FontSize = _fontSize + delta;

    private async Task OpenLinkAsync(string link)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(link) && LinkHandler is not null && await LinkHandler(link)) return;
            if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher || string.IsNullOrWhiteSpace(link)) return;
            if (link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                link.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                link.StartsWith("vscode://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(link, UriKind.Absolute, out var uri))
                    await launcher.LaunchUriAsync(uri);
                return;
            }
            var path = TerminalSearch.StripLineSuffix(link);
            if (File.Exists(path) || Directory.Exists(path))
                await launcher.LaunchUriAsync(new Uri(Path.GetFullPath(path)));
        }
        catch (Exception) { }
    }

    /// <summary>True when a logical row is hidden inside a collapsed command block.</summary>
    public bool IsLogicalRowHidden(int logicalRow)
    {
        var term = _terminal;
        if (term is null) return false;
        for (var bi = 0; bi < term.CommandBlockRanges.Count; bi++)
        {
            if (!term.IsCommandBlockCollapsed(bi)) continue;
            var range = term.CommandBlockRanges[bi];
            if (logicalRow > range.StartRow && logicalRow <= range.EndRow) return true;
        }
        return false;
    }

    private bool IsRowHiddenByCollapsedBlock(int logicalRow) => IsLogicalRowHidden(logicalRow);

    private List<(int From, int To, bool Current)> SearchRangesForRow(int logicalRow, int columns)
    {
        var result = new List<(int, int, bool)>();
        if (IsLogicalRowHidden(logicalRow)) return result;
        for (var i = 0; i < _searchMatches.Count; i++)
        {
            var match = _searchMatches[i];
            var endRow = match.EffectiveEndRow;
            if (logicalRow < match.Row || logicalRow > endRow) continue;
            int from, to;
            if (match.Row == endRow) { from = match.StartColumn; to = match.EndColumn; }
            else if (logicalRow == match.Row) { from = match.StartColumn; to = columns - 1; }
            else if (logicalRow == endRow) { from = 0; to = match.EndColumn; }
            else { from = 0; to = columns - 1; }
            result.Add((from, to, i == _searchIndex));
        }
        return result;
    }

    public string GetSelectionText()
    {
        var term = _terminal;
        if (term is null || _selection is not { } selection) return string.Empty;
        if (term.CommandBlockRanges.Count == 0) return selection.ExtractText(term);
        var total = term.TotalLines;
        var startRow = Math.Clamp(selection.StartRow, 0, Math.Max(0, total - 1));
        var endRow = Math.Clamp(selection.EndRow, 0, Math.Max(0, total - 1));
        if (startRow > endRow || term.Columns == 0) return string.Empty;
        var sb = new StringBuilder();
        for (var row = startRow; row <= endRow; row++)
        {
            if (IsLogicalRowHidden(row)) continue;
            if (sb.Length > 0) sb.Append('\n');
            var line = term.GetLogicalLine(row);
            var from = row == selection.StartRow ? selection.StartColumn : 0;
            var to = row == selection.EndRow ? selection.EndColumn : int.MaxValue;
            var lineText = new StringBuilder();
            for (var col = 0; col < line.Count; col++)
            {
                var cell = line[col];
                if (cell.IsContinuation) continue;
                var width = Math.Max(1, cell.Width);
                if (col <= to && col + width - 1 >= from) lineText.Append(cell.Text);
            }
            sb.Append(lineText.ToString().TrimEnd(' '));
        }
        return sb.ToString();
    }

    public void ClearSelection()
    {
        if (_selection is null) return;
        _selection = null;
        InvalidateVisual();
    }

    public void SelectAll()
    {
        var term = _terminal;
        if (term is null || term.TotalLines <= 0) return;
        _selection = new TerminalSelection(0, 0, term.TotalLines - 1, Math.Max(0, term.Columns - 1));
        InvalidateVisual();
    }

    public async Task CopySelectionAsync()
    {
        var text = GetSelectionText();
        if (string.IsNullOrEmpty(text)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception) { /* clipboard unavailable */ }
    }

    public async Task PasteFromClipboardAsync()
    {
        var term = _terminal;
        if (term is null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception) { return; }
        if (string.IsNullOrEmpty(text)) return;
        if (NeedsPasteReview(text) && TopLevel.GetTopLevel(this) is Window owner)
        {
            var dialog = new PasteReviewDialog(text);
            text = await dialog.ShowDialog<string?>(owner);
            if (text is null) return;
        }
        var bytes = TerminalInput.EncodePaste(text, term.BracketedPaste);
        Send(bytes);
    }

    private static bool NeedsPasteReview(string text) =>
        text.Any(c => (c == '\n' || c == '\r' || char.IsControl(c)) && c != '\t');

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        EnsureMetrics();
        if (_terminal is not null && _cellWidth > 0 && _cellHeight > 0)
        {
            var cols = Math.Max(1, (int)(Math.Max(1, finalSize.Width - 2 * _padding) / _cellWidth));
            var rows = Math.Max(1, (int)(Math.Max(1, finalSize.Height - 2 * _padding) / _cellHeight));
            if (cols != _lastCols || rows != _lastRows)
            {
                _lastCols = cols;
                _lastRows = rows;
                _imeClient.NotifyCursorRectangleChanged();
                Resized?.Invoke(cols, rows);
            }
        }
        return result;
    }

    private void EnsureMetrics()
    {
        if (_cellWidth > 0) return;
        var sample = MakeText("M", _regularTypeface, ToColor(_colorScheme.Foreground));
        _cellWidth = Math.Max(1, sample.WidthIncludingTrailingWhitespace);
        _cellHeight = Math.Max(1, Math.Ceiling(sample.Height * _lineHeightFactor));
        _textOffsetY = Math.Max(0, (_cellHeight - sample.Height) / 2);
    }

    private Dictionary<int, Color> BuildRowHighlights(IReadOnlyList<TerminalCell> line, int maxCols)
    {
        var result = new Dictionary<int, Color>();
        if (!_highlighter.HasRules) return result;
        var builder = new StringBuilder();
        var charCols = new List<int>(maxCols);
        for (var col = 0; col < Math.Min(maxCols, line.Count); col++)
        {
            var cell = line[col];
            if (cell.IsContinuation) continue;
            var text = cell.Text ?? string.Empty;
            builder.Append(text);
            for (var i = 0; i < text.Length; i++) charCols.Add(col);
        }
        if (builder.Length == 0) return result;
        foreach (var match in _highlighter.FindMatches(builder.ToString()))
        {
            var color = Color.FromRgb(match.Color.R, match.Color.G, match.Color.B);
            var end = Math.Min(charCols.Count, match.Start + match.Length);
            for (var i = match.Start; i < end; i++)
                result[charCols[i]] = color;
        }
        return result;
    }

    private FormattedText MakeText(string text, Typeface typeface, Color color)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, _fontSize, Brush(color));
        if (_ligatures)
        {
            try { formatted.SetFontFeatures(new FontFeatureCollection { FontFeature.Parse("liga"), FontFeature.Parse("calt") }); }
            catch (Exception) { }
        }
        return formatted;
    }

    private static Color ToColor(TerminalRgb rgb) => Color.FromRgb(rgb.R, rgb.G, rgb.B);

    private static IBrush Brush(Color color)
    {
        var key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (BrushCache.TryGetValue(key, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        BrushCache[key] = brush;
        return brush;
    }

    /// <summary>Computes inline image output size: cell geometry wins, otherwise fit within the viewport keeping aspect ratio.</summary>
    public static (double Width, double Height) ComputeInlineImageSize(
        int pixelWidth, int pixelHeight, int cellsWide, int cellsHigh,
        double cellWidth, double cellHeight, int maxCols, int maxRows)
    {
        var cw = Math.Max(1, cellWidth);
        var ch = Math.Max(1, cellHeight);
        var maxWidth = Math.Max(cw, Math.Max(1, maxCols) * cw);
        var maxHeight = Math.Max(ch, Math.Max(1, maxRows) * ch);
        var pw = Math.Max(0, pixelWidth);
        var ph = Math.Max(0, pixelHeight);
        double width, height;
        if (cellsWide > 0 && cellsHigh > 0)
        {
            width = cellsWide * cw;
            height = cellsHigh * ch;
        }
        else if (cellsWide > 0)
        {
            width = cellsWide * cw;
            height = pw > 0 && ph > 0 ? width * ph / pw : ch;
        }
        else if (cellsHigh > 0)
        {
            height = cellsHigh * ch;
            width = pw > 0 && ph > 0 ? height * pw / ph : cw;
        }
        else if (pw > 0 && ph > 0)
        {
            width = pw;
            height = ph;
            if (width > maxWidth) { height *= maxWidth / width; width = maxWidth; }
            if (height > maxHeight) { width *= maxHeight / height; height = maxHeight; }
        }
        else
        {
            width = Math.Min(maxWidth, 8 * cw);
            height = Math.Min(maxHeight, 4 * ch);
        }
        if (width > maxWidth) { height *= maxWidth / width; width = maxWidth; }
        if (height > maxHeight) { width *= maxHeight / height; height = maxHeight; }
        return (Math.Max(1, width), Math.Max(1, height));
    }

    public static string ResolveCursorShape(int decscusr, bool forceConfigured, string configuredShape, out bool blink)
    {
        blink = false;
        if (forceConfigured || decscusr is < 1 or > 6) return configuredShape;
        blink = decscusr % 2 == 1;
        return decscusr switch { 3 or 4 => "underline", 5 or 6 => "bar", _ => "block" };
    }

    private int TopLogicalLine(TerminalEmulator term) =>
        Math.Clamp(term.ScrollbackCount - _scrollOffset, 0, term.ScrollbackCount);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        var background = ToColor(_colorScheme.Background);
        var selectionColor = ToColor(_colorScheme.SelectionColor);
        context.FillRectangle(Brush(background), new Rect(0, 0, width, height));
        if (_backgroundImage is not null)
        {
            using (context.PushOpacity(_backgroundOpacity))
                context.DrawImage(_backgroundImage, new Rect(0, 0, width, height));
        }
        var term = _terminal;
        if (term is null) return;
        EnsureMetrics();
        var contentWidth = Math.Max(1, width - 2 * _padding);
        var contentHeight = Math.Max(1, height - 2 * _padding);
        var maxRows = Math.Min(term.Rows, (int)Math.Ceiling(contentHeight / _cellHeight));
        var maxCols = Math.Min(term.Columns, (int)Math.Ceiling(contentWidth / _cellWidth));
        var top = TopLogicalLine(term);

        for (var row = 0; row < maxRows; row++)
        {
            var logical = top + row;
            if (logical < 0 || logical >= term.TotalLines) continue;
            var line = term.GetLogicalLine(logical);
            var y = _padding + row * _cellHeight;
            var col = 0;
            var selectionRange = SelectionColumnsForRow(logical, term.Columns);
            var searchRanges = SearchRangesForRow(logical, term.Columns);
            var highlightCols = BuildRowHighlights(line, maxCols);
            foreach (var triggerHighlight in _triggerHighlights)
            {
                if (triggerHighlight.Row is { } targetRow)
                {
                    if (targetRow == logical)
                        for (var c = 0; c < maxCols; c++) highlightCols[c] = Color.FromRgb(0xF9, 0x73, 0x16);
                }
                else
                {
                    var sb = new StringBuilder();
                    for (var c = 0; c < Math.Min(maxCols, line.Count); c++)
                        sb.Append(line[c].IsContinuation ? '\0' : (line[c].Text.Length > 0 ? line[c].Text[0] : ' '));
                    var index = sb.ToString().IndexOf(triggerHighlight.Text, StringComparison.OrdinalIgnoreCase);
                    if (index >= 0)
                        for (var c = index; c < Math.Min(maxCols, index + triggerHighlight.Text.Length); c++) highlightCols[c] = Color.FromRgb(0xFA, 0xCC, 0x15);
                }
            }
            var blockIndex = -1;
            for (var bi = 0; bi < term.CommandBlockRanges.Count; bi++)
            {
                var range = term.CommandBlockRanges[bi];
                if (logical >= range.StartRow && logical <= range.EndRow) { blockIndex = bi; break; }
            }
            var collapsedBlockRange = default((int StartRow, int EndRow)?);
            if (blockIndex >= 0)
            {
                if (term.IsCommandBlockCollapsed(blockIndex))
                {
                    var range = term.CommandBlockRanges[blockIndex];
                    if (logical > range.StartRow) continue;
                    collapsedBlockRange = range;
                    context.FillRectangle(Brush(Color.FromArgb(30, 128, 128, 128)), new Rect(0, y, width, _cellHeight));
                }
                else if (blockIndex % 2 == 1)
                    context.FillRectangle(Brush(Color.FromArgb(14, 128, 128, 128)), new Rect(0, y, width, _cellHeight));
            }
            while (col < maxCols)
            {
                if (line[col].IsContinuation) { col++; continue; }
                var style = line[col].Style;
                var (fg, bg) = ResolvePair(style);
                Color? spanHighlight = style.Foreground.IsDefault && highlightCols.TryGetValue(col, out var hc0) ? hc0 : null;
                var startCol = col;
                var text = new StringBuilder();
                while (col < maxCols)
                {
                    var next = line[col];
                    if (next.IsContinuation)
                    {
                        col++;
                        continue;
                    }
                    if (next.Style != style) break;
                    var nextHighlight = style.Foreground.IsDefault && highlightCols.TryGetValue(col, out var hc) ? hc : (Color?)null;
                    if (text.Length > 0 && nextHighlight != spanHighlight) break;
                    var nextSpan = Math.Max(1, next.Width);
                    var x = _padding + col * _cellWidth;
                    if (bg != background)
                        context.FillRectangle(Brush(bg), new Rect(x, y, nextSpan * _cellWidth, _cellHeight));
                    if (selectionRange is { } range && col >= range.From && col <= range.To)
                        context.FillRectangle(Brush(selectionColor), new Rect(x, y, nextSpan * _cellWidth, _cellHeight),
                            (float)_colorScheme.SelectionOpacity);
                    if (searchRanges.Count > 0)
                    {
                        foreach (var search in searchRanges)
                        {
                            if (col < search.From || col > search.To) continue;
                            var highlight = search.Current ? Color.FromRgb(0xF9, 0x73, 0x16) : Color.FromRgb(0xFA, 0xCC, 0x15);
                            context.FillRectangle(Brush(highlight), new Rect(x, y, nextSpan * _cellWidth, _cellHeight), 0.5f);
                        }
                    }
                    text.Append(next.Text);
                    col += nextSpan;
                }
                if (text.Length > 0)
                {
                    var typeface = (style.Bold, style.Italic) switch
                    {
                        (true, true) => _boldItalicTypeface,
                        (true, false) => _boldTypeface,
                        (false, true) => _italicTypeface,
                        _ => _regularTypeface,
                    };
                    var formatted = MakeText(text.ToString(), typeface, spanHighlight ?? fg);
                    if (style.Underline) formatted.SetTextDecorations(TextDecorations.Underline);
                    context.DrawText(formatted, new Point(_padding + startCol * _cellWidth, y + _textOffsetY));
                }
            }
            if (collapsedBlockRange is { } cr)
            {
                var label = Localization.FormatCurrent("i18n.vm.terminal.collapsed_lines_format", Math.Max(0, cr.EndRow - cr.StartRow));
                var badge = MakeText(label, _italicTypeface, Color.FromRgb(190, 190, 190));
                var bx = Math.Max(_padding, width - badge.Width - 12);
                context.FillRectangle(Brush(Color.FromArgb(170, 40, 40, 40)), new Rect(bx - 4, y + 1, badge.Width + 8, _cellHeight - 2));
                context.DrawText(badge, new Point(bx, y + _textOffsetY));
            }
        }

        foreach (var image in term.InlineImages.OrderBy(image => image.ZIndex))
        {
            var imageRow = image.Row - top;
            if (imageRow < -image.CellsHigh || imageRow > maxRows) continue;
            var sourceX = Math.Clamp(image.SourceX, 0, Math.Max(0, image.Width - 1));
            var sourceY = Math.Clamp(image.SourceY, 0, Math.Max(0, image.Height - 1));
            var sourceWidth = image.SourceWidth > 0 ? Math.Min(image.SourceWidth, Math.Max(1, image.Width - sourceX)) : Math.Max(1, image.Width);
            var sourceHeight = image.SourceHeight > 0 ? Math.Min(image.SourceHeight, Math.Max(1, image.Height - sourceY)) : Math.Max(1, image.Height);
            if (image.Rgba is { Length: > 0 } && image.Width > 0 && image.Height > 0)
            {
                try
                {
                    using var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                    using (var fb = bitmap.Lock())
                    {
                        var stride = image.Width * 4;
                        var buffer = new byte[stride * image.Height];
                        for (var y = 0; y < image.Height; y++)
                        {
                            var src = y * image.Width * 4;
                            var dst = y * stride;
                            for (var x = 0; x < image.Width; x++)
                            {
                                buffer[dst + x * 4] = image.Rgba[src + x * 4 + 2];
                                buffer[dst + x * 4 + 1] = image.Rgba[src + x * 4 + 1];
                                buffer[dst + x * 4 + 2] = image.Rgba[src + x * 4];
                                buffer[dst + x * 4 + 3] = image.Rgba[src + x * 4 + 3];
                            }
                        }
                        Marshal.Copy(buffer, 0, fb.Address, buffer.Length);
                    }
                    var sx = _padding + image.Column * _cellWidth + image.XOffset;
                    var sy = _padding + imageRow * _cellHeight + image.YOffset;
                    var rawSize = ComputeInlineImageSize(image.Width, image.Height, image.CellsWide, image.CellsHigh,
                        _cellWidth, _cellHeight, maxCols, maxRows);
                    var drawRect = new Rect(sx, sy, Math.Max(1, rawSize.Width), Math.Max(1, rawSize.Height));
                    if (image.SourceWidth > 0 || image.SourceHeight > 0)
                    {
                        var crop = new Rect(sourceX, sourceY, sourceWidth, sourceHeight);
                        context.DrawImage(bitmap, crop, drawRect);
                    }
                    else context.DrawImage(bitmap, new Rect(0, 0, image.Width, image.Height), drawRect);
                }
                catch (Exception) { }
            }
            else if (image.Format is "png" or "jpeg" && image.Data.Length > 0)
            {
                try
                {
                    using var stream = new MemoryStream(image.Data);
                    var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                    var drawSize = ComputeInlineImageSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height, image.CellsWide, image.CellsHigh,
                        _cellWidth, _cellHeight, maxCols, maxRows);
                    var x = _padding + image.Column * _cellWidth + image.XOffset;
                    var y = _padding + imageRow * _cellHeight + image.YOffset;
                    if (image.SourceWidth > 0 || image.SourceHeight > 0)
                    {
                        var crop = new Rect(Math.Clamp(image.SourceX, 0, Math.Max(0, bitmap.PixelSize.Width - 1)),
                            Math.Clamp(image.SourceY, 0, Math.Max(0, bitmap.PixelSize.Height - 1)),
                            Math.Max(1, image.SourceWidth > 0 ? image.SourceWidth : bitmap.PixelSize.Width),
                            Math.Max(1, image.SourceHeight > 0 ? image.SourceHeight : bitmap.PixelSize.Height));
                        context.DrawImage(bitmap, crop, new Rect(x, y, Math.Max(1, drawSize.Width), Math.Max(1, drawSize.Height)));
                    }
                    else context.DrawImage(bitmap, new Rect(0, 0, bitmap.Size.Width, bitmap.Size.Height),
                        new Rect(x, y, Math.Max(1, drawSize.Width), Math.Max(1, drawSize.Height)));
                }
                catch (Exception) { }
            }
            else if (image.Width > 0 && image.Height > 0)
            {
                var x = _padding + image.Column * _cellWidth;
                var y = _padding + imageRow * _cellHeight;
                var label = MakeText($"[{image.Protocol} {image.Width}×{image.Height}]", _italicTypeface, Color.FromRgb(160, 200, 255));
                context.FillRectangle(Brush(Color.FromArgb(40, 60, 60, 60)), new Rect(x, y, Math.Max(60, label.Width + 8), _cellHeight));
                context.DrawText(label, new Point(x + 4, y + _textOffsetY));
            }
        }

        if (!string.IsNullOrEmpty(_predictedText) && _scrollOffset == 0 && term.CursorRow < maxRows && term.CursorColumn < term.Columns)
        {
            var predicted = MakeText(_predictedText, _italicTypeface, Color.FromArgb(175, 160, 170, 180));
            var px = _padding + term.CursorColumn * _cellWidth;
            var py = _padding + term.CursorRow * _cellHeight;
            context.DrawText(predicted, new Point(px, py + _textOffsetY));
        }

        if (!string.IsNullOrEmpty(_inlineSuggestion) && _scrollOffset == 0 && term.CursorRow < maxRows && term.CursorColumn < maxCols)
        {
            var suggestion = MakeText(_inlineSuggestion, _regularTypeface, Color.FromArgb(150, 140, 150, 160));
            var offset = _predictedText.Length > 0 ? _predictedText.Length : 1;
            var sx = _padding + (term.CursorColumn + offset) * _cellWidth;
            var sy = _padding + term.CursorRow * _cellHeight;
            context.DrawText(suggestion, new Point(sx, sy + _textOffsetY));
        }

        if (_cursorTrail != "off" && _scrollOffset == 0 && term.CursorVisible)
        {
            if (_lastCursorRow != term.CursorRow || _lastCursorCol != term.CursorColumn)
            {
                if (_lastCursorRow >= 0) _trail.Insert(0, (_lastCursorRow, _lastCursorCol, _cursorTrail == "smooth" ? 70 : 50));
                if (_trail.Count > (_cursorTrail == "smooth" ? 8 : 3)) _trail.RemoveAt(_trail.Count - 1);
                _lastCursorRow = term.CursorRow;
                _lastCursorCol = term.CursorColumn;
            }
            var trailBrush = Brush(ToColor(_colorScheme.Cursor));
            foreach (var (row, col, alpha) in _trail)
            {
                if (row < 0 || row >= maxRows || col < 0 || col >= maxCols) continue;
                context.FillRectangle(trailBrush, new Rect(_padding + col * _cellWidth, _padding + row * _cellHeight, _cellWidth, _cellHeight), alpha / 180f);
            }
        }

        if (!string.IsNullOrEmpty(_preeditText) && _scrollOffset == 0)
        {
            var px = _padding + Math.Clamp(term.CursorColumn, 0, Math.Max(0, maxCols - 1)) * _cellWidth;
            var py = _padding + Math.Clamp(term.CursorRow, 0, Math.Max(0, maxRows - 1)) * _cellHeight;
            var preeditFormatted = MakeText(_preeditText, _regularTypeface, background);
            var boxWidth = Math.Min(Math.Max(_cellWidth, preeditFormatted.Width + 6), Math.Max(_cellWidth, width - px - _padding));
            context.FillRectangle(Brush(selectionColor), new Rect(px, py, boxWidth, _cellHeight), 0.9f);
            context.DrawText(preeditFormatted, new Point(px + 2, py + _textOffsetY));
        }

        var effectiveShape = ResolveCursorShape(term.CursorStyle, _forceCursorStyle, _cursorShape, out var effectiveBlink);
        if (_scrollOffset == 0 && term.CursorVisible && term.CursorRow < maxRows && term.CursorColumn < maxCols &&
            IsFocused && (!effectiveBlink || _cursorOn))
        {
            var x = _padding + term.CursorColumn * _cellWidth;
            var y = _padding + term.CursorRow * _cellHeight;
            var cursorBrush = Brush(ToColor(_colorScheme.Cursor));
            if (effectiveShape == "bar")
            {
                context.FillRectangle(cursorBrush, new Rect(x, y, Math.Max(2, _cellWidth * 0.15), _cellHeight), 0.9f);
            }
            else if (effectiveShape == "underline")
            {
                var thickness = Math.Max(2, _cellHeight * 0.15);
                context.FillRectangle(cursorBrush, new Rect(x, y + _cellHeight - thickness, _cellWidth, thickness), 0.9f);
            }
            else
            {
                context.FillRectangle(cursorBrush, new Rect(x, y, _cellWidth, _cellHeight), 0.85f);
                var cell = term.GetCell(term.CursorRow, term.CursorColumn);
                var ch = cell.IsContinuation || string.IsNullOrEmpty(cell.Text) ? " " : cell.Text;
                var text = MakeText(ch, _regularTypeface, background);
                context.DrawText(text, new Point(x, y + _textOffsetY));
            }
        }

        if (_scrollOffset > 0)
        {
            var indicator = MakeText($"↑ {_scrollOffset}", _regularTypeface, ToColor(_colorScheme.Foreground));
            context.FillRectangle(Brush(background), new Rect(Math.Max(0, width - indicator.Width - 12), 2, indicator.Width + 10, indicator.Height + 2));
            context.DrawText(indicator, new Point(Math.Max(0, width - indicator.Width - 8), 2));
        }
    }

    private (int From, int To)? SelectionColumnsForRow(int logicalRow, int columns)
    {
        if (_selection is not { } selection) return null;
        if (IsLogicalRowHidden(logicalRow)) return null;
        if (logicalRow < selection.StartRow || logicalRow > selection.EndRow) return null;
        int from, to;
        if (selection.StartRow == selection.EndRow)
        {
            from = selection.StartColumn;
            to = selection.EndColumn;
        }
        else if (logicalRow == selection.StartRow)
        {
            from = selection.StartColumn;
            to = columns - 1;
        }
        else if (logicalRow == selection.EndRow)
        {
            from = 0;
            to = selection.EndColumn;
        }
        else
        {
            from = 0;
            to = columns - 1;
        }
        from = Math.Clamp(from, 0, Math.Max(0, columns - 1));
        to = Math.Clamp(to, 0, Math.Max(0, columns - 1));
        return from <= to ? (from, to) : null;
    }

    private (Color Fg, Color Bg) ResolvePair(TerminalStyle style)
    {
        var foreground = style.Foreground;
        if (_intenseBold && style.Bold && foreground.Kind == TerminalColorKind.Indexed && foreground.Index < 8)
            foreground = TerminalColor.Indexed((byte)(foreground.Index + 8));
        var fg = ResolveColor(foreground, ToColor(_colorScheme.Foreground));
        var bg = ResolveColor(style.Background, ToColor(_colorScheme.Background));
        if (style.Inverse) (fg, bg) = (bg, fg);
        if (style.Dim) fg = Color.FromArgb(180, fg.R, fg.G, fg.B);
        return (fg, bg);
    }

    private Color ResolveColor(TerminalColor color, Color fallback) =>
        color.Kind switch
        {
            TerminalColorKind.Default => fallback,
            TerminalColorKind.Indexed => IndexedColor(color.Index),
            TerminalColorKind.Rgb => Color.FromRgb(color.R, color.G, color.B),
            _ => fallback,
        };

    private Color IndexedColor(byte index)
    {
        if (index < 16) return ToColor(_colorScheme.Ansi[index]);
        if (index < 232)
        {
            var i = index - 16;
            var r = i / 36;
            var g = (i / 6) % 6;
            var b = i % 6;
            static byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return Color.FromRgb(Level(r), Level(g), Level(b));
        }
        var gray = (byte)(8 + (index - 232) * 10);
        return Color.FromRgb(gray, gray, gray);
    }

    private (int LogicalRow, int Column) CellAt(Point point)
    {
        var term = _terminal!;
        EnsureMetrics();
        var col = Math.Clamp((int)((point.X - _padding) / _cellWidth), 0, Math.Max(0, term.Columns - 1));
        var row = Math.Clamp((int)((point.Y - _padding) / _cellHeight), 0, Math.Max(0, term.Rows - 1));
        var logical = TopLogicalLine(term) + row;
        logical = Math.Clamp(logical, 0, Math.Max(0, term.TotalLines - 1));
        return (logical, col);
    }

    private (int Col, int Row) MouseCell(TerminalEmulator term, Point position)
    {
        EnsureMetrics();
        var col = Math.Clamp((int)((position.X - _padding) / _cellWidth), 0, Math.Max(0, term.Columns - 1));
        var row = Math.Clamp((int)((position.Y - _padding) / _cellHeight), 0, Math.Max(0, term.Rows - 1));
        return (col, row);
    }

    private void SendMouse(TerminalEmulator term, int button, int col, int row, bool release = false,
        KeyModifiers modifiers = KeyModifiers.None, bool motion = false)
    {
        var mods = ToModifiers(modifiers);
        if (term.MouseSgrEncoding)
            Send(TerminalInput.EncodeMouse(button, col, row, release, sgr: true, mods, motion));
        else if (term.MouseUrxvtEncoding)
            Send(TerminalInput.EncodeMouseUrxvt(button, col, row, release, mods, motion));
        else
            Send(TerminalInput.EncodeMouse(button, col, row, release, sgr: false, mods, motion));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var term = _terminal;
        if (term is null) { e.Handled = true; return; }
        var point = e.GetCurrentPoint(this);
        var shiftHeld = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (point.Properties.IsRightButtonPressed)
        {
            EnsureContextMenu();
            var (ctxLogical, ctxColumn) = CellAt(point.Position);
            _contextLink = TerminalSearch.FindLinkAt(term, ctxLogical, ctxColumn, _autoDetectLinks);
            if (_openLinkItem is not null) _openLinkItem.IsVisible = _contextLink is not null;
            if (_locateLinkItem is not null)
                _locateLinkItem.IsVisible = _contextLink is not null && RemoteFileLocator is not null &&
                    (_contextLink.StartsWith('/') || _contextLink.StartsWith("./", StringComparison.Ordinal) || _contextLink.StartsWith("../", StringComparison.Ordinal) || _contextLink.StartsWith("~/", StringComparison.Ordinal));
            if (_downloadLinkItem is not null)
                _downloadLinkItem.IsVisible = _contextLink is not null && DownloadLinkHandler is not null && _locateLinkItem?.IsVisible == true;
            RefreshEncodingMenu();
            _contextBlockIndex = -1;
            for (var bi = 0; bi < term.CommandBlockRanges.Count; bi++)
            {
                var range = term.CommandBlockRanges[bi];
                if (ctxLogical >= range.StartRow && ctxLogical <= range.EndRow) { _contextBlockIndex = bi; break; }
            }
            if (_collapseBlockItem is not null) _collapseBlockItem.IsVisible = _contextBlockIndex >= 0;
            if (_copyBlockCommandItem is not null) _copyBlockCommandItem.IsVisible = _contextBlockIndex >= 0 && BlockCommandProvider?.Invoke(_contextBlockIndex) is { Length: > 0 };
            if (_copyBlockOutputItem is not null) _copyBlockOutputItem.IsVisible = _contextBlockIndex >= 0 && BlockOutputProvider?.Invoke(_contextBlockIndex) is { Length: > 0 };
            if (shiftHeld)
            {
                ContextMenu?.Open(this);
            }
            else if (term.MouseReporting)
            {
                var (rc, rr) = MouseCell(term, point.Position);
                _mouseButton = 2;
                _mouseButtonDown = true;
                SendMouse(term, 2, rc, rr, modifiers: e.KeyModifiers);
            }
            else if (_rightClickPaste) _ = PasteFromClipboardAsync();
            else ContextMenu?.Open(this);
            e.Handled = true;
            return;
        }
        if (point.Properties.IsMiddleButtonPressed)
        {
            if (term.MouseReporting && !shiftHeld)
            {
                var (mc, mr) = MouseCell(term, point.Position);
                _mouseButton = 1;
                _mouseButtonDown = true;
                SendMouse(term, 1, mc, mr, modifiers: e.KeyModifiers);
            }
            e.Handled = true;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) { e.Handled = true; return; }
        var (logical, column) = CellAt(point.Position);
        var primaryModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((e.KeyModifiers & primaryModifier) != 0 && TerminalSearch.FindLinkAt(term, logical, column, _autoDetectLinks) is { } url)
        {
            _ = OpenLinkAsync(url);
            e.Handled = true;
            return;
        }
        if (term.MouseReporting && !shiftHeld)
        {
            var (col, row) = MouseCell(term, point.Position);
            _mouseButton = 0;
            _mouseButtonDown = true;
            SendMouse(term, 0, col, row, modifiers: e.KeyModifiers);
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 2)
        {
            SelectWord(logical, column);
            e.Handled = true;
            return;
        }
        _anchorRow = logical;
        _anchorColumn = column;
        _selection = new TerminalSelection(logical, column, logical, column);
        _selecting = true;
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_terminal is { } movingTerm && movingTerm.MouseReporting && !_selecting)
        {
            var (col, row) = MouseCell(movingTerm, e.GetPosition(this));
            if ((_mouseButtonDown || movingTerm.MouseAnyMotion) && (_lastMouseCell != (col, row)))
            {
                _lastMouseCell = (col, row);
                SendMouse(movingTerm, _mouseButtonDown ? _mouseButton : 3, col, row,
                    modifiers: e.KeyModifiers, motion: true);
            }
        }
        if (!_selecting || _terminal is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _selecting = false;
            e.Pointer.Capture(null);
            return;
        }
        var (logical, column) = CellAt(e.GetPosition(this));
        _selection = TerminalSelection.Create(_anchorRow, _anchorColumn, logical, column);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_mouseButtonDown && _terminal is { MouseReporting: true } mouseTerm)
        {
            _mouseButtonDown = false;
            var (col, row) = MouseCell(mouseTerm, e.GetPosition(this));
            SendMouse(mouseTerm, _mouseButton, col, row, release: true, modifiers: e.KeyModifiers);
            e.Handled = true;
            return;
        }
        if (!_selecting) return;
        _selecting = false;
        e.Pointer.Capture(null);
        if (_selection is { IsEmpty: true }) _selection = null;
        if (_selection is { IsEmpty: false } && _copyOnSelect) _ = CopySelectionAsync();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var term = _terminal;
        if (term is null) return;
        var delta = e.Delta.Y;
        if (Math.Abs(delta) < 0.01) return;
        var wheelPrimary = OperatingSystem.IsMacOS() ? (e.KeyModifiers & KeyModifiers.Meta) != 0 : (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (wheelPrimary)
        {
            ZoomBy(delta > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }
        if (term.MouseReporting && (e.KeyModifiers & KeyModifiers.Shift) == 0)
        {
            var (col, row) = MouseCell(term, e.GetPosition(this));
            SendMouse(term, delta > 0 ? 64 : 65, col, row, modifiers: e.KeyModifiers);
            e.Handled = true;
            return;
        }
        if (term.IsAlternateScreen) return;
        var lines = Math.Max(1, (int)Math.Round(Math.Abs(delta) * WheelLinesPerNotch));
        var next = _scrollOffset + (delta > 0 ? lines : -lines);
        next = Math.Clamp(next, 0, term.ScrollbackCount);
        if (next != _scrollOffset)
        {
            _scrollOffset = next;
            ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    private void SelectWord(int logicalRow, int column)
    {
        var term = _terminal;
        if (term is null) return;
        var line = term.GetLogicalLine(logicalRow);
        if (line.Count == 0) return;
        column = Math.Clamp(column, 0, line.Count - 1);
        if (line[column].IsContinuation && column > 0) column--;
        var isWord = IsWordCell(line, column);
        if (!isWord)
        {
            _selection = new TerminalSelection(logicalRow, column, logicalRow, column);
            InvalidateVisual();
            return;
        }
        var start = column;
        while (start > 0 && IsWordCell(line, start - 1)) start--;
        var end = column;
        while (end + 1 < line.Count && IsWordCell(line, end + 1)) end++;
        _selection = new TerminalSelection(logicalRow, start, logicalRow, end);
        InvalidateVisual();
    }

    private bool IsWordCell(IReadOnlyList<TerminalCell> line, int column)
    {
        var cell = line[column];
        if (cell.IsContinuation || string.IsNullOrEmpty(cell.Text)) return false;
        var ch = cell.Text[0];
        return !_wordDelimiters.Contains(ch) && !char.IsControl(ch);
    }

    private void ScrollBy(int lines)
    {
        var term = _terminal;
        if (term is null || term.IsAlternateScreen) return;
        _scrollOffset = Math.Clamp(_scrollOffset + lines, 0, term.ScrollbackCount);
        ScrollChanged?.Invoke(_scrollOffset, term.ScrollbackCount);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var term = _terminal;
        if (term is null) { base.OnKeyDown(e); return; }
        var isMac = OperatingSystem.IsMacOS();
        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var meta = (e.KeyModifiers & KeyModifiers.Meta) != 0;
        var alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;

        if (((isMac && meta && !shift && !alt && e.Key == Key.C) ||
             (!isMac && control && shift && !alt && e.Key == Key.C)))
        {
            _ = CopySelectionAsync();
            e.Handled = true;
            return;
        }
        if (((isMac && meta && !shift && !alt && e.Key == Key.V) ||
             (!isMac && control && shift && !alt && e.Key == Key.V)))
        {
            _ = PasteFromClipboardAsync();
            e.Handled = true;
            return;
        }
        if (((isMac && meta && !shift && !alt && e.Key == Key.A) ||
             (!isMac && control && shift && !alt && e.Key == Key.A)))
        {
            SelectAll();
            e.Handled = true;
            return;
        }
        if (((isMac && meta && !shift && !alt) || (!isMac && control && !alt)) && e.Key == Key.F)
        {
            SearchRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (((isMac && meta) || (!isMac && control)) && !alt && e.Key is Key.OemPlus or Key.Add)
        {
            ZoomBy(1);
            e.Handled = true;
            return;
        }
        if (((isMac && meta) || (!isMac && control)) && !alt && e.Key is Key.OemMinus or Key.Subtract)
        {
            ZoomBy(-1);
            e.Handled = true;
            return;
        }
        if (shift && e.Key == Key.PageUp) { ScrollBy(-Math.Max(1, term.Rows - 1)); e.Handled = true; return; }
        if (shift && e.Key == Key.PageDown) { ScrollBy(Math.Max(1, term.Rows - 1)); e.Handled = true; return; }

        if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(_inlineSuggestion))
        {
            TryAcceptInlineSuggestion();
            e.Handled = true;
            return;
        }
        var modifiers = ToModifiers(e.KeyModifiers);
        if (term.Win32InputMode)
        {
            var vk = Win32VirtualKey(e.Key);
            if (vk != 0)
            {
                Send(TerminalInput.EncodeWin32Key(vk, 0, Win32Unicode(e.Key, shift), 1, (int)modifiers, 1));
                e.Handled = true;
                return;
            }
        }
        if (control && e.Key >= Key.A && e.Key <= Key.Z)
        {
            var letter = (char)('A' + (e.Key - Key.A));
            if ((term.KittyKeyboardFlags & 1) != 0 && !OperatingSystem.IsMacOS())
                Send(TerminalInput.EncodeKittyKey(char.ToLowerInvariant(letter), modifiers));
            else
                Send(TerminalInput.EncodeControl(letter, modifiers.HasFlag(TerminalModifiers.Alt)));
            e.Handled = true;
            return;
        }
        if ((term.KittyKeyboardFlags & 1) != 0 &&
            KittyDisambiguatedCode(e.Key, out var kittyCode))
        {
            if (e.Key is Key.Enter or Key.Tab or Key.Back or Key.Escape)
            {
                var allModifiers = modifiers;
                if (kittyCode is 9 or 13 or 27 or 127 && allModifiers != TerminalModifiers.None)
                    Send(TerminalInput.EncodeKittyKey(kittyCode, allModifiers));
                else if (allModifiers == TerminalModifiers.None)
                    Send(TerminalInput.EncodeKittyKey(kittyCode));
                else
                {
                    var mappedKey = MapKey(e.Key);
                    Send(mappedKey != TerminalKey.Unknown
                        ? TerminalInput.EncodeKey(mappedKey, allModifiers, term.ApplicationCursorKeys)
                        : TerminalInput.EncodeKittyKey(kittyCode, allModifiers));
                }
                e.Handled = true;
                return;
            }
        }
        var key = MapKey(e.Key);
        if (key != TerminalKey.Unknown)
        {
            Send(TerminalInput.EncodeKey(key, modifiers, term.ApplicationCursorKeys));
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text))
        {
            if (_inputCompatibilityEnabled && CompatibilityResolver is not null)
            {
                var issues = InputCompatibility.Analyze(e.Text);
                if (issues.Count > 0)
                {
                    var text = e.Text;
                    e.Handled = true;
                    _ = ResolveCompatibilityInputAsync(text, issues);
                    return;
                }
            }
            var bytes = TerminalInput.EncodeText(e.Text);
            if (bytes.Length > 0)
            {
                Send(bytes);
                e.Handled = true;
                return;
            }
        }
        base.OnTextInput(e);
    }

    private async Task ResolveCompatibilityInputAsync(string text, IReadOnlyList<InputCompatibilityIssue> issues)
    {
        try
        {
            var choice = await CompatibilityResolver!(text, issues);
            var payload = choice switch
            {
                InputCompatibilityChoice.UseAscii => InputCompatibility.Normalize(text),
                InputCompatibilityChoice.KeepOriginal => text,
                _ => null,
            };
            if (string.IsNullOrEmpty(payload)) return;
            var bytes = TerminalInput.EncodeText(payload);
            if (bytes.Length > 0) Send(bytes);
        }
        catch (Exception) { }
    }

    private void Send(byte[] bytes)
    {
        if (bytes.Length == 0) return;
        if (_selection is not null || _scrollOffset != 0)
        {
            _selection = null;
            _scrollOffset = 0;
            InvalidateVisual();
        }
        Input?.Invoke(bytes);
    }

    private static TerminalModifiers ToModifiers(KeyModifiers modifiers)
    {
        var result = TerminalModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift)) result |= TerminalModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Alt)) result |= TerminalModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= TerminalModifiers.Control;
        return result;
    }

    private static bool KittyDisambiguatedCode(Key key, out int code)
    {
        code = key switch
        {
            Key.Escape => 27,
            Key.Enter => 13,
            Key.Tab => 9,
            Key.Back => 127,
            _ => 0,
        };
        return code != 0;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        var term = _terminal;
        if (term is { Win32InputMode: true })
        {
            var vk = Win32VirtualKey(e.Key);
            if (vk != 0)
            {
                Send(TerminalInput.EncodeWin32Key(vk, 0, 0, 0, (int)ToModifiers(e.KeyModifiers), 1));
                e.Handled = true;
                return;
            }
        }
        base.OnKeyUp(e);
    }

    private static int Win32VirtualKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 0x41 + (key - Key.A),
        >= Key.D0 and <= Key.D9 => 0x30 + (key - Key.D0),
        Key.Enter => 0x0D, Key.Tab => 0x09, Key.Escape => 0x1B, Key.Back => 0x08, Key.Delete => 0x2E,
        Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28, Key.Home => 0x24, Key.End => 0x23,
        Key.Space => 0x20, _ => 0,
    };

    private static int Win32Unicode(Key key, bool shift)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            var ch = (char)('a' + (key - Key.A));
            return shift ? char.ToUpperInvariant(ch) : ch;
        }
        if (key is >= Key.D0 and <= Key.D9) return '0' + (key - Key.D0);
        return key == Key.Enter ? 13 : key == Key.Tab ? 9 : 0;
    }

    private static TerminalKey MapKey(Key key) => key switch
    {
        Key.Up => TerminalKey.Up,
        Key.Down => TerminalKey.Down,
        Key.Left => TerminalKey.Left,
        Key.Right => TerminalKey.Right,
        Key.Home => TerminalKey.Home,
        Key.End => TerminalKey.End,
        Key.PageUp => TerminalKey.PageUp,
        Key.PageDown => TerminalKey.PageDown,
        Key.Insert => TerminalKey.Insert,
        Key.Delete => TerminalKey.Delete,
        Key.Back => TerminalKey.Backspace,
        Key.Enter or Key.Return => TerminalKey.Enter,
        Key.Tab => TerminalKey.Tab,
        Key.Escape => TerminalKey.Escape,
        Key.F1 => TerminalKey.F1,
        Key.F2 => TerminalKey.F2,
        Key.F3 => TerminalKey.F3,
        Key.F4 => TerminalKey.F4,
        Key.F5 => TerminalKey.F5,
        Key.F6 => TerminalKey.F6,
        Key.F7 => TerminalKey.F7,
        Key.F8 => TerminalKey.F8,
        Key.F9 => TerminalKey.F9,
        Key.F10 => TerminalKey.F10,
        Key.F11 => TerminalKey.F11,
        Key.F12 => TerminalKey.F12,
        _ => TerminalKey.Unknown,
    };

internal sealed class TerminalAutomationPeer : ControlAutomationPeer
{
    private readonly TerminalControl _owner;
    public TerminalAutomationPeer(TerminalControl owner) : base(owner) => _owner = owner;
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
    protected override string? GetNameCore() => AutomationProperties.GetName(_owner) ?? "Terminal";
    protected override string? GetHelpTextCore() => "Interactive terminal output. Use the search shortcut to search visible output.";
}

}
