using System.Text;

namespace Attoy.Terminal;

/// <summary>
/// VT/xterm-compatible terminal emulator core: UTF-8 input, screen buffer with
/// scrollback, alternate screen, SGR colors/styles, cursor movement and common
/// erase/edit/scroll/mode sequences. Rendering and I/O are owned by callers.
/// </summary>
public sealed class TerminalEmulator
{
    private sealed class ScreenBuffer
    {
        public TerminalCell[][] Lines;
        public bool[] Wrapped;
        public int Columns { get; private set; }
        public int Rows { get; private set; }

        public ScreenBuffer(int columns, int rows)
        {
            Columns = columns;
            Rows = rows;
            Lines = new TerminalCell[rows][];
            Wrapped = new bool[rows];
            for (var i = 0; i < rows; i++) Lines[i] = NewLine(columns, default);
        }

        public static TerminalCell[] NewLine(int columns, TerminalStyle style)
        {
            var line = new TerminalCell[columns];
            Array.Fill(line, TerminalCell.Blank(style));
            return line;
        }

        public void Clear(TerminalStyle style)
        {
            for (var i = 0; i < Rows; i++)
            {
                Lines[i] = NewLine(Columns, style);
                Wrapped[i] = false;
            }
        }

        public void ClearLine(int row, TerminalStyle style)
        {
            Lines[row] = NewLine(Columns, style);
            Wrapped[row] = false;
        }

        public void Replace(TerminalCell[][] lines, bool[] wrapped, int columns, int rows)
        {
            Lines = lines;
            Wrapped = wrapped;
            Columns = columns;
            Rows = rows;
        }

        public void Resize(int columns, int rows)
        {
            var next = new TerminalCell[rows][];
            var nextWrapped = new bool[rows];
            for (var r = 0; r < rows; r++)
            {
                var line = NewLine(columns, default);
                if (r < Rows)
                {
                    var old = Lines[r];
                    Array.Copy(old, line, Math.Min(columns, old.Length));
                    nextWrapped[r] = columns >= Columns && Wrapped[r];
                }
                next[r] = line;
            }
            Lines = next;
            Wrapped = nextWrapped;
            Columns = columns;
            Rows = rows;
        }
    }

    private enum ParseState
    {
        Ground,
        Escape,
        Csi,
        Osc,
        OscEscape,
        IgnoreString,
        IgnoreStringEscape,
        CharsetIgnore,
        Apc,
        ApcEscape,
        Dcs,
        DcsEscape,
    }

    private readonly Decoder _decoder = new UTF8Encoding(false, false).GetDecoder();
    private readonly Queue<byte[]> _responses = new();
    private readonly List<TerminalCell[]> _scrollback = [];
    private readonly List<bool> _scrollbackWrapped = [];
    private int _scrollbackLimit;
    private ScreenBuffer _main;
    private ScreenBuffer _alt;
    private ScreenBuffer _active;
    private bool _onAlt;

    private int _row;
    private int _col;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _pendingWrap;
    private TerminalStyle _style;
    private (int Row, int Col, TerminalStyle Style) _savedCursor;

    private ParseState _state = ParseState.Ground;
    private readonly StringBuilder _params = new();
    private readonly StringBuilder _oscText = new();
    private readonly StringBuilder _stringText = new();
    private readonly TerminalImageState _imageState = new();
    private Rune _lastPrinted = new(' ');
    private string? _currentLink;

    public TerminalEmulator(int columns, int rows, int scrollbackLimit = 5000)
    {
        if (columns < 1) throw new ArgumentOutOfRangeException(nameof(columns));
        if (rows < 1) throw new ArgumentOutOfRangeException(nameof(rows));
        _scrollbackLimit = Math.Max(0, scrollbackLimit);
        _main = new ScreenBuffer(columns, rows);
        _alt = new ScreenBuffer(columns, rows);
        _active = _main;
        _scrollTop = 0;
        _scrollBottom = rows - 1;
        _style = TerminalStyle.Default;
    }

    public TerminalImageState ImageState => _imageState;
    public IReadOnlyList<TerminalInlineImage> InlineImages => _imageState.Images;
    public event Action? InlineImagesChanged;
    public bool Win32InputMode { get; private set; }
    /// <summary>When true, SIXEL is advertised in DA1 and DCS sixel sequences are decoded.</summary>
    public bool SixelAdvertise { get; set; } = true;
    public IReadOnlyList<(int StartRow, int EndRow)> CommandBlockRanges => _commandBlockRanges;
    private readonly List<(int StartRow, int EndRow)> _commandBlockRanges = [];
    private readonly HashSet<int> _collapsedBlocks = [];
    private int? _openCommandBlockRow;

    public int Columns => _active.Columns;
    public int Rows => _active.Rows;
    public int CursorRow => _row;
    public int CursorColumn => _col;
    public bool CursorVisible { get; private set; } = true;
    public bool IsAlternateScreen => _onAlt;
    public string Title { get; private set; } = string.Empty;
    public string? CurrentDirectory { get; private set; }
    public bool BracketedPaste { get; private set; }
    public bool ApplicationCursorKeys { get; private set; }
    public bool AutoWrap { get; private set; } = true;
    public bool InsertMode { get; private set; }
    public bool SynchronizedOutput { get; private set; }
    public int ScrollbackCount => _scrollback.Count;
    public int TotalLines => _scrollback.Count + Rows;
    public bool MouseReporting { get; private set; }
    public bool MouseButtonMotion { get; private set; }
    public bool MouseAnyMotion { get; private set; }
    public bool MouseSgrEncoding { get; private set; }
    public bool MouseUrxvtEncoding { get; private set; }
    public bool FocusReporting { get; private set; }
    /// <summary>DECSCUSR cursor style: 0 default, 1/2 block, 3/4 underline, 5/6 bar (odd blinks).</summary>
    public int CursorStyle { get; private set; }
    public int KittyKeyboardFlags { get; private set; }
    private readonly Stack<int> _kittyKeyboardStack = new();
    public TerminalStyle CurrentStyle => _style;

