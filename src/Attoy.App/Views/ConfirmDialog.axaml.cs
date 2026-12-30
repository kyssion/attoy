using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Generic confirmation dialog used for remote clipboard writes, close confirmations and similar prompts.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog() : this(Localization.TCurrent("common.confirm_operation", "确认操作"), string.Empty, Localization.TCurrent("common.confirm", "确定"), Localization.TCurrent("common.cancel", "取消")) { }

    public ConfirmDialog(string title, string message, string? confirmText = null, string? cancelText = null)
    {
        confirmText ??= Localization.TCurrent("common.confirm", "确定");
        cancelText ??= Localization.TCurrent("common.cancel", "取消");
        InitializeComponent();
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
        Opened += (_, _) => CancelButton.Focus();
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
