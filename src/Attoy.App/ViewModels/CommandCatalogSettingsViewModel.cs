using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Dedicated settings category view-model for the online command catalog endpoint.</summary>
public sealed partial class CommandCatalogSettingsViewModel : ObservableObject
{
    private readonly Attoy.Core.Settings.SettingsService _settings;
    private readonly Action<string, object> _setSetting;
    private readonly Func<string> _dataDirectoryProvider;
    private bool _loading;
    private string DataDirectory => _dataDirectoryProvider();

    public CommandCatalogSettingsViewModel(Attoy.Core.Settings.SettingsService settings, Action<string, object> setSetting, Func<string> dataDirectoryProvider)
    {
        _settings = settings;
        _setSetting = setSetting;
        _dataDirectoryProvider = dataDirectoryProvider;
        Initialize();
    }

    [ObservableProperty] private string _commandCatalogUrl = string.Empty;
    [ObservableProperty] private string _commandCatalogStatusMessage = string.Empty;
    [ObservableProperty] private bool _isUpdatingCommandCatalog;

    public bool HasCommandCatalogStatus => !string.IsNullOrWhiteSpace(CommandCatalogStatusMessage);
    partial void OnCommandCatalogStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasCommandCatalogStatus));
    public event Action? Updated;

    partial void OnCommandCatalogUrlChanged(string value)
    {
        if (_loading) return;
        var clean = (value ?? string.Empty).Trim();
        if (clean.Length > 2048 || clean.Any(char.IsControl))
        {
            CommandCatalogStatusMessage = "命令库地址无效（最多 2048 字符且不能包含控制字符）。";
            return;
        }
        try
        {
            _setSetting("command_catalog_url", clean);
            CommandCatalogStatusMessage = string.IsNullOrEmpty(clean) ? "已清空在线命令库地址。" : "已保存在线命令库地址（支持 HTTPS 多镜像，以逗号/空白分隔）。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            CommandCatalogStatusMessage = "保存命令库地址失败：" + ex.Message;
        }
    }

    public void Initialize()
    {
        _loading = true;
        try
        {
            CommandCatalogUrl = _settings.GetString("command_catalog_url");
            CommandCatalogStatusMessage = string.Empty;
        }
        catch (Exception) { CommandCatalogStatusMessage = "读取命令库地址失败。"; }
        finally { _loading = false; }
    }

    [RelayCommand]
    private async Task UpdateCommandCatalogAsync()
    {
        if (IsUpdatingCommandCatalog) return;
        var urls = CommandCatalogUrl.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (urls.Length == 0)
        {
            CommandCatalogStatusMessage = "请先填写 HTTPS 命令库地址。";
            return;
        }
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            CommandCatalogStatusMessage = "数据目录不可用，无法保存命令库。";
            return;
        }
        IsUpdatingCommandCatalog = true;
        CommandCatalogStatusMessage = "正在更新命令库…";
        try
        {
            var result = await new CommandCatalogUpdater().FetchAsync(urls);
            if (!result.Success)
            {
                CommandCatalogStatusMessage = "命令库更新失败：" + result.Error +
                    (result.Attempts.Count > 0 ? " · " + string.Join("；", result.Attempts) : string.Empty);
                return;
            }
            CommandCatalogStore.Save(CommandCatalogStore.PathFor(DataDirectory), result.Commands);
            CommandCatalogStatusMessage = $"已更新命令库：{result.Commands.Count} 条（{string.Join("；", result.Attempts)}）";
            Updated?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            CommandCatalogStatusMessage = "保存命令库失败：" + ex.Message;
        }
        finally { IsUpdatingCommandCatalog = false; }
    }
}
