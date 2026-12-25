using System.Collections.ObjectModel;
using System.Text;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Records;
using Attoy.Core.Settings;
using Attoy.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record AiChatMessageView(string Role, string Content, bool IsUser)
{
    public string Header => Role switch
    {
        "user" => "你",
        "assistant" => "AI 助手",
        "tool" => "工具",
        "error" => "错误",
        _ => Role,
    };
}

public sealed record AiAssistantModeOption(string Value, string Label);

public sealed partial class AiAssistantViewModel : ObservableObject
{
    private readonly AiProviderCatalog _providers;
    private readonly VaultStore? _vault;
    private readonly IAiProviderClient _client;
    private readonly Func<string?>? _terminalContext;
    private readonly AiAgentRunner? _agentRunner;
    private readonly SettingsService? _settings;
    private readonly TimeSpan _requestTimeout;
    private readonly List<AiChatMessage> _history = [];
    private readonly List<AiChatMessage> _agentHistory = [];
    private CancellationTokenSource? _requestCts;
    private bool _agentModeApproved;
    private bool _suppressModeChange;

    public AiAssistantViewModel(
        AiProviderCatalog providers,
        VaultStore? vault,
        IAiProviderClient client,
        Func<string?>? terminalContext = null,
        AiAgentRunner? agentRunner = null,
        SettingsService? settings = null,
        TimeSpan? requestTimeout = null)
    {
        _providers = providers;
        _vault = vault;
        _client = client;
        _terminalContext = terminalContext;
        _agentRunner = agentRunner;
        _settings = settings;
        _requestTimeout = requestTimeout is { } timeout && timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMinutes(30);
        if (_settings is not null)
        {
            try { _agentModeApproved = _settings.GetBool("ai_agent_mode_approved"); }
            catch (Exception) { _agentModeApproved = false; }
        }
        SelectedMode = _agentModeApproved ? ModeOptions[1] : ModeOptions[0];
        ReloadProviders();
    }

