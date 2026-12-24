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

}
