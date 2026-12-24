using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

/// <summary>Generic confirmation dialog used for remote clipboard writes, close confirmations and similar prompts.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog() : this("确认操作", string.Empty, "确定", "取消") { }

    public ConfirmDialog(string title, string message, string confirmText = "确定", string cancelText = "取消")
    {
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
