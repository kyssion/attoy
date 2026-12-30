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

public sealed record AiChatMessageView(
    string Role, string Content, bool IsUser, string? AttachmentsLabel = null, string? Reasoning = null)
{
    public string Header => Role switch
    {
        "user" => "你",
        "assistant" => "AI 助手",
        "tool" => "工具",
        "error" => "错误",
        _ => Role,
    };
    public bool HasAttachments => !string.IsNullOrWhiteSpace(AttachmentsLabel);
    public bool HasReasoning => !string.IsNullOrWhiteSpace(Reasoning);
    public string CopyText => Content;
    public bool CanContinue => Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(Content);
}

public sealed record AiAttachmentItem(AiAttachment Attachment)
{
    public string Name => Attachment.Name;
    public string KindLabel => Attachment.MediaType.Contains("openxmlformats", StringComparison.OrdinalIgnoreCase)
        ? "Office 文档"
        : Attachment.IsImage ? "图片" : "文本";
    public string Summary => $"{KindLabel} · {Attachment.Name} · {FormatSize(Attachment.SizeBytes)}";
    private static string FormatSize(long size) => size < 1024 ? $"{size} B" : size < 1024 * 1024 ? $"{size / 1024.0:0.#} KiB" : $"{size / (1024.0 * 1024.0):0.##} MiB";
}

public sealed record AiAssistantModeOption(string Value, string Label);
public sealed record AiConversationItem(AiConversation Conversation)
{
    public string Id => Conversation.Id;
    public string Title => Conversation.Title;
    public string Summary => $"{Conversation.Title} · {Conversation.UpdatedAt.ToLocalTime():MM-dd HH:mm} · {Conversation.Mode}";
}

public sealed partial class AiAssistantViewModel : ObservableObject
{
    private readonly AiProviderCatalog _providers;
    private readonly VaultStore? _vault;
    private readonly IAiProviderClient _client;
    private readonly Func<string?>? _terminalContext;
    private readonly AiAgentRunner? _agentRunner;
    private readonly AiCliAgentRunner? _cliAgentRunner;
    private readonly SettingsService? _settings;
    private readonly AiConversationStore? _conversationStore;
    private readonly Func<IReadOnlyList<AiMentionTarget>>? _mentionTargets;
    private readonly Func<string, string?>? _mentionContext;
    private readonly AiNoteContextProviderNoteStore? _noteStore;
    private readonly AiHookDispatcher _hooks;
    private readonly List<string> _inbox = [];
    private readonly TimeSpan _requestTimeout;
    private readonly List<AiChatMessage> _history = [];
    private readonly List<AiChatMessage> _agentHistory = [];
    private IReadOnlyList<AiMentionTarget> _currentMentionTargets = [];
    private CancellationTokenSource? _requestCts;
    private bool _agentModeApproved;
    private bool _suppressModeChange;
    private bool _loadingConversation;
    private string _currentConversationId = string.Empty;

    public AiAssistantViewModel(
        AiProviderCatalog providers,
        VaultStore? vault,
        IAiProviderClient client,
        Func<string?>? terminalContext = null,
        AiAgentRunner? agentRunner = null,
        SettingsService? settings = null,
        TimeSpan? requestTimeout = null,
        AiConversationStore? conversations = null,
        AiCliAgentRunner? cliAgentRunner = null,
        Func<IReadOnlyList<AiMentionTarget>>? mentionTargets = null,
        Func<string, string?>? mentionContext = null, Attoy.Core.Records.IRecordStore? recordStore = null,
        AiHookDispatcher? hooks = null)
    {
        _providers = providers;
        _vault = vault;
        _client = client;
        _terminalContext = terminalContext;
        _agentRunner = agentRunner;
        _cliAgentRunner = cliAgentRunner;
        _settings = settings;
        _conversationStore = conversations;
        _mentionTargets = mentionTargets;
        _mentionContext = mentionContext;
        _noteStore = recordStore is null ? null : new AiNoteContextProviderNoteStore(recordStore);
        _hooks = hooks ?? new AiHookDispatcher(settings);
        _requestTimeout = requestTimeout is { } timeout && timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMinutes(30);
        if (_settings is not null)
        {
            try { _agentModeApproved = _settings.GetBool("ai_agent_mode_approved"); }
            catch (Exception) { _agentModeApproved = false; }
        }
        SelectedMode = _agentModeApproved ? ModeOptions[1] : ModeOptions[0];
        ReloadProviders();
        ReloadConversations();
        RefreshMentionHint();
    }

