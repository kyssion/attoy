using Attoy.Ai;
using Attoy.App.Views;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Attoy.App.Services;

/// <summary>Marshals AI approval prompts from background MCP/worker threads onto the UI thread.</summary>
public sealed class UiThreadApprovalPrompt : IAiApprovalPrompt
{
    private readonly Func<Window?> _ownerProvider;

    public UiThreadApprovalPrompt(Func<Window?> ownerProvider) =>
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));

    public Task<AiApprovalResult> RequestAsync(AiApprovalRequest request, CancellationToken cancellationToken = default)
    {
        if (Dispatcher.UIThread.CheckAccess()) return RequestOnUiAsync(request, cancellationToken);
        var tcs = new TaskCompletionSource<AiApprovalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try { tcs.TrySetResult(await RequestOnUiAsync(request, cancellationToken)); }
            catch (OperationCanceledException ex) { tcs.TrySetCanceled(ex.CancellationToken); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private async Task<AiApprovalResult> RequestOnUiAsync(AiApprovalRequest request, CancellationToken cancellationToken)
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
        if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
        return result ?? AiApprovalResult.Reject(Localization.TCurrent("i18n.service.ai_approval.window_closed"));
    }
}
