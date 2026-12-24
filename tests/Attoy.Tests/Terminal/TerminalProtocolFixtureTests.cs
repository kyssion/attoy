using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Attoy.Terminal;

namespace Attoy.Tests.Terminal;

public sealed record TerminalFixtureCase
{
    public string Name { get; set; } = string.Empty;
    public string Input { get; set; } = string.Empty;
    public int Row { get; set; }
    public string Expect { get; set; } = string.Empty;
    public bool BracketedPaste { get; set; }
    public bool SynchronizedOutput { get; set; }
    public bool FocusReporting { get; set; }
    public int CursorStyle { get; set; }
    public bool MouseReporting { get; set; }
    public bool Sgr { get; set; }
    public bool Urxvt { get; set; }
}

[TestClass]
public sealed class TerminalProtocolFixtureTests
{
    private static string FixturesDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Terminal", "Fixtures");

    [TestMethod]
    public void Json_protocol_cases_match_expected_screen_and_modes()
    {
        var path = Path.Combine(FixturesDirectory, "terminal-cases.json");
        var cases = JsonSerializer.Deserialize<List<TerminalFixtureCase>>(File.ReadAllText(path))!;
        Assert.IsNotEmpty(cases);
        foreach (var item in cases)
        {
            var term = new TerminalEmulator(40, 5, 100);
            term.Feed(Encoding.UTF8.GetBytes(item.Input));
            Assert.AreEqual(item.Expect, term.GetRowText(item.Row), item.Name);
            Assert.AreEqual(item.BracketedPaste, term.BracketedPaste, item.Name + " bracketed");
            Assert.AreEqual(item.SynchronizedOutput, term.SynchronizedOutput, item.Name + " sync");
            Assert.AreEqual(item.FocusReporting, term.FocusReporting, item.Name + " focus");
            if (item.CursorStyle > 0) Assert.AreEqual(item.CursorStyle, term.CursorStyle, item.Name + " cursor");
            if (item.MouseReporting) Assert.IsTrue(term.MouseReporting, item.Name + " mouse");
            if (item.Sgr) Assert.IsTrue(term.MouseSgrEncoding, item.Name + " sgr");
            if (item.Urxvt) Assert.IsTrue(term.MouseUrxvtEncoding, item.Name + " urxvt");
        }
    }

    [TestMethod]
    public void Motty_fuzz_seed_corpus_feeds_without_throwing()
    {
        var dir = Path.Combine(FixturesDirectory, "motty");
        Assert.IsTrue(Directory.Exists(dir), "Motty fuzz corpus not copied to fixtures");
        var files = Directory.GetFiles(dir);
        Assert.IsNotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var bytes = ParseGoFuzzCorpus(text);
            var term = new TerminalEmulator(24, 6, 100);
            term.Feed(bytes);
            _ = term.TakeResponses();
            _ = term.GetScreenText();
            term.Resize(12, 4);
            _ = term.GetScreenText();
            _ = term.GetRowText(0);
        }
    }

    public static byte[] ParseGoFuzzCorpus(string text)
    {
        var bytes = new List<byte>();
        foreach (Match match in Regex.Matches(text, @"\[\]byte\(""((?:[^""\\]|\\.)*)""\)"))
        {
            bytes.AddRange(DecodeGoString(match.Groups[1].Value));
        }
        foreach (Match match in Regex.Matches(text, @"byte\('((?:[^'\\]|\\.)*)'\)"))
        {
            var decoded = DecodeGoString(match.Groups[1].Value);
            bytes.AddRange(decoded);
        }
        return bytes.ToArray();
    }

    private static byte[] DecodeGoString(string value)
    {
        using var ms = new MemoryStream();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') { ms.WriteByte((byte)value[i]); continue; }
            if (++i >= value.Length) break;
            switch (value[i])
            {
                case 'x':
                    ms.WriteByte(Convert.ToByte(value.Substring(i + 1, 2), 16));
                    i += 2;
                    break;
                case 'u':
                    var code = (char)Convert.ToInt32(value.Substring(i + 1, 4), 16);
                    ms.Write(Encoding.UTF8.GetBytes(new[] { code }));
                    i += 4;
                    break;
                case 'n': ms.WriteByte((byte)'\n'); break;
                case 'r': ms.WriteByte((byte)'\r'); break;
                case 't': ms.WriteByte((byte)'\t'); break;
                case '\\': ms.WriteByte((byte)'\\'); break;
                case '"': ms.WriteByte((byte)'"'); break;
                case '\'': ms.WriteByte((byte)'\''); break;
                default: ms.WriteByte((byte)value[i]); break;
            }
        }
        return ms.ToArray();
    }
}
