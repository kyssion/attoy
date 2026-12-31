using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;

namespace Attoy.Ai;

/// <summary>
/// Parses line-delimited JSON events from the seven supported CLI agents into
/// final assistant text, token usage and completion state. Raw provider output
/// is never echoed into error messages.
/// </summary>
public sealed class AiCliEventParser
{
    private readonly string _adapterId;
    private readonly StringBuilder _text = new();
    private readonly Dictionary<int, string> _streamed = new();
    private bool _textSeen;
    private bool _piStreamed;
    private int _promptTokens;
    private int _completionTokens;

    public AiCliEventParser(string adapterId)
    {
        if (AiCliAdapters.Find(adapterId) is null)
            throw new AiCliException(AiCliFailureKind.Unsupported, Localization.FormatCurrent("i18n.ai_core.unknown_cli_adapter", adapterId));
        _adapterId = AiCliAdapters.Find(adapterId)!.Id;
    }

    public bool Done { get; private set; }
    public string Text => _text.ToString();
    public int? PromptTokens => _promptTokens > 0 ? _promptTokens : null;
    public int? CompletionTokens => _completionTokens > 0 ? _completionTokens : null;

    public void FeedLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (Done) throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_after_done"));
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException ex)
        {
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_invalid_json_line"), ex);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_event_not_object"));
            switch (_adapterId)
            {
                case "claude-code":
                case "codebuddy":
                case "qoder":
                    FeedClaudeStyle(root);
                    break;
                case "codex":
                    FeedCodex(root);
                    break;
                case "opencode":
                    FeedOpenCode(root);
                    break;
                case "pi":
                    FeedPi(root);
                    break;
                case "antigravity":
                    FeedAntigravity(root);
                    break;
                default:
                    throw new AiCliException(AiCliFailureKind.Unsupported, Localization.FormatCurrent("i18n.ai_core.unknown_cli_adapter", _adapterId));
            }
        }
    }

    public void EnsureCompletion()
    {
        if (!Done)
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_missing_done"));
    }

    private void FeedClaudeStyle(JsonElement root)
    {
        var type = GetString(root, "type");
        if (string.IsNullOrEmpty(type))
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_missing_type"));
        if (type is "error" or "turn.failed" || GetBool(root, "is_error"))
            throw ProviderError(ExtractErrorText(root));
        switch (type)
        {
            case "stream_event":
                if (!root.TryGetProperty("event", out var streamEvent) || streamEvent.ValueKind != JsonValueKind.Object) return;
                var eventType = GetString(streamEvent, "type");
                if (eventType == "message_start") _streamed.Clear();
                if (eventType == "content_block_start" &&
                    streamEvent.TryGetProperty("content_block", out var block) &&
                    GetString(block, "type") == "text")
                {
                    var index = GetInt(streamEvent, "index") ?? 0;
                    StreamDelta(index, GetString(block, "text"));
                }
                else if (eventType == "content_block_delta" &&
                         streamEvent.TryGetProperty("delta", out var delta) &&
                         GetString(delta, "type") == "text_delta")
                {
                    StreamDelta(GetInt(streamEvent, "index") ?? 0, GetString(delta, "text"));
                }
                break;
            case "assistant":
                if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
                if (!message.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) return;
                foreach (var item in blocks.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || GetString(item, "type") != "text") continue;
                    var text = GetString(item, "text");
                    if (string.IsNullOrEmpty(text)) continue;
                    var matched = false;
                    int? matchedKey = null;
                    foreach (var pair in _streamed)
                    {
                        if (pair.Value == text)
                        {
                            matched = true;
                            matchedKey = pair.Key;
                            break;
                        }
                    }
                    if (matched && matchedKey is not null)
                    {
                        _streamed.Remove(matchedKey.Value);
                        continue;
                    }
                    AppendText(text);
                }
                break;
            case "result":
                if (!string.Equals(GetString(root, "subtype"), "success", StringComparison.Ordinal))
                    throw ProviderError(ExtractErrorText(root));
                if (!_textSeen) AppendText(GetString(root, "result"));
                ReadUsage(root, "input_tokens", "output_tokens");
                Done = true;
                break;
            default:
                // system/init and similar informational events are ignored.
                break;
        }
    }

    private void FeedCodex(JsonElement root)
    {
        var type = GetString(root, "type");
        if (string.IsNullOrEmpty(type))
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_missing_type"));
        switch (type)
        {
            case "error":
            case "turn.failed":
                throw ProviderError(ExtractErrorText(root));
            case "item.completed":
                if (root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object &&
                    GetString(item, "type") == "agent_message")
                    AppendText(GetString(item, "text"));
                break;
            case "turn.completed":
                ReadUsage(root, "input_tokens", "output_tokens");
                Done = true;
                break;
            default:
                break;
        }
    }

    private void FeedOpenCode(JsonElement root)
    {
        var type = GetString(root, "type");
        if (string.IsNullOrEmpty(type))
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_missing_type"));
        switch (type)
        {
            case "error":
                throw ProviderError(ExtractErrorText(root));
            case "text":
                if (root.TryGetProperty("part", out var textPart) && textPart.ValueKind == JsonValueKind.Object)
                    AppendText(GetString(textPart, "text"));
                break;
            case "step_finish":
                if (root.TryGetProperty("part", out var part) && part.ValueKind == JsonValueKind.Object)
                {
                    if (part.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object)
                    {
                        _promptTokens += GetInt(tokens, "input") ?? 0;
                        _completionTokens += GetInt(tokens, "output") ?? 0;
                    }
                    if (GetString(part, "reason") == "stop") Done = true;
                }
                break;
            default:
                break;
        }
    }

    private void FeedPi(JsonElement root)
    {
        var type = GetString(root, "type");
        if (string.IsNullOrEmpty(type))
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.cli_output_missing_type"));
        switch (type)
        {
            case "error":
                throw ProviderError(ExtractErrorText(root));
            case "message_start":
                if (root.TryGetProperty("message", out var startMessage) &&
                    startMessage.ValueKind == JsonValueKind.Object &&
                    GetString(startMessage, "role") == "assistant")
                    _piStreamed = false;
                break;
            case "message_update":
            {
                if (root.TryGetProperty("assistantMessageEvent", out var assistantEvent) &&
                    assistantEvent.ValueKind == JsonValueKind.Object)
                {
                    var eventType = GetString(assistantEvent, "type");
                    if (eventType == "error")
                        throw ProviderError(ExtractErrorText(assistantEvent) ?? ExtractErrorText(root));
                    if (eventType == "text_delta")
                    {
                        var delta = GetString(assistantEvent, "delta");
                        if (!string.IsNullOrEmpty(delta))
                        {
                            _piStreamed = true;
                            AppendText(delta);
                        }
                    }
                }
                ReadPiUsage(root);
                break;
            }
            case "message_end":
                if (root.TryGetProperty("message", out var endMessage) && endMessage.ValueKind == JsonValueKind.Object)
                {
                    var role = GetString(endMessage, "role");
                    if (role == "assistant" && !_piStreamed && endMessage.TryGetProperty("content", out var content) &&
                        content.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var block in content.EnumerateArray())
                        {
                            if (block.ValueKind == JsonValueKind.Object && GetString(block, "type") == "text")
                                AppendText(GetString(block, "text"));
                        }
                    }
                }
                ReadPiUsage(root);
                break;
            case "agent_settled":
                Done = true;
                break;
            default:
                break;
        }
    }

    private void ReadPiUsage(JsonElement root)
    {
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            var input = GetInt(usage, "input") ?? 0;
            var output = GetInt(usage, "output") ?? 0;
            if (input > 0 || output > 0)
            {
                _promptTokens = input;
                _completionTokens = output;
            }
        }
    }

    private void FeedAntigravity(JsonElement root)
    {
        var envelope = GetString(root, "event");
        if (string.IsNullOrEmpty(envelope))
            throw new AiCliException(AiCliFailureKind.InvalidOutput, Localization.TCurrent("i18n.ai_core.antigravity_output_missing_event"));
        switch (envelope)
        {
            case "init":
            case "command_result":
                break;
            case "step_update":
                if (root.TryGetProperty("step_update", out var step) && step.ValueKind == JsonValueKind.Object &&
                    GetString(step, "step_type") == "agent_response")
                {
                    var delta = GetString(step, "text_delta");
                    if (!string.IsNullOrEmpty(delta)) AppendText(delta);
                }
                break;
            case "result":
                if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) break;
                var status = GetString(result, "status");
                if (!string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
                {
                    var error = ExtractErrorText(result);
                    if (string.IsNullOrEmpty(error)) error = GetString(result, "response");
                    if (string.IsNullOrEmpty(error)) error = status;
                    throw ProviderError(error);
                }
                if (!_textSeen) AppendText(GetString(result, "response"));
                ReadUsage(result, "input_tokens", "output_tokens");
                Done = true;
                break;
            default:
                break;
        }
    }

    private void StreamDelta(int index, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _streamed[index] = (_streamed.TryGetValue(index, out var existing) ? existing : string.Empty) + text;
        AppendText(text);
    }

    private void AppendText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _text.Append(text);
        _textSeen = true;
    }

    private void ReadUsage(JsonElement root, string promptName, string completionName)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
        var prompt = GetInt(usage, promptName);
        var completion = GetInt(usage, completionName);
        if (prompt is not null) _promptTokens = prompt.Value;
        if (completion is not null) _completionTokens = completion.Value;
    }

    private static AiCliException ProviderError(string? detail) =>
        AiCliErrors.IsLoginFailure(detail)
            ? new AiCliException(AiCliFailureKind.LoginRequired, Localization.TCurrent("i18n.ai_core.cli_login_required"))
            : new AiCliException(AiCliFailureKind.Failed, Localization.TCurrent("i18n.ai_core.cli_returned_failure"));

    private static string? ExtractErrorText(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.String) return root.GetString();
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "message", "error", "detail", "result", "response" })
        {
            if (!root.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            if (value.ValueKind == JsonValueKind.Object)
            {
                var nested = ExtractErrorText(value);
                if (!string.IsNullOrEmpty(nested)) return nested;
            }
        }
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var item in errors.EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString() : ExtractErrorText(item);
                if (!string.IsNullOrEmpty(text)) parts.Add(text);
            }
            if (parts.Count > 0) return string.Join(" ", parts);
        }
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            return ExtractErrorText(data);
        return null;
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int? GetInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number) return null;
        if (value.TryGetInt32(out var parsed)) return parsed;
        if (value.TryGetInt64(out var longValue)) return (int)Math.Clamp(longValue, 0, int.MaxValue);
        return null;
    }
}
