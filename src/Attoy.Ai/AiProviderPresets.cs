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
    public static IReadOnlyList<AiProviderPreset> All { get; } =
    [
        new("claude", "Claude", AiProviderKind.Anthropic, "https://api.anthropic.com", "claude-sonnet-4-5", "Anthropic 官方 Messages API"),
        new("openai", "OpenAI", AiProviderKind.OpenAiCompatible, "https://api.openai.com/v1", "gpt-4o-mini", "OpenAI 官方 API"),
        new("gemini", "Gemini", AiProviderKind.OpenAiCompatible, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", "Google Gemini OpenAI 兼容接口"),
        new("deepseek", "DeepSeek", AiProviderKind.OpenAiCompatible, "https://api.deepseek.com/v1", "deepseek-chat", "DeepSeek 官方 API"),
        new("kimi", "Kimi", AiProviderKind.OpenAiCompatible, "https://api.moonshot.cn/v1", "moonshot-v1-8k", "月之暗面 Kimi"),
        new("qwen", "Qwen", AiProviderKind.OpenAiCompatible, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", "阿里云百炼兼容接口"),
        new("zhipu", "Zhipu", AiProviderKind.OpenAiCompatible, "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "智谱 AI"),
        new("minimax", "MiniMax", AiProviderKind.OpenAiCompatible, "https://api.minimaxi.com/v1", "MiniMax-Text-01", "MiniMax 开放平台"),
        new("opencode", "OpenCode", AiProviderKind.OpenAiCompatible, "https://opencode.ai/inference/openai/v1", "gpt-5-mini", "OpenCode Inference"),
        new("ollama", "Ollama（本机）", AiProviderKind.OpenAiCompatible, "http://localhost:11434/v1", "llama3.1", "本机 Ollama OpenAI 兼容服务"),
        new("infistar", "无限星河AI（Infistar）", AiProviderKind.OpenAiCompatible, "https://infistar.cc/v1", "gpt-4o-mini", "Infistar 聚合服务"),
    ];

    public static AiProviderPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}
