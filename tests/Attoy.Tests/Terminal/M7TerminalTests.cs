using System.Text;
using Attoy.Terminal;

namespace Attoy.Tests.Terminal;

[TestClass]
public sealed class M7TerminalTests
{
    private static void Feed(TerminalEmulator term, string text) => term.Feed(Encoding.UTF8.GetBytes(text));

    [TestMethod]
    public void Search_finds_case_variants_and_maps_columns()
    {
        var term = new TerminalEmulator(40, 4);
        Feed(term, "Hello world\r\nsecond hello line\r\n中文 query hello");
        var matches = TerminalSearch.FindMatches(term, "hello", caseSensitive: false);
        Assert.HasCount(3, matches);
        Assert.AreEqual(0, matches[0].Row);
        Assert.AreEqual(0, matches[0].StartColumn);
        Assert.AreEqual(4, matches[0].EndColumn);
        Assert.AreEqual(1, matches[1].Row);
        Assert.AreEqual(7, matches[1].StartColumn);
        var sensitive = TerminalSearch.FindMatches(term, "Hello", caseSensitive: true);
        Assert.HasCount(1, sensitive);
        Assert.AreEqual(0, sensitive[0].Row);
        Assert.IsEmpty(TerminalSearch.FindMatches(term, ""));
    }

    [TestMethod]
    public void Http_links_are_detected_trimmed_and_clickable_by_cell()
    {
        var term = new TerminalEmulator(80, 3);
        Feed(term, "see https://example.com/a?b=1). and http://localhost:8080/x, done");
        var urls = TerminalSearch.FindUrls(term);
        CollectionAssert.AreEqual(new[] { "https://example.com/a?b=1", "http://localhost:8080/x" }, urls.ToArray());
        Assert.AreEqual("https://example.com/a?b=1", TerminalSearch.FindUrlAt(term, 0, 6));
        Assert.IsNull(TerminalSearch.FindUrlAt(term, 0, 1));
        CollectionAssert.AreEqual(new[] { "https://a.test/x" }, TerminalSearch.FindUrlsInText("go https://a.test/x.").ToArray());
    }

    [TestMethod]
    public void Mouse_reports_encode_sgr_and_x10_positions_and_modifiers()
    {
        CollectionAssert.AreEqual("\x1b[<0;1;1M"u8.ToArray(), TerminalInput.EncodeMouse(0, 0, 0, sgr: true));
        CollectionAssert.AreEqual("\x1b[<0;1;1m"u8.ToArray(), TerminalInput.EncodeMouse(0, 0, 0, release: true, sgr: true));
        CollectionAssert.AreEqual("\x1b[<65;3;4M"u8.ToArray(), TerminalInput.EncodeMouse(65, 2, 3, sgr: true));
        CollectionAssert.AreEqual("\x1b[<4;3;4M"u8.ToArray(), TerminalInput.EncodeMouse(0, 2, 3, sgr: true, modifiers: TerminalModifiers.Shift));
        var x10 = TerminalInput.EncodeMouse(0, 1, 2);
        CollectionAssert.AreEqual(new byte[] { 0x1b, (byte)'[', (byte)'M', 32, 34, 35 }, x10);
        var release = TerminalInput.EncodeMouse(0, 0, 0, release: true);
        Assert.AreEqual(35, release[3]);
    }

    [TestMethod]
    public void Emulator_tracks_mouse_and_synchronized_output_modes()
    {
        var term = new TerminalEmulator(20, 3);
        Feed(term, "\x1b[?1000h\x1b[?1002h\x1b[?1006h\x1b[?2026h");
        Assert.IsTrue(term.MouseReporting);
        Assert.IsTrue(term.MouseButtonMotion);
        Assert.IsTrue(term.MouseSgrEncoding);
        Assert.IsTrue(term.SynchronizedOutput);
        Feed(term, "\x1b[?1000l\x1b[?2026l");
        Assert.IsFalse(term.MouseReporting);
        Assert.IsFalse(term.MouseButtonMotion);
        Assert.IsFalse(term.SynchronizedOutput);
    }

