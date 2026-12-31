using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Attoy.Ai;

namespace Attoy.Mcp;

public enum McpAccessLevel
{
    Observe,
    Ask,
    All,
}

public sealed record McpToolDescriptor(string Name, string Description, string InputSchemaJson, AiRiskLevel Risk);

public sealed record McpToolCallResult(bool Success, string Output, bool Truncated = false);

public sealed record McpToolContext(string SessionId, McpAccessLevel AccessLevel);

public interface IMcpToolHandler
{
    IReadOnlyList<McpToolDescriptor> ListTools();
    Task<McpToolCallResult> CallAsync(string name, string argumentsJson, McpToolContext context, CancellationToken cancellationToken = default);
}

public sealed record McpAuditRecord(
    DateTimeOffset Timestamp,
    string SessionId,
    string Tool,
    AiRiskLevel Risk,
    string ArgumentsJson,
    bool Success,
    string OutputPreview);

public interface IMcpAuditSink
{
    void Record(McpAuditRecord record);
}

public sealed class McpServerOptions
{
    public string Name { get; init; } = "Attoy";
    public string Version { get; init; } = "0.1.0";
    public string ListenHost { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 17890;
    public required string BearerToken { get; init; }
    public McpAccessLevel AccessLevel { get; init; } = McpAccessLevel.Observe;
    public bool AllowRemote { get; init; }
    public IMcpAuditSink? AuditSink { get; init; }
    /// <summary>Optional named token store; named tokens carry their own access level.</summary>
    public McpTokenStore? NamedTokens { get; init; }
}

/// <summary>One JSON-RPC 2.0 / MCP session. Transport-independent; HTTP and stdio wrap it.</summary>
public sealed class McpProtocolSession
{
    private static readonly string[] SupportedVersions = ["2024-11-05", "2025-03-26", "2025-06-18"];
    private readonly IMcpToolHandler _handler;
    private readonly McpAccessLevel _access;
    private readonly IMcpAuditSink? _audit;
    private readonly string _serverName;
    private readonly string _serverVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public McpProtocolSession(IMcpToolHandler handler, McpAccessLevel access, IMcpAuditSink? audit = null,
        string? sessionId = null, string serverName = "Attoy", string serverVersion = "0.1.0")
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _access = access;
        _audit = audit;
        SessionId = string.IsNullOrWhiteSpace(sessionId) ? NewSessionId() : sessionId;
        _serverName = serverName;
        _serverVersion = serverVersion;
    }

    public string SessionId { get; }
    public bool IsInitialized => _initialized;
    public string? ProtocolVersion { get; private set; }

