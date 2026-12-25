using Attoy.App.Views;
using Avalonia.Controls;

namespace Attoy.App.Services;

/// <summary>Abstraction for common dialogs so feature modules do not construct windows directly.</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消");
    Task<string?> PromptTextAsync(string title, string initialValue = "");
}

public sealed class AvaloniaDialogService(Func<Window?> ownerProvider) : IDialogService
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消")
    {
        var owner = ownerProvider();
        if (owner is null) return false;
        var dialog = new ConfirmDialog(title, message, confirmText, cancelText);
        return await dialog.ShowDialog<bool>(owner);
    }

    public async Task<string?> PromptTextAsync(string title, string initialValue = "")
    {
        var owner = ownerProvider();
        if (owner is null) return initialValue;
        var dialog = new TextInputDialog(title, initialValue);
        return await dialog.ShowDialog<string?>(owner);
    }
}
