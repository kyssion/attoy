using System.ComponentModel;
using System.Text;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>
/// Side file panel bound to the active SSH terminal tab: local/remote browser toggle,
/// upload/download into the shared transfer queue.
/// </summary>
public sealed record ConflictPolicyOption(string Value, string Label);

public sealed partial class FilePanelViewModel : ObservableObject
{
    private SshTerminalViewModel? _attached;
    private FileBrowserViewModel? _wiredRemoteBrowser;
    private bool _navigatingFromTerminal;

    public FilePanelViewModel(string? localInitialPath = null, TransferQueueViewModel? queue = null)
    {
        LocalBrowser = new FileBrowserViewModel(new LocalFileBackend(), localInitialPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        TransferQueue = queue ?? new TransferQueueViewModel();
    }

    public SshTerminalViewModel? AttachedSession => _attached;
    public FileBrowserViewModel LocalBrowser { get; }
    public TransferQueueViewModel TransferQueue { get; }

    [ObservableProperty] private FileBrowserViewModel? _remoteBrowser;
    [ObservableProperty] private bool _hasRemote;
    [ObservableProperty] private bool _showLocal = true;
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _connectionText = "未连接 SSH 会话";
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private double _panelWidth = 390;
    [ObservableProperty] private bool _followTerminalDirectory;
    [ObservableProperty] private bool _terminalFollowsFilePanel;
    [ObservableProperty] private bool _downloadArchiveByServerDate;
    [ObservableProperty] private string _remoteServerAddress = string.Empty;
    [ObservableProperty] private string _conflictPolicyValue = "keep_both";
    public event Action<double>? PanelWidthChanged;
    public event Action<string>? ConflictPolicyChanged;
    public ConflictPolicyOption? SelectedConflictPolicyOption
    {
        get => ConflictPolicyOptions.FirstOrDefault(option => option.Value == ConflictPolicyValue) ?? ConflictPolicyOptions[0];
        set
        {
            if (value is not null) ConflictPolicyValue = value.Value;
        }
    }

    public IReadOnlyList<ConflictPolicyOption> ConflictPolicyOptions { get; } =
    [
        new("keep_both", "冲突时保留两者（自动编号）"),
        new("skip", "冲突时跳过"),
        new("replace", "冲突时替换"),
    ];

    internal void ApplyConflictPolicy(string value)
    {
        var normalized = ConflictPolicyOptions.Any(option => option.Value == value) ? value : "keep_both";
        if (ConflictPolicyValue == normalized)
        {
            ApplyConflictPolicyToBrowsers(normalized);
            return;
        }
        ConflictPolicyValue = normalized;
        ApplyConflictPolicyToBrowsers(normalized);
    }

    private void ApplyConflictPolicyToBrowsers(string value)
    {
        var policy = value switch
        {
            "skip" => TransferConflictPolicy.Skip,
            "replace" => TransferConflictPolicy.Replace,
            _ => TransferConflictPolicy.KeepBoth,
        };
        TransferQueue.ConflictPolicy = policy;
        LocalBrowser.PasteConflictPolicy = policy;
        if (RemoteBrowser is not null) RemoteBrowser.PasteConflictPolicy = policy;
    }

    partial void OnConflictPolicyValueChanged(string value)
    {
        ApplyConflictPolicyToBrowsers(value);
        OnPropertyChanged(nameof(SelectedConflictPolicyOption));
        ConflictPolicyChanged?.Invoke(value);
    }

    public bool IsLocalVisible => ShowLocal;
    public bool IsRemoteVisible => !ShowLocal;
    public string RemoteConnectionText => ConnectionText;
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    partial void OnPanelWidthChanged(double value)
    {
        var clamped = Math.Clamp(value, 260, 900);
        if (Math.Abs(clamped - value) > 0.01)
        {
            PanelWidth = clamped;
            return;
        }
        PanelWidthChanged?.Invoke(clamped);
    }

    [RelayCommand]
    private void NarrowerPanel() => PanelWidth -= 40;

    [RelayCommand]
    private void WiderPanel() => PanelWidth += 40;

    partial void OnShowLocalChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLocalVisible));
        OnPropertyChanged(nameof(IsRemoteVisible));
    }

    partial void OnConnectionTextChanged(string value) => OnPropertyChanged(nameof(RemoteConnectionText));
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    public async Task InitializeAsync()
    {
        await LocalBrowser.InitializeAsync();
    }

    public FilePanelViewModel CloneForTab(TransferQueueViewModel sharedQueue)
    {
        var clone = new FilePanelViewModel(LocalBrowser.CurrentPath, sharedQueue)
        {
            FollowTerminalDirectory = FollowTerminalDirectory,
            TerminalFollowsFilePanel = TerminalFollowsFilePanel,
            DownloadArchiveByServerDate = DownloadArchiveByServerDate,
            ShowLocal = ShowLocal,
        };
        clone.ApplyConflictPolicy(ConflictPolicyValue);
        return clone;
    }

    public void ToggleOpen() => IsOpen = !IsOpen;

    /// <summary>Opens foreground file panel and navigates/selects a remote path reported by the terminal.</summary>
    public async Task<bool> LocateRemotePathAsync(string path)
    {
        if (!HasRemote || RemoteBrowser is not { } browser) return false;
        try
        {
            var normalized = RemotePath.Normalize(path);
            if (normalized is "." or "/") return false;
            var parent = RemotePath.Parent(normalized);
            var name = RemotePath.FileName(normalized);
            IsOpen = true;
            ShowLocal = false;
            await browser.NavigateAsync(parent);
            var item = browser.FilteredEntries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
            if (item is not null)
            {
                browser.SetSelectedEntries([item]);
                StatusMessage = $"已定位远程文件：{normalized}";
            }
            else
            {
                StatusMessage = $"已打开远程目录：{parent}（未找到 {name}）";
            }
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "定位远程文件失败：" + ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void ShowLocalPanel() => ShowLocal = true;

    [RelayCommand]
    private void ShowRemotePanel() => ShowLocal = false;

    public async Task AttachAsync(TerminalSessionViewModel? session)
    {
        if (session is SshTerminalViewModel ssh && ReferenceEquals(_attached, ssh) && HasRemote) return;
        Detach();
        if (session is not SshTerminalViewModel sshSession)
        {
            HasRemote = false;
            RemoteBrowser = null;
            ConnectionText = session is null ? "没有活动终端" : "当前标签不是 SSH 会话";
            return;
        }
        _attached = sshSession;
        sshSession.PropertyChanged += OnSshPropertyChanged;
        sshSession.DirectoryChanged += OnTerminalDirectoryChanged;
        if (!sshSession.IsConnected)
        {
            HasRemote = false;
            WireRemoteBrowser(null);
            RemoteBrowser = null;
            ConnectionText = "等待 SSH 连接…";
            return;
        }
        await AttachSftpAsync(sshSession);
    }

    public void Detach()
    {
        UnwireRemoteBrowser();
        if (_attached is not null)
        {
            _attached.PropertyChanged -= OnSshPropertyChanged;
            _attached.DirectoryChanged -= OnTerminalDirectoryChanged;
            _attached = null;
        }
    }

    private void WireRemoteBrowser(FileBrowserViewModel? browser)
    {
        UnwireRemoteBrowser();
        _wiredRemoteBrowser = browser;
        if (browser is not null) browser.PropertyChanged += OnRemoteBrowserPropertyChanged;
    }

    private void UnwireRemoteBrowser()
    {
        if (_wiredRemoteBrowser is not null)
        {
            _wiredRemoteBrowser.PropertyChanged -= OnRemoteBrowserPropertyChanged;
            _wiredRemoteBrowser = null;
        }
    }

    private void OnRemoteBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FileBrowserViewModel.CurrentPath)) return;
        if (!TerminalFollowsFilePanel || _navigatingFromTerminal) return;
        if (_attached is not { IsConnected: true } ssh || RemoteBrowser is null) return;
        if (!ssh.Engine.AtShellPrompt) return;
        var path = RemoteBrowser.CurrentPath;
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/')) return;
        var escaped = path.Replace("'", "'\''");
        var payload = $"cd -- '{escaped}'\r";
        _ = ssh.SendInputAsync(Encoding.UTF8.GetBytes(payload));
        StatusMessage = "终端已跟随文件面板目录：" + path;
    }

    private void OnTerminalDirectoryChanged(string directory)
    {
        if (!FollowTerminalDirectory || !HasRemote || RemoteBrowser is null || string.IsNullOrWhiteSpace(directory)) return;
        if (!RemotePath.Normalize(directory).StartsWith('/')) return;
        _ = NavigateRemoteSafelyAsync(directory);
    }

    private async Task NavigateRemoteSafelyAsync(string directory)
    {
        _navigatingFromTerminal = true;
        try
        {
            if (RemoteBrowser is { } browser) await browser.NavigateAsync(directory);
        }
        catch (Exception) { }
        finally { _navigatingFromTerminal = false; }
    }

    private async void OnSshPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SshTerminalViewModel.IsConnected) || sender is not SshTerminalViewModel ssh) return;
        if (!ReferenceEquals(_attached, ssh)) return;
        if (ssh.IsConnected) await AttachSftpAsync(ssh);
        else
        {
            HasRemote = false;
            WireRemoteBrowser(null);
            RemoteBrowser = null;
            ConnectionText = "SSH 已断开";
        }
    }

    private async Task AttachSftpAsync(SshTerminalViewModel ssh)
    {
        try
        {
            ConnectionText = "正在打开远程文件…";
            var backend = await ssh.GetFileBackendAsync();
            if (!ReferenceEquals(_attached, ssh)) return;
            var browser = new FileBrowserViewModel(backend, ".");
            RemoteServerAddress = ssh.HostAddress;
            ApplyConflictPolicyToBrowsers(ConflictPolicyValue);
            await browser.NavigateAsync(".");
            if (!ReferenceEquals(_attached, ssh)) return;
            RemoteBrowser = browser;
            WireRemoteBrowser(browser);
            HasRemote = true;
            ConnectionText = ssh.IsUsingScp ? "已连接 · 远程文件（SCP 回退）" : "已连接 · 远程文件（SFTP）";
            OnPropertyChanged(nameof(RemoteConnectionText));
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_attached, ssh)) return;
            HasRemote = false;
            WireRemoteBrowser(null);
            RemoteBrowser = null;
            ConnectionText = "无法打开 SFTP：" + ex.Message;
        }
    }

    [RelayCommand]
    private async Task RefreshBothAsync()
    {
        await LocalBrowser.RefreshCommand.ExecuteAsync(null);
        if (RemoteBrowser is not null) await RemoteBrowser.RefreshCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task UploadAsync() => await UploadSelectedAsync();

    [RelayCommand]
    private async Task DownloadAsync() => await DownloadSelectedAsync();

    public async Task UploadSelectedAsync()
    {
        if (!HasRemote || RemoteBrowser is not { } remote)
        {
            StatusMessage = "请先连接 SSH 会话后再上传。";
            return;
        }
        var selectedItems = LocalBrowser.GetSelectedEntries();
        if (selectedItems.Count == 0)
        {
            StatusMessage = "请先在本地面板选择一个文件或目录。";
            return;
        }
        try
        {
            var files = new List<(FileEntry Entry, string Relative)>();
            foreach (var selected in selectedItems)
                files.AddRange(await CollectFilesAsync(LocalBrowser.Backend, selected.Entry));
            if (files.Count == 0)
            {
                StatusMessage = "所选目录没有可上传的文件。";
                return;
            }
            foreach (var (entry, relative) in files)
            {
                var target = remote.Backend.Combine(remote.CurrentPath, relative);
                TransferQueue.Enqueue(TransferDirection.Upload, LocalBrowser.Backend, remote.Backend,
                    entry.FullPath, target, entry.Size);
            }
            StatusMessage = $"已加入 {files.Count} 个上传任务（{selectedItems.Count} 项）。";
        }
        catch (Exception ex)
        {
            StatusMessage = "上传失败：" + ex.Message;
        }
    }

    public async Task DownloadSelectedAsync()
    {
        if (!HasRemote || RemoteBrowser is not { } remote)
        {
            StatusMessage = "请先连接 SSH 会话后再下载。";
            return;
        }
        var selectedItems = remote.GetSelectedEntries();
        if (selectedItems.Count == 0)
        {
            StatusMessage = "请先在远程面板选择一个文件或目录。";
            return;
        }
        try
        {
            var files = new List<(FileEntry Entry, string Relative)>();
            foreach (var selected in selectedItems)
                files.AddRange(await CollectFilesAsync(remote.Backend, selected.Entry));
            if (files.Count == 0)
            {
                StatusMessage = "所选目录没有可下载的文件。";
                return;
            }
            var downloadBase = DownloadArchivePlanner.Plan(LocalBrowser.CurrentPath, RemoteServerAddress, DateTime.Now, DownloadArchiveByServerDate);
            if (!string.Equals(downloadBase, LocalBrowser.CurrentPath, StringComparison.Ordinal))
            {
                try { Directory.CreateDirectory(downloadBase); } catch (Exception) { }
            }
            foreach (var (entry, relative) in files)
            {
                var target = LocalBrowser.Backend.Combine(downloadBase, relative);
                TransferQueue.Enqueue(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                    entry.FullPath, target, entry.Size);
            }
            StatusMessage = $"已加入 {files.Count} 个下载任务（{selectedItems.Count} 项）。";
        }
        catch (Exception ex)
        {
            StatusMessage = "下载失败：" + ex.Message;
        }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task OpenRemoteInTerminalAsync()
    {
        if (_attached is not { IsConnected: true } ssh || RemoteBrowser is not { } browser)
        {
            StatusMessage = "请先连接 SSH 会话并打开远程文件面板。";
            return;
        }
        if (!ssh.Engine.AtShellPrompt)
        {
            StatusMessage = "终端当前不空闲（需要 Shell 集成提示符），无法发送 cd。";
            return;
        }
        var command = TerminalCdCommand.Build(browser.CurrentPath);
        await ssh.SendInputAsync(System.Text.Encoding.UTF8.GetBytes(command + "\r"));
        StatusMessage = "已在终端中打开文件夹：" + browser.CurrentPath;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearFinishedTransfers()
    {
        TransferQueue.ClearFinished();
        StatusMessage = "已清理已结束的传输记录。";
    }

    public void CancelTransfer(TransferItem item) => TransferQueue.Cancel(item);
    public void PauseTransfer(TransferItem item) => TransferQueue.Pause(item);
    public bool ResumeTransfer(TransferItem item) => TransferQueue.Resume(item);
    public bool RetryTransfer(TransferItem item) => TransferQueue.Retry(item);

    private static async Task<List<(FileEntry Entry, string Relative)>> CollectFilesAsync(IFileBackend backend, FileEntry selected)
    {
        var result = new List<(FileEntry, string)>();
        if (selected.Kind != FileEntryKind.Directory)
        {
            result.Add((selected, selected.Name));
            return result;
        }
        async Task WalkAsync(string directory, string prefix)
        {
            IReadOnlyList<FileEntry> entries;
            try { entries = await backend.ListAsync(directory); }
            catch (Exception) { return; }
            foreach (var entry in entries)
            {
                var relative = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
                if (entry.Kind == FileEntryKind.Directory) await WalkAsync(entry.FullPath, relative);
                else result.Add((entry, relative));
            }
        }
        await WalkAsync(selected.FullPath, selected.Name);
        return result;
    }
}
