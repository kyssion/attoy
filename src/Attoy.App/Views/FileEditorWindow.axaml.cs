using Attoy.App.ViewModels;
using Avalonia.Controls;

namespace Attoy.App.Views;

public partial class FileEditorWindow : Window
{
    public FileEditorWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is FileEditorViewModel vm)
            {
                vm.CloseRequested += Close;
            }
        };
        Closing += async (_, e) =>
        {
            if (DataContext is not FileEditorViewModel { IsDirty: true } vm) return;
            e.Cancel = true;
            var confirm = new ConfirmDialog("未保存修改", $"「{vm.FileName}」有未保存的修改，确认放弃并关闭？", "放弃并关闭", "继续编辑");
            if (await confirm.ShowDialog<bool>(this)) Close();
        };
    }
}
