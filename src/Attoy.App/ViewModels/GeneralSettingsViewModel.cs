using System.Collections.ObjectModel;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public sealed partial class StartupHostOption : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    [ObservableProperty] private bool _isSelected;
    internal Action? Changed;
    partial void OnIsSelectedChanged(bool value) => Changed?.Invoke();
}

/// <summary>Dedicated settings view-model for general session lifecycle/startup and terminal safety toggles.</summary>
public sealed partial class GeneralSettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly HostCatalog? _hosts;
    private readonly Action<string, object> _setSetting;
    private readonly Action _onTerminalPreferencesChanged;
    private readonly Action<string> _setStatus;
    private bool _loading;
    private bool _loadingStartupHosts;

    public GeneralSettingsViewModel(SettingsService settings, HostCatalog? hosts, Action<string, object> setSetting,
        Action onTerminalPreferencesChanged, Action<string> setStatus)
    {
        _settings = settings;
        _hosts = hosts;
        _setSetting = setSetting;
        _onTerminalPreferencesChanged = onTerminalPreferencesChanged;
        _setStatus = setStatus;
        RefreshAll();
    }

    public ObservableCollection<StartupHostOption> StartupHostOptions { get; } = [];
    [ObservableProperty] private ThemeOption _selectedCloseOnEnd = null!;
    [ObservableProperty] private bool _showTerminalRtt;
    [ObservableProperty] private bool _windowTitleFollowSession;
    [ObservableProperty] private bool _terminalSixelAdvertise = true;
    [ObservableProperty] private bool _forceCursorStyle;
    [ObservableProperty] private string _terminalWordDelimiters = " ()[]{},;|";

    public void RefreshAll()
    {
        _loading = true;
        try
        {
            SelectedCloseOnEnd = ViewModels.SettingsOptionCatalog.Create().CloseOnEndOptions
                .FirstOrDefault(o => o.Value == _settings.GetString("close_on_end")) ?? new ThemeOption("keep", "保持标签（显示退出状态）");
            ShowTerminalRtt = _settings.GetBool("show_terminal_rtt");
            WindowTitleFollowSession = _settings.GetBool("window_title_follow_session");
            TerminalSixelAdvertise = _settings.GetBool("terminal_sixel_advertise");
            ForceCursorStyle = _settings.GetBool("terminal_force_cursor_style");
            TerminalWordDelimiters = _settings.GetString("terminal_word_delimiters");
        }
        catch (Exception) { }
        finally { _loading = false; }
        RefreshStartupHostOptions();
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
            _setSetting("startup_hosts", ids);
            _setStatus(ids.Count == 0 ? "已清空启动主机列表。" : $"已保存启动主机列表：{ids.Count} 台。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存启动主机失败：" + ex.Message);
        }
    }

    partial void OnSelectedCloseOnEndChanged(ThemeOption value)
    {
        if (_loading || value is null) return;
        try
        {
            _setSetting("close_on_end", value.Value);
            _setStatus($"已保存会话结束策略：{value.Label}。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存设置失败：" + ex.Message);
        }
    }

    partial void OnShowTerminalRttChanged(bool value)
    {
        if (_loading) return;
        try
        {
            _setSetting("show_terminal_rtt", value);
            _setStatus(value ? "已显示终端响应延迟。" : "已隐藏终端响应延迟。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存设置失败：" + ex.Message);
        }
    }

    partial void OnWindowTitleFollowSessionChanged(bool value)
    {
        if (_loading) return;
        try
        {
            _setSetting("window_title_follow_session", value);
            _setStatus(value ? "窗口标题将跟随当前会话。" : "窗口标题使用页面标题。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存设置失败：" + ex.Message);
        }
    }

    partial void OnTerminalSixelAdvertiseChanged(bool value)
    {
        if (_loading) return;
        try
        {
            _setSetting("terminal_sixel_advertise", value);
            _setStatus("已保存终端设置。");
            _onTerminalPreferencesChanged();
            _setStatus(value ? "已启用 SIXEL 广告与解码（可被主机覆盖）。" : "已关闭 SIXEL 广告与解码。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存终端设置失败：" + ex.Message);
        }
    }

    partial void OnForceCursorStyleChanged(bool value)
    {
        if (_loading) return;
        try
        {
            _setSetting("terminal_force_cursor_style", value);
            _setStatus("已保存终端设置。");
            _onTerminalPreferencesChanged();
            _setStatus(value ? "已强制使用配置的光标形状（忽略 DECSCUSR）。" : "已允许光标样式跟随 DECSCUSR。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存终端设置失败：" + ex.Message);
        }
    }

    partial void OnTerminalWordDelimitersChanged(string value)
    {
        if (_loading) return;
        var clean = (value ?? string.Empty).Trim();
        if (clean.Length > 64 || clean.Any(char.IsControl))
        {
            _setStatus("单词分隔符最多 64 个可见字符。");
            return;
        }
        try
        {
            _setSetting("terminal_word_delimiters", clean.Length == 0 ? " ()[]{},;|" : clean);
            _setStatus("已保存终端设置。");
            _onTerminalPreferencesChanged();
            _setStatus("已保存终端单词分隔符。");
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            _setStatus("保存终端设置失败：" + ex.Message);
        }
    }
}
