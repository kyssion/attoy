using Attoy.Core.Security;
using Attoy.Protocols.Ssh;

using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Avalonia.Threading;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async ValueTask<IReadOnlyList<string>?> BatchPromptWithOtpAsync(
        string otpSecret, string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt, CancellationToken cancellationToken)
    {
        var answers = new string?[prompts.Count];
        var remainingPrompts = new List<SshPrompt>();
        var remainingIndexes = new List<int>();
        for (var i = 0; i < prompts.Count; i++)
        {
            if (IsOtpPrompt(prompts[i].Prompt + " " + prompts[i].Title) && TryComputeOtp(otpSecret, out var code))
                answers[i] = code;
            else
            {
                remainingIndexes.Add(i);
                remainingPrompts.Add(prompts[i]);
            }
        }
        if (remainingPrompts.Count == 0) return answers.Select(answer => answer ?? string.Empty).ToArray();
        var otherAnswers = await BatchPromptAsync(host, port, user, remainingPrompts, attempt, cancellationToken);
        if (otherAnswers is null) return null;
        for (var i = 0; i < remainingIndexes.Count; i++)
            answers[remainingIndexes[i]] = otherAnswers[i];
        return answers.Select(answer => answer ?? string.Empty).ToArray();
    }

    private async ValueTask<SshHostKeyDecision> VerifyHostKeyAsync(SshHostKeyPrompt prompt, CancellationToken cancellationToken)
    {
        if (HostKeyPolicy.ShouldAutoTrust(ReadSettingBool("known_hosts_accept_new", false), prompt.Status == KnownHostStatus.Unknown))
        {
            AppLog.Info("ssh", $"accept-new auto trusted {prompt.Host}:{prompt.Port} {prompt.Sha256Fingerprint}");
            return SshHostKeyDecision.TrustAndSave;
        }
        var window = _window;
        if (window is null) return SshHostKeyDecision.Reject;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new HostKeyDialog(prompt);
            return dialog.ShowDialog<SshHostKeyDecision?>(window);
        });
        var result = await task;
        return result ?? SshHostKeyDecision.Reject;
    }

    private async ValueTask<string?> PromptAsync(SshPrompt prompt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new PromptDialog(prompt);
            return dialog.ShowDialog<string?>(window);
        });
        return await task;
    }

    private async ValueTask<IReadOnlyList<string>?> BatchPromptAsync(
        string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new KbiPromptDialog(host, port, user, prompts, attempt);
            return dialog.ShowDialog<IReadOnlyList<string>?>(window);
        });
        return await task;
    }


}
