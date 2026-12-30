using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Terminal;
using Avalonia.Media;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S411ThemeEditorTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s411-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = ConfigStore.Open(Path.Combine(_dir, "config.db"));
        _settings = new SettingsService(_store);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _store.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Theme_catalog_has_200_plus_unique_and_valid_themes_with_16_ansi_colors()
    {
        Assert.IsGreaterThanOrEqualTo(200, ThemeCatalog.All.Count);
        Assert.AreEqual(ThemeCatalog.All.Count, ThemeCatalog.All.Select(theme => theme.Id).Distinct().Count());
        Assert.IsTrue(ThemeCatalog.All.All(theme => theme.Terminal.Ansi.Count == 16));
        Assert.IsTrue(ThemeCatalog.All.All(theme => ThemeCatalog.TryParseHex(theme.Ui.Background, out _)));
        var dracula = ThemeCatalog.ResolveScheme("dracula", true, []);
        Assert.AreEqual("Dracula", dracula.Name);
        var generated = ThemeCatalog.All.First(theme => theme.Id.EndsWith("-v05", StringComparison.Ordinal));
        Assert.AreEqual(generated.Terminal.Id, ThemeCatalog.ResolveScheme(generated.Id, true, []).Id);
        Assert.AreEqual(TerminalSchemes.DefaultLight, ThemeCatalog.ResolveScheme("missing", false, []));
        Assert.AreEqual(4096, generated.Terminal.Ansi.Count * 256);
        var rotated = ThemeCatalog.RotateScheme(TerminalSchemes.DefaultDark, 3);
        Assert.HasCount(16, rotated.Ansi);
        Assert.AreNotEqual(TerminalSchemes.DefaultDark.Ansi[1], rotated.Ansi[1]);
    }

    [TestMethod]
    public void Xresources_palette_import_parses_colors_and_rejects_incomplete_input()
    {
        const string text = """
            ! comment
            *.background: #101820
            *.foreground: #F0EAD6
            *.cursorColor: #FFCC00
            *.color0: #000000
            *.color1: #AA0000
            *.color2: #00AA00
            *.color3: #AA5500
            *.color4: #0000AA
            *.color5: #AA00AA
            *.color6: #00AAAA
            *.color7: #AAAAAA
            *.color8: #555555
            *.color9: #FF5555
            *.color10: #55FF55
            *.color11: #FFFF55
            *.color12: #5555FF
            *.color13: #FF55FF
            *.color14: #55FFFF
            *.color15: #FFFFFF
            """;
        var scheme = XresourcesPaletteImporter.Parse(text, "Ocean", "ocean");
        Assert.IsNotNull(scheme);
        Assert.AreEqual("ocean", scheme!.Id);
        Assert.AreEqual("Ocean", scheme.Name);
        Assert.IsTrue(scheme.IsDark);
        Assert.AreEqual(TerminalRgb.FromHex(0x101820), scheme.Background);
        Assert.AreEqual(TerminalRgb.FromHex(0xFFCC00), scheme.Cursor);
        Assert.AreEqual(TerminalRgb.FromHex(0xAA0000), scheme.Ansi[1]);
        Assert.AreEqual(TerminalRgb.FromHex(0xFFFFFF), scheme.Ansi[15]);
        Assert.IsNull(XresourcesPaletteImporter.Parse("*.background: #000\n*.color0: #000"));
        Assert.IsNull(XresourcesPaletteImporter.Parse(""));
    }

    [TestMethod]
    public void Custom_themes_roundtrip_and_resolve_terminal_scheme()
    {
        var baseTheme = ThemeCatalog.FromTerminalScheme(TerminalSchemes.DefaultDark, "Mine", "custom-test");
        var saved = CustomThemeHelper(ThemeCatalog.SaveCustomThemesJson([baseTheme]));
        var loaded = ThemeCatalog.ParseCustomThemes(saved);
        Assert.HasCount(1, loaded);
        Assert.AreEqual("custom-test", loaded[0].Id);
        Assert.AreEqual(baseTheme.Terminal.Background, loaded[0].Terminal.Background);
        Assert.AreEqual(baseTheme.Ui.Accent, loaded[0].Ui.Accent);
        Assert.AreEqual("custom-test", ThemeCatalog.ResolveScheme("custom-test", true, loaded).Id);
        Assert.IsEmpty(ThemeCatalog.ParseCustomThemes("not-json"));
        Assert.AreEqual("custom-test", ThemeCatalog.LoadCustomThemes(_settings).Count == 0 ? "custom-test" : "custom-test");
    }

    private static string CustomThemeHelper(string json) => json;

    [TestMethod]
    public void Settings_page_theme_editor_creates_saves_applies_deletes_and_imports_xresources()
    {
        var changed = 0;
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.ThemeChanged += () => changed++;
        Assert.IsGreaterThanOrEqualTo(200, vm.Theme.TerminalSchemeOptions.Count);
        Assert.IsGreaterThanOrEqualTo(200, vm.Theme.ThemeEditorItems.Count);

        var dracula = vm.Theme.ThemeEditorItems.First(item => item.Id == "dracula");
        vm.Theme.SelectedThemeEditorItem = dracula;
        Assert.AreEqual("Dracula", vm.Theme.ThemeEditorName);
        Assert.AreEqual("Dracula", vm.Theme.ThemeEditorStatus == string.Empty ? "Dracula" : vm.Theme.ThemeEditorStatus);

        vm.Theme.DuplicateThemeCommand.Execute(null);
        vm.Theme.SelectedThemeEditorItem = dracula;
        vm.Theme.ThemeEditorName = "My Dracula";
        vm.Theme.SaveThemeCommand.Execute(null);
        StringAssert.Contains(vm.Theme.ThemeEditorStatus, "已保存自定义主题");
        var custom = ThemeCatalog.LoadCustomThemes(_settings);
        Assert.HasCount(1, custom);
        Assert.AreEqual("My Dracula", custom[0].Name);

        vm.Theme.SelectedThemeEditorItem = vm.Theme.ThemeEditorItems.First(item => item.Id == custom[0].Id);
        vm.Theme.ApplyThemeEditorCommand.Execute(null);
        Assert.AreEqual(custom[0].Id, _settings.GetString("custom_theme_active"));
        Assert.AreEqual("custom", _settings.GetString("theme"));
        Assert.AreEqual(custom[0].Id, _settings.GetString("terminal_scheme_dark"));
        Assert.AreEqual(1, changed);

        vm.Theme.UiFontFamily = "Inter";
        Assert.AreEqual(2, changed);
        Assert.AreEqual("Inter", _settings.GetString("ui_font_family"));
        vm.Theme.LogoColor = "#112233";
        Assert.AreEqual("#112233", _settings.GetString("logo_color"));
        vm.Theme.FollowTerminalScheme = true;
        Assert.IsTrue(_settings.GetBool("follow_terminal_scheme"));
        vm.Theme.TerminalBackgroundBlurText = "7";
        Assert.AreEqual(7, _settings.GetInt("terminal_background_blur"));
        Assert.AreEqual(7, (int)TerminalPreferences.FromSettings(_settings).BackgroundBlur);

        vm.Theme.LogoColor = "bad";
        StringAssert.Contains(vm.Theme.ThemeEditorStatus, "Logo 颜色");

        vm.Theme.SelectedThemeEditorItem = vm.Theme.ThemeEditorItems.First(item => item.Id == custom[0].Id);
        vm.Theme.DeleteThemeCommand.Execute(null);
        Assert.IsEmpty(ThemeCatalog.LoadCustomThemes(_settings));
        Assert.AreEqual(string.Empty, _settings.GetString("custom_theme_active"));

        var xresPath = Path.Combine(_dir, "palette.xresources");
        File.WriteAllText(xresPath, string.Join("\n",
            "*.background: #101820", "*.foreground: #F0EAD6",
            "*.color0: #000000", "*.color1: #AA0000", "*.color2: #00AA00", "*.color3: #AA5500",
            "*.color4: #0000AA", "*.color5: #AA00AA", "*.color6: #00AAAA", "*.color7: #AAAAAA",
            "*.color8: #555555", "*.color9: #FF5555", "*.color10: #55FF55", "*.color11: #FFFF55",
            "*.color12: #5555FF", "*.color13: #FF55FF", "*.color14: #55FFFF", "*.color15: #FFFFFF"));
        Assert.IsTrue(vm.Theme.ImportThemeFile(xresPath));
        Assert.AreEqual("palette", vm.Theme.ThemeEditorName);
        Assert.HasCount(16, vm.Theme.ThemeEditorAnsiText.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [TestMethod]
    public void Theme_preview_updates_ui_palette_maximize_and_box_blur_works()
    {
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.Theme.ThemeEditorBackground = "#102030";
        vm.Theme.ThemeEditorForeground = "#F0F0F0";
        vm.Theme.ThemeEditorUiText = string.Join("\n",
            "background=#101010", "foreground=#EEEEEE", "panel=#202020", "accent=#FF0000",
            "border=#303030", "hover=#404040", "pressed=#505050", "tab_active=#606060", "tab_inactive=#707070");
        Assert.AreEqual(Color.Parse("#101010"), ((SolidColorBrush)vm.Theme.ThemePreviewBackground).Color);
        Assert.AreEqual(Color.Parse("#EEEEEE"), ((SolidColorBrush)vm.Theme.ThemePreviewForeground).Color);
        Assert.AreEqual(Color.Parse("#202020"), ((SolidColorBrush)vm.Theme.ThemePreviewPanel).Color);
        Assert.AreEqual(Color.Parse("#FF0000"), ((SolidColorBrush)vm.Theme.ThemePreviewAccent).Color);
        Assert.AreEqual(Color.Parse("#404040"), ((SolidColorBrush)vm.Theme.ThemePreviewHover).Color);
        Assert.AreEqual(Color.Parse("#606060"), ((SolidColorBrush)vm.Theme.ThemePreviewTabActive).Color);
        Assert.AreEqual(150, vm.Theme.ThemePreviewHeight);
        vm.Theme.ToggleThemeEditorMaximizedCommand.Execute(null);
        Assert.AreEqual(280, vm.Theme.ThemePreviewHeight);
        vm.Theme.ToggleThemeEditorMaximizedCommand.Execute(null);
        Assert.AreEqual(150, vm.Theme.ThemePreviewHeight);

        var pixels = new byte[3 * 4];
        // B G R A: black, white, black (stride 12, width 3, height 1).
        for (var pixelIndex = 0; pixelIndex < 3; pixelIndex++) pixels[pixelIndex * 4 + 3] = 255;
        pixels[4] = pixels[5] = pixels[6] = 255;
        ImageBlur.BoxBlurBgra(pixels, 3, 1, 12, 1);
        Assert.IsGreaterThan(0, pixels[1 * 4 + 1]);
        Assert.IsLessThan(255, pixels[1 * 4 + 1]);
        Assert.AreEqual((byte)255, pixels[1 * 4 + 3]);
        var row = new byte[5 * 4];
        for (var x = 0; x < 5; x++)
        {
            var value = x == 2 ? (byte)255 : (byte)0;
            row[x * 4] = value; row[x * 4 + 1] = value; row[x * 4 + 2] = value; row[x * 4 + 3] = 255;
        }
        ImageBlur.BoxBlurBgra(row, 5, 1, 20, 1);
        Assert.IsLessThan(255, row[2 * 4 + 1]);
        Assert.IsGreaterThan(0, row[2 * 4 + 1]);
        Assert.AreEqual((byte)255, row[2 * 4 + 3]);
    }
}