    public event Action<string>? TitleChanged;
    public event Action? Bell;
    public event Action<string>? DirectoryChanged;
    /// <summary>OSC 133 shell integration markers.</summary>
    public event Action? PromptStarted;
    public event Action? CommandStarted;
    public event Action<int?>? CommandFinished;
    public bool AtShellPrompt { get; private set; }
    /// <summary>Raised when an application requests writing text to the local clipboard via OSC 52.</summary>
    public event Action<string>? ClipboardWriteRequested;

    /// <summary>Updates the scrollback limit (int.MaxValue keeps unlimited lines); trims existing history if needed.</summary>
    public void SetScrollbackLimit(int limit)
    {
        _scrollbackLimit = Math.Max(0, limit);
        if (_scrollback.Count > _scrollbackLimit)
        {
            var removed = _scrollback.Count - _scrollbackLimit;
            _scrollback.RemoveRange(0, removed);
            _scrollbackWrapped.RemoveRange(0, removed);
            ShiftLogicalRows(-removed);
        }
    }

    private void ShiftLogicalRows(int delta)
    {
        if (delta == 0) return;
        for (var i = 0; i < _commandBlockRanges.Count; i++)
            _commandBlockRanges[i] = (_commandBlockRanges[i].StartRow + delta, _commandBlockRanges[i].EndRow + delta);
        if (_openCommandBlockRow is { } open) _openCommandBlockRow = open + delta;
        _imageState.ShiftRows(-delta);
    }

    public TerminalCell GetCell(int row, int column) => _active.Lines[row][column];

    public IReadOnlyList<TerminalCell> GetRow(int row) => _active.Lines[row];

    /// <summary>True when this visual row soft-wrapped into the next row.</summary>
    public bool IsRowWrapped(int logicalRow)
    {
        if (logicalRow < 0 || logicalRow >= TotalLines) return false;
        return logicalRow < _scrollback.Count
            ? _scrollbackWrapped[logicalRow]
            : _active.Wrapped[logicalRow - _scrollback.Count];
    }

    public IReadOnlyList<TerminalCell> GetScrollbackLine(int index) => _scrollback[index];

    /// <summary>Line in logical coordinates: scrollback first, then the visible screen rows.</summary>
    public IReadOnlyList<TerminalCell> GetLogicalLine(int logicalIndex)
    {
        if (logicalIndex < 0 || logicalIndex >= TotalLines) return [];
        return logicalIndex < _scrollback.Count
            ? _scrollback[logicalIndex]
            : _active.Lines[logicalIndex - _scrollback.Count];
    }

    /// <summary>Visible row as plain text (wide-cell continuations omitted, trailing blanks trimmed).</summary>
    public string GetRowText(int row)
    {
        var line = _active.Lines[row];
        var sb = new StringBuilder(line.Length);
        foreach (var cell in line)
        {
            if (cell.IsContinuation) continue;
            sb.Append(cell.Text);
        }
        return sb.ToString().TrimEnd(' ');
    }

    public string GetScreenText() => string.Join('\n', Enumerable.Range(0, Rows).Select(GetRowText));

    public string GetScrollbackText() => string.Join('\n', _scrollback.Select(LineText));

    private static string LineText(TerminalCell[] line)
    {
        var sb = new StringBuilder(line.Length);
        foreach (var cell in line)
        {
            if (cell.IsContinuation) continue;
            sb.Append(cell.Text);
        }
        return sb.ToString().TrimEnd(' ');
    }

