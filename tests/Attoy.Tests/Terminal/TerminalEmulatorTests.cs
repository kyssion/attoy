using System.Text;
using Attoy.Terminal;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.Tests.Terminal;

[TestClass]
public sealed class TerminalEmulatorTests
{
    private static void Feed(TerminalEmulator term, string text) => term.Feed(Encoding.UTF8.GetBytes(text));

    [TestMethod]
    public void Plain_text_newlines_and_carriage_return()
    {
        var term = new TerminalEmulator(10, 3);
        Feed(term, "hello\r\nworld");
        Assert.AreEqual("hello", term.GetRowText(0));
        Assert.AreEqual("world", term.GetRowText(1));
        Assert.AreEqual(1, term.CursorRow);
        Assert.AreEqual(5, term.CursorColumn);
    }

    [TestMethod]
    public void Autowrap_scrolls_lines_into_scrollback()
    {
        var term = new TerminalEmulator(5, 2, scrollbackLimit: 3);
        Feed(term, "1234567890X");
        Assert.AreEqual("67890", term.GetRowText(0));
        Assert.AreEqual("X", term.GetRowText(1));
        Assert.AreEqual(1, term.ScrollbackCount);
        StringAssert.Contains(term.GetScrollbackText(), "12345");

        // Scrollback limit is honored.
        Feed(term, "\r\nabcdefghij");
        Assert.IsLessThanOrEqualTo(3, term.ScrollbackCount);
    }

    [TestMethod]
    public void Cursor_movement_cup_and_erase_line_display()
    {
        var term = new TerminalEmulator(10, 4);
        Feed(term, "aaaa\r\nbbbb\r\ncccc");
        Feed(term, "\x1b[2;2H"); // row 2 col 2 (1-based)
        Assert.AreEqual(1, term.CursorRow);
        Assert.AreEqual(1, term.CursorColumn);
        Feed(term, "\x1b[K"); // erase to end of line
        Assert.AreEqual("b", term.GetRowText(1));
        Feed(term, "\x1b[1;3H\x1b[J"); // erase from row 1 col 3 to end of display
        Assert.AreEqual("aa", term.GetRowText(0));
        Assert.AreEqual("", term.GetRowText(1));
        Assert.AreEqual("", term.GetRowText(2));
    }

    [TestMethod]
    public void Sgr_colors_and_attributes_apply_to_cells()
    {
        var term = new TerminalEmulator(20, 2);
        Feed(term, "\x1b[1;3;4;31;44mA\x1b[38;5;200;48;2;1;2;3mB\x1b[0mC");
        var a = term.GetCell(0, 0);
        Assert.AreEqual("A", a.Text);
        Assert.IsTrue(a.Style.Bold && a.Style.Italic && a.Style.Underline);
        Assert.AreEqual(TerminalColor.Indexed(1), a.Style.Foreground);
        Assert.AreEqual(TerminalColor.Indexed(4), a.Style.Background);
        var b = term.GetCell(0, 1);
        Assert.AreEqual(TerminalColor.Indexed(200), b.Style.Foreground);
        Assert.AreEqual(TerminalColor.Rgb(1, 2, 3), b.Style.Background);
        var c = term.GetCell(0, 2);
        Assert.AreEqual(TerminalStyle.Default, c.Style);
    }

    [TestMethod]
    public void Alternate_screen_restores_main_content_and_cursor()
    {
        var term = new TerminalEmulator(10, 3);
        Feed(term, "main");
        Feed(term, "\x1b[?1049h");
        Assert.IsTrue(term.IsAlternateScreen);
        Assert.AreEqual("", term.GetRowText(0));
        Feed(term, "alt");
        Assert.AreEqual("alt", term.GetRowText(0));
        Feed(term, "\x1b[?1049l");
        Assert.IsFalse(term.IsAlternateScreen);
        Assert.AreEqual("main", term.GetRowText(0));
        Assert.AreEqual(0, term.CursorRow);
        Assert.AreEqual(4, term.CursorColumn);
    }

    [TestMethod]
    public void Scroll_region_limits_scrolling_and_preserves_header()
    {
        var term = new TerminalEmulator(10, 4);
        Feed(term, "head\r\nl1\r\nl2\r\nl3");
        Feed(term, "\x1b[2;4r"); // rows 2..4 (1-based)
        Feed(term, "\x1b[4;1H\n"); // newline at bottom scrolls region only
        Assert.AreEqual("head", term.GetRowText(0));
        Assert.AreEqual("l2", term.GetRowText(1));
        Assert.AreEqual("l3", term.GetRowText(2));
        Assert.AreEqual("", term.GetRowText(3));
    }

