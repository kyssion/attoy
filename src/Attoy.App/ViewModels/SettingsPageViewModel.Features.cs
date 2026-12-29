using System.Diagnostics;
using Attoy.App.Services;
using Attoy.Core.Settings;

namespace Attoy.App.ViewModels;

public sealed partial class SettingsPageViewModel
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _locatedSettingTitle = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _privacyMask;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logRetentionDaysText = "30";
    public string RecentErrorsText => Attoy.App.Services.AppLog.RecentErrors.Count == 0
        ? "最近没有错误记录。"
        : string.Join("\n", Attoy.App.Services.AppLog.RecentErrors.TakeLast(10));

    partial void OnPrivacyMaskChanged(bool value)
    {
        if (_loading) return;
        try { _settings.Set("privacy_mask", value); SettingsResetAll?.Invoke(); StatusMessage = value ? "已开启主机隐私掩码。" : "已关闭主机隐私掩码。"; }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { StatusMessage = "保存隐私掩码失败：" + ex.Message; }
    }

    partial void OnLogRetentionDaysTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var days) || days is < 0 or > 3650) { StatusMessage = "日志保留天数必须在 0–3650 之间（0 表示不清理）。"; return; }
        try { _settings.Set("log_retention_days", days); StatusMessage = days == 0 ? "应用日志不自动清理。" : $"应用日志保留 {days} 天。"; }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { StatusMessage = "保存日志保留天数失败：" + ex.Message; }
    }

    public string ReleaseNotes =>
        "Attoy 版本说明\n" +
        "- 当前版本：" + AppVersion.Value + "\n" +
        "- S4 工程/工作台/终端/编辑器/AI 高频体验收口批次\n" +
        "- 新增主题编辑器、工具栏停靠、通用侧边面板、会话生命周期与安全文档\n" +
        "- 设置与数据导入/导出继续兼容 .attoybak 与云同步";

    public string SettingOverrideSummary
    {
        get
        {
            var id = SelectedCategory?.Id ?? string.Empty;
            var keys = OverriddenSettingKeys(id);
            return keys.Count == 0
                ? "当前分类全部为默认值。"
                : $"当前分类有 {keys.Count} 项已修改：{string.Join("、", keys.Take(6))}" + (keys.Count > 6 ? "…" : string.Empty);
        }
    }

    public IReadOnlyList<string> OverriddenSettingKeys(string categoryId)
    {
        var result = new List<string>();
        foreach (var key in KeysForCategory(categoryId))
        {
            if (!_settings.Registry.TryGet(key, out var definition)) continue;
            var kind = SettingsService.RecordKind(definition.Scope);
            var record = _store?.GetRecord(kind, key);
            if (record is { Deleted: false }) result.Add(key);
        }
        return result;
    }

    public bool IsSettingOverridden(string key)
    {
        if (!_settings.Registry.TryGet(key, out var definition)) return false;
        var record = _store?.GetRecord(SettingsService.RecordKind(definition.Scope), key);
        return record is { Deleted: false };
    }

    public bool ResetSingleSetting(string key)
    {
        try
        {
            _settings.Reset(key);
            SyncAllControls();
            if (key == "theme") _applyTheme(_settings.GetString("theme"));
            OnPropertyChanged(nameof(SettingOverrideSummary));
            StatusMessage = $"已恢复单项默认值：{key}";
            SettingsResetAll?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            StatusMessage = "恢复单项默认值失败：" + ex.Message;
            return false;
        }
    }

    public bool OpenDataDirectory()
    {
        if (string.IsNullOrWhiteSpace(DataDirectory)) return false;
        return TryOpenPath(DataDirectory);
    }

    public bool OpenLogDirectory()
    {
        if (string.IsNullOrWhiteSpace(LogDirectory)) return false;
        try { Directory.CreateDirectory(LogDirectory); } catch (Exception) { return false; }
        return TryOpenPath(LogDirectory);
    }

    public string ExportLogBundle(string destinationPath, string diagnosticsText)
    {
        var path = LogBundleService.ExportZip(LogDirectory, diagnosticsText, destinationPath);
        StatusMessage = "已导出日志包：" + path;
        return path;
    }

    private static bool TryOpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
