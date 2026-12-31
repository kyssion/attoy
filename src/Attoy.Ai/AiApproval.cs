using System.Text.Json;
using Attoy.Core.I18n;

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
    public static string CriticalConfirmationText => Localization.TCurrent("i18n.ai_core.critical_confirmation_text");

    private readonly IAiApprovalPrompt? _prompt;
    private readonly HashSet<string> _sessionAllowed = new(StringComparer.Ordinal);

    public AiApprovalGate(IAiApprovalPrompt? prompt = null) => _prompt = prompt;

    public IReadOnlyCollection<string> SessionAllowedTools => _sessionAllowed.ToArray();

    public void ResetSessionAllowances() => _sessionAllowed.Clear();

    public async Task<AiApprovalOutcome> EvaluateAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ToolName)) return AiApprovalOutcome.Deny(Localization.TCurrent("i18n.ai_core.approval_tool_name_empty"));
        if (!TryResolveArguments(request.ArgumentsJson, out var argumentsJson, out var argsError))
            return AiApprovalOutcome.Deny(argsError!);

        if (request.Risk == AiRiskLevel.Low)
            return AiApprovalOutcome.Allow(argumentsJson);

        if (request.Risk == AiRiskLevel.Critical)
        {
            if (_prompt is null) return AiApprovalOutcome.Deny(Localization.TCurrent("i18n.ai_core.approval_critical_prompt_unavailable"));
            var result = await _prompt.RequestAsync(request, cancellationToken);
            if (result is null || result.Decision == AiApprovalDecision.Reject)
                return AiApprovalOutcome.Deny(result?.Reason ?? Localization.TCurrent("i18n.ai_core.approval_critical_user_denied"));
            if (result.Decision == AiApprovalDecision.AllowForSession)
                return AiApprovalOutcome.Deny(Localization.TCurrent("i18n.ai_core.approval_critical_allow_for_session_denied"));
            if (!string.Equals(result.ConfirmationText?.Trim(), CriticalConfirmationText, StringComparison.Ordinal))
                return AiApprovalOutcome.Deny(Localization.TCurrent("i18n.ai_core.approval_critical_confirmation_mismatch"));
            var resolved = ResolveApprovalArguments(result, request.ArgumentsJson, out var editedError);
            return editedError is null
                ? AiApprovalOutcome.Allow(resolved!)
                : AiApprovalOutcome.Deny(editedError);
        }

        if (_sessionAllowed.Contains(request.ToolName))
            return AiApprovalOutcome.Allow(argumentsJson);
        if (_prompt is null) return AiApprovalOutcome.Deny(Localization.TCurrent("i18n.ai_core.approval_prompt_not_configured"));
        var approval = await _prompt.RequestAsync(request, cancellationToken);
        if (approval is null || approval.Decision == AiApprovalDecision.Reject)
            return AiApprovalOutcome.Deny(approval?.Reason ?? Localization.TCurrent("i18n.ai_core.approval_user_denied"));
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
            error = Localization.TCurrent("i18n.ai_core.approval_edited_arguments_empty");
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
                error = Localization.TCurrent("i18n.ai_core.approval_arguments_not_object");
                return false;
            }
            normalized = argumentsJson.Trim();
            return true;
        }
        catch (JsonException ex)
        {
            error = Localization.FormatCurrent("i18n.ai_core.approval_arguments_invalid_json", ex.Message);
            return false;
        }
    }
}
