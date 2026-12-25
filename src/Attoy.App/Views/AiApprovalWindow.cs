using System.Text.Json;
using Attoy.Ai;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Attoy.App.Views;

/// <summary>Modal approval dialog for one AI tool invocation. Confirmation is local to this dialog.</summary>
public sealed class AiApprovalWindow : Window
{
    private readonly AiApprovalRequest _request;
    private readonly TextBox _arguments;
    private readonly TextBox? _confirmation;
    private readonly Button _allowButton;
    private readonly TextBlock _error;

    public AiApprovalWindow(AiApprovalRequest request)
    {
        _request = request;
        Title = "AI 工具审批";
        Width = 660;
        Height = 560;
        MinWidth = 540;
        MinHeight = 440;

        var root = new DockPanel { Margin = new Thickness(16) };
        var top = new StackPanel { Spacing = 6 };
        DockPanel.SetDock(top, Dock.Top);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new TextBlock { Text = "AI 工具调用审批", FontSize = 18, FontWeight = FontWeight.SemiBold });
        header.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2),
            Background = new SolidColorBrush(Color.Parse(RiskColor(request.Risk))),
            Child = new TextBlock { Text = request.Risk.ToString(), Foreground = Brushes.White, FontSize = 12 },
        });
        top.Children.Add(header);
        top.Children.Add(new TextBlock { Text = $"工具：{request.ToolName}", FontSize = 13, FontWeight = FontWeight.SemiBold });
        top.Children.Add(new TextBlock { Text = request.Description, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        top.Children.Add(new TextBlock { Text = $"主机：{request.HostLabel}", FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        top.Children.Add(new TextBlock { Text = "影响：" + request.Impact, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(top);

        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        _error = new TextBlock { Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        bottom.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var reject = new Button { Content = "拒绝" };
        reject.Click += (_, _) => Close(AiApprovalResult.Reject("用户拒绝执行工具。"));
        buttons.Children.Add(reject);
        if (request.Risk != AiRiskLevel.Critical)
        {
            var always = new Button { Content = "本次会话始终允许" };
            always.Click += (_, _) => Accept(AiApprovalDecision.AllowForSession);
            buttons.Children.Add(always);
        }
        _allowButton = new Button
        {
            Content = request.Risk == AiRiskLevel.Critical ? "确认并允许执行" : "仅本次允许",
            IsEnabled = request.Risk != AiRiskLevel.Critical,
        };
        _allowButton.Click += (_, _) => Accept(AiApprovalDecision.AllowOnce);
        buttons.Children.Add(_allowButton);
        bottom.Children.Add(buttons);
        root.Children.Add(bottom);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "参数（JSON，可编辑）", FontSize = 12, Opacity = 0.7 });
        _arguments = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(request.ArgumentsJson) ? "{}" : request.ArgumentsJson,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            MaxHeight = 220,
            FontFamily = new FontFamily("monospace"),
            FontSize = 12,
        };
        panel.Children.Add(_arguments);
        if (request.Risk == AiRiskLevel.Critical)
        {
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Background = new SolidColorBrush(Color.Parse("#22DC2626")),
                BorderBrush = new SolidColorBrush(Color.Parse("#DC2626")),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "高风险操作每次都需要确认。请完整输入下面的确认文字（区分文字内容）：",
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        new TextBox
                        {
                            Text = AiApprovalGate.CriticalConfirmationText,
                            IsReadOnly = true,
                            FontSize = 13,
                            FontWeight = FontWeight.SemiBold,
                        },
                    },
                },
            });
            _confirmation = new TextBox { PlaceholderText = "输入确认文字" };
            _confirmation.TextChanged += (_, _) =>
                _allowButton.IsEnabled = string.Equals(
                    _confirmation.Text?.Trim(),
                    AiApprovalGate.CriticalConfirmationText,
                    StringComparison.Ordinal);
            panel.Children.Add(_confirmation);
        }
        scroll.Content = panel;
        root.Children.Add(scroll);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(AiApprovalResult.Reject("用户取消审批。"));
        };
    }

    private void Accept(AiApprovalDecision decision)
    {
        var text = _arguments.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) text = "{}";
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                _error.Text = "参数必须是 JSON 对象。";
                return;
            }
        }
        catch (JsonException ex)
        {
            _error.Text = "参数不是合法 JSON：" + ex.Message;
            return;
        }
        if (_request.Risk == AiRiskLevel.Critical)
        {
            if (!string.Equals(_confirmation?.Text?.Trim(), AiApprovalGate.CriticalConfirmationText, StringComparison.Ordinal))
            {
                _error.Text = "确认文字不匹配，无法执行高风险操作。";
                return;
            }
        }
        var changed = !string.Equals(text.Trim(), (_request.ArgumentsJson ?? "{}").Trim(), StringComparison.Ordinal);
        var finalDecision = decision == AiApprovalDecision.AllowForSession
            ? AiApprovalDecision.AllowForSession
            : changed ? AiApprovalDecision.EditAndAllow : AiApprovalDecision.AllowOnce;
        Close(new AiApprovalResult(
            finalDecision,
            text.Trim(),
            _request.Risk == AiRiskLevel.Critical ? _confirmation?.Text : null));
    }

    private static string RiskColor(AiRiskLevel risk) => risk switch
    {
        AiRiskLevel.Low => "#16A34A",
        AiRiskLevel.Medium => "#D97706",
        AiRiskLevel.High => "#EA580C",
        _ => "#DC2626",
    };
}
