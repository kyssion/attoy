using Attoy.App.Services;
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
            vm.StatusMessage = Localization.TCurrent("i18n.view.ai_assistant_message_copied");
        }
        catch (Exception ex)
        {
            vm.StatusMessage = Localization.FormatCurrent("i18n.view.ai_assistant_copy_failed_format", ex.Message);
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
            var files = await AppFileDialogService.PickOpenFilesAsync(TopLevel.GetTopLevel(this), Localization.TCurrent("i18n.view.ai_assistant_select_attachments"));
            foreach (var path in files) vm.AddAttachment(path);
        }
        catch (Exception ex)
        {
            vm.StatusMessage = Localization.FormatCurrent("i18n.view.ai_assistant_select_attachments_failed_format", ex.Message);
        }
    }
}