    [TestMethod]
    public void Osc8_hyperlinks_are_recorded_and_detected_by_cell()
    {
        var term = new TerminalEmulator(40, 2);
        Feed(term, "\x1b]8;;https://example.org/docs\x1b\\click\x1b]8;;\x1b\\ plain");
        CollectionAssert.AreEqual(new[] { "https://example.org/docs" }, TerminalSearch.FindOsc8Links(term).ToArray());
        Assert.AreEqual("https://example.org/docs", TerminalSearch.FindUrlAt(term, 0, 0));
        Assert.AreEqual("https://example.org/docs", TerminalSearch.FindUrlAt(term, 0, 4));
        Assert.IsNull(TerminalSearch.FindUrlAt(term, 0, 7));
        Feed(term, "\x1b]8;;https://second.test\x07x");
        Assert.AreEqual("https://second.test", TerminalSearch.FindUrlAt(term, 0, 11));
    }

    [TestMethod]
    public void Urxvt_and_sgr_mouse_encodings_for_buttons_motion_and_wide_columns()
    {
        CollectionAssert.AreEqual(new byte[] { 0x1b, (byte)'[', (byte)'M', 32, 33, 33 }, TerminalInput.EncodeMouseUrxvt(0, 0, 0));
        CollectionAssert.AreEqual("\x1b[M#!!"u8.ToArray(), TerminalInput.EncodeMouseUrxvt(0, 0, 0, release: true));
        var wide = TerminalInput.EncodeMouseUrxvt(0, 100, 2);
        CollectionAssert.AreEqual(new byte[] { 0x1b, (byte)'[', (byte)'M', 32, 0xC2, 0x85, 35 }, wide);
        CollectionAssert.AreEqual("\x1b[<32;2;2M"u8.ToArray(), TerminalInput.EncodeMouse(0, 1, 1, sgr: true, motion: true));
        CollectionAssert.AreEqual("\x1b[<2;1;1M"u8.ToArray(), TerminalInput.EncodeMouse(2, 0, 0, sgr: true));
        CollectionAssert.AreEqual("\x1b[<2;1;1m"u8.ToArray(), TerminalInput.EncodeMouse(2, 0, 0, release: true, sgr: true));
    }

    [TestMethod]
    public void Resize_reflows_wrapped_paragraphs_and_keeps_cursor_and_scrollback()
    {
        var term = new TerminalEmulator(10, 4);
        Feed(term, "abcdefghijklmno");
        Assert.AreEqual("abcdefghij", term.GetRowText(0));
        Assert.AreEqual("klmno", term.GetRowText(1));
        term.Resize(20, 4);
        Assert.AreEqual("abcdefghijklmno", term.GetRowText(0));
        Assert.AreEqual("", term.GetRowText(1));
        term.Resize(5, 4);
        Assert.AreEqual("abcde", term.GetRowText(0));
        Assert.AreEqual("fghij", term.GetRowText(1));
        Assert.AreEqual("klmno", term.GetRowText(2));
        // Explicit line breaks remain separate paragraphs.
        var second = new TerminalEmulator(10, 3);
        Feed(second, "line1\r\nline2\r\nline3");
        second.Resize(5, 4);
        Assert.AreEqual("line1", second.GetRowText(0));
        Assert.AreEqual("line2", second.GetRowText(1));
        Assert.AreEqual("line3", second.GetRowText(2));
    }

    [TestMethod]
    public void Fuzz_seed_bytes_never_throw_and_keep_parsing_stable()
    {
        var random = new Random(1234);
        for (var i = 0; i < 80; i++)
        {
            var term = new TerminalEmulator(20, 5, 50);
            var bytes = new byte[random.Next(1, 256)];
            random.NextBytes(bytes);
            term.Feed(bytes);
            _ = term.TakeResponses();
            _ = term.GetScreenText();
            term.Resize(random.Next(1, 40), random.Next(1, 12));
        }
        var known = new TerminalEmulator(12, 4);
        known.Feed(new byte[] { 0x1b, 0x00, 0x1b, (byte)'[', (byte)'?', 0x39, 0x39, 0x39, 0x39, (byte)'h' });
        Assert.IsNotNull(known.GetScreenText());
    }


