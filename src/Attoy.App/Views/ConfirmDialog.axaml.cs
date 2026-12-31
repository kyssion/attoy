using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.App.Services;

namespace Attoy.App.Views;

/// <summary>Generic confirmation dialog used for remote clipboard writes, close confirmations and similar prompts.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog() : this(Localization.TCurrent("common.confirm_operation"), string.Empty, Localization.TCurrent("common.confirm"), Localization.TCurrent("common.cancel")) { }

    public ConfirmDialog(string title, string message, string? confirmText = null, string? cancelText = null)
    {
        confirmText ??= Localization.TCurrent("common.confirm");
        cancelText ??= Localization.TCurrent("common.cancel");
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
