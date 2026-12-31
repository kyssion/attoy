using System.Security.Cryptography;
using System.Text.Json;
using Attoy.Core.Json;
using Attoy.Core.I18n;
using Attoy.Core.Records;

namespace Attoy.Ai;

public enum AiProviderKind
{
    OpenAiCompatible,
    Anthropic,
    LocalCli,
}

public sealed record AiProvider
{
    public const int CurrentModelVersion = 1;
    public int Version { get; init; } = CurrentModelVersion;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public AiProviderKind Kind { get; init; } = AiProviderKind.OpenAiCompatible;
    public string Endpoint { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string ApiKeyVaultName { get; init; } = string.Empty;
    public int MaxTokens { get; init; } = 1024;
    public bool Enabled { get; init; } = true;
    public string CliAdapterId { get; init; } = string.Empty;
    public string CliPath { get; init; } = string.Empty;
    public string? ReasoningEffort { get; init; }

    public static string VaultName(string providerId) => "ai:" + providerId;
}

/// <summary>Supported HTTP reasoning effort tiers and Anthropic thinking-budget mapping.</summary>
public static class AiReasoningLevels
{
    public static readonly IReadOnlyList<string> Allowed =
        ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    public static string? Normalize(string? effort)
    {
        var value = (effort ?? string.Empty).Trim().ToLowerInvariant();
        return value.Length == 0 ? null : value;
    }

    public static bool IsValid(string? effort)
    {
        var value = Normalize(effort);
        return value is null || Allowed.Contains(value, StringComparer.Ordinal);
    }

