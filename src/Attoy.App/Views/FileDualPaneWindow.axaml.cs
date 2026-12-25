using Attoy.App.ViewModels;
using Avalonia.Controls;

namespace Attoy.App.Views;

public partial class FileDualPaneWindow : Window
{
    public FileDualPaneWindow()
    {
        InitializeComponent();
        Closing += async (_, e) =>
        {
            if (e.Cancel || DataContext is not FileDualPaneViewModel { TransferQueue.ActiveCount: > 0 } vm) return;
            e.Cancel = true;
            var confirm = new ConfirmDialog("关闭双栏文件窗口", $"当前有 {vm.TransferQueue.ActiveCount} 个进行中的传输，确认关闭并取消这些传输？", "关闭并取消", "继续传输");
            if (await confirm.ShowDialog<bool>(this))
            {
                vm.TransferQueue.CancelAll();
                Close();
            }
        };
    }
}