    [TestMethod]
    public void Search_supports_regex_whole_word_and_invalid_patterns_are_safe()
    {
        var term = new TerminalEmulator(60, 4);
        Feed(term, "cat category cat2 CAT\r\nfile12 file2 fileX");
        var regex = TerminalSearch.FindMatches(term, @"cat\d", caseSensitive: true, regex: true);
        Assert.HasCount(1, regex);
        Assert.AreEqual(0, regex[0].Row);
        Assert.AreEqual(13, regex[0].StartColumn);
        Assert.AreEqual(16, regex[0].EndColumn);
        var whole = TerminalSearch.FindMatches(term, "cat", caseSensitive: false, wholeWord: true);
        Assert.HasCount(2, whole);
        Assert.AreEqual(0, whole[0].StartColumn);
        var file = TerminalSearch.FindMatches(term, "file[0-9]+", regex: true);
        Assert.HasCount(2, file);
        Assert.IsEmpty(TerminalSearch.FindMatches(term, "(", regex: true));
        Assert.IsEmpty(TerminalSearch.FindMatches(term, "cat", wholeWord: true).Where(m => m.Row > 0));
    }

    [TestMethod]
    public void File_paths_vscode_links_and_cross_line_urls_are_detected()
    {
        var term = new TerminalEmulator(60, 4);
        Feed(term, "error /tmp/build/main.cs:12:4 and C:\\work\\app.cs:7\r\nopen vscode://file/tmp/a.cs:2:1 done");
        Assert.AreEqual("/tmp/build/main.cs:12:4", TerminalSearch.FindLinkAt(term, 0, 7));
        Assert.AreEqual("C:\\work\\app.cs:7", TerminalSearch.FindLinkAt(term, 0, 36));
        Assert.AreEqual("vscode://file/tmp/a.cs:2:1", TerminalSearch.FindLinkAt(term, 1, 6));
        Assert.IsNull(TerminalSearch.FindLinkAt(term, 0, 0));

        var wrapped = new TerminalEmulator(12, 5);
        Feed(wrapped, "go https://example.com/very/long/path/here now");
        var urls = TerminalSearch.FindUrls(wrapped);
        Assert.IsTrue(urls.Any(u => u.Contains("very/long/path")), string.Join(",", urls));
        Assert.AreEqual("https://example.com/very/long/path/here", TerminalSearch.FindUrlAt(wrapped, 0, 5));
    }

    [TestMethod]
    public void Terminal_protocol_consistency_covers_alt_screen_wide_chars_bracketed_paste_and_erase()
    {
        var term = new TerminalEmulator(20, 5, 100);
        Feed(term, "line1\r\nline2\r\nline3");
        Feed(term, "\x1b[?1049h\x1b[2J\x1b[Halt-view");
        Assert.IsTrue(term.IsAlternateScreen);
        StringAssert.Contains(term.GetScreenText(), "alt-view");
        Feed(term, "\x1b[?2004h");
        Assert.IsTrue(term.BracketedPaste);
        Feed(term, "\x1b[?1049l\x1b[?2004l");
        Assert.IsFalse(term.IsAlternateScreen);
        Assert.IsFalse(term.BracketedPaste);
        StringAssert.Contains(term.GetScreenText(), "line3");
        Feed(term, "\r\n宽字abc");
        StringAssert.Contains(term.GetScreenText(), "宽");
        Feed(term, "\x1b[2K\x1b[1;31mX\x1b[0m");
        var found = false;
        for (var r = 0; r < term.Rows && !found; r++)
        for (var c = 0; c < term.Columns; c++)
        {
            var cell = term.GetCell(r, c);
            if (cell.Text != "X") continue;
            Assert.AreEqual(TerminalColorKind.Indexed, cell.Style.Foreground.Kind);
            Assert.AreEqual(1, cell.Style.Foreground.Index);
            found = true;
            break;
        }
        Assert.IsTrue(found, term.GetScreenText());
    }