    public byte[] TakeResponses()
    {
        if (_responses.Count == 0) return [];
        using var ms = new MemoryStream();
        while (_responses.Count > 0)
        {
            var item = _responses.Dequeue();
            ms.Write(item, 0, item.Length);
        }
        return ms.ToArray();
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        var chars = new char[Encoding.UTF8.GetMaxCharCount(data.Length)];
        var count = _decoder.GetChars(data, chars, flush: false);
        var index = 0;
        while (index < count)
        {
            if (Rune.DecodeFromUtf16(chars.AsSpan(index, count - index), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }
            index += consumed;
            ProcessRune(rune);
        }
    }

    public void Resize(int columns, int rows)
    {
        if (columns < 1) columns = 1;
        if (rows < 1) rows = 1;
        if (!_onAlt && columns != _main.Columns)
        {
            ReflowMain(columns, rows);
            _alt.Resize(columns, rows);
            _scrollTop = 0;
            _scrollBottom = rows - 1;
            _pendingWrap = false;
            _savedCursor.Row = Math.Clamp(_savedCursor.Row, 0, rows - 1);
            _savedCursor.Col = Math.Clamp(_savedCursor.Col, 0, columns - 1);
            return;
        }
        _main.Resize(columns, rows);
        _alt.Resize(columns, rows);
        _scrollTop = 0;
        _scrollBottom = rows - 1;
        _row = Math.Clamp(_row, 0, rows - 1);
        _col = Math.Clamp(_col, 0, columns - 1);
        _savedCursor.Row = Math.Clamp(_savedCursor.Row, 0, rows - 1);
        _savedCursor.Col = Math.Clamp(_savedCursor.Col, 0, columns - 1);
        _pendingWrap = false;
    }

    private static bool IsDefaultBlank(TerminalCell[] line)
    {
        foreach (var cell in line)
            if (!cell.IsBlank || cell.Style != default || cell.Link is not null) return false;
        return true;
    }

    private static bool IsTrimmableBlank(TerminalCell cell) =>
        cell.IsBlank && cell.Style == default && cell.Link is null;

    private void ReflowMain(int newColumns, int newRows)
    {
        var oldScroll = _scrollback.Count;
        var oldMainRows = _main.Rows;
        var totalRows = oldScroll + oldMainRows;
        var cursorAbs = oldScroll + _row;
        var lastRow = totalRows - 1;
        while (lastRow > cursorAbs)
        {
            var line = lastRow < oldScroll ? _scrollback[lastRow] : _main.Lines[lastRow - oldScroll];
            var wrapped = lastRow < oldScroll ? _scrollbackWrapped[lastRow] : _main.Wrapped[lastRow - oldScroll];
            if (!wrapped && IsDefaultBlank(line)) lastRow--;
            else break;
        }
        var paragraphs = new List<List<TerminalCell>>();
        var current = new List<TerminalCell>();
        var cursorParagraph = -1;
        var cursorOffsetInParagraph = 0;
        for (var i = 0; i <= lastRow; i++)
        {
            var line = i < oldScroll ? _scrollback[i] : _main.Lines[i - oldScroll];
            var wrapped = i < oldScroll ? _scrollbackWrapped[i] : _main.Wrapped[i - oldScroll];
            var len = line.Length;
            while (len > 0 && IsTrimmableBlank(line[len - 1])) len--;
            if (i == cursorAbs && cursorParagraph < 0)
            {
                cursorParagraph = paragraphs.Count;
                cursorOffsetInParagraph = current.Count + Math.Min(_col, len);
            }
            for (var c = 0; c < len; c++) current.Add(line[c]);
            if (!wrapped)
            {
                paragraphs.Add(current);
                current = new List<TerminalCell>();
            }
        }
        if (current.Count > 0) paragraphs.Add(current);
        if (paragraphs.Count == 0) paragraphs.Add([]);
        if (cursorParagraph < 0)
        {
            cursorParagraph = paragraphs.Count - 1;
            cursorOffsetInParagraph = paragraphs[^1].Count;
        }

        var newLines = new List<TerminalCell[]>();
        var newWrapped = new List<bool>();
        var newCursorLine = 0;
        var newCursorCol = 0;
        var cursorMapped = false;
        for (var p = 0; p < paragraphs.Count; p++)
        {
            var cells = paragraphs[p];
            if (cells.Count == 0)
            {
                newLines.Add(ScreenBuffer.NewLine(newColumns, default));
                newWrapped.Add(false);
                if (p == cursorParagraph)
                {
                    newCursorLine = newLines.Count - 1;
                    newCursorCol = 0;
                    cursorMapped = true;
                }
                continue;
            }
            var pos = 0;
            while (pos < cells.Count)
            {
                var take = Math.Min(newColumns, cells.Count - pos);
                if (pos + take < cells.Count && take > 0 && cells[pos + take - 1].Width == 2) take--;
                if (take <= 0) take = 1;
                var line = ScreenBuffer.NewLine(newColumns, default);
                for (var c = 0; c < take; c++) line[c] = cells[pos + c];
                newLines.Add(line);
                var continues = pos + take < cells.Count;
                newWrapped.Add(continues);
                if (p == cursorParagraph && !cursorMapped && (cursorOffsetInParagraph < pos + take || !continues))
                {
                    newCursorLine = newLines.Count - 1;
                    newCursorCol = Math.Clamp(cursorOffsetInParagraph - pos, 0, newColumns - 1);
                    cursorMapped = true;
                }
                pos += take;
            }
        }
        var totalNew = newLines.Count;
        var screenStart = Math.Max(0, totalNew - newRows);
        var scrollCount = Math.Min(screenStart, _scrollbackLimit);
        var scrollSkip = screenStart - scrollCount;
        _scrollback.Clear();
        _scrollbackWrapped.Clear();
        for (var i = scrollSkip; i < screenStart; i++)
        {
            _scrollback.Add(newLines[i]);
            _scrollbackWrapped.Add(newWrapped[i]);
        }
        var screenLines = new TerminalCell[newRows][];
        var screenWrapped = new bool[newRows];
        for (var r = 0; r < newRows; r++)
        {
            var index = screenStart + r;
            if (index < totalNew)
            {
                screenLines[r] = newLines[index];
                screenWrapped[r] = newWrapped[index];
            }
            else
            {
                screenLines[r] = ScreenBuffer.NewLine(newColumns, default);
            }
        }
        _main.Replace(screenLines, screenWrapped, newColumns, newRows);
        _row = newCursorLine >= screenStart ? Math.Min(newRows - 1, newCursorLine - screenStart) : 0;
        _col = Math.Clamp(newCursorCol, 0, newColumns - 1);
    }

    private void ProcessRune(Rune rune)
    {
        switch (_state)
        {
            case ParseState.Ground:
                ProcessGround(rune);
                break;
            case ParseState.Escape:
                ProcessEscape(rune);
                break;
            case ParseState.Csi:
                ProcessCsi(rune);
                break;
            case ParseState.Osc:
                if (rune.Value == 0x07)
                {
                    DispatchOsc();
                    _state = ParseState.Ground;
                }
                else if (rune.Value == 0x1b)
                {
                    _state = ParseState.OscEscape;
                }
                else
                {
                    _oscText.Append(rune.ToString());
                }
                break;
            case ParseState.OscEscape:
                if (rune.Value == '\\')
                {
                    DispatchOsc();
                    _state = ParseState.Ground;
                }
                else
                {
                    _state = ParseState.Ground;
                }
                break;
            case ParseState.Apc:
                if (rune.Value == 0x07 || rune.Value == 0x9c)
                {
                    DispatchApc();
                    _state = ParseState.Ground;
                }
                else if (rune.Value == 0x1b) _state = ParseState.ApcEscape;
                else _stringText.Append(rune.ToString());
                break;
            case ParseState.ApcEscape:
                if (rune.Value == '\\') DispatchApc();
                _state = ParseState.Ground;
                break;
            case ParseState.Dcs:
                if (rune.Value == 0x07 || rune.Value == 0x9c)
                {
                    DispatchDcs();
                    _state = ParseState.Ground;
                }
                else if (rune.Value == 0x1b) _state = ParseState.DcsEscape;
                else _stringText.Append(rune.ToString());
                break;
            case ParseState.DcsEscape:
                if (rune.Value == '\\') DispatchDcs();
                _state = ParseState.Ground;
                break;
            case ParseState.IgnoreString:
                if (rune.Value == 0x1b) _state = ParseState.IgnoreStringEscape;
                break;
            case ParseState.IgnoreStringEscape:
                _state = rune.Value == '\\' ? ParseState.Ground : ParseState.IgnoreString;
                break;
            case ParseState.CharsetIgnore:
                _state = ParseState.Ground;
                break;
        }
    }

    private void ProcessGround(Rune rune)
    {
        switch (rune.Value)
        {
            case 0x1b:
                _state = ParseState.Escape;
                return;
            case 0x07:
                Bell?.Invoke();
                return;
            case 0x08: // BS
                _pendingWrap = false;
                if (_col > 0) _col--;
                return;
            case 0x09: // HT
                _pendingWrap = false;
                _col = Math.Min(Columns - 1, (_col / 8 + 1) * 8);
                return;
            case 0x0a: // LF
            case 0x0b:
            case 0x0c:
                _active.Wrapped[_row] = false;
                LineFeed();
                return;
            case 0x0d: // CR
                _pendingWrap = false;
                _col = 0;
                return;
            case 0x0e:
            case 0x0f:
                return; // charset shift out/in (not implemented)
        }
        if (rune.Value < 0x20 || rune.Value == 0x7f) return;
        Print(rune);
    }

    private void Print(Rune rune)
    {
        var width = UnicodeWidth.GetWidth(rune.Value);
        if (width == 0)
        {
            AppendCombining(rune);
            return;
        }
        if (_pendingWrap)
        {
            if (AutoWrap)
            {
                _active.Wrapped[_row] = true;
                _col = 0;
                LineFeed();
            }
            else
            {
                _pendingWrap = false;
            }
        }
        if (width == 2 && _col == Columns - 1)
        {
            if (AutoWrap)
            {
                ClearCell(_row, _col);
                _active.Wrapped[_row] = true;
                _col = 0;
                LineFeed();
            }
            else
            {
                width = 1;
            }
        }
        var line = _active.Lines[_row];
        if (InsertMode)
        {
            for (var c = Columns - 1; c >= _col + width; c--)
                line[c] = line[c - width];
        }
        ClearCell(_row, _col);
        if (width == 2 && _col + 1 < Columns) ClearCell(_row, _col + 1);
        line = _active.Lines[_row];
        line[_col] = new TerminalCell(rune.ToString(), width, _style, _currentLink);
        if (width == 2 && _col + 1 < Columns)
            line[_col + 1] = TerminalCell.Continuation(_style);
        _lastPrinted = rune;
        _col += width;
        if (_col >= Columns)
        {
            _col = Columns - 1;
            _pendingWrap = true;
        }
    }

    private void AppendCombining(Rune rune)
    {
        if (_row < 0 || _row >= Rows) return;
        var col = _col;
        if (_pendingWrap) col = Columns - 1;
        else if (col > 0) col--;
        else if (_row > 0) { _row--; col = Columns - 1; }
        else return;
        var line = _active.Lines[_row];
        if (col >= 0 && col < Columns && line[col].IsContinuation && col > 0) col--;
        if (col < 0 || col >= Columns) return;
        var cell = line[col];
        line[col] = cell with { Text = cell.Text + rune.ToString() };
    }

    private void ClearCell(int row, int col)
    {
        var line = _active.Lines[row];
        if (col < 0 || col >= Columns) return;
        if (line[col].IsContinuation && col > 0)
            line[col - 1] = TerminalCell.Blank(EraseStyle());
        if (line[col].Width == 2 && col + 1 < Columns && line[col + 1].IsContinuation)
            line[col + 1] = TerminalCell.Blank(EraseStyle());
        line[col] = TerminalCell.Blank(EraseStyle());
    }

    private TerminalStyle EraseStyle() => new(TerminalColor.Default, _style.Background);

    private void LineFeed()
    {
        _pendingWrap = false;
        if (_row == _scrollBottom)
            ScrollUp(1);
        else if (_row < Rows - 1)
            _row++;
    }

    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_row == _scrollTop)
            ScrollDown(1);
        else if (_row > 0)
            _row--;
    }

    private void ScrollUp(int count)
    {
        count = Math.Clamp(count, 0, _scrollBottom - _scrollTop + 1);
        for (var i = 0; i < count; i++)
        {
            var top = _active.Lines[_scrollTop];
            var topWrapped = _active.Wrapped[_scrollTop];
            if (_scrollTop == 0 && !_onAlt && _scrollbackLimit > 0)
            {
                _scrollback.Add(top);
                _scrollbackWrapped.Add(topWrapped);
                if (_scrollback.Count > _scrollbackLimit)
                {
                    _scrollback.RemoveAt(0);
                    _scrollbackWrapped.RemoveAt(0);
                    ShiftLogicalRows(-1);
                }
            }
            for (var r = _scrollTop; r < _scrollBottom; r++)
            {
                _active.Lines[r] = _active.Lines[r + 1];
                _active.Wrapped[r] = _active.Wrapped[r + 1];
            }
            _active.Lines[_scrollBottom] = ScreenBuffer.NewLine(Columns, default);
            _active.Wrapped[_scrollBottom] = false;
        }
    }

    private void ScrollDown(int count)
    {
        count = Math.Clamp(count, 0, _scrollBottom - _scrollTop + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _scrollBottom; r > _scrollTop; r--)
            {
                _active.Lines[r] = _active.Lines[r - 1];
                _active.Wrapped[r] = _active.Wrapped[r - 1];
            }
            _active.Lines[_scrollTop] = ScreenBuffer.NewLine(Columns, default);
            _active.Wrapped[_scrollTop] = false;
        }
    }

    private void ProcessEscape(Rune rune)
    {
        _state = ParseState.Ground;
        switch (rune.Value)
        {
            case '[':
                _params.Clear();
                _state = ParseState.Csi;
                break;
            case ']':
                _oscText.Clear();
                _state = ParseState.Osc;
                break;
            case '7':
                SaveCursor();
                break;
            case '8':
                RestoreCursor();
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                _col = 0;
                LineFeed();
                break;
            case 'M':
                ReverseIndex();
                break;
            case 'c':
                Reset();
                break;
            case 'P':
                _stringText.Clear();
                _state = ParseState.Dcs;
                break;
            case '_':
                _stringText.Clear();
                _state = ParseState.Apc;
                break;
            case 'X':
            case '^':
                _state = ParseState.IgnoreString;
                break;
            case '(':
            case ')':
            case '*':
            case '+':
            case '-':
            case '.':
            case '/':
            case '#':
                // Designate character set / DEC alignment: consume the next character.
                _state = ParseState.CharsetIgnore;
                break;
        }
    }

    private void SaveCursor()
    {
        _savedCursor = (_row, _col, _style);
        _pendingWrap = false;
    }

    private void RestoreCursor()
    {
        _row = Math.Clamp(_savedCursor.Row, 0, Rows - 1);
        _col = Math.Clamp(_savedCursor.Col, 0, Columns - 1);
        _style = _savedCursor.Style;
        _pendingWrap = false;
    }

    private void ProcessCsi(Rune rune)
    {
        if (rune.Value is >= 0x40 and <= 0x7e)
        {
            DispatchCsi((char)rune.Value, _params.ToString());
            _params.Clear();
            _state = ParseState.Ground;
            return;
        }
        if (rune.Value < 0x20)
        {
            // C0 controls inside CSI execute immediately in xterm.
            if (rune.Value == 0x1b)
            {
                _state = ParseState.Escape;
                _params.Clear();
            }
            else
            {
                ProcessGround(rune);
            }
            return;
        }
        _params.Append((char)rune.Value);
    }

    private static int[] ParseParams(string raw, out char prefix)
    {
        prefix = '\0';
        if (raw.Length > 0 && raw[0] is '?' or '>' or '!' or '=' or '<')
        {
            prefix = raw[0];
            raw = raw[1..];
        }
        if (raw.Length == 0) return [];
        var parts = raw.Split(';');
        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var piece = parts[i];
            var colon = piece.IndexOf(':');
            if (colon >= 0) piece = piece[..colon];
            values[i] = int.TryParse(piece, out var v) ? v : 0;
        }
        return values;
    }

    private static int Param(int[] p, int index, int defaultValue) =>
        index < p.Length && p[index] > 0 ? p[index] : defaultValue;

    private static int RawParam(int[] p, int index, int defaultValue) =>
        index < p.Length ? p[index] : defaultValue;

    private void DispatchCsi(char final, string raw)
    {
        if (raw.Contains("9001", StringComparison.Ordinal))
            Win32InputMode = final == 'h';
        if (final == 'J' && (raw == "2" || raw == "3" || raw == "?2" || raw == "?3"))
        {
            _imageState.Clear();
            InlineImagesChanged?.Invoke();
        }
        var p = ParseParams(raw, out var prefix);
        if (final == 'u' && prefix is '>' or '<' or '=' or '?')
        {
            if (prefix == '>')
            {
                _kittyKeyboardStack.Push(KittyKeyboardFlags);
                KittyKeyboardFlags = RawParam(p, 0, 0);
            }
            else if (prefix == '<')
            {
                var count = Math.Max(1, RawParam(p, 0, 1));
                while (count-- > 0 && _kittyKeyboardStack.Count > 0)
                    KittyKeyboardFlags = _kittyKeyboardStack.Pop();
                if (_kittyKeyboardStack.Count == 0) KittyKeyboardFlags = 0;
            }
            else if (prefix == '=') KittyKeyboardFlags = RawParam(p, 0, 0);
            else QueueResponse($"\x1b[?{KittyKeyboardFlags}u");
            return;
        }
        if (prefix == '?' || prefix == '>' || prefix == '!')
        {
            if (final is 'h' or 'l' && prefix == '?')
            {
                foreach (var mode in p)
                    SetPrivateMode(mode, final == 'h');
                return;
            }
            if (final == 'c' && prefix == '>') return; // secondary DA
            return;
        }
        if (prefix != '\0') return;

        switch (final)
        {
            case 'A': MoveCursor(-Param(p, 0, 1), 0); break;
            case 'B': MoveCursor(Param(p, 0, 1), 0); break;
            case 'C': MoveCursor(0, Param(p, 0, 1)); break;
            case 'D': MoveCursor(0, -Param(p, 0, 1)); break;
            case 'E': MoveCursor(Param(p, 0, 1), 0); _col = 0; break;
            case 'F': MoveCursor(-Param(p, 0, 1), 0); _col = 0; break;
            case 'G':
            case '`':
                _pendingWrap = false;
                _col = Math.Clamp(Param(p, 0, 1) - 1, 0, Columns - 1);
                break;
            case 'd':
                _pendingWrap = false;
                _row = Math.Clamp(Param(p, 0, 1) - 1, 0, Rows - 1);
                break;
            case 'H':
            case 'f':
                _pendingWrap = false;
                _row = Math.Clamp(Param(p, 0, 1) - 1, 0, Rows - 1);
                _col = Math.Clamp(Param(p, 1, 1) - 1, 0, Columns - 1);
                break;
            case 'J': EraseDisplay(RawParam(p, 0, 0)); break;
            case 'K': EraseLine(RawParam(p, 0, 0)); break;
            case 'L': InsertLines(Param(p, 0, 1)); break;
            case 'M': DeleteLines(Param(p, 0, 1)); break;
            case '@': InsertChars(Param(p, 0, 1)); break;
            case 'P': DeleteChars(Param(p, 0, 1)); break;
            case 'X': EraseChars(Param(p, 0, 1)); break;
            case 'S': ScrollUp(Param(p, 0, 1)); break;
            case 'T': ScrollDown(Param(p, 0, 1)); break;
            case 'r':
                _scrollTop = Math.Clamp(Param(p, 0, 1) - 1, 0, Rows - 1);
                _scrollBottom = Math.Clamp(Param(p, 1, Rows) - 1, _scrollTop, Rows - 1);
                _pendingWrap = false;
                _row = 0;
                _col = 0;
                break;
            case 'm': ApplySgr(p); break;
            case 'h':
                foreach (var mode in p) ApplyAnsiMode(mode, true);
                break;
            case 'l':
                foreach (var mode in p) ApplyAnsiMode(mode, false);
                break;
            case 'n':
                if (RawParam(p, 0, 0) == 6)
                    QueueResponse($"\x1b[{_row + 1};{_col + 1}R");
                else if (RawParam(p, 0, 0) == 5)
                    QueueResponse("\x1b[0n");
                break;
            case 'c':
                QueueResponse(SixelAdvertise ? "\x1b[?1;2;4c" : "\x1b[?1;2c");
                break;
            case 's':
                if (p.Length == 0) SaveCursor();
                break;
            case 'u':
                if (raw.Length > 0 && raw.EndsWith(' '))
                {
                    var style = raw.TrimEnd(' ');
                    CursorStyle = int.TryParse(style, out var parsed) ? Math.Clamp(parsed, 0, 6) : 0;
                }
                else RestoreCursor();
                break;
            case 'q':
                if (raw.EndsWith(' '))
                {
                    var value = raw.TrimEnd(' ');
                    CursorStyle = int.TryParse(value, out var parsedStyle) ? Math.Clamp(parsedStyle, 0, 6) : 0;
                }
                break;
            case 'b':
                for (var i = 0; i < Param(p, 0, 1); i++) Print(_lastPrinted);
                break;
        }
    }

    private void MoveCursor(int deltaRow, int deltaCol)
    {
        _pendingWrap = false;
        _row = Math.Clamp(_row + deltaRow, 0, Rows - 1);
        _col = Math.Clamp(_col + deltaCol, 0, Columns - 1);
    }

    private void SetPrivateMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: ApplicationCursorKeys = on; break;
            case 7: AutoWrap = on; break;
            case 25: CursorVisible = on; break;
            case 47:
            case 1047:
            case 1049:
                SetAlternateScreen(on, saveCursor: mode == 1049);
                break;
            case 2004: BracketedPaste = on; break;
            case 1000: MouseReporting = on; if (!on) { MouseButtonMotion = false; MouseAnyMotion = false; } break;
            case 1002: MouseButtonMotion = on; if (on) { MouseReporting = true; MouseAnyMotion = false; } break;
            case 1003: MouseAnyMotion = on; if (on) { MouseReporting = true; MouseButtonMotion = true; } break;
            case 1006: MouseSgrEncoding = on; break;
            case 1015: MouseUrxvtEncoding = on; if (on) MouseReporting = true; break;
            case 1004: FocusReporting = on; break;
            case 2026: SynchronizedOutput = on; break;
        }
    }

    private void SetAlternateScreen(bool on, bool saveCursor)
    {
        if (on == _onAlt) return;
        if (on)
        {
            if (saveCursor) SaveCursor();
            _onAlt = true;
            _active = _alt;
            _active.Clear(default);
            _row = 0;
            _col = 0;
            _pendingWrap = false;
            _scrollTop = 0;
            _scrollBottom = Rows - 1;
        }
        else
        {
            _onAlt = false;
            _active = _main;
            _scrollTop = 0;
            _scrollBottom = Rows - 1;
            if (saveCursor) RestoreCursor();
            _pendingWrap = false;
        }
    }

    private void ApplyAnsiMode(int mode, bool on)
    {
        if (mode == 4) InsertMode = on;
    }

    private void ApplySgr(int[] p)
    {
        if (p.Length == 0) { _style = TerminalStyle.Default; return; }
        for (var i = 0; i < p.Length; i++)
        {
            var code = p[i];
            switch (code)
            {
                case 0: _style = TerminalStyle.Default; break;
                case 1: _style = _style with { Bold = true }; break;
                case 2: _style = _style with { Dim = true }; break;
                case 3: _style = _style with { Italic = true }; break;
                case 4: _style = _style with { Underline = true }; break;
                case 7: _style = _style with { Inverse = true }; break;
                case 9: _style = _style with { Strike = true }; break;
                case 22: _style = _style with { Bold = false, Dim = false }; break;
                case 23: _style = _style with { Italic = false }; break;
                case 24: _style = _style with { Underline = false }; break;
                case 27: _style = _style with { Inverse = false }; break;
                case 29: _style = _style with { Strike = false }; break;
                case >= 30 and <= 37: _style = _style.WithForeground(TerminalColor.Indexed((byte)(code - 30))); break;
                case 39: _style = _style.WithForeground(TerminalColor.Default); break;
                case >= 40 and <= 47: _style = _style.WithBackground(TerminalColor.Indexed((byte)(code - 40))); break;
                case 49: _style = _style.WithBackground(TerminalColor.Default); break;
                case >= 90 and <= 97: _style = _style.WithForeground(TerminalColor.Indexed((byte)(code - 90 + 8))); break;
                case >= 100 and <= 107: _style = _style.WithBackground(TerminalColor.Indexed((byte)(code - 100 + 8))); break;
                case 38:
                case 48:
                    if (i + 1 < p.Length && p[i + 1] == 5 && i + 2 < p.Length)
                    {
                        var color = TerminalColor.Indexed((byte)Math.Clamp(p[i + 2], 0, 255));
                        _style = code == 38 ? _style.WithForeground(color) : _style.WithBackground(color);
                        i += 2;
                    }
                    else if (i + 1 < p.Length && p[i + 1] == 2 && i + 4 < p.Length)
                    {
                        var color = TerminalColor.Rgb((byte)Math.Clamp(p[i + 2], 0, 255), (byte)Math.Clamp(p[i + 3], 0, 255), (byte)Math.Clamp(p[i + 4], 0, 255));
                        _style = code == 38 ? _style.WithForeground(color) : _style.WithBackground(color);
                        i += 4;
                    }
                    break;
            }
        }
    }

    private void EraseDisplay(int mode)
    {
        _pendingWrap = false;
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var r = _row + 1; r < Rows; r++) ClearLineSegment(r, 0, Columns - 1);
                break;
            case 1:
                EraseLine(1);
                for (var r = 0; r < _row; r++) ClearLineSegment(r, 0, Columns - 1);
                break;
            case 2:
                for (var r = 0; r < Rows; r++) _active.ClearLine(r, EraseStyle());
                break;
            case 3:
                for (var r = 0; r < Rows; r++) _active.ClearLine(r, EraseStyle());
                var cleared = _scrollback.Count;
                _scrollback.Clear();
                _scrollbackWrapped.Clear();
                ShiftLogicalRows(-cleared);
                break;
        }
    }

    private void EraseLine(int mode)
    {
        _pendingWrap = false;
        switch (mode)
        {
            case 0: ClearLineSegment(_row, _col, Columns - 1); break;
            case 1: ClearLineSegment(_row, 0, _col); break;
            case 2: _active.ClearLine(_row, EraseStyle()); break;
        }
    }

    private void ClearLineSegment(int row, int from, int to)
    {
        var line = _active.Lines[row];
        from = Math.Clamp(from, 0, Columns - 1);
        to = Math.Clamp(to, 0, Columns - 1);
        for (var c = from; c <= to; c++)
        {
            if (c > 0 && line[c].IsContinuation && c - 1 >= from) line[c - 1] = TerminalCell.Blank(EraseStyle());
            if (line[c].Width == 2 && c + 1 <= to && c + 1 < Columns) line[c + 1] = TerminalCell.Blank(EraseStyle());
            line[c] = TerminalCell.Blank(EraseStyle());
        }
    }

    private void InsertLines(int count)
    {
        if (_row < _scrollTop || _row > _scrollBottom) return;
        count = Math.Clamp(count, 0, _scrollBottom - _row + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _scrollBottom; r > _row; r--)
            {
                _active.Lines[r] = _active.Lines[r - 1];
                _active.Wrapped[r] = _active.Wrapped[r - 1];
            }
            _active.Lines[_row] = ScreenBuffer.NewLine(Columns, default);
            _active.Wrapped[_row] = false;
        }
        _pendingWrap = false;
    }

    private void DeleteLines(int count)
    {
        if (_row < _scrollTop || _row > _scrollBottom) return;
        count = Math.Clamp(count, 0, _scrollBottom - _row + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _row; r < _scrollBottom; r++)
            {
                _active.Lines[r] = _active.Lines[r + 1];
                _active.Wrapped[r] = _active.Wrapped[r + 1];
            }
            _active.Lines[_scrollBottom] = ScreenBuffer.NewLine(Columns, default);
            _active.Wrapped[_scrollBottom] = false;
        }
        _pendingWrap = false;
    }

    private void InsertChars(int count)
    {
        var line = _active.Lines[_row];
        count = Math.Clamp(count, 0, Columns - _col);
        if (count == 0) return;
        for (var c = Columns - 1; c >= _col + count; c--) line[c] = line[c - count];
        for (var c = _col; c < _col + count; c++) line[c] = TerminalCell.Blank(EraseStyle());
        _pendingWrap = false;
    }

    private void DeleteChars(int count)
    {
        var line = _active.Lines[_row];
        count = Math.Clamp(count, 0, Columns - _col);
        if (count == 0) return;
        for (var c = _col; c < Columns - count; c++) line[c] = line[c + count];
        for (var c = Columns - count; c < Columns; c++) line[c] = TerminalCell.Blank(EraseStyle());
        _pendingWrap = false;
    }

    private void EraseChars(int count)
    {
        count = Math.Clamp(count, 0, Columns - _col);
        if (count > 0) ClearLineSegment(_row, _col, _col + count - 1);
        _pendingWrap = false;
    }

    private void DispatchOsc()
    {
        var text = _oscText.ToString();
        var separator = text.IndexOf(';');
        var code = separator >= 0 ? text[..separator] : text;
        var body = separator >= 0 ? text[(separator + 1)..] : string.Empty;
        switch (code)
        {
            case "0":
            case "2":
                if (Title != body)
                {
                    Title = body;
                    TitleChanged?.Invoke(Title);
                }
                break;
            case "7":
                if (Uri.TryCreate(body, UriKind.Absolute, out var uri) && uri.IsFile)
                {
                    CurrentDirectory = Uri.UnescapeDataString(uri.AbsolutePath);
                    DirectoryChanged?.Invoke(CurrentDirectory);
                }
                break;
            case "52":
                HandleOsc52(body);
                break;
            case "8":
                HandleOsc8(body);
                break;
            case "133":
                HandleOsc133(body);
                break;
            case "1337":
                if (_imageState.FeedOsc1337(body, Math.Max(0, TotalLineIndex()), _col))
                    InlineImagesChanged?.Invoke();
                break;
        }
    }

    private int TotalLineIndex() => _onAlt ? _row : _scrollback.Count + _row;

    private void DispatchApc()
    {
        var body = _stringText.ToString();
        _stringText.Clear();
        var accepted = _imageState.FeedApc(body, TotalLineIndex(), _col);
        foreach (var response in _imageState.TakeResponses())
            QueueResponse(response);
        if (accepted)
            InlineImagesChanged?.Invoke();
    }

    private void DispatchDcs()
    {
        var body = _stringText.ToString();
        _stringText.Clear();
        if (SixelAdvertise && body.Contains('q') && _imageState.FeedSixel(body, TotalLineIndex(), _col))
            InlineImagesChanged?.Invoke();
    }

    public void CollapseCommandBlock(int index, bool collapsed = true)
    {
        if (index < 0 || index >= _commandBlockRanges.Count) return;
        if (collapsed) _collapsedBlocks.Add(index); else _collapsedBlocks.Remove(index);
    }

    public bool IsCommandBlockCollapsed(int index) => _collapsedBlocks.Contains(index);

    public void ClearInlineImages()
    {
        _imageState.Clear();
        InlineImagesChanged?.Invoke();
    }

    public void BeginFallbackCommandBlock()
    {
        if (_onAlt) return;
        _openCommandBlockRow ??= TotalLineIndex();
    }

    public void EndFallbackCommandBlock()
    {
        if (_openCommandBlockRow is not { } startRow) return;
        _openCommandBlockRow = null;
        AddCommandBlockRange(startRow, TotalLineIndex());
    }

    public void ClearCommandBlocks()
    {
        _commandBlockRanges.Clear();
        _collapsedBlocks.Clear();
        _openCommandBlockRow = null;
    }

    private void AddCommandBlockRange(int startRow, int endRow)
    {
        _commandBlockRanges.Add((Math.Clamp(startRow, -1000000, Math.Max(0, TotalLines - 1)), Math.Clamp(endRow, 0, Math.Max(0, TotalLines - 1))));
        if (_commandBlockRanges.Count > 100) _commandBlockRanges.RemoveAt(0);
    }

    private void HandleOsc133(string body)
    {
        var subSeparator = body.IndexOf(';');
        var marker = subSeparator >= 0 ? body[..subSeparator].Trim() : body.Trim();
        var argument = subSeparator >= 0 ? body[(subSeparator + 1)..].Trim() : string.Empty;
        switch (marker.ToUpperInvariant())
        {
            case "A":
                AtShellPrompt = true;
                PromptStarted?.Invoke();
                break;
            case "B":
                AtShellPrompt = true;
                break;
            case "C":
                AtShellPrompt = false;
                _openCommandBlockRow = TotalLineIndex();
                CommandStarted?.Invoke();
                break;
            case "D":
                AtShellPrompt = false;
                if (_openCommandBlockRow is { } startRow)
                {
                    AddCommandBlockRange(startRow, TotalLineIndex());
                    _openCommandBlockRow = null;
                }
                int? exitCode = int.TryParse(argument, out var parsed) ? parsed : null;
                CommandFinished?.Invoke(exitCode);
                break;
        }
    }

    private void HandleOsc8(string body)
    {
        var separator = body.IndexOf(';');
        if (separator < 0) return;
        var uri = body[(separator + 1)..].Trim();
        _currentLink = uri.Length is > 0 and <= 2048 && !uri.Any(char.IsControl) ? uri : null;
    }

    private void HandleOsc52(string body)
    {
        var separator = body.IndexOf(';');
        if (separator < 0) return;
        var selection = body[..separator];
        var payload = body[(separator + 1)..].Trim();
        if (payload.Length == 0 || payload == "?") return; // clipboard read is always refused
        if (!selection.Contains('c', StringComparison.Ordinal)) return;
        try
        {
            var raw = Convert.FromBase64String(payload);
            if (raw.Length > 1024 * 1024) return;
            var text = Encoding.UTF8.GetString(raw);
            if (text.Length > 0) ClipboardWriteRequested?.Invoke(text);
        }
        catch (FormatException) { }
    }

    private void QueueResponse(string response) => _responses.Enqueue(Encoding.ASCII.GetBytes(response));

    private void Reset()
    {
        _main.Clear(default);
        _alt.Clear(default);
        _onAlt = false;
        _active = _main;
        _row = 0;
        _col = 0;
        _scrollTop = 0;
        _scrollBottom = Rows - 1;
        _style = TerminalStyle.Default;
        _pendingWrap = false;
        CursorVisible = true;
        _imageState.Clear();
        _commandBlockRanges.Clear();
        _collapsedBlocks.Clear();
        _openCommandBlockRow = null;
        InlineImagesChanged?.Invoke();
        AutoWrap = true;
        InsertMode = false;
        BracketedPaste = false;
        ApplicationCursorKeys = false;
        MouseReporting = false;
        MouseButtonMotion = false;
        MouseAnyMotion = false;
        MouseSgrEncoding = false;
        MouseUrxvtEncoding = false;
        SynchronizedOutput = false;
        AtShellPrompt = false;
        _currentLink = null;
        Title = string.Empty;
    }
}
