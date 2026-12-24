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
}
