using System.Collections.ObjectModel;
using System.Diagnostics;
using Attoy.App.Services;
using Attoy.Core.Settings;

namespace Attoy.App.ViewModels;

public sealed partial class SettingsPageViewModel
{
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _locatedSettingTitle = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _privacyMask;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _logRetentionDaysText = "30";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _diagnosticsPreviewText = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _diagnosticsCopyStatus = string.Empty;
    public ObservableCollection<string> DiagnosticsAuditItems { get; } = [];
    public void RefreshDiagnosticsAuditItems()
    {
        DiagnosticsAuditItems.Clear();
        string T(string key, string fallback) => Localization.T(Localization.CurrentLanguage, key, fallback);
        DiagnosticsAuditItems.Add(T("settings.diagnostics.item1", "包含：版本、操作系统、.NET 运行时、数据目录/日志路径、配置与记录数量、保险库锁定摘要、主机/转发/代理数量。"));
        DiagnosticsAuditItems.Add(T("settings.diagnostics.item2", "包含：最近日志与错误文本（已对私钥、URL 凭据、password/token/api_key 赋值与 Bearer 令牌脱敏）。"));
        DiagnosticsAuditItems.Add(T("settings.diagnostics.item3", "不包含：保险库主密码/明文密钥、主机密码、AI API Key、会话终端输出、文件内容。"));
        DiagnosticsAuditItems.Add(T("settings.diagnostics.item4", "导出仅写入本地数据目录 diagnostics/，不会自动上传；可在导出前预览以下脱敏报告。"));
    }
    public bool HasRecentErrors => Attoy.App.Services.AppLog.RecentErrors.Count > 0;
    public string RecentErrorsText => Attoy.App.Services.AppLog.RecentErrors.Count == 0
        ? "最近没有错误记录。"
        : string.Join("\n", Attoy.App.Services.AppLog.RecentErrors.TakeLast(50));
    public bool HasDiagnosticsPreview => !string.IsNullOrWhiteSpace(DiagnosticsPreviewText);
    public bool HasDiagnosticsCopyStatus => !string.IsNullOrWhiteSpace(DiagnosticsCopyStatus);
    partial void OnDiagnosticsPreviewTextChanged(string value) => OnPropertyChanged(nameof(HasDiagnosticsPreview));
    partial void OnDiagnosticsCopyStatusChanged(string value) => OnPropertyChanged(nameof(HasDiagnosticsCopyStatus));
    public event Action? DiagnosticsPreviewRequested;
    public event Action? ClearApplicationLogsRequested;

    public void SetDiagnosticsPreview(string text)
    {
        DiagnosticsPreviewText = text ?? string.Empty;
        DiagnosticsCopyStatus = "诊断预览已生成（脱敏）。";
    }

    public void ClearDiagnosticsPreview()
    {
        DiagnosticsPreviewText = string.Empty;
        DiagnosticsCopyStatus = string.Empty;
    }

    partial void OnPrivacyMaskChanged(bool value)
    {
        if (_loading) return;
        try { SetSetting("privacy_mask", value); SettingsResetAll?.Invoke(); StatusMessage = value ? "已开启主机隐私掩码。" : "已关闭主机隐私掩码。"; }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { StatusMessage = "保存隐私掩码失败：" + ex.Message; }
    }

    partial void OnLogRetentionDaysTextChanged(string value)
    {
        if (_loading) return;
        if (!int.TryParse(value, out var days) || days is < 0 or > 3650) { StatusMessage = "日志保留天数必须在 0–3650 之间（0 表示不清理）。"; return; }
        try
        {
            SetSetting("log_retention_days", days);
            var pruned = LogRetentionService.Prune(LogDirectory, days);
            StatusMessage = days == 0 ? "应用日志不自动清理。" : $"应用日志保留 {days} 天，已立即清理 {pruned} 个过期日志文件。";
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigConflictException) { StatusMessage = "保存日志保留天数失败：" + ex.Message; }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void PreviewDiagnostics()
    {
        DiagnosticsCopyStatus = "正在生成脱敏诊断预览…";
        DiagnosticsPreviewRequested?.Invoke();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void CloseDiagnosticsPreview() => ClearDiagnosticsPreview();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearRecentErrors()
    {
        AppLog.ClearRecentErrors();
        OnPropertyChanged(nameof(RecentErrorsText));
        OnPropertyChanged(nameof(HasRecentErrors));
        DiagnosticsCopyStatus = "已清空最近错误列表。";
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearApplicationLogs()
    {
        ClearApplicationLogsLocal();
        ClearApplicationLogsRequested?.Invoke();
    }

    public void ClearApplicationLogsLocal()
    {
        var removed = LogRetentionService.Clear(LogDirectory);
        DiagnosticsCopyStatus = $"已清理 {removed} 个应用日志文件（当前会话仍可继续记录）。";
        StatusMessage = DiagnosticsCopyStatus;
    }

    public string ReleaseNotes
    {
        get
        {
            try
            {
                using var stream = typeof(SettingsPageViewModel).Assembly.GetManifestResourceStream("Attoy.App.Resources.changelog.md");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
                    var text = reader.ReadToEnd().Replace("{version}", AppVersion.Value, StringComparison.Ordinal).Trim();
                    if (text.Length > 0) return text;
                }
            }
            catch (Exception) { }
            return $"Attoy 版本说明\n- 当前版本：{AppVersion.Value}\n- 更新日志资源暂不可用。";
        }
    }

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
