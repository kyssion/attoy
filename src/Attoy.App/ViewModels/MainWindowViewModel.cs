using System.Collections.ObjectModel;
using Attoy.App.Services;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class NavItem : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Glyph { get; init; }
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private readonly Dictionary<string, PageViewModel> _pages;
    private readonly SettingsPageViewModel _settingsPage;
    private LocalTerminalViewModel? _localTerminal;

    public MainWindowViewModel(AppServices services)
    {
        _services = services;
        DataDirectory = services.DataDirectory;
        NavItems =
        [
            new NavItem { Id = "hosts", Title = "主机", Glyph = "🖥" },
            new NavItem { Id = "local-terminal", Title = "本地终端", Glyph = ">_" },
            new NavItem { Id = "workspaces", Title = "工作区", Glyph = "🗂" },
            new NavItem { Id = "monitor", Title = "监控台", Glyph = "📈" },
            new NavItem { Id = "session-logs", Title = "会话日志", Glyph = "🧾" },
            new NavItem { Id = "keychain", Title = "密钥链", Glyph = "🔑" },
            new NavItem { Id = "proxies", Title = "跳板路由", Glyph = "🧭" },
            new NavItem { Id = "forwards", Title = "端口转发", Glyph = "🔀" },
            new NavItem { Id = "known-hosts", Title = "已知主机", Glyph = "🛡" },
            new NavItem { Id = "snippets", Title = "快捷命令", Glyph = "⚡" },
            new NavItem { Id = "notes", Title = "笔记", Glyph = "📝" },
            new NavItem { Id = "settings", Title = "设置", Glyph = "⚙" },
        ];

        var hostsPage = new HostsPageViewModel(services.Hosts);
        _settingsPage = new SettingsPageViewModel(services.Settings, ApplyTheme) { DataDirectory = services.DataDirectory };
        _pages = new Dictionary<string, PageViewModel>
        {
            ["hosts"] = hostsPage,
            ["settings"] = _settingsPage,
            ["workspaces"] = new PlaceholderPageViewModel("工作区", "保存常用的终端组合与布局，一次打开。"),
            ["monitor"] = new PlaceholderPageViewModel("监控台", "多主机 CPU、内存、磁盘与网络概览。"),
            ["session-logs"] = new PlaceholderPageViewModel("会话日志", "本机会话审计与输入时间线。"),
            ["keychain"] = new PlaceholderPageViewModel("密钥链", "管理保存在 Attoy 中的密钥与证书。"),
            ["proxies"] = new PlaceholderPageViewModel("跳板路由", "配置并批量应用跳板路由。"),
            ["forwards"] = new PlaceholderPageViewModel("端口转发", "本地、远程、SOCKS5 与 HTTP CONNECT 规则。"),
            ["known-hosts"] = new PlaceholderPageViewModel("已知主机", "查看并重新验证已信任的主机密钥。"),
            ["snippets"] = new PlaceholderPageViewModel("快捷命令", "保存并发送常用命令。"),
            ["notes"] = new PlaceholderPageViewModel("笔记", "Markdown 笔记库。"),
        };
        _currentPage = hostsPage;
        _currentPageTitle = hostsPage.Title;
        _currentPageSubtitle = hostsPage.Subtitle;
        ApplySavedTheme();
        Select("hosts");
        var startPage = Environment.GetEnvironmentVariable("ATTOY_START_PAGE");
        if (!string.IsNullOrWhiteSpace(startPage) && NavItems.Any(item => item.Id == startPage))
            Select(startPage);
    }

    public string AppTitle => "Attoy";
    public string Version => "0.1.0-dev";
    public string DataDirectory { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    [ObservableProperty] private PageViewModel _currentPage;
    [ObservableProperty] private string _currentPageTitle = "主机";
    [ObservableProperty] private string _currentPageSubtitle = string.Empty;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isDarkTheme;

    public IEnumerable<NavItem> FilteredNavItems =>
        string.IsNullOrWhiteSpace(SearchQuery)
            ? NavItems
            : NavItems.Where(item =>
                item.Title.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) ||
                item.Id.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase));

    partial void OnSearchQueryChanged(string value) => OnPropertyChanged(nameof(FilteredNavItems));

    [RelayCommand]
    private void Select(string id)
    {
        if (NavItems.FirstOrDefault(item => item.Id == id) is not { } selected) return;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, selected);
        if (id == "local-terminal")
        {
            if (_localTerminal is null)
            {
                _localTerminal = new LocalTerminalViewModel();
                _pages["local-terminal"] = _localTerminal;
                _ = _localTerminal.StartAsync();
            }
        }
        CurrentPage = _pages[id];
        CurrentPageTitle = CurrentPage.Title;
        CurrentPageSubtitle = CurrentPage.Subtitle;
    }

    public void Dispose() => _localTerminal?.Close();

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = IsDarkTheme ? "light" : "dark";
        try
        {
            _services.Settings.Set("theme", next);
            ApplyTheme(next);
            _settingsPage.SyncTheme();
        }
        catch (Exception ex) when (ex is Attoy.Core.Settings.SettingException or Attoy.Core.Records.ConfigConflictException)
        {
            // Leave the current theme in place if the setting cannot be saved.
        }
    }

    private void ApplySavedTheme()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        ApplyTheme(stored);
    }

    private void ApplyTheme(string value)
    {
        var variant = value switch
        {
            "dark" => ThemeVariant.Dark,
            "light" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        IsDarkTheme = value == "dark";
        if (Application.Current is { } app)
            app.RequestedThemeVariant = variant;
    }
}
