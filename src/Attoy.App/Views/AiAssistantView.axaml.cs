using Attoy.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

public partial class AiAssistantView : UserControl
{
    public AiAssistantView()
    {
        InitializeComponent();
    }

    private void OnContinueFromMessageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        if (sender is not Control { DataContext: AiChatMessageView message }) return;
        vm.ContinueFromMessage(message);
    }

    private async void OnCopyMessageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        if (sender is not Control { DataContext: AiChatMessageView message }) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try
        {
            await clipboard.SetTextAsync(message.CopyText);
            vm.StatusMessage = "已复制整条消息。";
        }
        catch (Exception ex)
        {
            vm.StatusMessage = "复制失败：" + ex.Message;
        }
    }

    private async void OnUploadAttachmentClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        if (sender is not Control { DataContext: AiAttachmentItem item }) return;
        await vm.UploadAttachmentToHostAsync(item);
    }

    private async void OnAttachClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AiAssistantViewModel vm) return;
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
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
