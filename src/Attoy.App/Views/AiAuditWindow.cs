using Attoy.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Attoy.App.Views;

/// <summary>Read-only local AI tool audit viewer with refresh and clear.</summary>
public sealed class AiAuditWindow : Window
{
    private readonly AiAuditLog _log;
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };

    public AiAuditWindow(AiAuditLog log)
    {
        _log = log;
        Title = Localization.TCurrent("ai.audit.window_title", "AI 工具审计");
        Width = 860;
        Height = 580;
        MinWidth = 620;
        MinHeight = 420;
        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel { Spacing = 6 };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = Localization.TCurrent("ai.audit.title", "AI 工具审计（本地）"), FontSize = 18, FontWeight = FontWeight.SemiBold });
        top.Children.Add(new TextBlock
        {
            Text = Localization.TCurrent("ai.audit.description", "记录 AI 工具调用（工具、风险、是否批准/执行、主机、参数摘要与脱敏预览、结果预览）；仅保存在本机，不参与同步/备份。"),
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var refresh = new Button { Content = Localization.TCurrent("ai.audit.refresh", "刷新") };
        refresh.Click += (_, _) => Refresh();
        var clear = new Button { Content = Localization.TCurrent("ai.audit.clear", "清空审计") };
        clear.Click += (_, _) =>
        {
            _log.Clear();
            Refresh();
            _status.Text = Localization.TCurrent("ai.audit.cleared", "已清空本地 AI 审计。");
        };
        var export = new Button { Content = Localization.TCurrent("ai.audit.export", "导出…") };
        export.Click += async (_, _) => await ExportAsync();
        var close = new Button { Content = Localization.TCurrent("command_history.close", "关闭") };
        close.Click += (_, _) => Close();
        buttons.Children.Add(refresh);
        buttons.Children.Add(export);
        buttons.Children.Add(clear);
        buttons.Children.Add(close);
        top.Children.Add(buttons);
        root.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(_status);
        root.Children.Add(bottom);

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        root.Children.Add(_list);
        Content = root;
        Refresh();
    }

    private void Refresh()
    {
        var entries = _log.ReadTail(200);
        _list.ItemsSource = entries.Select(Format).ToList();
        _status.Text = entries.Count == 0
            ? Localization.TCurrent("ai.audit.empty", "还没有 AI 工具调用审计记录。")
            : Localization.FormatCurrent("ai.audit.recent_format", "显示最近 {0} 条本地审计记录（最多 2000 条，保留 30 天）。", entries.Count);
    }

    private async Task ExportAsync()
    {
        var path = await Attoy.App.Services.AppFileDialogService.PickSaveFileAsync(this,
            Localization.TCurrent("ai.audit.window_title", "AI 工具审计"), $"attoy-ai-audit-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl", "jsonl");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            _log.ExportToFile(path);
            _status.Text = Localization.FormatCurrent("ai.audit.exported_format", "已导出脱敏审计：{0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status.Text = Localization.FormatCurrent("ai.audit.export_failed_format", "导出失败：{0}", ex.Message);
        }
    }

    private static string Format(AiAuditEntry entry)
    {
        var decision = entry.Approved ? (entry.Executed ? "已批准/已执行" : "已批准/未执行") : "未批准/未执行";
        return $"[{entry.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss}] {entry.Tool} · {entry.Risk} · {decision} · 主机 {entry.HostLabel}\n" +
               $"参数摘要 {entry.ArgumentsDigest[..12]}… · 参数预览 {entry.ArgumentsPreview}\n" +
               $"结果预览 {entry.ResultPreview}";
    }
}
