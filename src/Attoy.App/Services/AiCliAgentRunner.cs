using System.Security.Cryptography;
using Attoy.Ai;
using Attoy.Mcp;

namespace Attoy.App.Services;

public delegate Task<AiChatResponse> AiCliAgentExecutor(
    AiProvider provider,
    IReadOnlyList<AiChatMessage> messages,
    AiCliMcpBinding binding,
    string workspaceRoot,
    CancellationToken cancellationToken);

/// <summary>
/// Runs a local CLI agent against a short-lived, loopback-only MCP server with a
/// fresh bearer token. The MCP endpoint is disposed when the run ends; every tool
/// call goes through the same approval gate and local audit log as the built-in
/// Agent loop.
/// </summary>
public sealed class AiCliAgentRunner
{
    private readonly AiToolCatalog _catalog;
    private readonly AiToolHost _host;
    private readonly AiApprovalGate _gate;
    private readonly string _workspaceRoot;
    private readonly AiAuditLog? _audit;
    private readonly AiCliAgentExecutor _executor;
    private readonly Action<Action> _dispatch;
    public AiApprovalGate Gate => _gate;

    public AiCliAgentRunner(
        AiToolCatalog catalog,
        AiToolHost host,
        AiApprovalGate gate,
        string workspaceRoot,
        AiAuditLog? audit = null,
        AiCliAgentExecutor? executor = null,
        Action<Action>? eventDispatcher = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        if (string.IsNullOrWhiteSpace(workspaceRoot)) throw new ArgumentException("workspace root is required", nameof(workspaceRoot));
        _workspaceRoot = workspaceRoot;
        _audit = audit;
        _executor = executor ?? ((provider, messages, binding, root, cancellationToken) =>
            AiCliRunner.CompleteAgentAsync(provider, messages, binding, root, cancellationToken));
        if (eventDispatcher is not null)
        {
            _dispatch = eventDispatcher;
        }
        else
        {
            var context = SynchronizationContext.Current;
            _dispatch = context is null ? action => action() : action => context.Post(_ => action(), null);
        }
    }

    public string WorkspaceRoot => _workspaceRoot;

    public async Task<AiAgentRunOutcome> RunAsync(
        AiProvider provider,
        IReadOnlyList<AiChatMessage> conversation,
        Action<AiAgentEvent>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(conversation);
        if (provider.Kind != AiProviderKind.LocalCli)
            throw new AiProviderException(Localization.TCurrent("i18n.service.ai_cli.not_local_cli"));

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var serverName = AiCliAdapters.NewServerName();
        var handler = new McpToolHandlerAdapter(
            _catalog,
            _host,
            _gate,
            _audit,
            allowShell: false,
            includeWebTools: true,
            onEvent: ev => Dispatch(onEvent, ev),
            auditLabel: "CLI Agent");
        using var server = new McpHttpServer(new McpServerOptions
        {
            Name = "Attoy CLI Agent",
            Version = AppVersion.Value,
            ListenHost = "127.0.0.1",
            Port = 0,
            BearerToken = token,
            AccessLevel = McpAccessLevel.Ask,
            AllowRemote = false,
        }, handler);
        try
        {
            server.Start();
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException)
        {
            throw new AiProviderException(Localization.FormatCurrent("i18n.service.ai_cli.bridge_start_failed", ex.Message), inner: ex);
        }
        var toolNames = handler.ListTools().Select(tool => tool.Name).ToArray();
        var binding = new AiCliMcpBinding(serverName, server.Endpoint, token, toolNames);
        try
        {
            AiChatResponse response;
            try
            {
                response = await _executor(provider, conversation, binding, _workspaceRoot, cancellationToken).ConfigureAwait(false);
            }
            catch (AiCliException ex)
            {
                throw new AiProviderException(ex.Message, inner: ex);
            }
            var finalText = response.Content ?? string.Empty;
            var added = string.IsNullOrWhiteSpace(finalText)
                ? Array.Empty<AiChatMessage>()
                : new[] { new AiChatMessage("assistant", finalText) };
            return new AiAgentRunOutcome(finalText, added, handler.ToolCalls, false);
        }
        finally
        {
            server.Stop();
        }
    }

    private void Dispatch(Action<AiAgentEvent>? onEvent, AiAgentEvent ev)
    {
        if (onEvent is null) return;
        _dispatch(() =>
        {
            try { onEvent(ev); } catch (Exception) { }
        });
    }
}
