using Attoy.Terminal;

namespace Attoy.Tests.Terminal;

[TestClass]
public sealed class TerminalColorSchemeTests
{
    [TestMethod]
    public void Built_in_schemes_match_motty_ids_and_have_sixteen_ansi_colors()
    {
        var ids = TerminalSchemes.BuiltIn.Select(scheme => scheme.Id).ToArray();
        CollectionAssert.AreEqual(new[]
        {
            "windows-terminal", "dracula", "nord", "one-dark", "tokyo-night", "gruvbox-dark",
            "monokai", "solarized-dark", "solarized-light", "github-light", "one-light",
        }, ids);
        Assert.AreEqual(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (var scheme in TerminalSchemes.BuiltIn)
        {
            Assert.HasCount(16, scheme.Ansi, scheme.Id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(scheme.Name), scheme.Id);
        }
        Assert.HasCount(16, TerminalSchemes.DefaultDark.Ansi);
        Assert.HasCount(16, TerminalSchemes.DefaultLight.Ansi);
    }

    [TestMethod]
    public void Default_resolution_follows_dark_and_light_look()
    {
        Assert.AreSame(TerminalSchemes.DefaultDark, TerminalSchemes.Resolve("", darkLook: true));
        Assert.AreSame(TerminalSchemes.DefaultLight, TerminalSchemes.Resolve("", darkLook: false));
        Assert.AreSame(TerminalSchemes.DefaultDark, TerminalSchemes.Resolve(null, darkLook: true));
        Assert.AreSame(TerminalSchemes.DefaultLight, TerminalSchemes.Resolve("default", darkLook: false));

        // A named scheme is used as chosen for either window look (light scheme in dark look and vice versa).
        var light = TerminalSchemes.Resolve("github-light", darkLook: true);
        Assert.AreEqual("github-light", light.Id);
        Assert.IsFalse(light.IsDark);
        var dark = TerminalSchemes.Resolve("dracula", darkLook: false);
        Assert.AreEqual("dracula", dark.Id);
        Assert.IsTrue(dark.IsDark);

        // Unknown ids fall back to the look-specific default.
        Assert.AreSame(TerminalSchemes.DefaultLight, TerminalSchemes.Resolve("does-not-exist", darkLook: false));
        Assert.AreSame(TerminalSchemes.DefaultDark, TerminalSchemes.Resolve("does-not-exist", darkLook: true));
        Assert.IsTrue(TerminalSchemes.IsKnown(""));
        Assert.IsTrue(TerminalSchemes.IsKnown("default"));
        Assert.IsTrue(TerminalSchemes.IsKnown("one-dark"));
        Assert.IsFalse(TerminalSchemes.IsKnown("does-not-exist"));
    }

    [TestMethod]
    public void Selection_color_follows_dark_and_light_defaults()
    {
        Assert.AreEqual(TerminalSchemes.DefaultDark.Foreground, TerminalSchemes.DefaultDark.SelectionColor);
        Assert.AreEqual(0.50, TerminalSchemes.DefaultDark.SelectionOpacity);
        Assert.AreEqual(TerminalSchemes.DefaultLight.Ansi[4], TerminalSchemes.DefaultLight.SelectionColor);
        Assert.AreEqual(0.25, TerminalSchemes.DefaultLight.SelectionOpacity);

        var custom = TerminalSchemes.DefaultDark with { Selection = TerminalRgb.FromHex(0x123456) };
        Assert.AreEqual(TerminalRgb.FromHex(0x123456), custom.SelectionColor);
        Assert.AreEqual(1.0, custom.SelectionOpacity);
    }

    [TestMethod]
    public void Palette_values_match_reference_schemes()
    {
        var dracula = TerminalSchemes.Resolve("dracula", true);
        Assert.AreEqual(TerminalRgb.FromHex(0x282A36), dracula.Background);
        Assert.AreEqual(TerminalRgb.FromHex(0xF8F8F2), dracula.Foreground);
        Assert.AreEqual(TerminalRgb.FromHex(0xFF5555), dracula.Ansi[1]);
        Assert.AreEqual(TerminalRgb.FromHex(0x69FF94), dracula.Ansi[10]);

        var github = TerminalSchemes.Resolve("github-light", false);
        Assert.AreEqual(TerminalRgb.FromHex(0xFFFFFF), github.Background);
        Assert.AreEqual(TerminalRgb.FromHex(0x0969DA), github.Cursor);
        Assert.AreEqual(TerminalRgb.FromHex(0x24292F), github.Ansi[0]);
    }
}
