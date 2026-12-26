using System.Text.Json;
using System.Text.Json.Nodes;

namespace Attoy.Mcp;

public sealed record McpClientPreset(string Id, string Name, string ConfigFileHint, string Description);

/// <summary>
/// Ready-to-paste MCP client configuration snippets for the 15 clients supported by
/// Motty (Claude Code/Cursor/VS Code/Codex/OpenCode/etc.). The token is interpolated
/// into the preview only; it is never logged or persisted by this class.
/// </summary>
public static class McpClientPresets
{
    public static IReadOnlyList<McpClientPreset> All { get; } =
    [
        new("claude", "Claude Code", "~/.claude.json / claude mcp add", "JSON mcpServers（HTTP）"),
        new("cursor", "Cursor", "~/.cursor/mcp.json", "JSON mcpServers"),
        new("codebuddy", "CodeBuddy Code CLI", "CLI 命令", "codebuddy mcp add"),
        new("zcode", "ZCode", "ZCode MCP 配置", "JSON mcp.servers"),
        new("trae", "TRAE", "TRAE MCP 配置", "JSON mcpServers"),
        new("vscode", "VS Code", ".vscode/mcp.json", "JSON servers"),
        new("windsurf", "Windsurf", "~/.codeium/windsurf/mcp_config.json", "JSON mcpServers（serverUrl）"),
        new("codex", "Codex", "~/.codex/config.toml", "TOML mcp_servers"),
        new("deepseek", "DeepSeek Harness", "DeepSeek MCP 配置", "YAML insert 条目"),
        new("opencode", "OpenCode", "opencode.json", "JSON mcp（remote）"),
        new("cherry", "Cherry Studio", "Cherry Studio MCP 配置", "JSON mcpServers（baseUrl）"),
        new("qoder", "Qoder", "Qoder MCP 配置", "JSON mcpServers（type=http）"),
        new("workbuddy", "WorkBuddy", "WorkBuddy MCP 配置", "JSON mcpServers（type=http）"),
        new("pi", "Pi Coding Agent", "Pi MCP 配置", "JSON mcpServers（exposure=direct）"),
        new("antigravity", "Antigravity", "Antigravity MCP 配置", "JSON mcpServers（serverUrl）"),
    ];

    public static McpClientPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string Render(string id, string endpoint, string token)
    {
        var preset = Find(id) ?? throw new ArgumentException("unknown MCP client preset: " + id, nameof(id));
        var authorization = "Bearer " + (token ?? string.Empty);
        switch (preset.Id)
        {
            case "codebuddy":
                return $"codebuddy mcp add --scope local --transport http --header \"Authorization: {authorization}\" -- attoy {endpoint}";
            case "codex":
            {
                var url = JsonSerializer.Serialize(endpoint);
                var auth = JsonSerializer.Serialize(authorization);
                return $"[mcp_servers.attoy]\nurl = {url}\nhttp_headers = {{ Authorization = {auth} }}";
            }
            case "deepseek":
            {
                var url = JsonSerializer.Serialize(endpoint);
                var auth = JsonSerializer.Serialize(authorization);
                return "- insert:\n    - id: mcp-attoy\n      name: '@deepseek-ai/dsh-mcp-client'\n      config:\n        serverName: attoy\n        transport: streamable-http\n        url: " + url + "\n        headers:\n          Authorization: " + auth;
            }
        }
        var server = new JsonObject();
        switch (preset.Id)
        {
            case "windsurf":
            case "antigravity":
                server["serverUrl"] = endpoint;
                server["headers"] = new JsonObject { ["Authorization"] = authorization };
                break;
            case "cherry":
                server["baseUrl"] = endpoint;
                server["type"] = "streamableHttp";
                server["name"] = "attoy";
                server["headers"] = new JsonObject { ["Authorization"] = authorization };
                break;
            case "opencode":
                server["type"] = "remote";
                server["url"] = endpoint;
                server["enabled"] = true;
                server["oauth"] = false;
                server["headers"] = new JsonObject { ["Authorization"] = authorization };
                break;
            case "pi":
                server["url"] = endpoint;
                server["headers"] = new JsonObject { ["Authorization"] = authorization };
                server["exposure"] = "direct";
                server["timeout"] = 900;
                break;
            default:
                server["url"] = endpoint;
                server["headers"] = new JsonObject { ["Authorization"] = authorization };
                if (preset.Id is "trae" or "vscode" or "qoder" or "workbuddy" or "zcode")
                    server["type"] = "http";
                break;
        }
        var path = preset.Id switch
        {
            "vscode" => new[] { "servers" },
            "opencode" => new[] { "mcp" },
            "zcode" => new[] { "mcp", "servers" },
            _ => new[] { "mcpServers" },
        };
        JsonObject root = new() { ["attoy"] = server };
        for (var i = path.Length - 1; i >= 0; i--)
            root = new JsonObject { [path[i]] = root };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
