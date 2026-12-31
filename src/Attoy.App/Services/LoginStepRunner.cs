using System.Text;
using Attoy.Core.Hosts;

namespace Attoy.App.Services;

/// <summary>Result of matching one ordered login step; Send=null means the step was skipped (e.g. missing credential).</summary>
public sealed record LoginStepAction(int StepNumber, string? Send, string Message)
{
    public bool HasSend => Send is not null;
}

/// <summary>
/// Bounded, ordered expect/send matcher for post-login prompts. Matching strips ANSI sequences,
/// is case-insensitive and supports the literal <c>{password}</c> placeholder from the login credential.
/// </summary>
public sealed class LoginStepRunner
{
    public const int MaxBufferLength = 8192;
    private readonly IReadOnlyList<HostLoginStep> _steps;
    private readonly string? _password;
    private readonly StringBuilder _buffer = new();
    private int _index;

    public LoginStepRunner(IReadOnlyList<HostLoginStep>? steps, string? loginPassword = null)
    {
        _steps = steps ?? [];
        _password = loginPassword;
    }

    public bool HasPendingSteps => _index < _steps.Count;
    public int CompletedSteps => _index;
    public int TotalSteps => _steps.Count;

    public LoginStepAction? Feed(string? text)
    {
        if (_index >= _steps.Count) return null;
        if (!string.IsNullOrEmpty(text))
        {
            _buffer.Append(LoginPromptHelper.StripAnsi(text));
            if (_buffer.Length > MaxBufferLength)
                _buffer.Remove(0, _buffer.Length - MaxBufferLength);
        }
        else if (_buffer.Length == 0)
        {
            return null;
        }
        var pending = _buffer.ToString();
        var step = _steps[_index];
        if (pending.IndexOf(step.Expect, StringComparison.OrdinalIgnoreCase) < 0) return null;
        _index++;
        _buffer.Clear();
        var number = _index;
        if (step.Send.Contains("{password}", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(_password))
                return new LoginStepAction(number, null, Localization.FormatCurrent("i18n.service.login_step.missing_credential", number));
            var resolved = step.Send.Replace("{password}", _password, StringComparison.Ordinal);
            return new LoginStepAction(number, resolved, Localization.FormatCurrent("i18n.service.login_step.answered", number, _steps.Count));
        }
        return new LoginStepAction(number, step.Send, Localization.FormatCurrent("i18n.service.login_step.answered", number, _steps.Count));
    }
}
