using Attoy.Ai;
using Attoy.Mcp;

namespace Attoy.App.Services;

/// <summary>Owns the in-app HTTP MCP server lifecycle and wiring to the built-in AI tools.</summary>
public sealed class McpServerHost : IDisposable
{
    private readonly AppServices _services;
    private readonly Func<AiToolHost> _hostFactory;
    private readonly Func<IAiApprovalPrompt> _promptFactory;
    private McpHttpServer? _server;
    private AiToolHost? _toolHost;

    public McpServerHost(AppServices services, Func<AiToolHost> hostFactory, Func<IAiApprovalPrompt> promptFactory)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _hostFactory = hostFactory ?? throw new ArgumentNullException(nameof(hostFactory));
        _promptFactory = promptFactory ?? throw new ArgumentNullException(nameof(promptFactory));
    }

    public bool IsRunning => _server is not null;
    public string StatusMessage { get; private set; } = "MCP 未启用";
    public string? Endpoint { get; private set; }
    public event Action<string>? StatusChanged;

    public void Apply(bool enabled, string host, int port, McpAccessLevel access, bool allowRemote, string? token, bool allowShell = false)
    {
        StopCore();
        if (!enabled)
        {
            SetStatus("MCP 已关闭。");
            return;
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            SetStatus("MCP 已启用但缺少令牌：请解锁保险库并保存 MCP 令牌。");
            return;
        }
        try
        {
            var toolHost = _hostFactory();
            var catalog = AiToolCatalog.CreateDefault();
            var audit = new AiAuditLog(Path.Combine(_services.DataDirectory, "ai-audit.jsonl"));
            var adapter = new McpToolHandlerAdapter(catalog, toolHost, new AiApprovalGate(_promptFactory()), audit, allowShell);
            var server = new McpHttpServer(new McpServerOptions
            {
                Name = "Attoy",
                Version = AppVersion.Value,
                ListenHost = host,
                Port = port,
                BearerToken = token,
                AccessLevel = access,
                AllowRemote = allowRemote,
                AuditSink = new McpAuditLogSink(audit),
                NamedTokens = _services.McpTokens,
            }, adapter);
            server.Start();
            _server = server;
            _toolHost = toolHost;
            Endpoint = server.Endpoint;
            SetStatus($"MCP 已启动：{server.Endpoint}（{access}）");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or System.Net.Sockets.SocketException)
        {
            StopCore();
            SetStatus("MCP 启动失败：" + ex.Message);
        }
    }

    private void StopCore()
    {
        Endpoint = null;
        if (_server is not null)
        {
            try { _server.Dispose(); } catch (Exception) { }
            _server = null;
        }
        if (_toolHost is not null)
        {
            try { _toolHost.Dispose(); } catch (Exception) { }
            _toolHost = null;
        }
    }

    private void SetStatus(string message)
    {
        StatusMessage = message;
        StatusChanged?.Invoke(message);
    }

    public void Dispose()
    {
        StopCore();
    }
}