    [TestMethod]
    public void Wide_and_combining_characters_occupy_expected_cells()
    {
        var term = new TerminalEmulator(10, 2);
        Feed(term, "a中e\u0301");
        Assert.AreEqual("a", term.GetCell(0, 0).Text);
        Assert.AreEqual("中", term.GetCell(0, 1).Text);
        Assert.AreEqual(2, term.GetCell(0, 1).Width);
        Assert.IsTrue(term.GetCell(0, 2).IsContinuation);
        Assert.AreEqual("e\u0301", term.GetCell(0, 3).Text);
        Assert.AreEqual(4, term.CursorColumn);
        Assert.AreEqual("a中e\u0301", term.GetRowText(0));
    }

    [TestMethod]
    public void Utf8_split_across_feeds_is_decoded()
    {
        var term = new TerminalEmulator(10, 2);
        var bytes = Encoding.UTF8.GetBytes("你好");
        term.Feed(bytes.AsSpan(0, 2));
        Assert.AreEqual(0, term.CursorColumn);
        term.Feed(bytes.AsSpan(2));
        Assert.AreEqual("你好", term.GetRowText(0));
        Assert.AreEqual(4, term.CursorColumn);
    }

    [TestMethod]
    public void Title_osc_7_directory_bell_and_responses()
    {
        var term = new TerminalEmulator(20, 4);
        var bells = 0;
        string? title = null;
        term.Bell += () => bells++;
        term.TitleChanged += value => title = value;
        Feed(term, "\x07\x1b]0;my title\x07\x1b]7;file://host/tmp/project\x07");
        Assert.AreEqual(1, bells);
        Assert.AreEqual("my title", title);
        Assert.AreEqual("my title", term.Title);
        Assert.AreEqual("/tmp/project", term.CurrentDirectory);

        Feed(term, "\x1b[3;4H\x1b[6n\x1b[c");
        var response = Encoding.ASCII.GetString(term.TakeResponses());
        Assert.AreEqual("\x1b[3;4R\x1b[?1;2;4c", response);
    }

    [TestMethod]
    public void Modes_bracket_paste_cursor_keys_and_mouse()
    {
        var term = new TerminalEmulator(10, 2);
        Assert.IsTrue(term.AutoWrap);
        Assert.IsTrue(term.CursorVisible);
        Feed(term, "\x1b[?2004h\x1b[?1h\x1b[?25l\x1b[?1000h\x1b[?1006h\x1b[?2026h");
        Assert.IsTrue(term.BracketedPaste);
        Assert.IsTrue(term.ApplicationCursorKeys);
        Assert.IsFalse(term.CursorVisible);
        Assert.IsTrue(term.MouseReporting);
        Assert.IsTrue(term.MouseSgrEncoding);
        Assert.IsTrue(term.SynchronizedOutput);
        Feed(term, "\x1b[?2004l\x1b[?1l\x1b[?25h\x1b[?1000l");
        Assert.IsFalse(term.BracketedPaste);
        Assert.IsFalse(term.ApplicationCursorKeys);
        Assert.IsTrue(term.CursorVisible);
        Assert.IsFalse(term.MouseReporting);
    }

    [TestMethod]
    public void Insert_delete_chars_and_lines_and_erase_chars()
    {
        var term = new TerminalEmulator(10, 3);
        Feed(term, "abcdef\x1b[1;3H\x1b[@"); // insert 1 char at col 3
        Assert.AreEqual("ab cdef", term.GetRowText(0));
        Feed(term, "\x1b[1;3H\x1b[P"); // delete 1 char
        Assert.AreEqual("abcdef", term.GetRowText(0));
        Feed(term, "\x1b[1;2H\x1b[2X"); // erase 2 chars
        Assert.AreEqual("a  def", term.GetRowText(0));
        Feed(term, "\r\nline2\r\nline3");
        Feed(term, "\x1b[2;1H\x1b[L"); // insert line at row 2
        Assert.AreEqual("", term.GetRowText(1));
        Assert.AreEqual("line2", term.GetRowText(2));
        Feed(term, "\x1b[2;1H\x1b[M"); // delete that line
        Assert.AreEqual("line2", term.GetRowText(1));
    }

    [TestMethod]
    public void Save_restore_cursor_and_resize()
    {
        var term = new TerminalEmulator(10, 3);
        Feed(term, "abc\u001b7\r\nxyz\u001b8");
        Assert.AreEqual(0, term.CursorRow);
        Assert.AreEqual(3, term.CursorColumn);
        term.Resize(20, 5);
        Assert.AreEqual(20, term.Columns);
        Assert.AreEqual(5, term.Rows);
        Assert.AreEqual("abc", term.GetRowText(0));
        Assert.AreEqual("xyz", term.GetRowText(1));
        Feed(term, "def");
        Assert.AreEqual("abcdef", term.GetRowText(0));
    }

    [TestMethod]
    public void Line_editing_and_deleting_scrollback_on_erase()
    {
        var term = new TerminalEmulator(5, 2, scrollbackLimit: 10);
        Feed(term, "12345\r\n67890\r\nabc"); // pushes 12345 into scrollback
        Assert.IsGreaterThanOrEqualTo(1, term.ScrollbackCount);
        Feed(term, "\x1b[3J");
        Assert.AreEqual(0, term.ScrollbackCount);
    }
}

