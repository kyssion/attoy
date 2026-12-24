using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.App.Views;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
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
    private readonly HostsPageViewModel _hostsPage;
    private readonly KnownHostsPageViewModel _knownHostsPage;
    private readonly TerminalWorkspaceViewModel _terminalWorkspace;
    private Window? _window;

    public MainWindowViewModel(AppServices services)
    {
        _services = services;
        DataDirectory = services.DataDirectory;
        NavItems =
        [
            new NavItem { Id = "hosts", Title = "主机", Glyph = "🖥" },
            new NavItem { Id = "terminal", Title = "终端", Glyph = ">_" },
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

        _hostsPage = new HostsPageViewModel(services.Hosts);
        _hostsPage.ConnectRequested += host => _ = ConnectToHostAsync(host);
        _settingsPage = new SettingsPageViewModel(services.Settings, ApplyTheme, services.Vault) { DataDirectory = services.DataDirectory };
        _settingsPage.VaultUnlockRequested += () => _ = UnlockVaultAsync();
        _settingsPage.VaultSetPasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: false);
        _settingsPage.VaultChangePasswordRequested += () => _ = SetVaultMasterPasswordAsync(change: true);
        _settingsPage.VaultRemovePasswordRequested += () => _ = RemoveVaultMasterPasswordAsync();
        _settingsPage.TerminalSchemeChanged += ApplyTerminalScheme;
        _settingsPage.TerminalPreferencesChanged += ApplyTerminalPreferences;
        _knownHostsPage = new KnownHostsPageViewModel(new KnownHostsStore(Path.Combine(services.DataDirectory, "known_hosts")));
        _terminalWorkspace = new TerminalWorkspaceViewModel
        {
            Preferences = TerminalPreferences.FromSettings(services.Settings),
        };
        _pages = new Dictionary<string, PageViewModel>
        {
            ["hosts"] = _hostsPage,
            ["terminal"] = _terminalWorkspace,
            ["settings"] = _settingsPage,
            ["workspaces"] = new PlaceholderPageViewModel("工作区", "保存常用的终端组合与布局，一次打开。"),
            ["monitor"] = new PlaceholderPageViewModel("监控台", "多主机 CPU、内存、磁盘与网络概览。"),
            ["session-logs"] = new PlaceholderPageViewModel("会话日志", "本机会话审计与输入时间线。"),
            ["keychain"] = new PlaceholderPageViewModel("密钥链", "管理保存在 Attoy 中的密钥与证书。"),
            ["proxies"] = new PlaceholderPageViewModel("跳板路由", "配置并批量应用跳板路由。"),
            ["forwards"] = new PlaceholderPageViewModel("端口转发", "本地、远程、SOCKS5 与 HTTP CONNECT 规则。"),
            ["known-hosts"] = _knownHostsPage,
            ["snippets"] = new PlaceholderPageViewModel("快捷命令", "保存并发送常用命令。"),
            ["notes"] = new PlaceholderPageViewModel("笔记", "Markdown 笔记库。"),
        };
        _currentPage = _hostsPage;
        _currentPageTitle = _hostsPage.Title;
        _currentPageSubtitle = _hostsPage.Subtitle;
        if (Application.Current is { } themeApp)
            themeApp.ActualThemeVariantChanged += OnActualThemeVariantChanged;
        ApplySavedTheme();
        Select("hosts");
        var startPage = Environment.GetEnvironmentVariable("ATTOY_START_PAGE");
        if (startPage == "local-terminal") startPage = "terminal";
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

    public void AttachWindow(Window window) => _window = window;

    [RelayCommand]
    private void Select(string id)
    {
        if (id == "local-terminal") id = "terminal";
        if (NavItems.FirstOrDefault(item => item.Id == id) is not { } selected) return;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, selected);
        if (id == "terminal" && _terminalWorkspace.Tabs.Count == 0)
            _terminalWorkspace.AddLocalTab();
        if (id == "known-hosts")
            _knownHostsPage.RefreshCommand.Execute(null);
        CurrentPage = _pages[id];
        CurrentPageTitle = CurrentPage.Title;
        CurrentPageSubtitle = CurrentPage.Subtitle;
    }

    private async Task ConnectToHostAsync(Host host)
    {
        var window = _window;
        if (window is null) return;
        if (host.Protocol != HostProtocol.Ssh)
        {
            _hostsPage.ErrorMessage = $"协议 {host.Protocol} 的连接后端尚未接入，目前仅支持 SSH。";
            return;
        }
        var vault = _services.Vault;
        HostCredentialSecret? saved = null;
        var vaultAvailable = vault is { IsUnlocked: true };
        if (vaultAvailable)
        {
            try { saved = HostCredentialSecret.TryParse(vault!.GetSecret(HostCredentialSecret.VaultName(host.Id))); }
            catch (Attoy.Security.VaultException) { vaultAvailable = false; }
        }
        var dialog = new ConnectDialog(host, saved, vaultAvailable);
        var credentials = await dialog.ShowDialog<SshDialogCredentials?>(window);
        if (credentials is null) return;

        SshTerminalViewModel? terminal = null;
        SshConnectOptions options;
        try
        {
            options = SshConnectionFactory.Create(
                host,
                new SshConnectionCredentials(credentials.Password, credentials.IdentityFile, credentials.Passphrase, credentials.UseAgent),
                _services.DataDirectory,
                _services.Settings,
                VerifyHostKeyAsync,
                PromptAsync,
                BatchPromptAsync,
                stage => terminal?.ReportStage(stage));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            _hostsPage.ErrorMessage = ex.Message;
            return;
        }
        terminal = _terminalWorkspace.AddSshTab(host, options);
        foreach (var item in NavItems) item.IsSelected = item.Id == "terminal";
        CurrentPage = _terminalWorkspace;
        CurrentPageTitle = _terminalWorkspace.Title;
        CurrentPageSubtitle = _terminalWorkspace.Subtitle;
        await terminal.StartAsync();
        if (terminal.IsConnected && credentials.SaveToVault && vaultAvailable)
        {
            try
            {
                vault!.SetSecret(HostCredentialSecret.VaultName(host.Id),
                    HostCredentialSecret.Serialize(new HostCredentialSecret(credentials.Password, credentials.Passphrase)));
            }
            catch (Attoy.Security.VaultException)
            {
                // Keep the working terminal even if the vault write fails.
            }
        }
    }

    private async ValueTask<SshHostKeyDecision> VerifyHostKeyAsync(SshHostKeyPrompt prompt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return SshHostKeyDecision.Reject;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new HostKeyDialog(prompt);
            return dialog.ShowDialog<SshHostKeyDecision?>(window);
        });
        var result = await task;
        return result ?? SshHostKeyDecision.Reject;
    }

    private async ValueTask<string?> PromptAsync(SshPrompt prompt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new PromptDialog(prompt);
            return dialog.ShowDialog<string?>(window);
        });
        return await task;
    }

    private async ValueTask<IReadOnlyList<string>?> BatchPromptAsync(
        string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt, CancellationToken cancellationToken)
    {
        var window = _window;
        if (window is null) return null;
        var task = Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new KbiPromptDialog(host, port, user, prompts, attempt);
            return dialog.ShowDialog<IReadOnlyList<string>?>(window);
        });
        return await task;
    }

    private void ApplyTerminalPreferences()
    {
        _terminalWorkspace.Preferences = TerminalPreferences.FromSettings(_services.Settings);
    }

    private async Task UnlockVaultAsync()
    {
        var vault = _services.Vault;
        var window = _window;
        if (vault is null || window is null) return;
        string? error = null;
        while (true)
        {
            var dialog = new VaultPasswordDialog(VaultPasswordDialogMode.Unlock, error);
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result?.CurrentPassword is not { } password) return;
            try
            {
                vault.UnlockWithMasterPassword(password);
                _settingsPage.RefreshVaultState();
                _settingsPage.StatusMessage = "保险库已使用主密码解锁。";
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = "主密码不正确，请重试。";
            }
            catch (Attoy.Security.VaultException ex)
            {
                error = ex.Message;
            }
        }
    }

    private async Task SetVaultMasterPasswordAsync(bool change)
    {
        var vault = _services.Vault;
        var window = _window;
        if (vault is null || !vault.IsUnlocked || window is null) return;
        string? error = null;
        while (true)
        {
            var mode = change ? VaultPasswordDialogMode.Change : VaultPasswordDialogMode.Set;
            var dialog = new VaultPasswordDialog(mode, error);
            var result = await dialog.ShowDialog<VaultPasswordSubmission?>(window);
            if (result is null) return;
            try
            {
                if (change)
                    vault.ChangeMasterPassword(result.CurrentPassword ?? string.Empty, result.NewPassword!);
                else
                    vault.SetMasterPassword(result.NewPassword!);
                _settingsPage.RefreshVaultState();
                _settingsPage.StatusMessage = change
                    ? "主密码已修改。"
                    : "主密码已设置；锁定后需使用主密码解锁。";
                return;
            }
            catch (Attoy.Security.VaultLockedException)
            {
                error = change ? "当前主密码不正确，请重试。" : "保险库未解锁，无法设置主密码。";
                if (!change) return;
            }
            catch (Exception ex) when (ex is Attoy.Security.VaultException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = "操作失败：" + ex.Message;
            }
        }
    }

    private Task RemoveVaultMasterPasswordAsync()
    {
        var vault = _services.Vault;
        if (vault is null || !vault.IsUnlocked) return Task.CompletedTask;
        try
        {
            vault.RemoveMasterPassword();
            _settingsPage.RefreshVaultState();
            _settingsPage.StatusMessage = "已移除主密码；之后通过系统凭据存储解锁保险库。";
        }
        catch (Exception ex) when (ex is Attoy.Security.VaultException or IOException or UnauthorizedAccessException)
        {
            _settingsPage.RefreshVaultState();
            _settingsPage.StatusMessage = "移除主密码失败：" + ex.Message;
        }
        return Task.CompletedTask;
    }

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
        ApplyTerminalScheme();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => ApplyTerminalScheme();

    private bool IsDarkLook()
    {
        string stored;
        try { stored = _services.Settings.GetString("theme"); }
        catch (Exception) { stored = "system"; }
        return stored switch
        {
            "dark" => true,
            "light" => false,
            _ => Application.Current?.ActualThemeVariant != ThemeVariant.Light,
        };
    }

    private string ReadSettingOrEmpty(string key)
    {
        try { return _services.Settings.GetString(key); }
        catch (Exception) { return string.Empty; }
    }

    /// <summary>Resolves the terminal scheme from the current look and shared scheme settings.</summary>
    private void ApplyTerminalScheme()
    {
        if (_terminalWorkspace is null) return;
        var darkLook = IsDarkLook();
        var schemeId = darkLook
            ? ReadSettingOrEmpty("terminal_scheme_dark")
            : ReadSettingOrEmpty("terminal_scheme_light");
        _terminalWorkspace.ColorScheme = TerminalSchemes.Resolve(schemeId, darkLook);
    }

    public void Dispose()
    {
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _terminalWorkspace.CloseAll();
    }
}
