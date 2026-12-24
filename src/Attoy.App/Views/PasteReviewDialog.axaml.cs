using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Attoy.App.Views;

/// <summary>Reviewed paste dialog for multi-line or control-bearing clipboard text.</summary>
public partial class PasteReviewDialog : Window
{
    public PasteReviewDialog() : this(string.Empty) { }

    public PasteReviewDialog(string text)
    {
        InitializeComponent();
        InputBox.Text = text;
        Opened += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(InputBox.Text ?? string.Empty);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