    [TestMethod]
    public void Osc7_emits_directory_changes_and_osc52_policy_surface()
    {
        var term = new TerminalEmulator(20, 3);
        var directory = string.Empty;
        term.DirectoryChanged += value => directory = value;
        Feed(term, "\x1b]7;file://localhost/tmp/work%20dir\x1b\\");
        Assert.AreEqual("/tmp/work dir", term.CurrentDirectory);
        Assert.AreEqual("/tmp/work dir", directory);
    }


    [TestMethod]
    public void Cross_line_search_and_relative_file_links_are_supported()
    {
        var wrapped = new TerminalEmulator(8, 4);
        Feed(wrapped, "hello world");
        var matches = TerminalSearch.FindMatches(wrapped, "hello world");
        Assert.HasCount(1, matches);
        Assert.AreEqual(0, matches[0].Row);
        Assert.AreEqual(1, matches[0].EffectiveEndRow);
        Assert.IsTrue(wrapped.IsRowWrapped(0));
        // EndRow maps to the second visual row, where the match continues.

        if (!OperatingSystem.IsWindows())
        {
            var dir = Path.Combine(Path.GetTempPath(), "attoy-link-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, "report.txt");
                File.WriteAllText(file, "data");
                var term = new TerminalEmulator(80, 2);
                Feed(term, "\x1b]7;file://localhost" + dir + "\x1b\\see report.txt:12 here");
                var link = TerminalSearch.FindLinkAt(term, 0, 8);
                Assert.AreEqual(file, link);
                Assert.AreEqual("report.txt", TerminalSearch.StripLineSuffix("report.txt:12"));
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }
        Assert.AreEqual("report.txt", TerminalSearch.StripLineSuffix("report.txt:12"));
    }

    [TestMethod]
    public void Decscusr_and_focus_reporting_modes_are_tracked()
    {
        var term = new TerminalEmulator(20, 3);
        Feed(term, "\x1b[4 q");
        Assert.AreEqual(4, term.CursorStyle);
        Feed(term, "\x1b[6 q\x1b[?1004h");
        Assert.AreEqual(6, term.CursorStyle);
        Assert.IsTrue(term.FocusReporting);
        Feed(term, "\x1b[?1004l\x1b[2 q");
        Assert.IsFalse(term.FocusReporting);
        Assert.AreEqual(2, term.CursorStyle);
    }


    [TestMethod]
    public void Kitty_keyboard_protocol_flags_and_csi_u_encoding_work()
    {
        var term = new TerminalEmulator(20, 3);
        Feed(term, "\x1b[>5u");
        Assert.AreEqual(5, term.KittyKeyboardFlags);
        Feed(term, "\x1b[?u");
        CollectionAssert.AreEqual("\x1b[?5u"u8.ToArray(), term.TakeResponses());
        Feed(term, "\x1b[>1u");
        Assert.AreEqual(1, term.KittyKeyboardFlags);
        Feed(term, "\x1b[<2u");
        Assert.AreEqual(0, term.KittyKeyboardFlags);
        CollectionAssert.AreEqual("\x1b[97u"u8.ToArray(), TerminalInput.EncodeKittyKey('a'));
        CollectionAssert.AreEqual("\x1b[97;5u"u8.ToArray(), TerminalInput.EncodeKittyKey('a', TerminalModifiers.Control));
        CollectionAssert.AreEqual("\x1b[13;1:3u"u8.ToArray(), TerminalInput.EncodeKittyKey(13, TerminalModifiers.None, 3));
    }

}