    private sealed class AiNoteContextProviderNoteStore(Attoy.Core.Records.IRecordStore store)
    {
        public Attoy.Core.Records.IRecordStore Store { get; } = store;
    }

    public int MaxMentionCount
    {
        get
        {
            try { return Math.Clamp(_settings?.GetInt("ai_max_hosts") ?? 7, 1, 64); }
            catch (Exception) { return 7; }
        }
    }

    public ObservableCollection<string> Inbox { get; } = [];
    public int InboxCount => Inbox.Count;
    public bool HasInbox => Inbox.Count > 0;
    public string RunState { get; private set; } = "空闲";
    public event Action<string>? RunStateChanged;

    private void SetRunState(string state)
    {
        if (RunState == state) return;
        RunState = state;
        OnPropertyChanged(nameof(RunState));
        RunStateChanged?.Invoke(state);
    }

    public bool QueueMessage(string? text)
    {
        var message = (text ?? string.Empty).Trim();
        if (message.Length == 0 || message.Length > 4000) { StatusMessage = "输入队列消息不能为空且不能超过 4000 字符。"; return false; }
        if (Inbox.Count >= 16) { StatusMessage = "输入队列最多 16 条消息。"; return false; }
        Inbox.Add(message);
        OnPropertyChanged(nameof(InboxCount));
        OnPropertyChanged(nameof(HasInbox));
        StatusMessage = "已加入输入队列。";
        return true;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Interject()
    {
        if (QueueMessage(InputText))
        {
            InputText = string.Empty;
            if (!IsBusy && Inbox.Count > 0) _ = FlushInboxAsync();
        }
    }

    private async Task FlushInboxAsync()
    {
        while (!IsBusy && Inbox.Count > 0)
        {
            var next = Inbox[0];
            Inbox.RemoveAt(0);
            OnPropertyChanged(nameof(InboxCount));
            OnPropertyChanged(nameof(HasInbox));
            InputText = next;
            await SendAsync();
        }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RevokeSessionApprovals()
    {
        _agentRunner?.Gate.ResetSessionAllowances();
        _cliAgentRunner?.Gate.ResetSessionAllowances();
        StatusMessage = "已撤销当前会话的工具审批。";
    }

    public ObservableCollection<AiProviderItem> Providers { get; } = [];
    public ObservableCollection<AiChatMessageView> Messages { get; } = [];
    public ObservableCollection<AiConversationItem> Conversations { get; } = [];
    public ObservableCollection<AiAttachmentItem> Attachments { get; } = [];
    public Func<AiAttachmentItem, Task<string?>>? UploadToHostHandler { get; set; }

    public async Task UploadAttachmentToHostAsync(AiAttachmentItem item)
    {
        if (UploadToHostHandler is null)
        {
            StatusMessage = "上传到 SSH 主机需要在主窗口活跃的 SSH 会话中执行。";
            return;
        }
        try
        {
            var result = await UploadToHostHandler(item);
            StatusMessage = string.IsNullOrWhiteSpace(result) ? "已取消上传。" : result;
        }
        catch (Exception ex)
        {
            StatusMessage = "上传到 SSH 主机失败：" + ex.Message;
        }
    }
    public bool HasAttachments => Attachments.Count > 0;
    public string AttachmentsHint => Attachments.Count == 0 ? string.Empty : $"待发送附件 {Attachments.Count} 个（每条消息最多 {AiAttachmentLimits.MaxPerMessage} 个）";
    [ObservableProperty] private string _mentionHint = string.Empty;
    public bool HasMentionHint => !string.IsNullOrWhiteSpace(MentionHint);
    partial void OnMentionHintChanged(string value) => OnPropertyChanged(nameof(HasMentionHint));
    public IReadOnlyList<AiAssistantModeOption> ModeOptions { get; } =
    [
        new("ask", "Ask 模式"),
        new("agent", "Agent 模式"),
    ];
    [ObservableProperty] private AiProviderItem? _selectedProvider;
    [ObservableProperty] private AiAssistantModeOption? _selectedMode;
    [ObservableProperty] private AiConversationItem? _selectedConversation;
    [ObservableProperty] private string _conversationTitle = "新对话";
    [ObservableProperty] private string _conversationSearch = string.Empty;
    public bool HasConversations => Conversations.Count > 0;
    public bool HasConversationHistory => _conversationStore is not null;
    public bool HasConversationSearch => !string.IsNullOrWhiteSpace(ConversationSearch);
    public bool HasNoConversationSearchResults => HasConversationSearch && Conversations.Count == 0;
    public string ConversationEmptyHint => HasConversationSearch ? "没有匹配搜索的会话。" : "还没有保存的会话。";
    [ObservableProperty] private bool _isAgentSwitchConfirming;
    [ObservableProperty] private string _inputText = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasMessages => Messages.Count > 0;
    public bool IsAgentMode => SelectedMode?.Value == "agent" && _agentModeApproved;
    public bool IsSelectedProviderCli => SelectedProvider?.Provider.Kind == AiProviderKind.LocalCli;
    public string ContextStatus => IsAgentMode ? "上下文：当前终端屏幕 + 工具调用（需审批）" : "上下文：当前终端屏幕（Ask 模式）";
    public string ModeHint => IsSelectedProviderCli
        ? IsAgentMode
            ? "本机 CLI Agent 模式：在隔离目录运行，仅通过本次请求的短期回环 MCP 入口调用 Attoy 工具；非低风险调用需审批。"
            : "本机 CLI Ask 模式：使用 CLI 自身登录与模型，在隔离目录运行；不提供工具或修改文件。"
        : IsAgentMode
            ? "Agent 模式：AI 可请求调用主机/设置/在途 SSH 会话工具；非低风险调用需审批，Critical 需输入确认文字。"
            : "Ask 模式：只读取当前终端屏幕上下文，不执行工具或修改文件。";
    public string InputPlaceholder => IsAgentMode
        ? IsSelectedProviderCli
            ? "输入任务（CLI Agent 模式，工具调用会先请求审批）"
            : "输入任务（Agent 模式，工具调用会先请求审批）"
        : "输入问题（Ask 模式会携带当前终端屏幕上下文）";

    partial void OnSelectedProviderChanged(AiProviderItem? value)
    {
        OnPropertyChanged(nameof(IsSelectedProviderCli));
        OnPropertyChanged(nameof(ContextStatus));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(InputPlaceholder));
    }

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

    public void RefreshMentionHint()
    {
        _currentMentionTargets = _mentionTargets?.Invoke() ?? [];
        MentionHint = AiMentionParser.FormatHint(_currentMentionTargets, MaxMentionCount);
    }

    public bool AddAttachment(string path)
    {
        if (Attachments.Count >= AiAttachmentLimits.MaxPerMessage)
        {
            StatusMessage = $"每条消息最多添加 {AiAttachmentLimits.MaxPerMessage} 个附件。";
            return false;
        }
        try
        {
            var attachment = AiAttachmentLoader.Load(path);
            Attachments.Add(new AiAttachmentItem(attachment));
            NotifyAttachmentsChanged();
            StatusMessage = $"已添加附件：{attachment.Name}";
            return true;
        }
        catch (Exception ex) when (ex is AiAttachmentException or IOException or UnauthorizedAccessException)
        {
            StatusMessage = "添加附件失败：" + ex.Message;
            return false;
        }
    }

    public bool RemoveAttachment(AiAttachmentItem item)
    {
        var removed = Attachments.Remove(item);
        if (removed)
        {
            NotifyAttachmentsChanged();
            StatusMessage = "已移除附件：" + item.Name;
        }
        return removed;
    }

    [RelayCommand]
    private void ClearAttachments()
    {
        if (Attachments.Count == 0) return;
        Attachments.Clear();
        NotifyAttachmentsChanged();
        StatusMessage = "已清除待发送附件。";
    }

    private void NotifyAttachmentsChanged()
    {
        OnPropertyChanged(nameof(HasAttachments));
        OnPropertyChanged(nameof(AttachmentsHint));
    }

    private List<AiAttachment> TakeAttachments()
    {
        var list = Attachments.Select(item => item.Attachment).ToList();
        if (list.Count > 0)
        {
            Attachments.Clear();
            NotifyAttachmentsChanged();
        }
        return list;
    }

    private static string? FormatAttachmentsLabel(IReadOnlyList<AiAttachment> attachments) =>
        attachments.Count == 0 ? null : "附件：" + string.Join("、", attachments.Select(attachment => attachment.Name));

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var input = InputText.Trim();
        if (input.Length == 0 && !HasAttachments) return;
        if (SelectedProvider is null)
        {
            StatusMessage = "请先在 设置 → AI 助手 中添加服务商。";
            return;
        }
        RefreshMentionHint();
        if (SelectedProvider.Provider.Kind == AiProviderKind.LocalCli && Attachments.Any(item => item.Attachment.IsImage))
        {
            StatusMessage = "本机 CLI 当前仅支持文本附件，不支持图片附件。";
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
        var attachments = TakeAttachments();
        var attachmentsLabel = FormatAttachmentsLabel(attachments);
        IsBusy = true;
        SetRunState("运行中");
        _ = _hooks.RunAsync("run_started", detail: input);
        StatusMessage = "正在请求 AI…";
        InputText = string.Empty;
        Messages.Add(new AiChatMessageView("user", input, true, attachmentsLabel));
        OnPropertyChanged(nameof(HasMessages));
        _history.Add(new AiChatMessage("user", input, Attachments: attachments.Count > 0 ? attachments : null));
        using var timeoutCts = new CancellationTokenSource(_requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        _requestCts = linked;
        try
        {
            var provider = SelectedProvider!.Provider;
            var apiKey = ResolveApiKey(provider);
            var requestMessages = BuildRequestMessages(input);
            var response = await _client.CompleteAsync(provider, apiKey, requestMessages, null, linked.Token);
            Messages.Add(new AiChatMessageView("assistant", response.Content, false, Reasoning: response.Reasoning));
            _history.Add(new AiChatMessage("assistant", response.Content));
            StatusMessage = response.PromptTokens is not null || response.CompletionTokens is not null
                ? $"完成 · tokens {response.PromptTokens ?? 0} / {response.CompletionTokens ?? 0}"
                : "完成";
            _ = _hooks.RunAsync("run_completed", success: true, detail: input);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = timeoutCts.IsCancellationRequested ? "请求超时。" : "请求已取消。";
            _ = _hooks.RunAsync(timeoutCts.IsCancellationRequested ? "run_failed" : "run_cancelled", success: false, detail: StatusMessage);
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or IOException)
        {
            var message = ex is TaskCanceledException ? "请求超时" : ex.Message;
            Messages.Add(new AiChatMessageView("error", message, false));
            StatusMessage = "请求失败：" + message;
            _ = _hooks.RunAsync("run_failed", success: false, detail: message);
        }
        finally
        {
            if (ReferenceEquals(_requestCts, linked)) _requestCts = null;
            IsBusy = false;
            SetRunState("空闲");
            OnPropertyChanged(nameof(HasMessages));
            SaveCurrentConversation();
            if (Inbox.Count > 0) _ = FlushInboxAsync();
        }
    }

    private async Task SendAgentAsync(string input)
    {
        var isCliProvider = SelectedProvider?.Provider.Kind == AiProviderKind.LocalCli;
        if (isCliProvider && _cliAgentRunner is null)
        {
            StatusMessage = "本机 CLI Agent 环境不可用。";
            return;
        }
        if (!isCliProvider && _agentRunner is null)
        {
            StatusMessage = "Agent 工具环境不可用。";
            return;
        }
        var attachments = TakeAttachments();
        var attachmentsLabel = FormatAttachmentsLabel(attachments);
        IsBusy = true;
        SetRunState("运行中");
        _ = _hooks.RunAsync("run_started", detail: input);
        StatusMessage = "Agent 正在处理…";
        InputText = string.Empty;
        Messages.Add(new AiChatMessageView("user", input, true, attachmentsLabel));
        _agentHistory.Add(new AiChatMessage("user", input, Attachments: attachments.Count > 0 ? attachments : null));
        OnPropertyChanged(nameof(HasMessages));
        using var timeoutCts = new CancellationTokenSource(_requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
        _requestCts = linked;
        try
        {
            var provider = SelectedProvider!.Provider;
            var apiKey = ResolveApiKey(provider);
            var requestMessages = BuildAgentRequestMessages();
            AiAgentRunOutcome outcome;
            if (isCliProvider)
            {
                outcome = await _cliAgentRunner!.RunAsync(provider, requestMessages, HandleAgentEvent, linked.Token);
            }
            else
            {
                outcome = await _agentRunner!.RunAsync(provider, apiKey, requestMessages, HandleAgentEvent, linked.Token);
            }
            foreach (var message in outcome.AddedMessages) _agentHistory.Add(message);
            if (!string.IsNullOrWhiteSpace(outcome.FinalText))
                Messages.Add(new AiChatMessageView("assistant", outcome.FinalText, false, Reasoning: outcome.Reasoning));
            StatusMessage = $"Agent 完成 · 工具调用 {outcome.ToolCalls.Count} 次" + (outcome.Stopped ? " · 已达到步数上限" : string.Empty);
            _ = _hooks.RunAsync("run_completed", success: true, detail: input);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = timeoutCts.IsCancellationRequested ? "请求超时。" : "请求已取消。";
            _ = _hooks.RunAsync(timeoutCts.IsCancellationRequested ? "run_failed" : "run_cancelled", success: false, detail: StatusMessage);
        }
        catch (Exception ex) when (ex is AiProviderException or HttpRequestException or TaskCanceledException or IOException)
        {
            var message = ex is TaskCanceledException ? "请求超时" : ex.Message;
            Messages.Add(new AiChatMessageView("error", message, false));
            StatusMessage = "请求失败：" + message;
            _ = _hooks.RunAsync("run_failed", success: false, detail: message);
        }
        finally
        {
            if (ReferenceEquals(_requestCts, linked)) _requestCts = null;
            IsBusy = false;
            SetRunState("空闲");
            OnPropertyChanged(nameof(HasMessages));
            SaveCurrentConversation();
            if (Inbox.Count > 0) _ = FlushInboxAsync();
        }
    }

    private void HandleAgentEvent(AiAgentEvent ev)
    {
        var hookEvent = ev.Kind switch
        {
            AiAgentEventKind.ToolRequested => "tool_requested",
            AiAgentEventKind.ToolApproved => "tool_approved",
            AiAgentEventKind.ToolDenied => "tool_denied",
            AiAgentEventKind.ToolCompleted => "tool_completed",
            AiAgentEventKind.ToolFailed => "tool_failed",
            _ => null,
        };
        if (hookEvent is not null)
            _ = _hooks.RunAsync(hookEvent, ev.ToolName,
                ev.Kind is AiAgentEventKind.ToolApproved or AiAgentEventKind.ToolCompleted, ev.Text);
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
    }

    public IReadOnlyList<AiChatMessage> BuildRequestMessages(string currentInput)
    {
        var list = new List<AiChatMessage>();
        var system = new StringBuilder();
        system.Append("You are Attoy's AI assistant. Answer concisely and helpfully. ");
        system.Append("You are in Ask mode: you can see the current terminal screen but cannot execute commands or modify files.");
        AppendCustomInstructions(system);
        AppendTerminalContexts(system, currentInput);
        AppendNoteContexts(system, currentInput);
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
        AppendCustomInstructions(system);
        var lastUserInput = _agentHistory.LastOrDefault(message => message.Role == "user")?.Content ?? string.Empty;
        AppendTerminalContexts(system, lastUserInput);
        AppendNoteContexts(system, lastUserInput);
        list.Add(new AiChatMessage("system", system.ToString()));
        foreach (var message in _agentHistory.TakeLast(40))
            list.Add(SanitizeMessage(message));
        return list;
    }

    private void AppendNoteContexts(StringBuilder system, string? userInput)
    {
        if (_noteStore is null) return;
        var context = AiNoteContextProvider.BuildContext(_noteStore.Store, userInput, 8);
        if (!string.IsNullOrWhiteSpace(context)) system.Append(context);
    }

    private void AppendCustomInstructions(StringBuilder system)
    {
        if (_settings is null) return;
        string instructions;
        try { instructions = (_settings.GetString("ai_custom_instructions") ?? string.Empty).Trim(); }
        catch (Exception) { return; }
        if (instructions.Length == 0) return;
        if (instructions.Length > 256) instructions = instructions[..256];
        var sanitized = AiContextSanitizer.Sanitize(instructions);
        if (string.IsNullOrWhiteSpace(sanitized)) return;
        system.Append("\n\nUser custom instructions (local only; follow unless they conflict with safety or approval rules):\n")
            .Append(sanitized);
    }

    private void AppendTerminalContexts(StringBuilder system, string? userInput)
    {
        var mentions = AiMentionParser.FindMentions(userInput, _currentMentionTargets, MaxMentionCount);
        var currentBudget = mentions.Count == 0 ? AiContextSanitizer.DefaultContextChars : 4000;
        var context = AiContextSanitizer.BuildTerminalContext(_terminalContext?.Invoke(), currentBudget);
        if (!string.IsNullOrWhiteSpace(context))
            system.Append("\n\nCurrent terminal screen:\n```\n").Append(context).Append("\n```");
        if (mentions.Count == 0) return;
        var perMentionBudget = Math.Clamp((AiContextSanitizer.DefaultContextChars - 4000) / mentions.Count, 1000, 4000);
        foreach (var mention in mentions)
        {
            if (mention.Kind == "笔记") continue;
            var text = _mentionContext?.Invoke(mention.Id);
            var sanitized = AiContextSanitizer.BuildTerminalContext(text, perMentionBudget);
            if (string.IsNullOrWhiteSpace(sanitized)) continue;
            var title = AiContextSanitizer.Sanitize(mention.Title).Replace('`', '\'').Replace('\r', ' ').Replace('\n', ' ');
            system.Append("\n\nMentioned terminal («").Append(title).Append("»):\n```\n").Append(sanitized).Append("\n```");
        }
    }

    private string? ResolveApiKey(AiProvider provider)
    {
        if (provider.Kind == AiProviderKind.LocalCli) return null;
        if (_vault is not { IsUnlocked: true } || string.IsNullOrEmpty(provider.ApiKeyVaultName)) return null;
        try { return _vault.GetSecret(provider.ApiKeyVaultName); }
        catch (Exception) { return null; }
    }

    private static AiChatMessage SanitizeMessage(AiChatMessage message)
    {
        var calls = message.ToolCalls?.Select(call =>
            call with { ArgumentsJson = AiContextSanitizer.Sanitize(call.ArgumentsJson) }).ToList();
        var attachments = message.Attachments?.Select(attachment => attachment with
        {
            Text = attachment.Text is null ? null : AiContextSanitizer.Sanitize(attachment.Text),
        }).ToList();
        return message with
        {
            Content = AiContextSanitizer.Sanitize(message.Content),
            ToolCalls = calls,
            Attachments = attachments,
        };
    }

    partial void OnSelectedConversationChanged(AiConversationItem? value)
    {
        if (_loadingConversation || value is null) return;
        LoadConversation(value.Conversation);
    }

    partial void OnConversationSearchChanged(string value)
    {
        if (_loadingConversation) return;
        OnPropertyChanged(nameof(HasConversationSearch));
        OnPropertyChanged(nameof(HasNoConversationSearchResults));
        OnPropertyChanged(nameof(ConversationEmptyHint));
        if (_conversationStore is not null) ReloadConversationsOnly(_currentConversationId);
    }

    private IEnumerable<AiConversation> FilterConversations(IEnumerable<AiConversation> source)
    {
        var query = (ConversationSearch ?? string.Empty).Trim();
        if (query.Length == 0) return source;
        return source.Where(conversation =>
            conversation.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            conversation.Display.Any(message => message.Content.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }

    private void ReloadConversations()
    {
        Conversations.Clear();
        if (_conversationStore is null)
        {
            OnPropertyChanged(nameof(HasConversations));
            return;
        }
        foreach (var conversation in FilterConversations(_conversationStore.Load()))
            Conversations.Add(new AiConversationItem(conversation));
        _loadingConversation = true;
        SelectedConversation = Conversations.FirstOrDefault();
        _loadingConversation = false;
        if (SelectedConversation is { } item)
            LoadConversation(item.Conversation);
        else if (!HasConversationSearch)
            StartBlankConversation("新对话");
        OnPropertyChanged(nameof(HasConversations));
        OnPropertyChanged(nameof(HasNoConversationSearchResults));
        OnPropertyChanged(nameof(ConversationEmptyHint));
    }

    /// <summary>Starts a new conversation branch seeded with the visible messages up to the selected message.</summary>
    public bool ContinueFromMessage(AiChatMessageView? selectedMessage)
    {
        if (selectedMessage is null) return false;
        if (selectedMessage.Role is not ("user" or "assistant"))
        {
            StatusMessage = "只能基于用户或助手消息继续对话。";
            return false;
        }
        var index = Messages.IndexOf(selectedMessage);
        if (index < 0)
        {
            var match = Messages.FirstOrDefault(m => string.Equals(m.Content, selectedMessage.Content, StringComparison.Ordinal));
            if (match is null) return false;
            selectedMessage = match;
            index = Messages.IndexOf(match);
        }
        if (_conversationStore is not null) SaveCurrentConversation();
        var branchId = AiConversationStore.NewId();
        var now = DateTimeOffset.UtcNow;
        var display = Messages.Take(index + 1)
            .Select(m => new AiStoredMessage(m.Role, m.Content, m.IsUser, m.AttachmentsLabel, m.Reasoning))
            .ToList();
        var seededHistory = display
            .Where(m => m.Role is "user" or "assistant")
            .Select(m => new AiChatMessage(m.Role, m.Content))
            .ToList();
        var titleSource = selectedMessage.Content.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (titleSource.Length == 0) titleSource = "消息";
        var title = "继续：" + (titleSource.Length <= 32 ? titleSource : titleSource[..32] + "…");
        var branch = new AiConversation(branchId, title, IsAgentMode ? "agent" : "ask", now, now,
            display, seededHistory, IsAgentMode ? seededHistory : []);
        if (_conversationStore is not null)
        {
            _conversationStore.Save(branch);
            if (HasConversationSearch)
            {
                _loadingConversation = true;
                ConversationSearch = string.Empty;
                _loadingConversation = false;
                OnPropertyChanged(nameof(HasConversationSearch));
                OnPropertyChanged(nameof(HasNoConversationSearchResults));
                OnPropertyChanged(nameof(ConversationEmptyHint));
            }
            ReloadConversationsOnly(branchId);
        }
        LoadConversation(branch);
        StatusMessage = "已基于该消息创建新会话分支。";
        return true;
    }

    private void StartBlankConversation(string title)
    {
        _currentConversationId = AiConversationStore.NewId();
        ConversationTitle = title;
        Messages.Clear();
        _history.Clear();
        _agentHistory.Clear();
        Attachments.Clear();
        NotifyAttachmentsChanged();
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasMessages));
    }

    private void LoadConversation(AiConversation conversation)
    {
        _currentConversationId = conversation.Id;
        ConversationTitle = conversation.Title;
        Messages.Clear();
        Attachments.Clear();
        NotifyAttachmentsChanged();
        foreach (var message in conversation.Display)
            Messages.Add(new AiChatMessageView(message.Role, message.Content, message.IsUser, message.AttachmentsLabel, message.Reasoning));
        _history.Clear();
        _history.AddRange(conversation.AskHistory);
        _agentHistory.Clear();
        _agentHistory.AddRange(conversation.AgentHistory);
        var wantAgent = conversation.Mode == "agent" && _agentModeApproved;
        _suppressModeChange = true;
        SelectedMode = wantAgent ? ModeOptions[1] : ModeOptions[0];
        _suppressModeChange = false;
        NotifyModeChanged();
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasMessages));
    }

    private void SaveCurrentConversation()
    {
        if (_conversationStore is null) return;
        if (string.IsNullOrWhiteSpace(_currentConversationId)) _currentConversationId = AiConversationStore.NewId();
        var existing = _conversationStore.Get(_currentConversationId);
        var now = DateTimeOffset.UtcNow;
        var title = string.IsNullOrWhiteSpace(ConversationTitle) ? "新对话" : ConversationTitle.Trim();
        if (title == "新对话")
        {
            var firstUser = Messages.FirstOrDefault(m => m.IsUser)?.Content;
            if (!string.IsNullOrWhiteSpace(firstUser))
                title = firstUser.Length <= 40 ? firstUser : firstUser[..40] + "…";
        }
        var conversation = new AiConversation(
            _currentConversationId,
            title,
            IsAgentMode ? "agent" : "ask",
            existing?.CreatedAt ?? now,
            now,
            Messages.Select(m => new AiStoredMessage(m.Role, m.Content, m.IsUser, m.AttachmentsLabel, m.Reasoning)).ToList(),
            _history.ToList(),
            _agentHistory.ToList());
        _conversationStore.Save(conversation);
        ReloadConversationsOnly(conversation.Id);
        ConversationTitle = conversation.Title;
    }

    private void ReloadConversationsOnly(string? selectId = null)
    {
        if (_conversationStore is null) return;
        var keep = selectId ?? _currentConversationId;
        Conversations.Clear();
        foreach (var conversation in FilterConversations(_conversationStore.Load()))
            Conversations.Add(new AiConversationItem(conversation));
        _loadingConversation = true;
        SelectedConversation = Conversations.FirstOrDefault(c => c.Id == keep) ?? Conversations.FirstOrDefault();
        _loadingConversation = false;
        OnPropertyChanged(nameof(HasConversations));
        OnPropertyChanged(nameof(HasNoConversationSearchResults));
        OnPropertyChanged(nameof(ConversationEmptyHint));
    }

    [RelayCommand]
    private void NewConversation()
    {
        if (_conversationStore is null)
        {
            StartBlankConversation("新对话");
            return;
        }
        var conversation = new AiConversation(AiConversationStore.NewId(), "新对话", "ask", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [], [], []);
        _conversationStore.Save(conversation);
        ReloadConversationsOnly(conversation.Id);
        LoadConversation(conversation);
        StatusMessage = "已新建对话。";
    }

    [RelayCommand]
    private void RenameConversation()
    {
        if (_conversationStore is null) { StatusMessage = "会话历史不可用。"; return; }
        var title = ConversationTitle.Trim();
        if (title.Length == 0) { StatusMessage = "会话标题不能为空。"; return; }
        ConversationTitle = title;
        SaveCurrentConversation();
        StatusMessage = "已重命名会话。";
    }

    [RelayCommand]
    private void CopyConversation()
    {
        if (_conversationStore is null) return;
        SaveCurrentConversation();
        var current = _conversationStore.Get(_currentConversationId);
        if (current is null) return;
        var copy = current with
        {
            Id = AiConversationStore.NewId(),
            Title = current.Title + " 副本",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        _conversationStore.Save(copy);
        ReloadConversationsOnly(copy.Id);
        LoadConversation(copy);
        StatusMessage = "已复制会话。";
    }

    [RelayCommand]
    private void DeleteConversation()
    {
        if (_conversationStore is null) return;
        var id = _currentConversationId;
        if (string.IsNullOrEmpty(id)) return;
        _conversationStore.Delete(id);
        ReloadConversationsOnly();
        if (SelectedConversation is { } item)
            LoadConversation(item.Conversation);
        else
            StartBlankConversation("新对话");
        StatusMessage = "已删除会话。";
    }

    [RelayCommand]
    private void Clear()
    {
        Messages.Clear();
        _history.Clear();
        _agentHistory.Clear();
        Attachments.Clear();
        NotifyAttachmentsChanged();
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(HasMessages));
        SaveCurrentConversation();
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
