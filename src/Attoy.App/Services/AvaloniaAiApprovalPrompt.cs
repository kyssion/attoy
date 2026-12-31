using Attoy.Ai;
using Attoy.App.Views;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Attoy.App.Services;

/// <summary>Shows <see cref="AiApprovalWindow"/> over the current AI assistant window.</summary>
public sealed class AvaloniaAiApprovalPrompt : IAiApprovalPrompt
{
    private readonly Func<Window?> _ownerProvider;

    public AvaloniaAiApprovalPrompt(Func<Window?> ownerProvider) =>
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));

    public async Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
    {
        var owner = _ownerProvider();
        if (owner is null || !owner.IsVisible)
            return AiApprovalResult.Reject(Localization.TCurrent("i18n.service.ai_approval.no_window"));
        var window = new AiApprovalWindow(request);
        using var registration = cancellationToken.Register(() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible) window.Close();
            }));
        AiApprovalResult? result;
        try
        {
            result = await window.ShowDialog<AiApprovalResult?>(owner);
        }
        catch (InvalidOperationException)
        {
            return AiApprovalResult.Reject(Localization.TCurrent("i18n.service.ai_approval.window_unavailable"));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result ?? AiApprovalResult.Reject(Localization.TCurrent("i18n.service.ai_approval.window_closed"));
    }
}
