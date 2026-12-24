using System.Collections.ObjectModel;
using Attoy.Core.Platform;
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

public sealed partial class MainWindowViewModel : ObservableObject
{
    public MainWindowViewModel()
    {
        DataDirectory = Core.Platform.DataDirectory.EffectiveDirectory(Core.Platform.DataDirectory.Current());
        NavItems =
        [
            new NavItem { Id = "hosts", Title = "主机", Glyph = "🖥" },
            new NavItem { Id = "workspaces", Title = "工作区", Glyph = "🗂" },
            new NavItem { Id = "monitor", Title = "监控台", Glyph = "📈" },
            new NavItem { Id = "session-logs", Title = "会话日志", Glyph = "🧾" },
            new NavItem { Id = "keychain", Title = "密钥链", Glyph = "🔑" },
            new NavItem { Id = "proxies", Title = "跳板路由", Glyph = "🧭" },
            new NavItem { Id = "forwards", Title = "端口转发", Glyph = "🔀" },
            new NavItem { Id = "known-hosts", Title = "已知主机", Glyph = "🛡" },
            new NavItem { Id = "snippets", Title = "快捷命令", Glyph = "⚡" },
            new NavItem { Id = "notes", Title = "笔记", Glyph = "📝" },
        ];
        Select("hosts");
    }

    public string AppTitle => "Attoy";
    public string Version => "0.1.0-dev";
    public string DataDirectory { get; }
    public ObservableCollection<NavItem> NavItems { get; }
    [ObservableProperty] private string _currentPageTitle = "主机";
    [ObservableProperty] private string _currentPageSubtitle = "新建主机并开始一次 SSH 会话。";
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
        CurrentPageTitle = selected.Title;
        CurrentPageSubtitle = SelectedSubtitle(selected.Id);
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        if (Avalonia.Application.Current is { } app)
            app.RequestedThemeVariant = IsDarkTheme
                ? Avalonia.Styling.ThemeVariant.Dark
                : Avalonia.Styling.ThemeVariant.Light;
    }

    private static string SelectedSubtitle(string id) => id switch
    {
        "hosts" => "新建主机并开始一次 SSH 会话。",
        "workspaces" => "保存常用的终端组合与布局，一次打开。",
        "monitor" => "多主机 CPU、内存、磁盘与网络概览。",
        "session-logs" => "本机会话审计与输入时间线。",
        "keychain" => "管理保存在 Attoy 中的密钥与证书。",
        "proxies" => "配置并批量应用跳板路由。",
        "forwards" => "本地、远程、SOCKS5 与 HTTP CONNECT 规则。",
        "known-hosts" => "查看并重新验证已信任的主机密钥。",
        "snippets" => "保存并发送常用命令。",
        "notes" => "Markdown 笔记库。",
        _ => string.Empty,
    };
}
