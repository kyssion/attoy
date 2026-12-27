using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class AiAssistantWindow : Window
{
    public AiAssistantWindow()
    {
        InitializeComponent();
    }

    private void OnContinueFromMessageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        if (sender is not Control { DataContext: AiChatMessageView message }) return;
        vm.ContinueFromMessage(message);
    }

    private async void OnAttachClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 AI 附件（文本或图片）",
                AllowMultiple = true,
            });
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(path)) vm.AddAttachment(path);
            }
        }
        catch (Exception ex)
        {
            vm.StatusMessage = "选择附件失败：" + ex.Message;
        }
    }
}
