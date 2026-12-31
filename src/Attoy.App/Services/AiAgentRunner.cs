using Attoy.Ai;

namespace Attoy.App.Services;

public enum AiAgentEventKind
{
    ToolRequested,
    ToolApproved,
    ToolDenied,
    ToolCompleted,
    ToolFailed,
}

public sealed record AiAgentEvent(AiAgentEventKind Kind, string ToolName, string Text);

public sealed record AiToolCallRecord(
    string Name,
    string ArgumentsJson,
    AiRiskLevel Risk,
    bool Approved,
    bool Executed,
    string ResultPreview);

public sealed record AiAgentRunOutcome(
    string FinalText,
    IReadOnlyList<AiChatMessage> AddedMessages,
    IReadOnlyList<AiToolCallRecord> ToolCalls,
    bool Stopped,
    string? Reasoning = null);

/// <summary>
/// Bounded Agent loop: asks the model for tool calls, gates each call through
/// <see cref="AiApprovalGate"/>, executes approved tools and feeds results back
/// until the model answers or the step budget is exhausted.
/// </summary>
public sealed class AiAgentRunner
{
    private const int MaxModelToolOutputChars = 12000;
    private readonly IAiProviderClient _client;
    private readonly AiToolCatalog _catalog;
    private readonly AiApprovalGate _gate;
    private readonly AiToolHost _host;
    private readonly AiAuditLog? _audit;
    private readonly int _maxSteps;