    public static string NewSessionId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Handles one JSON-RPC message; returns null for notifications.</summary>
    public async Task<string?> HandleJsonLineAsync(string line, CancellationToken cancellationToken = default)
    {
        JsonNode? request;
        try
        {
            request = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            return ErrorResponse(null, -32700, "Parse error: " + ex.Message).ToJsonString();
        }
        if (request is not JsonObject obj)
            return ErrorResponse(null, -32600, "Invalid Request: expected a JSON object").ToJsonString();
        var idNode = obj["id"]?.DeepClone();
        var hasId = obj.ContainsKey("id");
        if (obj["jsonrpc"]?.GetValue<string>() != "2.0" || obj["method"] is not JsonValue methodValue ||
            !methodValue.TryGetValue<string>(out var method) || string.IsNullOrWhiteSpace(method))
            return hasId ? ErrorResponse(idNode, -32600, "Invalid Request").ToJsonString() : null;
        if (!hasId)
        {
            // Notifications never receive a response. initialized/cancelled are accepted silently.
            if (method == "notifications/initialized") return null;
            return null;
        }
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var parameters = obj["params"] as JsonObject;
            JsonObject response = method switch
            {
                "initialize" => Initialize(idNode, parameters),
                "ping" => ResultResponse(idNode, new JsonObject()),
                "tools/list" => ListTools(idNode),
                "tools/call" => await CallToolAsync(idNode, parameters, cancellationToken).ConfigureAwait(false),
                _ => ErrorResponse(idNode, -32601, $"Method not found: {method}"),
            };
            return response.ToJsonString();
        }
        finally
        {
            _gate.Release();
        }
    }

    private JsonObject Initialize(JsonNode? id, JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"]?.GetValue<string>();
        ProtocolVersion = requested is not null && SupportedVersions.Contains(requested) ? requested : SupportedVersions[^1];
        _initialized = true;
        var result = new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = _serverName,
                ["version"] = _serverVersion,
            },
        };
        return ResultResponse(id, result);
    }

    private JsonObject ListTools(JsonNode? id)
    {
        if (!_initialized) return ErrorResponse(id, -32002, "Server not initialized");
        var tools = new JsonArray();
        foreach (var descriptor in _handler.ListTools())
        {
            if (_access == McpAccessLevel.Observe && descriptor.Risk != AiRiskLevel.Low) continue;
            if (descriptor.Name == "note_edit" && _access != McpAccessLevel.All) continue;
            JsonNode schema;
            try
            {
                schema = JsonNode.Parse(string.IsNullOrWhiteSpace(descriptor.InputSchemaJson) ? "{\"type\":\"object\"}" : descriptor.InputSchemaJson)
                         ?? new JsonObject { ["type"] = "object" };
            }
            catch (JsonException)
            {
                schema = new JsonObject { ["type"] = "object" };
            }
            tools.Add(new JsonObject
            {
                ["name"] = descriptor.Name,
                ["description"] = descriptor.Description,
                ["inputSchema"] = schema,
            });
        }
        return ResultResponse(id, new JsonObject { ["tools"] = tools });
    }

    private async Task<JsonObject> CallToolAsync(JsonNode? id, JsonObject? parameters, CancellationToken cancellationToken)
    {
        if (!_initialized) return ErrorResponse(id, -32002, "Server not initialized");
        var name = parameters?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name)) return ErrorResponse(id, -32602, "Invalid params: tool name is required");
        var descriptor = _handler.ListTools().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
        if (descriptor is null) return ErrorResponse(id, -32602, $"Unknown tool: {name}");
        if (_access == McpAccessLevel.Observe && descriptor.Risk != AiRiskLevel.Low)
            return ErrorResponse(id, -32602, $"Tool {name} is not allowed in observe mode");
        if (name == "note_edit" && _access != McpAccessLevel.All)
            return ErrorResponse(id, -32602, $"Tool {name} requires full access mode");
        var argumentsNode = parameters?["arguments"];
        if (argumentsNode is not null && argumentsNode.GetValueKind() is not (JsonValueKind.Object or JsonValueKind.Null))
            return ErrorResponse(id, -32602, "Invalid params: arguments must be an object");
        var argumentsJson = argumentsNode is null || argumentsNode.GetValueKind() == JsonValueKind.Null
            ? "{}"
            : argumentsNode.ToJsonString();
        McpToolCallResult result;
        try
        {
            result = await _handler.CallAsync(name, argumentsJson, new McpToolContext(SessionId, _access), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new McpToolCallResult(false, "Tool execution failed: " + ex.Message);
        }
        _audit?.Record(new McpAuditRecord(DateTimeOffset.UtcNow, SessionId, name, descriptor.Risk, argumentsJson, result.Success, Preview(result.Output)));
        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = result.Output,
            },
        };
        return ResultResponse(id, new JsonObject
        {
            ["content"] = content,
            ["isError"] = !result.Success,
        });
    }

    private static string Preview(string text)
    {
        var single = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 300 ? single : single[..300] + "…";
    }

    private static JsonObject ResultResponse(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone() ?? JsonValue.Create((string?)null),
        ["result"] = result,
    };

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone() ?? JsonValue.Create((string?)null),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };
}

/// <summary>Line-delimited JSON-RPC over stdin/stdout for `attoy mcp-serve`.</summary>
public sealed class McpStdioServer
{
    private readonly McpProtocolSession _session;
    public McpStdioServer(IMcpToolHandler handler, McpAccessLevel access, IMcpAuditSink? audit = null,
        string serverName = "Attoy", string serverVersion = "0.1.0")
    {
        _session = new McpProtocolSession(handler, access, audit, "stdio", serverName, serverVersion);
    }

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var response = await _session.HandleJsonLineAsync(line, cancellationToken).ConfigureAwait(false);
            if (response is null) continue;
            await output.WriteLineAsync(response).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
