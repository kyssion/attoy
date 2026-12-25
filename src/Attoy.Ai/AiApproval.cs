using System.Text.Json;

namespace Attoy.Ai;

public enum AiApprovalDecision
{
    AllowOnce,
    AllowForSession,
    EditAndAllow,
    Reject,
}

/// <summary>Approval request shown for one tool invocation.</summary>
public sealed record AiApprovalRequest(
    string ToolName,
    string Description,
    string ArgumentsJson,
    AiRiskLevel Risk,
    string HostLabel,
    string Impact)
{
    public string? RequiredConfirmationText =>
        Risk == AiRiskLevel.Critical ? AiApprovalGate.CriticalConfirmationText : null;
}

public sealed record AiApprovalResult(
    AiApprovalDecision Decision,
    string? EditedArgumentsJson = null,
    string? ConfirmationText = null,
    string? Reason = null)
{
    public static AiApprovalResult AllowOnce() => new(AiApprovalDecision.AllowOnce);
    public static AiApprovalResult AllowForSession() => new(AiApprovalDecision.AllowForSession);
    public static AiApprovalResult EditAndAllow(string editedArgumentsJson) =>
        new(AiApprovalDecision.EditAndAllow, editedArgumentsJson);
    public static AiApprovalResult Reject(string? reason = null) => new(AiApprovalDecision.Reject, Reason: reason);
}

public interface IAiApprovalPrompt
{
    Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default);
}

public sealed record AiApprovalOutcome(bool Approved, string ArgumentsJson, string? Reason)
{
    public static AiApprovalOutcome Allow(string argumentsJson) => new(true, argumentsJson, null);
    public static AiApprovalOutcome Deny(string reason) => new(false, "{}", reason);
}

/// <summary>
/// Conservative tool approval gate. Low-risk tools run without prompting; Medium/High
/// require approval and can be allowed for the current agent session. Critical calls
/// always require the exact confirmation phrase and can never be cached as always-allow.
/// </summary>
public sealed class AiApprovalGate
{
    public const string CriticalConfirmationText = "我确认执行该高风险操作";

    private readonly IAiApprovalPrompt? _prompt;
    private readonly HashSet<string> _sessionAllowed = new(StringComparer.Ordinal);

    public AiApprovalGate(IAiApprovalPrompt? prompt = null) => _prompt = prompt;

    public IReadOnlyCollection<string> SessionAllowedTools => _sessionAllowed.ToArray();

    public void ResetSessionAllowances() => _sessionAllowed.Clear();

    public async Task<AiApprovalOutcome> EvaluateAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ToolName)) return AiApprovalOutcome.Deny("工具名称为空。");
        if (!TryResolveArguments(request.ArgumentsJson, out var argumentsJson, out var argsError))
            return AiApprovalOutcome.Deny(argsError!);

        if (request.Risk == AiRiskLevel.Low)
            return AiApprovalOutcome.Allow(argumentsJson);

        if (request.Risk == AiRiskLevel.Critical)
        {
            if (_prompt is null) return AiApprovalOutcome.Deny("高风险操作需要审批界面，当前不可用。");
            var result = await _prompt.RequestAsync(request, cancellationToken);
            if (result is null || result.Decision == AiApprovalDecision.Reject)
                return AiApprovalOutcome.Deny(result?.Reason ?? "用户拒绝执行高风险操作。");
            if (result.Decision == AiApprovalDecision.AllowForSession)
                return AiApprovalOutcome.Deny("高风险操作不允许「始终允许」，需要每次确认。");
            if (!string.Equals(result.ConfirmationText?.Trim(), CriticalConfirmationText, StringComparison.Ordinal))
                return AiApprovalOutcome.Deny("高风险操作确认文字不匹配。");
            var resolved = ResolveApprovalArguments(result, request.ArgumentsJson, out var editedError);
            return editedError is null
                ? AiApprovalOutcome.Allow(resolved!)
                : AiApprovalOutcome.Deny(editedError);
        }

        if (_sessionAllowed.Contains(request.ToolName))
            return AiApprovalOutcome.Allow(argumentsJson);
        if (_prompt is null) return AiApprovalOutcome.Deny("该工具需要审批，当前未配置审批界面。");
        var approval = await _prompt.RequestAsync(request, cancellationToken);
        if (approval is null || approval.Decision == AiApprovalDecision.Reject)
            return AiApprovalOutcome.Deny(approval?.Reason ?? "用户拒绝执行工具。");
        var finalArguments = ResolveApprovalArguments(approval, request.ArgumentsJson, out var error);
        if (error is not null) return AiApprovalOutcome.Deny(error);
        if (approval.Decision == AiApprovalDecision.AllowForSession)
            _sessionAllowed.Add(request.ToolName);
        return AiApprovalOutcome.Allow(finalArguments!);
    }

    private static string? ResolveApprovalArguments(AiApprovalResult result, string originalArguments, out string? error)
    {
        error = null;
        if (result.Decision == AiApprovalDecision.EditAndAllow && result.EditedArgumentsJson is null)
        {
            error = "编辑后的工具参数为空。";
            return null;
        }
        if (result.EditedArgumentsJson is null)
            return originalArguments;
        if (!TryResolveArguments(result.EditedArgumentsJson, out var edited, out error))
            return null;
        return edited;
    }

    private static bool TryResolveArguments(string? argumentsJson, out string normalized, out string? error)
    {
        normalized = "{}";
        error = null;
        if (string.IsNullOrWhiteSpace(argumentsJson))
            return true;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "工具参数必须是 JSON 对象。";
                return false;
            }
            normalized = argumentsJson.Trim();
            return true;
        }
        catch (JsonException ex)
        {
            error = "工具参数不是合法 JSON：" + ex.Message;
            return false;
        }
    }
}