[TestClass]
public sealed class TerminalInputTests
{
    [TestMethod]
    public void Cursor_keys_respect_application_mode_and_modifiers()
    {
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[A"), TerminalInput.EncodeKey(TerminalKey.Up));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1bOA"), TerminalInput.EncodeKey(TerminalKey.Up, applicationCursorKeys: true));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[1;2A"), TerminalInput.EncodeKey(TerminalKey.Up, TerminalModifiers.Shift));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[1;6C"), TerminalInput.EncodeKey(TerminalKey.Right, TerminalModifiers.Shift | TerminalModifiers.Control));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[5~"), TerminalInput.EncodeKey(TerminalKey.PageUp));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1bOP"), TerminalInput.EncodeKey(TerminalKey.F1));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[1;2P"), TerminalInput.EncodeKey(TerminalKey.F1, TerminalModifiers.Shift));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[15~"), TerminalInput.EncodeKey(TerminalKey.F5));
    }

    [TestMethod]
    public void Control_keys_tabs_backspace_and_alt()
    {
        CollectionAssert.AreEqual(new byte[] { 3 }, TerminalInput.EncodeControl('c'));
        CollectionAssert.AreEqual(new byte[] { 0x1b, 0x03 }, TerminalInput.EncodeControl('c', alt: true));
        CollectionAssert.AreEqual(new byte[] { 1 }, TerminalInput.EncodeControl('A'));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\r"), TerminalInput.EncodeKey(TerminalKey.Enter));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\t"), TerminalInput.EncodeKey(TerminalKey.Tab));
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("\x1b[Z"), TerminalInput.EncodeKey(TerminalKey.Tab, TerminalModifiers.Shift));
        CollectionAssert.AreEqual(new byte[] { 0x7f }, TerminalInput.EncodeKey(TerminalKey.Backspace));
        CollectionAssert.AreEqual(new byte[] { 0x1b, 0x7f }, TerminalInput.EncodeKey(TerminalKey.Backspace, TerminalModifiers.Alt));
    }

    [TestMethod]
    public void Paste_and_text_normalize_newlines_and_bracket_when_enabled()
    {
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("a\rb\rc\r"), TerminalInput.EncodePaste("a\nb\r\nc\n", bracketedPaste: false));
        var bracketed = TerminalInput.EncodePaste("x\ny", bracketedPaste: true);
        Assert.AreEqual("\x1b[200~x\ry\x1b[201~", Encoding.UTF8.GetString(bracketed));
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("hi"), TerminalInput.EncodeText("hi"));
        CollectionAssert.AreEqual(new byte[] { 0x1b, (byte)'h', (byte)'i' }, TerminalInput.EncodeText("hi", alt: true));
    }
}

[TestClass]
public sealed class TerminalSelectionTests
{
    private static void Feed(TerminalEmulator term, string text) => term.Feed(Encoding.UTF8.GetBytes(text));

    [TestMethod]
    public void Extracts_single_line_and_normalizes_reverse_drag()
    {
        var term = new TerminalEmulator(10, 2);
        Feed(term, "hello world");
        var sel = TerminalSelection.Create(0, 0, 0, 4);
        Assert.AreEqual("hello", sel.ExtractText(term));
        var reverse = TerminalSelection.Create(0, 4, 0, 0);
        Assert.AreEqual("hello", reverse.ExtractText(term));
        Assert.IsTrue(TerminalSelection.Create(0, 2, 0, 2).IsEmpty);
    }

    [TestMethod]
    public void Extracts_multiline_across_scrollback_and_trims_trailing_spaces()
    {
        var term = new TerminalEmulator(6, 2, scrollbackLimit: 10);
        Feed(term, "line1 \r\nline2\r\nline3\r\nline4");
        Assert.IsGreaterThanOrEqualTo(1, term.ScrollbackCount);
        Assert.IsGreaterThanOrEqualTo(term.ScrollbackCount, term.TotalLines);
        var sel = TerminalSelection.Create(0, 0, term.TotalLines - 1, 5);
        var text = sel.ExtractText(term);
        StringAssert.Contains(text, "line1\nline2\nline3");
        StringAssert.Contains(text, "line4");
        Assert.DoesNotContain("line1 \n", text);
    }

    [TestMethod]
    public void Wide_characters_are_copied_as_whole_cells()
    {
        var term = new TerminalEmulator(10, 2);
        Feed(term, "a中b");
        // Selection starting at the continuation column still includes the wide character.
        var sel = TerminalSelection.Create(0, 2, 0, 2);
        Assert.AreEqual("中", sel.ExtractText(term));
        Assert.AreEqual("a中b", TerminalSelection.Create(0, 0, 0, 4).ExtractText(term));
    }
}