    public AiAgentRunner(
        IAiProviderClient client,
        AiToolCatalog catalog,
        AiApprovalGate gate,
        AiToolHost host,
        AiAuditLog? audit = null,
        int maxSteps = 8)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _audit = audit;
        _maxSteps = Math.Clamp(maxSteps, 1, 24);
    }

    public AiApprovalGate Gate => _gate;
    public AiToolCatalog Catalog => _catalog;

    public async Task<AiAgentRunOutcome> RunAsync(
        AiProvider provider,
        string? apiKey,
        IReadOnlyList<AiChatMessage> conversation,
        Action<AiAgentEvent>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(conversation);
        var messages = conversation.ToList();
        var added = new List<AiChatMessage>();
        var records = new List<AiToolCallRecord>();
        var webApproved = false;
        string? lastReasoning = null;

        for (var step = 0; step < _maxSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await _client.CompleteAsync(provider, apiKey, messages, _catalog.Definitions, cancellationToken);
            if (!string.IsNullOrWhiteSpace(response.Reasoning)) lastReasoning = response.Reasoning;
            var toolCalls = response.ToolCalls ?? [];
            if (toolCalls.Count == 0)
            {
                var final = response.Content ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(final))
                {
                    var finalMessage = new AiChatMessage("assistant", final);
                    messages.Add(finalMessage);
                    added.Add(finalMessage);
                }
                return new AiAgentRunOutcome(final, added, records, false, lastReasoning);
            }

            var assistantMessage = new AiChatMessage("assistant", response.Content ?? string.Empty, ToolCalls: toolCalls);
            messages.Add(assistantMessage);
            added.Add(assistantMessage);

            foreach (var call in toolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var argumentsJson = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson.Trim();
                if (!_catalog.TryGet(call.Name, out var tool))
                {
                    var unknown = Localization.FormatCurrent("i18n.service.ai_agent.unknown_tool", call.Name);
                    onEvent?.Invoke(new AiAgentEvent(AiAgentEventKind.ToolFailed, call.Name, unknown));
                    AddToolResult(messages, added, call, unknown);
                    records.Add(new AiToolCallRecord(call.Name, argumentsJson, AiRiskLevel.High, false, false, Shorten(unknown, 240)));
                    _audit?.Append(call.Name, AiRiskLevel.High, false, false, _host.HostLabel, argumentsJson, unknown);
                    continue;
                }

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
                var request = new AiApprovalRequest(tool.Name, tool.Description, argumentsJson, risk, _host.HostLabel, impact);
                onEvent?.Invoke(new AiAgentEvent(
                    AiAgentEventKind.ToolRequested,
                    tool.Name,
                    Localization.FormatCurrent("i18n.service.ai_agent.tool_requested", tool.Name, risk)));
                var isWebTool = call.Name is "web_search" or "web_fetch";
                AiApprovalOutcome approval;
                if (isWebTool && webApproved)
                    approval = AiApprovalOutcome.Allow(argumentsJson);
                else
                {
                    approval = await _gate.EvaluateAsync(request, cancellationToken);
                    if (approval.Approved && isWebTool) webApproved = true;
                }
                if (!approval.Approved)
                {
                    var denial = Localization.FormatCurrent("i18n.service.ai_agent.tool_denied", tool.Name, approval.Reason ?? Localization.TCurrent("i18n.service.ai_agent.user_denied"));
                    onEvent?.Invoke(new AiAgentEvent(AiAgentEventKind.ToolDenied, tool.Name, denial));
                    AddToolResult(messages, added, call, denial);
                    records.Add(new AiToolCallRecord(tool.Name, argumentsJson, risk, false, false, Shorten(denial, 240)));
                    _audit?.Append(tool.Name, risk, false, false, _host.HostLabel, argumentsJson, denial);
                    continue;
                }

                onEvent?.Invoke(new AiAgentEvent(AiAgentEventKind.ToolApproved, tool.Name, Localization.FormatCurrent("i18n.service.ai_agent.tool_approved", tool.Name)));
                try
                {
                    var result = await tool.ExecuteAsync(_host, approval.ArgumentsJson, cancellationToken);
                    var success = result.Success;
                    var output = result.Output;
                    if (output.Length > MaxModelToolOutputChars)
                        output = output[..MaxModelToolOutputChars] + "\n" + Localization.TCurrent("i18n.service.ai_agent.tool_output_truncated");
                    var content = success ? output : Localization.TCurrent("i18n.service.ai_agent.tool_non_success") + "\n" + output;
                    onEvent?.Invoke(new AiAgentEvent(
                        AiAgentEventKind.ToolCompleted,
                        tool.Name,
                        success
                            ? Localization.FormatCurrent("i18n.service.ai_agent.tool_completed", tool.Name, Shorten(output, 240))
                            : Localization.FormatCurrent("i18n.service.ai_agent.tool_returned_failure", tool.Name, Shorten(output, 240))));
                    AddToolResult(messages, added, call, content);
                    records.Add(new AiToolCallRecord(
                        tool.Name,
                        approval.ArgumentsJson,
                        risk,
                        true,
                        true,
                        Shorten(content, 240)));
                    _audit?.Append(tool.Name, risk, true, true, _host.HostLabel, approval.ArgumentsJson, content);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var failure = Localization.FormatCurrent("i18n.service.ai_agent.tool_failed", tool.Name, ex.Message);
                    onEvent?.Invoke(new AiAgentEvent(AiAgentEventKind.ToolFailed, tool.Name, failure));
                    AddToolResult(messages, added, call, failure);
                    records.Add(new AiToolCallRecord(
                        tool.Name,
                        approval.ArgumentsJson,
                        risk,
                        true,
                        false,
                        Shorten(failure, 240)));
                    _audit?.Append(tool.Name, risk, true, false, _host.HostLabel, approval.ArgumentsJson, failure);
                }
            }
        }

        var stoppedMessage = Localization.FormatCurrent("i18n.service.ai_agent.max_steps", _maxSteps);
        var stop = new AiChatMessage("assistant", stoppedMessage);
        added.Add(stop);
        return new AiAgentRunOutcome(stoppedMessage, added, records, true, lastReasoning);
    }

    private static void AddToolResult(List<AiChatMessage> messages, List<AiChatMessage> added, AiToolCall call, string content)
    {
        var message = new AiChatMessage("tool", content, ToolCallId: call.Id, ToolName: call.Name);
        messages.Add(message);
        added.Add(message);
    }

    private static string Shorten(string text, int max)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }
}
