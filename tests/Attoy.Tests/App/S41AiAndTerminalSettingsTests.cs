using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Terminal;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S41AiAndTerminalSettingsTests
{
    private string _dir = null!;
    private ConfigStore _store = null!;
    private SettingsService _settings = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-s41-settings-" + Guid.NewGuid().ToString("N"));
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

    private sealed class NoopAiClient : IAiProviderClient
    {
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResponse("ok"));
    }

    [TestMethod]
    public void Ai_custom_instructions_setting_validates_persists_searches_and_rejects_control_chars()
    {
        Assert.AreEqual(string.Empty, _settings.GetString("ai_custom_instructions"));
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.Ai.AiCustomInstructions = "  用中文简洁回答  ";
        Assert.AreEqual("用中文简洁回答", _settings.GetString("ai_custom_instructions"));
        StringAssert.Contains(vm.Ai.AiInstructionsStatusMessage, "已保存");

        vm.Ai.AiCustomInstructions = new string('x', 257);
        // 超长输入被拒绝，保留上一次成功保存的值。
        Assert.AreEqual("用中文简洁回答", _settings.GetString("ai_custom_instructions"));
        StringAssert.Contains(vm.Ai.AiInstructionsStatusMessage, "256");

        vm.Ai.AiCustomInstructions = "bad\ninstruction";
        Assert.DoesNotContain("\n", _settings.GetString("ai_custom_instructions"));
        StringAssert.Contains(vm.Ai.AiInstructionsStatusMessage, "控制字符");

        vm.SearchQuery = "自定义指令";
        Assert.AreEqual("ai", vm.SelectedCategory!.Id);
        Assert.IsTrue(vm.FilteredSettingItems.Any(item => item.CategoryId == "ai"));
    }

    [TestMethod]
    public void Ai_assistant_appends_sanitized_custom_instructions_to_ask_and_agent_prompts()
    {
        _settings.Set("ai_custom_instructions", "Always answer in Chinese; password=secret123");
        var vm = new AiAssistantViewModel(new AiProviderCatalog(_store), null, new NoopAiClient(), settings: _settings);
        var askSystem = vm.BuildRequestMessages("hello")[0].Content;
        StringAssert.Contains(askSystem, "Always answer in Chinese");
        StringAssert.Contains(askSystem, "User custom instructions");
        StringAssert.Contains(askSystem, "password=***");
        Assert.DoesNotContain("secret123", askSystem);

        var agentSystem = vm.BuildAgentRequestMessages()[0].Content;
        StringAssert.Contains(agentSystem, "Always answer in Chinese");
        Assert.DoesNotContain("secret123", agentSystem);

        _settings.Set("ai_custom_instructions", new string('y', 300));
        var longVm = new AiAssistantViewModel(new AiProviderCatalog(_store), null, new NoopAiClient(), settings: _settings);
        var longSystem = longVm.BuildRequestMessages("hello")[0].Content;
        StringAssert.Contains(longSystem, new string('y', 256));
        Assert.DoesNotContain(new string('y', 257), longSystem);

        _settings.Set("ai_custom_instructions", "   ");
        var blankVm = new AiAssistantViewModel(new AiProviderCatalog(_store), null, new NoopAiClient(), settings: _settings);
        Assert.DoesNotContain("User custom instructions", blankVm.BuildRequestMessages("hello")[0].Content);
    }

    [TestMethod]
    public void Terminal_auto_links_setting_flows_to_preferences_search_and_reset()
    {
        Assert.IsTrue(_settings.GetBool("terminal_auto_links"));
        var vm = new SettingsPageViewModel(_settings, _ => { });
        vm.AutoDetectLinks = false;
        Assert.IsFalse(_settings.GetBool("terminal_auto_links"));
        StringAssert.Contains(vm.StatusMessage, "仅 OSC 8");
        Assert.IsFalse(TerminalPreferences.FromSettings(_settings).AutoDetectLinks);
        _settings.Set("terminal_auto_links", true);
        Assert.IsTrue(TerminalPreferences.FromSettings(_settings).AutoDetectLinks);

        vm.AutoDetectLinks = false;
        vm.SearchQuery = "自动识别链接";
        Assert.AreEqual("terminal", vm.SelectedCategory!.Id);
        var item = vm.FilteredSettingItems.First(entry => entry.Title == "终端自动识别链接");
        vm.SelectSettingItemCommand.Execute(item);
        Assert.AreEqual("input", vm.TerminalSubpage.Value);
        Assert.IsTrue(vm.IsTerminalInput);
        vm.ResetCurrentCategory();
        Assert.IsTrue(_settings.GetBool("terminal_auto_links"));
    }

    [TestMethod]
    public void Auto_link_detection_can_be_disabled_while_osc8_links_stay_clickable()
    {
        var term = new TerminalEmulator(80, 2);
        term.Feed(Encoding.UTF8.GetBytes("see https://example.com/x and /tmp/a.txt"));
        Assert.AreEqual("https://example.com/x", TerminalSearch.FindLinkAt(term, 0, 6));
        Assert.IsNull(TerminalSearch.FindLinkAt(term, 0, 6, autoDetectLinks: false));
        Assert.IsNull(TerminalSearch.FindLinkAt(term, 0, 28, autoDetectLinks: false));

        var osc8 = new TerminalEmulator(40, 2);
        osc8.Feed(Encoding.UTF8.GetBytes("\x1b]8;;https://example.org/docs\x1b\\click\x1b]8;;\x1b\\"));
        Assert.AreEqual("https://example.org/docs", TerminalSearch.FindLinkAt(osc8, 0, 0, autoDetectLinks: false));
        Assert.AreEqual("https://example.org/docs", TerminalSearch.FindUrlAt(osc8, 0, 4, autoDetectLinks: false));
    }
}
