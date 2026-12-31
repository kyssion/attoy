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
        Title = Localization.TCurrent("ai.audit.window_title");
        Width = 860;
        Height = 580;
        MinWidth = 620;
        MinHeight = 420;
        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel { Spacing = 6 };
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = Localization.TCurrent("ai.audit.title"), FontSize = 18, FontWeight = FontWeight.SemiBold });
        top.Children.Add(new TextBlock
        {
            Text = Localization.TCurrent("ai.audit.description"),
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var refresh = new Button { Content = Localization.TCurrent("ai.audit.refresh") };
        refresh.Click += (_, _) => Refresh();
        var clear = new Button { Content = Localization.TCurrent("ai.audit.clear") };
        clear.Click += (_, _) =>
        {
            _log.Clear();
            Refresh();
            _status.Text = Localization.TCurrent("ai.audit.cleared");
        };
        var export = new Button { Content = Localization.TCurrent("ai.audit.export") };
        export.Click += async (_, _) => await ExportAsync();
        var close = new Button { Content = Localization.TCurrent("command_history.close") };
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
            ? Localization.TCurrent("ai.audit.empty")
            : Localization.FormatCurrent("ai.audit.recent_format", entries.Count);
    }

    private async Task ExportAsync()
    {
        var path = await Attoy.App.Services.AppFileDialogService.PickSaveFileAsync(this,
            Localization.TCurrent("ai.audit.window_title"), $"attoy-ai-audit-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl", "jsonl");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            _log.ExportToFile(path);
            _status.Text = Localization.FormatCurrent("ai.audit.exported_format", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status.Text = Localization.FormatCurrent("ai.audit.export_failed_format", ex.Message);
        }
    }

    private static string Format(AiAuditEntry entry)
    {
        var decision = entry.Approved
            ? (entry.Executed ? Localization.TCurrent("i18n.view.ai_audit_decision_approved_executed") : Localization.TCurrent("i18n.view.ai_audit_decision_approved_not_executed"))
            : Localization.TCurrent("i18n.view.ai_audit_decision_not_approved_not_executed");
        return Localization.FormatCurrent("i18n.view.ai_audit_entry_format",
            entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            entry.Tool,
            entry.Risk,
            decision,
            entry.HostLabel,
            entry.ArgumentsDigest[..12],
            entry.ArgumentsPreview,
            entry.ResultPreview);
    }
}