    public ObservableCollection<AiProviderItem> Providers { get; } = [];
    public ObservableCollection<AiChatMessageView> Messages { get; } = [];
    public IReadOnlyList<AiAssistantModeOption> ModeOptions { get; } =
    [
        new("ask", "Ask 模式"),
        new("agent", "Agent 模式"),
    ];
    [ObservableProperty] private AiProviderItem? _selectedProvider;
    [ObservableProperty] private AiAssistantModeOption? _selectedMode;
    [ObservableProperty] private bool _isAgentSwitchConfirming;
    [ObservableProperty] private string _inputText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasMessages => Messages.Count > 0;
    public bool IsAgentMode => SelectedMode?.Value == "agent" && _agentModeApproved;
    public string ContextStatus => IsAgentMode ? "上下文：当前终端屏幕 + 工具调用（需审批）" : "上下文：当前终端屏幕（Ask 模式）";
    public string ModeHint => IsAgentMode
        ? "Agent 模式：AI 可请求调用主机/设置/在途 SSH 会话工具；非低风险调用需审批，Critical 需输入确认文字。"
        : "Ask 模式：只读取当前终端屏幕上下文，不执行工具或修改文件。";
    public string InputPlaceholder => IsAgentMode
        ? "输入任务（Agent 模式，工具调用会先请求审批）"
        : "输入问题（Ask 模式会携带当前终端屏幕上下文）";

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanCancel));
        SendCommand.NotifyCanExecuteChanged();
    }
    public bool CanSend => !IsBusy;
    public bool CanCancel => IsBusy;

    partial void OnSelectedModeChanged(AiAssistantModeOption? value)
    {
        if (_suppressModeChange) return;
        if (value?.Value == "agent" && !_agentModeApproved)
            IsAgentSwitchConfirming = true;
        else if (value?.Value != "agent")
            IsAgentSwitchConfirming = false;
        NotifyModeChanged();
    }

    private void NotifyModeChanged()
    {
        OnPropertyChanged(nameof(IsAgentMode));
        OnPropertyChanged(nameof(ContextStatus));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(InputPlaceholder));
    }

    [RelayCommand]
    private void ConfirmAgentMode()
    {
        _agentModeApproved = true;
        IsAgentSwitchConfirming = false;
        try { _settings?.Set("ai_agent_mode_approved", true); }
        catch (Exception ex) when (ex is SettingException or ConfigConflictException) { }
        NotifyModeChanged();
    }

    [RelayCommand]
    private void CancelAgentMode()
    {
        IsAgentSwitchConfirming = false;
        _suppressModeChange = true;
        SelectedMode = ModeOptions[0];
        _suppressModeChange = false;
        NotifyModeChanged();
    }

    public void ReloadProviders()
    {
        var previous = SelectedProvider?.Id;
        Providers.Clear();
        foreach (var provider in _providers.List().Where(p => p.Enabled)) Providers.Add(new AiProviderItem(provider));
        SelectedProvider = Providers.FirstOrDefault(p => p.Id == previous) ?? Providers.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var input = InputText.Trim();
        if (input.Length == 0) return;
        if (SelectedProvider is null)
        {
            StatusMessage = "请先在 设置 → AI 助手 中添加服务商。";
            return;
        }
        if (SelectedMode?.Value == "agent")
        {
            if (!IsAgentMode)
            {
                StatusMessage = "请先确认切换到 Agent 模式。";
                return;
            }
            await SendAgentAsync(input);
            return;
        }
        await SendAskAsync(input);
    }

    private async Task SendAskAsync(string input)
    {
        IsBusy = true;
        StatusMessage = "正在请求 AI…";
        InputText = string.Empty;
        Messages.Add(new AiChatMessageView("user", input, true));
        OnPropertyChanged(nameof(HasMessages));
        _history.Add(new AiChatMessage("user", input));
        using var timeoutCts = new CancellationTokenSource(_requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        _requestCts = linked;
        try
        {
            var provider = SelectedProvider!.Provider;
            var apiKey = _vault is { IsUnlocked: true } ? _vault.GetSecret(provider.ApiKeyVaultName) : null;
            var requestMessages = BuildRequestMessages(input);
            var response = await _client.CompleteAsync(provider, apiKey, requestMessages, null, linked.Token);
            Messages.Add(new AiChatMessageView("assistant", response.Content, false));
            _history.Add(new AiChatMessage("assistant", response.Content));
            StatusMessage = response.PromptTokens is not null || response.CompletionTokens is not null
                ? $"完成 · tokens {response.PromptTokens ?? 0} / {response.CompletionTokens ?? 0}"
                : "完成";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = timeoutCts.IsCancellationRequested ? "请求超时。" : "请求已取消。";
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or IOException)
        {
            var message = ex is TaskCanceledException ? "请求超时" : ex.Message;
            Messages.Add(new AiChatMessageView("error", message, false));
            StatusMessage = "请求失败：" + message;
        }
        finally
        {
            if (ReferenceEquals(_requestCts, linked)) _requestCts = null;
            IsBusy = false;
            OnPropertyChanged(nameof(HasMessages));
        }
    }

    private async Task SendAgentAsync(string input)
    {
        if (_agentRunner is null)
        {
            StatusMessage = "Agent 工具环境不可用。";
            return;
        }
        IsBusy = true;
        StatusMessage = "Agent 正在处理…";
        InputText = string.Empty;
        Messages.Add(new AiChatMessageView("user", input, true));
        _agentHistory.Add(new AiChatMessage("user", input));
        OnPropertyChanged(nameof(HasMessages));
        using var timeoutCts = new CancellationTokenSource(_requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        _requestCts = linked;
        try
        {
            var provider = SelectedProvider!.Provider;
            var apiKey = _vault is { IsUnlocked: true } ? _vault.GetSecret(provider.ApiKeyVaultName) : null;
            var requestMessages = BuildAgentRequestMessages();
            var outcome = await _agentRunner.RunAsync(provider, apiKey, requestMessages, ev =>
            {
                if (ev.Kind is AiAgentEventKind.ToolDenied or AiAgentEventKind.ToolFailed or AiAgentEventKind.ToolCompleted)
                {
                    Messages.Add(new AiChatMessageView("tool", ev.Text, false));
                    OnPropertyChanged(nameof(HasMessages));
                }
                StatusMessage = ev.Kind switch
                {
                    AiAgentEventKind.ToolRequested => "等待审批：" + ev.ToolName,
                    AiAgentEventKind.ToolApproved => "已批准工具：" + ev.ToolName,
                    _ => ev.Text,
                };
            }, linked.Token);
            foreach (var message in outcome.AddedMessages) _agentHistory.Add(message);
            if (!string.IsNullOrWhiteSpace(outcome.FinalText))
                Messages.Add(new AiChatMessageView("assistant", outcome.FinalText, false));
            StatusMessage = $"Agent 完成 · 工具调用 {outcome.ToolCalls.Count} 次" + (outcome.Stopped ? " · 已达到步数上限" : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = timeoutCts.IsCancellationRequested ? "请求超时。" : "请求已取消。";
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or IOException)
        {
            var message = ex is TaskCanceledException ? "请求超时" : ex.Message;
            Messages.Add(new AiChatMessageView("error", message, false));
            StatusMessage = "请求失败：" + message;
        }
        finally
        {
            if (ReferenceEquals(_requestCts, linked)) _requestCts = null;
            IsBusy = false;
            OnPropertyChanged(nameof(HasMessages));
        }
    }

    public IReadOnlyList<AiChatMessage> BuildRequestMessages(string currentInput)
    {
        var list = new List<AiChatMessage>();
        var system = new StringBuilder();
        system.Append("You are Attoy's AI assistant. Answer concisely and helpfully. ");
        system.Append("You are in Ask mode: you can see the current terminal screen but cannot execute commands or modify files.");
        var context = AiContextSanitizer.BuildTerminalContext(_terminalContext?.Invoke(), AiContextSanitizer.DefaultContextChars);
        if (!string.IsNullOrWhiteSpace(context))
            system.Append("\n\nCurrent terminal screen:\n```\n").Append(context).Append("\n```");
        list.Add(new AiChatMessage("system", system.ToString()));
        foreach (var message in _history.TakeLast(20))
            list.Add(SanitizeMessage(message));
        if (_history.Count == 0 || _history[^1].Content != currentInput)
            list.Add(new AiChatMessage("user", AiContextSanitizer.Sanitize(currentInput)));
        return list;
    }

    public IReadOnlyList<AiChatMessage> BuildAgentRequestMessages()
    {
        var list = new List<AiChatMessage>();
        var system = new StringBuilder();
        system.Append("You are Attoy's AI assistant in Agent mode. You may call tools to query saved hosts/settings/forwards and execute commands over the active SSH session. ");
        system.Append("All non-low-risk tool calls require explicit user approval; never fabricate tool results. ");
        system.Append("When the task is complete, answer concisely without calling more tools.");
        var context = AiContextSanitizer.BuildTerminalContext(_terminalContext?.Invoke(), AiContextSanitizer.DefaultContextChars);
        if (!string.IsNullOrWhiteSpace(context))
            system.Append("\n\nCurrent terminal screen:\n```\n").Append(context).Append("\n```");
        list.Add(new AiChatMessage("system", system.ToString()));
        foreach (var message in _agentHistory.TakeLast(40))
            list.Add(SanitizeMessage(message));
        return list;
    }

    private static AiChatMessage SanitizeMessage(AiChatMessage message)
    {
        var calls = message.ToolCalls?.Select(call =>
            call with { ArgumentsJson = AiContextSanitizer.Sanitize(call.ArgumentsJson) }).ToList();
        return message with
        {
            Content = AiContextSanitizer.Sanitize(message.Content),
            ToolCalls = calls,
        };
    }

    [RelayCommand]
    private void Clear()
    {
        Messages.Clear();
        _history.Clear();
        _agentHistory.Clear();
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasMessages));
    }

    [RelayCommand]
    private void Cancel()
    {
        var cts = _requestCts;
        if (cts is null)
        {
            StatusMessage = "当前没有进行中的请求。";
            return;
        }
        try
        {
            cts.Cancel();
            StatusMessage = "正在取消请求…";
        }
        catch (ObjectDisposedException)
        {
            StatusMessage = "请求已结束。";
        }
    }
}
