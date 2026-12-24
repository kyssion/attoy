using System.ComponentModel;
using Attoy.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>
/// Side file panel bound to the active SSH terminal tab: local/remote browser toggle,
/// upload/download into the shared transfer queue.
/// </summary>
public sealed partial class FilePanelViewModel : ObservableObject
{
    private SshTerminalViewModel? _attached;

    public FilePanelViewModel(string? localInitialPath = null, TransferQueueViewModel? queue = null)
    {
        LocalBrowser = new FileBrowserViewModel(new LocalFileBackend(), localInitialPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        TransferQueue = queue ?? new TransferQueueViewModel();
    }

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
    public event Action<double>? PanelWidthChanged;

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

    public void ToggleOpen() => IsOpen = !IsOpen;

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
            RemoteBrowser = null;
            ConnectionText = "等待 SSH 连接…";
            return;
        }
        await AttachSftpAsync(sshSession);
    }

    public void Detach()
    {
        if (_attached is not null)
        {
            _attached.PropertyChanged -= OnSshPropertyChanged;
            _attached.DirectoryChanged -= OnTerminalDirectoryChanged;
            _attached = null;
        }
    }

    private void OnTerminalDirectoryChanged(string directory)
    {
        if (!FollowTerminalDirectory || !HasRemote || RemoteBrowser is null || string.IsNullOrWhiteSpace(directory)) return;
        if (!RemotePath.Normalize(directory).StartsWith('/')) return;
        _ = NavigateRemoteSafelyAsync(directory);
    }

    private async Task NavigateRemoteSafelyAsync(string directory)
    {
        try
        {
            if (RemoteBrowser is { } browser) await browser.NavigateAsync(directory);
        }
        catch (Exception) { }
    }

    private async void OnSshPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SshTerminalViewModel.IsConnected) || sender is not SshTerminalViewModel ssh) return;
        if (!ReferenceEquals(_attached, ssh)) return;
        if (ssh.IsConnected) await AttachSftpAsync(ssh);
        else
        {
            HasRemote = false;
            RemoteBrowser = null;
            ConnectionText = "SSH 已断开";
        }
    }

    private async Task AttachSftpAsync(SshTerminalViewModel ssh)
    {
        try
        {
            ConnectionText = "正在打开 SFTP…";
            var client = await ssh.GetSftpAsync();
            if (!ReferenceEquals(_attached, ssh)) return;
            var browser = new FileBrowserViewModel(new SftpFileBackend(client), ".");
            await browser.NavigateAsync(".");
            if (!ReferenceEquals(_attached, ssh)) return;
            RemoteBrowser = browser;
            HasRemote = true;
            ConnectionText = "已连接 · 远程文件";
            OnPropertyChanged(nameof(RemoteConnectionText));
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_attached, ssh)) return;
            HasRemote = false;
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
            foreach (var (entry, relative) in files)
            {
                var target = LocalBrowser.Backend.Combine(LocalBrowser.CurrentPath, relative);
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
