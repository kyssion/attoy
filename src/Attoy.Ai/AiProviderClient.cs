using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Attoy.Core.I18n;

namespace Attoy.Ai;

public interface IAiProviderClient
{
    Task<AiChatResponse> CompleteAsync(
        AiProvider provider,
        string? apiKey,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition>? tools = null,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches available model ids; providers that do not support listing throw <see cref="NotSupportedException"/>.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(
        AiProvider provider,
        string? apiKey,
        CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<string>>(new NotSupportedException(Localization.TCurrent("i18n.ai_core.provider_client_models_unsupported")));
}

/// <summary>OpenAI-compatible and Anthropic chat completion client over HttpClient.</summary>
public sealed class HttpAiProviderClient : IAiProviderClient
{
    private readonly HttpClient _http;
    private readonly string _cliWorkspaceRoot;

    public HttpAiProviderClient(HttpClient? http = null, string? cliWorkspaceRoot = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        _cliWorkspaceRoot = string.IsNullOrWhiteSpace(cliWorkspaceRoot)
            ? Path.Combine(Path.GetTempPath(), "attoy-ai-cli")
            : Path.GetFullPath(cliWorkspaceRoot);
    }

    public async Task<AiChatResponse> CompleteAsync(
        AiProvider provider,
        string? apiKey,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition>? tools = null,
        CancellationToken cancellationToken = default)
    {
        if (provider.Kind == AiProviderKind.LocalCli)
        {
            try
            {
                return await AiCliRunner.CompleteAsync(provider, messages, tools, _cliWorkspaceRoot, cancellationToken);
            }
            catch (AiCliException ex)
            {
                throw new AiProviderException(ex.Message, inner: ex);
            }
        }
        return provider.Kind == AiProviderKind.Anthropic
            ? await CompleteAnthropicAsync(provider, apiKey, messages, tools, cancellationToken)
            : await CompleteOpenAiAsync(provider, apiKey, messages, tools, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        AiProvider provider,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Kind == AiProviderKind.LocalCli) return await Task.FromResult<IReadOnlyList<string>>(["default"]);
        if (provider.Kind == AiProviderKind.Anthropic)
        {
            var endpoint = provider.Endpoint.TrimEnd('/');
            if (endpoint.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase))
                endpoint = endpoint[..^"/v1/messages".Length];
            else if (endpoint.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
                endpoint = endpoint[..^"/messages".Length];
            var baseUrl = endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? endpoint : endpoint + "/v1";
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/models");
            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
            return await ReadModelListAsync(request, cancellationToken);
        }
        var openAiEndpoint = provider.Endpoint.TrimEnd('/');
        if (openAiEndpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            openAiEndpoint = openAiEndpoint[..^"/chat/completions".Length];
        var url = openAiEndpoint.EndsWith("/models", StringComparison.OrdinalIgnoreCase) ? openAiEndpoint : openAiEndpoint + "/models";
        using var openAiRequest = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            openAiRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return await ReadModelListAsync(openAiRequest, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> ReadModelListAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_http_error", (int)response.StatusCode, Truncate(body, 400)), (int)response.StatusCode);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            JsonElement array = default;
            var found = false;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                array = data;
                found = true;
            }
            else if (root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
            {
                array = models;
                found = true;
            }
            var result = new List<string>();
            if (found)
            {
                foreach (var item in array.EnumerateArray())
                {
                    string? id = null;
                    if (item.ValueKind == JsonValueKind.String) id = item.GetString();
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String)
                        id = idElement.GetString();
                    if (!string.IsNullOrWhiteSpace(id) && !result.Contains(id, StringComparer.Ordinal)) result.Add(id);
                }
            }
            if (result.Count == 0) throw new AiProviderException(Localization.TCurrent("i18n.ai_core.provider_model_list_empty"));
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_model_list_parse_failed", ex.Message), inner: ex);
        }
    }

    private async Task<AiChatResponse> CompleteOpenAiAsync(
        AiProvider provider,
        string? apiKey,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        var url = provider.Endpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? provider.Endpoint
            : provider.Endpoint + "/chat/completions";
        var payload = new Dictionary<string, object?>
        {
            ["model"] = provider.Model,
            ["max_tokens"] = provider.MaxTokens,
            ["messages"] = messages.Select(ToOpenAiMessage).ToList(),
        };
        if (AiReasoningLevels.Normalize(provider.ReasoningEffort) is { } reasoningEffort)
            payload["reasoning_effort"] = reasoningEffort;
        if (tools is { Count: > 0 })
        {
            payload["tools"] = tools.Select(tool => new Dictionary<string, object?>
            {
                ["type"] = "function",
                ["function"] = new Dictionary<string, object?>
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = ParseSchema(tool.ParametersJsonSchema),
                },
            }).ToList();
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_http_error", (int)response.StatusCode, Truncate(body, 400)), (int)response.StatusCode);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var content = string.Empty;
            var reasoning = string.Empty;
            var toolCalls = new List<AiToolCall>();
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("message", out var message))
                {
                    if (message.TryGetProperty("content", out var text))
                        content = ReadTextContent(text);
                    reasoning = ReadReasoningContent(message);
                    if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    {
                        var index = 0;
                        foreach (var item in calls.EnumerateArray())
                        {
                            var id = item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                                ? idElement.GetString() ?? $"call_{index}"
                                : $"call_{index}";
                            var name = string.Empty;
                            var arguments = "{}";
                            if (item.TryGetProperty("function", out var function))
                            {
                                if (function.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                                    name = nameElement.GetString() ?? string.Empty;
                                if (function.TryGetProperty("arguments", out var argsElement))
                                    arguments = argsElement.ValueKind == JsonValueKind.String
                                        ? argsElement.GetString() ?? "{}"
                                        : argsElement.GetRawText();
                            }
                            if (!string.IsNullOrWhiteSpace(name)) toolCalls.Add(new AiToolCall(id, name, arguments));
                            index++;
                        }
                    }
                }
                else if (choice.TryGetProperty("text", out var legacy) && legacy.ValueKind == JsonValueKind.String)
                {
                    content = legacy.GetString() ?? string.Empty;
                }
            }
            int? promptTokens = null, completionTokens = null;
            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out var p)) promptTokens = p;
                if (usage.TryGetProperty("completion_tokens", out var ct) && ct.TryGetInt32(out var c)) completionTokens = c;
            }
            if (string.IsNullOrEmpty(content) && toolCalls.Count == 0)
                throw new AiProviderException(Localization.TCurrent("i18n.ai_core.provider_response_empty"));
            return new AiChatResponse(content, promptTokens, completionTokens,
                toolCalls.Count > 0 ? toolCalls : null,
                string.IsNullOrWhiteSpace(reasoning) ? null : reasoning.Trim());
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_response_parse_failed", ex.Message), inner: ex);
        }
    }

    private async Task<AiChatResponse> CompleteAnthropicAsync(
        AiProvider provider,
        string? apiKey,
        IReadOnlyList<AiChatMessage> messages,
        IReadOnlyList<AiToolDefinition>? tools,
        CancellationToken cancellationToken)
    {
        var url = provider.Endpoint.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)
            ? provider.Endpoint
            : provider.Endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? provider.Endpoint + "/messages" : provider.Endpoint + "/v1/messages";
        var system = string.Join("\n\n", messages.Where(m => m.Role == "system").Select(m => m.Content));
        var chat = BuildAnthropicMessages(messages);
        var maxTokens = provider.MaxTokens;
        var thinkingBudget = AiReasoningLevels.AnthropicThinkingBudget(provider.ReasoningEffort);
        if (thinkingBudget > 0)
        {
            // Thinking tokens share the output cap; keep the configured answer budget intact.
            if (maxTokens <= thinkingBudget) maxTokens = thinkingBudget + maxTokens;
            if (thinkingBudget >= maxTokens) thinkingBudget = maxTokens - 1;
        }
        var payload = new Dictionary<string, object?>
        {
            ["model"] = provider.Model,
            ["max_tokens"] = maxTokens,
            ["messages"] = chat,
        };
        if (thinkingBudget >= 1024)
            payload["thinking"] = new Dictionary<string, object?>
            {
                ["type"] = "enabled",
                ["budget_tokens"] = thinkingBudget,
            };
        if (!string.IsNullOrWhiteSpace(system)) payload["system"] = system;
        if (tools is { Count: > 0 })
        {
            payload["tools"] = tools.Select(tool => new Dictionary<string, object?>
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = ParseSchema(tool.ParametersJsonSchema),
            }).ToList();
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_http_error", (int)response.StatusCode, Truncate(body, 400)), (int)response.StatusCode);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var content = string.Empty;
            var reasoning = new StringBuilder();
            var toolCalls = new List<AiToolCall>();
            if (root.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in blocks.EnumerateArray())
                {
                    var type = block.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                        ? typeElement.GetString()
                        : null;
                    if (type == "text" && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                    {
                        content += text.GetString();
                    }
                    else if (type == "thinking" && block.TryGetProperty("thinking", out var thinking) && thinking.ValueKind == JsonValueKind.String)
                    {
                        if (reasoning.Length > 0) reasoning.Append("\n\n");
                        reasoning.Append(thinking.GetString());
                    }
                    else if (type == "tool_use")
                    {
                        var id = block.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                            ? idElement.GetString() ?? $"call_{toolCalls.Count}"
                            : $"call_{toolCalls.Count}";
                        var name = block.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                            ? nameElement.GetString() ?? string.Empty
                            : string.Empty;
                        var input = block.TryGetProperty("input", out var inputElement)
                            ? inputElement.GetRawText()
                            : "{}";
                        if (!string.IsNullOrWhiteSpace(name)) toolCalls.Add(new AiToolCall(id, name, input));
                    }
                }
            }
            int? promptTokens = null, completionTokens = null;
            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("input_tokens", out var it) && it.TryGetInt32(out var i)) promptTokens = i;
                if (usage.TryGetProperty("output_tokens", out var ot) && ot.TryGetInt32(out var o)) completionTokens = o;
            }
            if (string.IsNullOrEmpty(content) && toolCalls.Count == 0)
                throw new AiProviderException(Localization.TCurrent("i18n.ai_core.provider_response_empty"));
            return new AiChatResponse(content, promptTokens, completionTokens,
                toolCalls.Count > 0 ? toolCalls : null,
                reasoning.Length == 0 ? null : reasoning.ToString());
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(Localization.FormatCurrent("i18n.ai_core.provider_response_parse_failed", ex.Message), inner: ex);
        }
    }

    private static string ReadReasoningContent(JsonElement message)
    {
        if (message.TryGetProperty("reasoning_content", out var reasoningContent) && reasoningContent.ValueKind == JsonValueKind.String)
            return reasoningContent.GetString() ?? string.Empty;
        if (!message.TryGetProperty("reasoning", out var reasoning)) return string.Empty;
        if (reasoning.ValueKind == JsonValueKind.String) return reasoning.GetString() ?? string.Empty;
        if (reasoning.ValueKind == JsonValueKind.Object)
        {
            if (reasoning.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                return content.GetString() ?? string.Empty;
            if (reasoning.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString() ?? string.Empty;
        }
        if (reasoning.ValueKind == JsonValueKind.Array)
        {
            var builder = new StringBuilder();
            foreach (var part in reasoning.EnumerateArray())
            {
                var text = part.ValueKind == JsonValueKind.String
                    ? part.GetString()
                    : part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var partText) && partText.ValueKind == JsonValueKind.String
                        ? partText.GetString()
                        : null;
                if (string.IsNullOrEmpty(text)) continue;
                if (builder.Length > 0) builder.Append("\n");
                builder.Append(text);
            }
            return builder.ToString();
        }
        return string.Empty;
    }

    private static Dictionary<string, object?> ToOpenAiMessage(AiChatMessage message)
    {
        if (message.Role == "tool")
        {
            return new Dictionary<string, object?>
            {
                ["role"] = "tool",
                ["tool_call_id"] = message.ToolCallId ?? string.Empty,
                ["content"] = message.Content,
            };
        }
        if (message.Role == "assistant" && message.ToolCalls is { Count: > 0 } calls)
        {
            return new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["content"] = string.IsNullOrEmpty(message.Content) ? null : message.Content,
                ["tool_calls"] = calls.Select(call => new Dictionary<string, object?>
                {
                    ["id"] = call.Id,
                    ["type"] = "function",
                    ["function"] = new Dictionary<string, object?>
                    {
                        ["name"] = call.Name,
                        ["arguments"] = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson,
                    },
                }).ToList(),
            };
        }
        if (message.Role == "user" && message.Attachments is { Count: > 0 } attachments)
        {
            var parts = new List<object?>();
            if (!string.IsNullOrEmpty(message.Content))
                parts.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = message.Content });
            foreach (var attachment in attachments)
            {
                if (attachment.IsImage && !string.IsNullOrEmpty(attachment.Base64Data))
                {
                    parts.Add(new Dictionary<string, object?>
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new Dictionary<string, object?>
                        {
                            ["url"] = $"data:{attachment.MediaType};base64,{attachment.Base64Data}",
                        },
                    });
                }
                else if (!string.IsNullOrEmpty(attachment.Text))
                {
                    parts.Add(new Dictionary<string, object?>
                    {
                        ["type"] = "text",
                        ["text"] = Localization.FormatCurrent("i18n.ai_core.provider_attachment_text_format", attachment.Name, attachment.Text),
                    });
                }
            }
            if (parts.Count > 0)
                return new Dictionary<string, object?> { ["role"] = "user", ["content"] = parts };
        }
        return new Dictionary<string, object?>
        {
            ["role"] = message.Role,
            ["content"] = message.Content,
        };
    }

    private static List<Dictionary<string, object?>> BuildAnthropicMessages(IReadOnlyList<AiChatMessage> messages)
    {
        var chat = new List<Dictionary<string, object?>>();
        var previousWasTool = false;
        foreach (var message in messages.Where(m => m.Role != "system"))
        {
            if (message.Role == "tool")
            {
                var block = new Dictionary<string, object?>
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = message.ToolCallId ?? string.Empty,
                    ["content"] = message.Content,
                };
                if (previousWasTool && chat.Count > 0 && chat[^1]["content"] is List<object?> existing)
                {
                    existing.Add(block);
                }
                else
                {
                    chat.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["content"] = new List<object?> { block },
                    });
                }
                previousWasTool = true;
                continue;
            }
            previousWasTool = false;
            if (message.Role == "assistant" && message.ToolCalls is { Count: > 0 } calls)
            {
                var blocks = new List<object?>();
                if (!string.IsNullOrEmpty(message.Content))
                    blocks.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = message.Content });
                foreach (var call in calls)
                {
                    blocks.Add(new Dictionary<string, object?>
                    {
                        ["type"] = "tool_use",
                        ["id"] = call.Id,
                        ["name"] = call.Name,
                        ["input"] = ParseObject(call.ArgumentsJson),
                    });
                }
                chat.Add(new Dictionary<string, object?>
                {
                    ["role"] = "assistant",
                    ["content"] = blocks,
                });
                continue;
            }
            if (message.Role == "user" && message.Attachments is { Count: > 0 } attachments)
            {
                var blocks = new List<object?>();
                if (!string.IsNullOrEmpty(message.Content))
                    blocks.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = message.Content });
                foreach (var attachment in attachments)
                {
                    if (attachment.IsImage && !string.IsNullOrEmpty(attachment.Base64Data))
                    {
                        blocks.Add(new Dictionary<string, object?>
                        {
                            ["type"] = "image",
                            ["source"] = new Dictionary<string, object?>
                            {
                                ["type"] = "base64",
                                ["media_type"] = attachment.MediaType,
                                ["data"] = attachment.Base64Data,
                            },
                        });
                    }
                    else if (!string.IsNullOrEmpty(attachment.Text))
                    {
                        blocks.Add(new Dictionary<string, object?>
                        {
                            ["type"] = "text",
                            ["text"] = Localization.FormatCurrent("i18n.ai_core.provider_attachment_text_format", attachment.Name, attachment.Text),
                        });
                    }
                }
                if (blocks.Count > 0)
                {
                    chat.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["content"] = blocks,
                    });
                    continue;
                }
            }
            chat.Add(new Dictionary<string, object?>
            {
                ["role"] = message.Role == "assistant" ? "assistant" : "user",
                ["content"] = message.Content,
            });
        }
        return chat;
    }

    private static string ReadTextContent(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) return element.GetString() ?? string.Empty;
        if (element.ValueKind == JsonValueKind.Array)
        {
            var builder = new StringBuilder();
            foreach (var part in element.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String)
                    builder.Append(part.GetString());
                else if (part.ValueKind == JsonValueKind.Object &&
                         part.TryGetProperty("type", out var type) && type.GetString() == "text" &&
                         part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                    builder.Append(text.GetString());
            }
            return builder.ToString();
        }
        return element.ValueKind == JsonValueKind.Null ? string.Empty : element.ToString();
    }

    private static JsonElement ParseSchema(string schema)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(schema) ? "{}" : schema);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var doc = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
            return doc.RootElement.Clone();
        }
    }

    private static JsonElement ParseObject(string? argumentsJson)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(argumentsJson))
            {
                using var doc = JsonDocument.Parse(argumentsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return doc.RootElement.Clone();
            }
        }
        catch (JsonException) { }
        using var fallback = JsonDocument.Parse("{}");
        return fallback.RootElement.Clone();
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
