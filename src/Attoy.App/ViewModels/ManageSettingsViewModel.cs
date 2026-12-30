using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed record SettingOverrideItem(string Key, string Title);

public sealed record ManagementShortcut(string Title, string Subtitle, string Target);

/// <summary>Dedicated settings category view-model for the management hub and overridden-setting recovery.</summary>
public sealed partial class ManageSettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly ConfigStore? _store;
    private readonly Func<IEnumerable<SettingCategory>> _categories;
    private readonly Func<string?> _selectedCategoryId;
    private readonly Action<string?> _selectCategory;
    private readonly Action _clearSearch;
    private readonly Func<string, SubpageOption?> _findSubpage;
    private readonly Action<SubpageOption> _selectSubpage;
    private readonly Func<string, string?> _settingTitle;
    private readonly Action<string> _setStatus;
    private readonly Action<string> _resetSingleSetting;

    public ManageSettingsViewModel(
        SettingsService settings, ConfigStore? store,
        Func<IEnumerable<SettingCategory>> categories,
        Func<string?> selectedCategoryId,
        Action<string?> selectCategory,
        Action clearSearch,
        Func<string, SubpageOption?> findSubpage,
        Action<SubpageOption> selectSubpage,
        Func<string, string?> settingTitle,
        Action<string> setStatus,
        Action<string> resetSingleSetting)
    {
        _settings = settings;
        _store = store;
        _categories = categories;
        _selectedCategoryId = selectedCategoryId;
        _selectCategory = selectCategory;
        _clearSearch = clearSearch;
        _findSubpage = findSubpage;
        _selectSubpage = selectSubpage;
        _settingTitle = settingTitle;
        _setStatus = setStatus;
        _resetSingleSetting = resetSingleSetting;
        RefreshShortcuts();
    }

    public ObservableCollection<SettingOverrideItem> OverriddenSettings { get; } = [];
    public ObservableCollection<ManagementShortcut> ManagementShortcuts { get; } = [];

    public bool IsManagementCategory => _selectedCategoryId() == "management";
    public bool HasOverriddenSettings => OverriddenSettings.Count > 0;
    public string OverriddenSettingsSummary => OverriddenSettings.Count == 0
        ? "当前没有覆盖默认值的设置项。"
        : $"共有 {OverriddenSettings.Count} 项设置已覆盖默认值，可在下方逐项恢复。";

    public void RefreshShortcuts()
    {
        ManagementShortcuts.Clear();
        void Add(string titleKey, string titleFallback, string subtitleKey, string subtitleFallback, string target) =>
            ManagementShortcuts.Add(new ManagementShortcut(
                Localization.T(Localization.CurrentLanguage, titleKey, titleFallback),
                Localization.T(Localization.CurrentLanguage, subtitleKey, subtitleFallback),
                target));
        Add("settings.management.files_title", "编辑器与文件预览", "settings.management.files_subtitle", "文件预览上限、保存与外部编辑器相关设置", "files");
        Add("settings.management.shell_title", "自定义 Shell", "settings.management.shell_subtitle", "本地 Shell 路径、参数与环境变量", "terminal:shell");
        Add("settings.management.rules_title", "高亮与触发器规则", "settings.management.rules_subtitle", "内置高亮开关、自定义高亮与输出触发器", "terminal:automation");
        Add("settings.management.shortcuts_title", "快捷键", "settings.management.shortcuts_subtitle", "查看和修改命令快捷键绑定", "shortcuts");
        Add("settings.management.backup_title", "备份与同步", "settings.management.backup_subtitle", "加密备份、WebDAV/S3/Git 同步与恢复", "backup-sync");
    }

    public void NotifyCategoryChanged()
    {
        OnPropertyChanged(nameof(IsManagementCategory));
        if (IsManagementCategory) RefreshOverriddenSettings();
    }

    public void RefreshOverriddenSettings()
    {
        OverriddenSettings.Clear();
        foreach (var definition in _settings.Registry.All)
        {
            var kind = SettingsService.RecordKind(definition.Scope);
            var record = _store?.GetRecord(kind, definition.Key);
            if (record is not { Deleted: false }) continue;
            var title = _settingTitle(definition.Key) ?? definition.Key;
            OverriddenSettings.Add(new SettingOverrideItem(definition.Key, title));
        }
        OnPropertyChanged(nameof(HasOverriddenSettings));
        OnPropertyChanged(nameof(OverriddenSettingsSummary));
    }

    [RelayCommand]
    private void RefreshManagement() => RefreshOverriddenSettings();

    [RelayCommand]
    private void NavigateManagementShortcut(ManagementShortcut? shortcut)
    {
        if (shortcut is null) return;
        NavigateManagementTarget(shortcut.Target);
    }

    public bool NavigateManagementTarget(string target)
    {
        var parts = (target ?? string.Empty).Split(':', 2);
        var category = _categories().FirstOrDefault(item => item.Id == parts[0]);
        if (category is null) return false;
        _clearSearch();
        _selectCategory(category.Id);
        if (parts.Length == 2)
        {
            var subpage = _findSubpage(parts[1]);
            if (subpage is not null) _selectSubpage(subpage);
        }
        _setStatus($"已打开管理入口：{category.Title}");
        return true;
    }

    [RelayCommand]
    private void ResetOverriddenSetting(SettingOverrideItem? item)
    {
        if (item is null) return;
        _resetSingleSetting(item.Key);
        RefreshOverriddenSettings();
    }
}
