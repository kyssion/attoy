using System.Collections.Concurrent;
using Attoy.Ai;
using Attoy.Mcp;

namespace Attoy.App.Services;

/// <summary>Adapts the built-in AI tool catalog/host to the transport-independent MCP handler contract.</summary>
public sealed class McpToolHandlerAdapter : IMcpToolHandler
{
    private readonly AiToolCatalog _catalog;
    private readonly AiToolHost _host;
    private readonly AiApprovalGate _gate;
    private readonly AiAuditLog? _audit;
    private readonly bool _allowShell;
    private readonly bool _includeWebTools;
    private readonly Action<AiAgentEvent>? _onEvent;
    private readonly string _auditLabel;
    private readonly ConcurrentQueue<AiToolCallRecord> _toolCalls = new();
    private int _webApproved;

    public McpToolHandlerAdapter(AiToolCatalog catalog, AiToolHost host, AiApprovalGate gate,
        AiAuditLog? audit = null, bool allowShell = false, bool includeWebTools = false,
        Action<AiAgentEvent>? onEvent = null, string auditLabel = "MCP")
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _audit = audit;
        _allowShell = allowShell;
        _includeWebTools = includeWebTools;
        _onEvent = onEvent;
        _auditLabel = string.IsNullOrWhiteSpace(auditLabel) ? "MCP" : auditLabel;
    }

    public IReadOnlyList<AiToolCallRecord> ToolCalls => _toolCalls.ToArray();

    public IReadOnlyList<McpToolDescriptor> ListTools() =>
        _catalog.All
            .Where(tool => _includeWebTools || !IsWebTool(tool.Name))
            .Select(tool => new McpToolDescriptor(tool.Name, tool.Description, tool.ParametersJsonSchema, tool.BaseRisk))
            .ToList();

    private static bool IsWebTool(string name) => name is "web_search" or "web_fetch";

    public async Task<McpToolCallResult> CallAsync(string name, string argumentsJson, McpToolContext context,
        CancellationToken cancellationToken = default)
    {
        if (!_catalog.TryGet(name, out var tool)) return new McpToolCallResult(false, $"未知工具：{name}");
        if (IsWebTool(name) && !_includeWebTools) return new McpToolCallResult(false, "联网工具仅在桌面 AI 助手中可用，外部 MCP 不提供。");
        if (string.IsNullOrWhiteSpace(argumentsJson)) argumentsJson = "{}";
        AiRiskLevel risk;
        string impact;
        try
        {
            risk = tool.AssessRisk(argumentsJson);
            impact = tool.DescribeImpact(argumentsJson);
        }
        catch (Exception)
        {
            risk = tool.BaseRisk;
            impact = tool.Description;
        }
        if (context.AccessLevel == McpAccessLevel.Observe && risk != AiRiskLevel.Low)
            return new McpToolCallResult(false, $"observe 模式只允许低风险工具，{name} 风险为 {risk}");

        var isWebTool = IsWebTool(name);
        var webApproved = isWebTool && _includeWebTools && Volatile.Read(ref _webApproved) == 1;
        var requiresApproval = context.AccessLevel == McpAccessLevel.Ask &&
            !(_allowShell && name.StartsWith("terminal_", StringComparison.Ordinal)) &&
            !webApproved;
        if (isWebTool && _includeWebTools && !webApproved && context.AccessLevel != McpAccessLevel.Observe)
            requiresApproval = true;

        Notify(new AiAgentEvent(AiAgentEventKind.ToolRequested, name, $"请求调用工具 {name}（风险 {risk}）"));
        if (risk == AiRiskLevel.Critical || requiresApproval)
        {
            var request = new AiApprovalRequest(name, tool.Description, argumentsJson, risk, _host.HostLabel, impact);
            var approval = await _gate.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
            if (!approval.Approved)
            {
                var denial = $"未获批准：{approval.Reason ?? "需要审批"}";
                Notify(new AiAgentEvent(AiAgentEventKind.ToolDenied, name, $"工具 {name} {denial}"));
                _audit?.Append(name, risk, false, false, _auditLabel, argumentsJson, denial);
                _toolCalls.Enqueue(new AiToolCallRecord(name, argumentsJson, risk, false, false, Shorten(denial, 240)));
                return new McpToolCallResult(false, denial);
            }
            argumentsJson = approval.ArgumentsJson;
            if (isWebTool && _includeWebTools) Interlocked.Exchange(ref _webApproved, 1);
        }
        Notify(new AiAgentEvent(AiAgentEventKind.ToolApproved, name, $"已批准工具 {name}"));
        try
        {
            var result = await tool.ExecuteAsync(_host, argumentsJson, cancellationToken).ConfigureAwait(false);
            _audit?.Append(name, risk, true, true, _auditLabel, argumentsJson, result.Output);
            _toolCalls.Enqueue(new AiToolCallRecord(
                name, argumentsJson, risk, true, true, Shorten(result.Output, 240)));
            Notify(new AiAgentEvent(
                result.Success ? AiAgentEventKind.ToolCompleted : AiAgentEventKind.ToolFailed,
                name,
                result.Success
                    ? $"工具 {name} 完成：{Shorten(result.Output, 240)}"
                    : $"工具 {name} 返回失败：{Shorten(result.Output, 240)}"));
            return new McpToolCallResult(result.Success, result.Output, result.Truncated);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var message = $"工具 {name} 执行失败：{ex.Message}";
            _audit?.Append(name, risk, true, false, _auditLabel, argumentsJson, message);
            _toolCalls.Enqueue(new AiToolCallRecord(name, argumentsJson, risk, true, false, Shorten(message, 240)));
            Notify(new AiAgentEvent(AiAgentEventKind.ToolFailed, name, message));
            return new McpToolCallResult(false, message);
        }
    }

    private void Notify(AiAgentEvent ev)
    {
        if (_onEvent is null) return;
        try { _onEvent(ev); } catch (Exception) { }
    }

    private static string Shorten(string text, int max)
    {
        var single = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }
}

public sealed class McpAuditLogSink : IMcpAuditSink
{
    private readonly AiAuditLog _log;
    public McpAuditLogSink(AiAuditLog log) => _log = log ?? throw new ArgumentNullException(nameof(log));
    public void Record(McpAuditRecord record) =>
        _log.Append(record.Tool, record.Risk, true, record.Success, "MCP " + record.SessionId, record.ArgumentsJson, record.OutputPreview);
}