    /// <summary>Returns the Anthropic thinking token budget for a level, or 0 when thinking is off.</summary>
    public static int AnthropicThinkingBudget(string? effort) => Normalize(effort) switch
    {
        "minimal" => 1024,
        "low" => 2048,
        "medium" => 4096,
        "high" => 8192,
        "xhigh" => 16384,
        "max" => 32768,
        _ => 0,
    };
}

public static class AiProviderValidator
{
    public static IReadOnlyList<string> Validate(AiProvider provider)
    {
        var errors = new List<string>();
        if (provider.Version != AiProvider.CurrentModelVersion) errors.Add(Localization.TCurrent("i18n.ai_core.provider_invalid_version"));
        if (string.IsNullOrWhiteSpace(provider.Name)) errors.Add(Localization.TCurrent("i18n.ai_core.provider_name_empty"));
        else if (provider.Name.Length > 256 || provider.Name.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.ai_core.provider_name_invalid"));
        if (provider.Kind == AiProviderKind.LocalCli)
        {
            if (AiCliAdapters.Find(provider.CliAdapterId) is null) errors.Add(Localization.TCurrent("i18n.ai_core.provider_cli_adapter_invalid"));
            if (provider.CliPath.Length > 1024 || provider.CliPath.Any(char.IsControl)) errors.Add(Localization.TCurrent("i18n.ai_core.provider_cli_path_invalid"));
        }
        else
        {
            if (!Uri.TryCreate(provider.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                errors.Add(Localization.TCurrent("i18n.ai_core.provider_endpoint_invalid"));
            if (string.IsNullOrWhiteSpace(provider.Model)) errors.Add(Localization.TCurrent("i18n.ai_core.provider_model_empty"));
        }
        if (provider.MaxTokens is < 1 or > 32768) errors.Add(Localization.TCurrent("i18n.ai_core.provider_max_tokens_out_of_range"));
        if (!AiReasoningLevels.IsValid(provider.ReasoningEffort)) errors.Add(Localization.TCurrent("i18n.ai_core.provider_reasoning_effort_invalid"));
        return errors;
    }

    public static AiProvider Normalize(AiProvider provider)
    {
        var isCli = provider.Kind == AiProviderKind.LocalCli;
        return provider with
        {
            Name = (provider.Name ?? string.Empty).Trim(),
            Endpoint = isCli ? string.Empty : (provider.Endpoint ?? string.Empty).Trim().TrimEnd('/'),
            Model = isCli && string.IsNullOrWhiteSpace(provider.Model) ? "default" : (provider.Model ?? string.Empty).Trim(),
            CliAdapterId = (provider.CliAdapterId ?? string.Empty).Trim().ToLowerInvariant(),
            CliPath = (provider.CliPath ?? string.Empty).Trim(),
            MaxTokens = Math.Clamp(provider.MaxTokens, 1, 32768),
            ReasoningEffort = AiReasoningLevels.Normalize(provider.ReasoningEffort),
        };
    }

    public static string NewId() => "ai_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}

public sealed class AiProviderValidationException : Exception
{
    public AiProviderValidationException(IReadOnlyList<string> errors) : base("invalid ai provider: " + string.Join("; ", errors)) => Errors = errors;
    public IReadOnlyList<string> Errors { get; }
}

public sealed class AiProviderCatalog
{
    private readonly IRecordStore _store;
    public AiProviderCatalog(IRecordStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public static byte[] Serialize(AiProvider provider) => JsonSerializer.SerializeToUtf8Bytes(provider, AttoyJson.Options);
    public static AiProvider Deserialize(byte[] payload) =>
        JsonSerializer.Deserialize<AiProvider>(payload, AttoyJson.Options) ?? throw new ConfigStoreException("ai provider record is empty");

    public IReadOnlyList<AiProvider> List()
    {
        var result = new List<AiProvider>();
        foreach (var record in _store.Load().Records)
        {
            if (record.Kind != RecordKinds.AiProvider || record.Payload is null) continue;
            result.Add(Deserialize(record.Payload));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public AiProvider? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var record = _store.GetRecord(RecordKinds.AiProvider, id);
        return record is { Deleted: false, Payload: not null } ? Deserialize(record.Payload) : null;
    }

    public byte[]? GetRevision(string id)
    {
        var record = _store.GetRecord(RecordKinds.AiProvider, id);
        return record is { Deleted: false } ? record.Payload : null;
    }

    public AiProvider Add(AiProvider provider)
    {
        var normalized = AiProviderValidator.Normalize(provider);
        if (string.IsNullOrEmpty(normalized.Id)) normalized = normalized with { Id = AiProviderValidator.NewId() };
        if (string.IsNullOrEmpty(normalized.ApiKeyVaultName)) normalized = normalized with { ApiKeyVaultName = AiProvider.VaultName(normalized.Id) };
        Validate(normalized);
        var existing = _store.GetRecord(RecordKinds.AiProvider, normalized.Id);
        if (existing is { Deleted: false }) throw new AiProviderValidationException([Localization.TCurrent("i18n.ai_core.provider_duplicate_id")]);
        var change = new Change { Writer = "ai-provider-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.AiProvider, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.AiProvider, normalized.Id)] = null;
        _store.Commit(change);
        return normalized;
    }

    public AiProvider Update(AiProvider provider, byte[] expected)
    {
        var normalized = AiProviderValidator.Normalize(provider);
        if (string.IsNullOrEmpty(normalized.ApiKeyVaultName) && !string.IsNullOrEmpty(normalized.Id))
            normalized = normalized with { ApiKeyVaultName = AiProvider.VaultName(normalized.Id) };
        Validate(normalized);
        var change = new Change { Writer = "ai-provider-catalog" };
        change.Put.Add(new RecordEntry { Kind = RecordKinds.AiProvider, Id = normalized.Id, Payload = Serialize(normalized) });
        change.Expected[new RecordKey(RecordKinds.AiProvider, normalized.Id)] = expected;
        _store.Commit(change);
        return normalized;
    }

    public void Delete(string id)
    {
        var record = _store.GetRecord(RecordKinds.AiProvider, id);
        if (record is not { Deleted: false }) throw new ConfigStoreException($"ai provider not found: {id}");
        var change = new Change { Writer = "ai-provider-catalog" };
        change.Delete.Add(new RecordKey(RecordKinds.AiProvider, id));
        change.Expected[new RecordKey(RecordKinds.AiProvider, id)] = record.Payload;
        _store.Commit(change);
    }

    private static void Validate(AiProvider provider)
    {
        var errors = AiProviderValidator.Validate(provider);
        if (errors.Count > 0) throw new AiProviderValidationException(errors);
    }
}

public sealed record AiChatMessage(
    string Role,
    string Content,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    IReadOnlyList<AiAttachment>? Attachments = null);

public sealed record AiToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>Tool exposed to the model (name, description and JSON Schema parameters).</summary>
public sealed record AiToolDefinition(string Name, string Description, string ParametersJsonSchema);

public sealed record AiChatResponse(
    string Content,
    int? PromptTokens = null,
    int? CompletionTokens = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    string? Reasoning = null);

public sealed class AiProviderException : Exception
{
    public AiProviderException(string message, int? statusCode = null, Exception? inner = null) : base(message, inner) => StatusCode = statusCode;
    public int? StatusCode { get; }
}
