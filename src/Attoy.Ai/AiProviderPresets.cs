using Attoy.Core.I18n;

namespace Attoy.Ai;

public sealed record AiProviderPreset(
    string Id,
    string Name,
    AiProviderKind Kind,
    string Endpoint,
    string SuggestedModel,
    string Description);

/// <summary>Common provider presets for the AI provider editor (endpoints mirror Motty presets).</summary>
public static class AiProviderPresets
{
    public static IReadOnlyList<AiProviderPreset> All =>
    [
        new("claude", "Claude", AiProviderKind.Anthropic, "https://api.anthropic.com", "claude-sonnet-4-5", Localization.TCurrent("i18n.ai_core.presets.claude.description")),
        new("openai", "OpenAI", AiProviderKind.OpenAiCompatible, "https://api.openai.com/v1", "gpt-4o-mini", Localization.TCurrent("i18n.ai_core.presets.openai.description")),
        new("gemini", "Gemini", AiProviderKind.OpenAiCompatible, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", Localization.TCurrent("i18n.ai_core.presets.gemini.description")),
        new("deepseek", "DeepSeek", AiProviderKind.OpenAiCompatible, "https://api.deepseek.com/v1", "deepseek-chat", Localization.TCurrent("i18n.ai_core.presets.deepseek.description")),
        new("kimi", "Kimi", AiProviderKind.OpenAiCompatible, "https://api.moonshot.cn/v1", "moonshot-v1-8k", Localization.TCurrent("i18n.ai_core.presets.kimi.description")),
        new("qwen", "Qwen", AiProviderKind.OpenAiCompatible, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", Localization.TCurrent("i18n.ai_core.presets.qwen.description")),
        new("zhipu", "Zhipu", AiProviderKind.OpenAiCompatible, "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", Localization.TCurrent("i18n.ai_core.presets.zhipu.description")),
        new("minimax", "MiniMax", AiProviderKind.OpenAiCompatible, "https://api.minimaxi.com/v1", "MiniMax-Text-01", Localization.TCurrent("i18n.ai_core.presets.minimax.description")),
        new("opencode", "OpenCode", AiProviderKind.OpenAiCompatible, "https://opencode.ai/inference/openai/v1", "gpt-5-mini", "OpenCode Inference"),
        new("ollama", Localization.TCurrent("i18n.ai_core.presets.ollama.name"), AiProviderKind.OpenAiCompatible, "http://localhost:11434/v1", "llama3.1", Localization.TCurrent("i18n.ai_core.presets.ollama.description")),
        new("infistar", Localization.TCurrent("i18n.ai_core.presets.infistar.name"), AiProviderKind.OpenAiCompatible, "https://infistar.cc/v1", "gpt-4o-mini", Localization.TCurrent("i18n.ai_core.presets.infistar.description")),
    ];

    public static AiProviderPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
