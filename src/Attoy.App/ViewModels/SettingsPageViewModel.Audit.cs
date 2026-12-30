using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class StartupHostOption : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    [ObservableProperty] private bool _isSelected;
    internal Action? Changed;
    partial void OnIsSelectedChanged(bool value) => Changed?.Invoke();
}

public sealed partial class SettingsPageViewModel
{
    public ObservableCollection<StartupHostOption> StartupHostOptions { get; } = [];
    [ObservableProperty] private ThemeOption _selectedCloseOnEnd;
    [ObservableProperty] private bool _showTerminalRtt;
    [ObservableProperty] private bool _windowTitleFollowSession;
    [ObservableProperty] private bool _terminalSixelAdvertise = true;
    [ObservableProperty] private bool _forceCursorStyle;
    [ObservableProperty] private string _terminalWordDelimiters = " ()[]{},;|";
    [ObservableProperty] private string _locatedSettingKey = string.Empty;
    private bool _loadingStartupHosts;

    private void InitializeAuditSettings()
    {
        RefreshStartupHostOptions();
        RefreshTriggerHostOptions();
        RefreshHighlightRules();
        RefreshTriggerRules();
        RefreshManagementShortcuts();
        RefreshDiagnosticsAuditItems();
        RecomputeThemePreview();
    }

    public void RefreshStartupHostOptions()
    {
        _loadingStartupHosts = true;
        StartupHostOptions.Clear();
        string[] selectedIds;
        try { selectedIds = (_settings.Get<List<string>>("startup_hosts") ?? []).ToArray(); }
        catch (Exception) { selectedIds = []; }
        IReadOnlyList<Host> hosts;
        try { hosts = _hosts?.List() ?? []; }
        catch (Exception) { hosts = []; }
        foreach (var host in hosts.Where(h => h.Protocol == HostProtocol.Ssh).OrderBy(h => h.Label, StringComparer.OrdinalIgnoreCase))
        {
            var option = new StartupHostOption
            {
                Id = host.Id,
                Label = $"{host.Label} ({host.User}@{host.Address}:{host.Port})",
                IsSelected = selectedIds.Contains(host.Id, StringComparer.Ordinal),
            };
            option.Changed = PersistStartupHosts;
            StartupHostOptions.Add(option);
        }
        _loadingStartupHosts = false;
    }

    private void PersistStartupHosts()
    {
        if (_loadingStartupHosts) return;
        try
        {
            var ids = StartupHostOptions.Where(o => o.IsSelected).Select(o => o.Id).ToList();
            SetSetting("startup_hosts", ids);
            StatusMessage = ids.Count == 0 ? "已清空启动主机列表。" : $"已保存启动主机列表：{ids.Count} 台。";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "保存启动主机失败：" + ex.Message;
        }
    }

    partial void OnSelectedCloseOnEndChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        SaveSetting("close_on_end", value.Value, $"已保存会话结束策略：{value.Label}。");
    }

    partial void OnShowTerminalRttChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("show_terminal_rtt", value, value ? "已显示终端响应延迟。" : "已隐藏终端响应延迟。");
    }

    partial void OnWindowTitleFollowSessionChanged(bool value)
    {
        if (_loading) return;
        SaveSetting("window_title_follow_session", value, value ? "窗口标题将跟随当前会话。" : "窗口标题使用页面标题。");
    }

    partial void OnTerminalSixelAdvertiseChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_sixel_advertise", value);
        StatusMessage = value ? "已启用 SIXEL 广告与解码（可被主机覆盖）。" : "已关闭 SIXEL 广告与解码。";
    }

    partial void OnForceCursorStyleChanged(bool value)
    {
        if (_loading) return;
        SaveTerminalPreference("terminal_force_cursor_style", value);
        StatusMessage = value ? "已强制使用配置的光标形状（忽略 DECSCUSR）。" : "已允许光标样式跟随 DECSCUSR。";
    }

    partial void OnTerminalWordDelimitersChanged(string value)
    {
        if (_loading) return;
        var clean = (value ?? string.Empty).Trim();
        if (clean.Length > 64 || clean.Any(char.IsControl))
        {
            StatusMessage = "单词分隔符最多 64 个可见字符。";
            return;
        }
        SaveTerminalPreference("terminal_word_delimiters", clean.Length == 0 ? " ()[]{},;|" : clean);
        StatusMessage = "已保存终端单词分隔符。";
    }

    private bool CanResetLocatedSetting => !string.IsNullOrWhiteSpace(LocatedSettingKey);

    [RelayCommand(CanExecute = nameof(CanResetLocatedSetting))]
    private void ResetLocatedSetting()
    {
        if (string.IsNullOrWhiteSpace(LocatedSettingKey)) return;
        ResetSingleSetting(LocatedSettingKey);
        LocatedSettingTitle = string.Empty;
        LocatedSettingKey = string.Empty;
        ResetLocatedSettingCommand.NotifyCanExecuteChanged();
    }
}
