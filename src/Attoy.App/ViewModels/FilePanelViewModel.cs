using System.ComponentModel;
using System.Text;
using Attoy.App.Services;
using Attoy.Remote;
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

    public FilePanelViewModel(
        string? localInitialPath = null,
        TransferQueueViewModel? queue = null,
        FileBookmarkStore? bookmarkStore = null,
        TransferHistoryStore? historyStore = null)
    {
        BookmarkStore = bookmarkStore ?? new FileBookmarkStore();
        LocalBrowser = new FileBrowserViewModel(new LocalFileBackend(), localInitialPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), BookmarkStore)
        {
            CounterpartNavigation = bookmark => NavigateCounterpartAsync(bookmark, fromLocal: true),
        };
        TransferQueue = queue ?? new TransferQueueViewModel(historyStore);
        TransferQueue.PreserveTimes = PreserveTimes;
    }

    public SshTerminalViewModel? AttachedSession => _attached;
    [ObservableProperty] private ToolbarDockController? _toolbar;
    public FileBrowserViewModel LocalBrowser { get; }
    public FileBookmarkStore BookmarkStore { get; }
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
    [ObservableProperty] private string _downloadDirectory = string.Empty;
    [ObservableProperty] private bool _compressFolders;
    [ObservableProperty] private bool _isSudoElevated;
    [ObservableProperty] private bool _preserveTimes = true;
    [ObservableProperty] private string _remoteServerAddress = string.Empty;
    [ObservableProperty] private string _conflictPolicyValue = "keep_both";
    [ObservableProperty] private long _editorMaxFileBytes = FileEditorViewModel.DefaultMaxBytes;
    public event Action<double>? PanelWidthChanged;
    partial void OnEditorMaxFileBytesChanged(long value)
    {
        LocalBrowser.EditorMaxFileBytes = value;
        if (RemoteBrowser is not null) RemoteBrowser.EditorMaxFileBytes = value;
    }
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
    public bool CanEnableSudo => HasRemote && !IsSudoElevated;
    public string RemoteConnectionText => ConnectionText;
    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    partial void OnHasRemoteChanged(bool value) => OnPropertyChanged(nameof(CanEnableSudo));
    partial void OnIsSudoElevatedChanged(bool value) => OnPropertyChanged(nameof(CanEnableSudo));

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
    partial void OnPreserveTimesChanged(bool value) => TransferQueue.PreserveTimes = value;

    public async Task InitializeAsync()
    {
        await LocalBrowser.InitializeAsync();
    }

    public FilePanelViewModel CloneForTab(TransferQueueViewModel sharedQueue)
    {
        var clone = new FilePanelViewModel(LocalBrowser.CurrentPath, sharedQueue, BookmarkStore)
        {
            FollowTerminalDirectory = FollowTerminalDirectory,
            TerminalFollowsFilePanel = TerminalFollowsFilePanel,
            DownloadArchiveByServerDate = DownloadArchiveByServerDate,
            DownloadDirectory = DownloadDirectory,
            CompressFolders = CompressFolders,
            PreserveTimes = PreserveTimes,
            ShowLocal = ShowLocal,
            EditorMaxFileBytes = EditorMaxFileBytes,
            Toolbar = Toolbar,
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

    public async Task<bool> LocateTransferHistoryAsync(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Direction == TransferDirection.Upload && HasRemote && RemoteBrowser is not null &&
            !string.IsNullOrWhiteSpace(entry.TargetPath))
        {
            try
            {
                var normalized = RemotePath.Normalize(entry.TargetPath);
                var parent = RemotePath.Parent(normalized);
                var name = RemotePath.FileName(normalized);
                IsOpen = true;
                ShowLocal = false;
                await RemoteBrowser.NavigateAsync(parent);
                var match = RemoteBrowser.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
                if (match is not null) RemoteBrowser.SetSelectedEntries([match]);
                StatusMessage = match is not null ? $"已定位远程路径：{normalized}" : $"已打开远程目录：{parent}（未找到 {name}）";
                return true;
            }
            catch (Exception ex)
            {
                StatusMessage = "定位远程传输记录失败：" + ex.Message;
            }
        }
        var localPath = entry.Direction == TransferDirection.Upload ? entry.SourcePath : entry.TargetPath;
        return await LocateLocalPathAsync(localPath);
    }

    public async Task<bool> RetryHistoryAsync(TransferHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!HasRemote || RemoteBrowser is not { } remote)
        {
            StatusMessage = "请先连接 SSH 会话后再从历史重试传输。";
            return false;
        }
        var isUpload = entry.Direction == TransferDirection.Upload;
        var sourceBackend = isUpload ? (IFileBackend)LocalBrowser.Backend : remote.Backend;
        var targetBackend = isUpload ? remote.Backend : LocalBrowser.Backend;
        if (string.IsNullOrWhiteSpace(entry.SourcePath) || string.IsNullOrWhiteSpace(entry.TargetPath))
        {
            StatusMessage = "历史记录缺少源或目标路径，无法重试。";
            return false;
        }
        try
        {
            if (entry.IsFolder)
            {
                var rootName = LeafName(sourceBackend, entry.SourcePath);
                if (string.IsNullOrWhiteSpace(rootName)) rootName = entry.Name;
                var rootEntry = new FileEntry(rootName, sourceBackend.Normalize(entry.SourcePath), 0,
                    FileEntryKind.Directory, string.Empty, null);
                var scan = await FolderTransferScanner.ScanAsync(sourceBackend, rootEntry);
                if (scan.LimitReached)
                {
                    StatusMessage = "无法重试：" + scan.LimitReason;
                    return false;
                }
                var executor = isUpload ? GetRemoteExecutor() : null;
                TransferQueue.EnqueueFolder(entry.Direction, sourceBackend, targetBackend, scan,
                    targetBackend.Normalize(entry.TargetPath), executor, isUpload && CompressFolders);
            }
            else
            {
                var totalBytes = await TryGetSourceSizeAsync(sourceBackend, entry.SourcePath, entry.TotalBytes);
                TransferQueue.Enqueue(entry.Direction, sourceBackend, targetBackend,
                    entry.SourcePath, entry.TargetPath, totalBytes);
            }
            StatusMessage = $"已从历史重新加入{(entry.IsFolder ? "文件夹" : "文件")}传输：{entry.Name}";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "从历史重试失败：" + ex.Message;
            return false;
        }
    }

    private static string LeafName(IFileBackend backend, string path)
    {
        var normalized = backend.Normalize(path);
        return backend.IsRemote
            ? RemotePath.FileName(normalized)
            : Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private static async Task<long> TryGetSourceSizeAsync(IFileBackend source, string path, long fallback)
    {
        try
        {
            if (source.IsRemote)
            {
                var entries = await source.ListAsync(source.Parent(path));
                var name = LeafName(source, path);
                var match = entries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
                if (match is not null) return match.Size;
            }
            else
            {
                var info = new FileInfo(path);
                if (info.Exists) return info.Length;
            }
        }
        catch (Exception) { }
        return fallback;
    }

    private async Task<bool> LocateLocalPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = "该历史记录没有可定位的本地路径。";
            return false;
        }
        try
        {
            var normalized = LocalBrowser.Backend.Normalize(path);
            var name = Path.GetFileName(normalized);
            var directory = Path.GetDirectoryName(normalized);
            while (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                directory = Path.GetDirectoryName(directory);
            if (string.IsNullOrEmpty(directory))
            {
                StatusMessage = "本地目录不存在：" + normalized;
                return false;
            }
            IsOpen = true;
            ShowLocal = true;
            await LocalBrowser.NavigateAsync(directory);
            var match = LocalBrowser.FilteredEntries.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
            if (match is not null) LocalBrowser.SetSelectedEntries([match]);
            StatusMessage = match is not null ? $"已定位本地路径：{normalized}" : $"已打开本地目录：{directory}（未找到 {name}）";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "定位本地传输记录失败：" + ex.Message;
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
        IsSudoElevated = false;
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
        if (!IsStrictIdlePrompt(ssh)) return;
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
            IsSudoElevated = false;
            WireRemoteBrowser(null);
            RemoteBrowser = null;
            ConnectionText = "SSH 已断开";
        }
    }

    public async Task<bool> EnableSudoAsync(string password)
    {
        if (!HasRemote || RemoteBrowser is not { } current || _attached is not { IsConnected: true } ssh)
        {
            StatusMessage = "请先连接 SSH 会话后再提权。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(password))
        {
            StatusMessage = "sudo 密码不能为空。";
            return false;
        }
        try
        {
            var backend = new SudoFileBackend(new SshSudoCommandExecutor(ssh.Session), password);
            var path = current.CurrentPath;
            await backend.ListAsync(path);
            var browser = new FileBrowserViewModel(backend, path, BookmarkStore, ssh.HostId)
            {
                CounterpartNavigation = bookmark => NavigateCounterpartAsync(bookmark, fromLocal: false),
                EditorMaxFileBytes = EditorMaxFileBytes,
            };
            await browser.NavigateAsync(path);
            RemoteBrowser = browser;
            WireRemoteBrowser(browser);
            ApplyConflictPolicyToBrowsers(ConflictPolicyValue);
            HasRemote = true;
            IsSudoElevated = true;
            ConnectionText = "已连接 · 远程文件（sudo 提权）";
            OnPropertyChanged(nameof(RemoteConnectionText));
            StatusMessage = "已启用 sudo 提权（密码仅保存在当前会话内存，上传暂不支持）。";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "sudo 提权失败：" + ex.Message;
            return false;
        }
    }

    public async Task<bool> DisableSudoAsync()
    {
        if (!IsSudoElevated) return true;
        if (_attached is not { IsConnected: true } ssh)
        {
            IsSudoElevated = false;
            StatusMessage = "SSH 已断开，sudo 提权已失效。";
            return false;
        }
        try
        {
            var path = RemoteBrowser?.CurrentPath ?? ".";
            var backend = await ssh.GetFileBackendAsync();
            var browser = new FileBrowserViewModel(backend, ".", BookmarkStore, ssh.HostId)
            {
                CounterpartNavigation = bookmark => NavigateCounterpartAsync(bookmark, fromLocal: false),
                EditorMaxFileBytes = EditorMaxFileBytes,
            };
            await browser.NavigateAsync(path);
            RemoteBrowser = browser;
            WireRemoteBrowser(browser);
            ApplyConflictPolicyToBrowsers(ConflictPolicyValue);
            HasRemote = true;
            IsSudoElevated = false;
            ConnectionText = ssh.IsUsingScp ? "已连接 · 远程文件（SCP 回退）" : "已连接 · 远程文件（SFTP）";
            OnPropertyChanged(nameof(RemoteConnectionText));
            StatusMessage = "已退出 sudo 提权。";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "退出 sudo 提权失败：" + ex.Message;
            return false;
        }
    }

    private async Task AttachSftpAsync(SshTerminalViewModel ssh)
    {
        try
        {
            IsSudoElevated = false;
            ConnectionText = "正在打开远程文件…";
            var backend = await ssh.GetFileBackendAsync();
            if (!ReferenceEquals(_attached, ssh)) return;
            var browser = new FileBrowserViewModel(backend, ".", BookmarkStore, ssh.HostId)
            {
                CounterpartNavigation = bookmark => NavigateCounterpartAsync(bookmark, fromLocal: false),
                EditorMaxFileBytes = EditorMaxFileBytes,
            };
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
            var added = 0;
            var skipped = new List<string>();
            foreach (var selected in selectedItems)
            {
                if (selected.Entry.Kind == FileEntryKind.Directory)
                {
                    var scan = await FolderTransferScanner.ScanAsync(LocalBrowser.Backend, selected.Entry);
                    if (scan.LimitReached)
                    {
                        skipped.Add($"{selected.Name}（{scan.LimitReason}）");
                        continue;
                    }
                    var targetDirectory = remote.Backend.Combine(remote.CurrentPath, selected.Name);
                    TransferQueue.EnqueueFolder(TransferDirection.Upload, LocalBrowser.Backend, remote.Backend,
                        scan, targetDirectory, GetRemoteExecutor(), CompressFolders);
                    added++;
                }
                else
                {
                    var target = remote.Backend.Combine(remote.CurrentPath, selected.Name);
                    TransferQueue.Enqueue(TransferDirection.Upload, LocalBrowser.Backend, remote.Backend,
                        selected.Entry.FullPath, target, selected.Entry.Size);
                    added++;
                }
            }
            if (added == 0)
            {
                StatusMessage = "无法上传：" + string.Join("；", skipped);
                return;
            }
            StatusMessage = skipped.Count > 0
                ? $"已加入 {added} 个上传任务，跳过 {skipped.Count} 项：{string.Join("；", skipped)}"
                : $"已加入 {added} 个上传任务（{selectedItems.Count} 项）。";
        }
        catch (Exception ex)
        {
            StatusMessage = "上传失败：" + ex.Message;
        }
    }

    public async Task DownloadRemotePathAsync(string linkPath)
    {
        if (!HasRemote || RemoteBrowser is not { } remote)
        {
            StatusMessage = "请先连接 SSH 会话后再下载。";
            return;
        }
        var raw = (linkPath ?? string.Empty).Trim();
        if (raw.Length == 0) { StatusMessage = "链接路径为空。"; return; }
        try
        {
            if (raw.StartsWith("~/", StringComparison.Ordinal))
            {
                var home = await ResolveRemoteHomeAsync();
                if (string.IsNullOrWhiteSpace(home))
                {
                    StatusMessage = "无法解析远程家目录（~），请改用绝对路径或相对路径。";
                    return;
                }
                raw = RemotePath.Combine(home, raw[2..]);
            }
            if (raw.StartsWith("./", StringComparison.Ordinal) || raw.StartsWith("../", StringComparison.Ordinal) ||
                !raw.StartsWith('/'))
            {
                var baseDir = _attached?.Engine.CurrentDirectory ?? remote.CurrentPath;
                raw = RemotePath.Combine(baseDir, raw);
            }
            var normalized = remote.Backend.Normalize(raw);
            var parent = remote.Backend.Parent(normalized);
            var name = RemotePath.FileName(normalized);
            var entries = await remote.Backend.ListAsync(parent);
            var entry = entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));
            if (entry is null)
            {
                StatusMessage = "远程文件不存在：" + normalized;
                return;
            }
            var downloadBase = ResolveDownloadBasePath();
            Directory.CreateDirectory(downloadBase);
            if (entry.Kind == FileEntryKind.Directory)
            {
                var scan = await FolderTransferScanner.ScanAsync(remote.Backend, entry);
                if (scan.LimitReached)
                {
                    StatusMessage = "无法下载目录：" + scan.LimitReason;
                    return;
                }
                TransferQueue.EnqueueFolder(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                    scan, LocalBrowser.Backend.Combine(downloadBase, entry.Name));
            }
            else
            {
                TransferQueue.Enqueue(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                    entry.FullPath, LocalBrowser.Backend.Combine(downloadBase, entry.Name), entry.Size);
            }
            StatusMessage = "已加入下载任务：" + normalized + " → " + downloadBase;
        }
        catch (Exception ex)
        {
            StatusMessage = "下载远程文件失败：" + ex.Message;
        }
    }

    private async Task<string?> ResolveRemoteHomeAsync()
    {
        if (_attached is not { } ssh) return null;
        try
        {
            using var process = await ssh.Session.OpenExecAsync("printf %s \"$HOME\"");
            process.WriteEof();
            var reader = new StreamReader(process.StandardOutput, new UTF8Encoding(false));
            var stdout = await reader.ReadToEndAsync();
            var exit = await process.WaitForExitAsync();
            var home = stdout.Trim();
            return exit == 0 && home.StartsWith('/') && !home.Any(char.IsControl) ? home : null;
        }
        catch (Exception)
        {
            return null;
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
            var downloadBase = ResolveDownloadBasePath();
            if (!string.Equals(downloadBase, LocalBrowser.CurrentPath, StringComparison.Ordinal))
            {
                try { Directory.CreateDirectory(downloadBase); } catch (Exception) { }
            }
            var added = 0;
            var skipped = new List<string>();
            foreach (var selected in selectedItems)
            {
                if (selected.Entry.Kind == FileEntryKind.Directory)
                {
                    var scan = await FolderTransferScanner.ScanAsync(remote.Backend, selected.Entry);
                    if (scan.LimitReached)
                    {
                        skipped.Add($"{selected.Name}（{scan.LimitReason}）");
                        continue;
                    }
                    var targetDirectory = LocalBrowser.Backend.Combine(downloadBase, selected.Name);
                    TransferQueue.EnqueueFolder(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                        scan, targetDirectory);
                    added++;
                }
                else
                {
                    var target = LocalBrowser.Backend.Combine(downloadBase, selected.Name);
                    TransferQueue.Enqueue(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                        selected.Entry.FullPath, target, selected.Entry.Size);
                    added++;
                }
            }
            if (added == 0)
            {
                StatusMessage = "无法下载：" + string.Join("；", skipped);
                return;
            }
            StatusMessage = skipped.Count > 0
                ? $"已加入 {added} 个下载任务，跳过 {skipped.Count} 项：{string.Join("；", skipped)}"
                : $"已加入 {added} 个下载任务（{selectedItems.Count} 项）。";
        }
        catch (Exception ex)
        {
            StatusMessage = "下载失败：" + ex.Message;
        }
    }

    private string ResolveDownloadBasePath()
    {
        var configured = (DownloadDirectory ?? string.Empty).Trim();
        var basePath = configured.Length > 0
            ? LocalBrowser.Backend.Normalize(configured)
            : LocalBrowser.CurrentPath;
        return DownloadArchivePlanner.Plan(basePath, RemoteServerAddress, DateTime.Now, DownloadArchiveByServerDate);
    }

    public async Task<bool> DownloadSelectedAsAsync(string localPath, CancellationToken cancellationToken = default)
    {
        if (!HasRemote || RemoteBrowser is not { } remote)
        {
            StatusMessage = "请先连接 SSH 会话后再下载。";
            return false;
        }
        var selected = remote.GetSelectedEntries();
        if (selected.Count != 1 || selected[0].IsDirectory)
        {
            StatusMessage = "另存为仅支持选择单个远程文件；文件夹或多个文件请使用“下载选中”。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(localPath))
        {
            StatusMessage = "另存为目标路径不能为空。";
            return false;
        }
        try
        {
            var normalized = LocalBrowser.Backend.Normalize(localPath);
            if (Directory.Exists(normalized))
            {
                StatusMessage = "另存为目标不能是目录：" + normalized;
                return false;
            }
            var parent = Path.GetDirectoryName(normalized);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var entry = selected[0];
            TransferQueue.Enqueue(TransferDirection.Download, remote.Backend, LocalBrowser.Backend,
                entry.Entry.FullPath, normalized, entry.Entry.Size, TransferConflictPolicy.Replace);
            StatusMessage = $"已加入另存为下载任务：{entry.Name} → {normalized}";
            await Task.CompletedTask;
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "另存为失败：" + ex.Message;
            return false;
        }
    }

    private static bool IsStrictIdlePrompt(SshTerminalViewModel ssh) =>
        ssh.Engine.AtShellPrompt && ShellPromptIdleValidator.IsStrictIdlePrompt(ssh.Engine.GetScreenText(), false);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task OpenRemoteInTerminalAsync()
    {
        if (_attached is not { IsConnected: true } ssh || RemoteBrowser is not { } browser)
        {
            StatusMessage = "请先连接 SSH 会话并打开远程文件面板。";
            return;
        }
        if (!IsStrictIdlePrompt(ssh))
        {
            StatusMessage = "终端当前不空闲（需要严格空闲提示符校验），无法发送 cd。";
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

    private IRemoteCommandExecutor? GetRemoteExecutor()
    {
        if (_attached is not { IsConnected: true } ssh) return null;
        return new SshRemoteCommandExecutor(ssh.Session);
    }

    private async Task NavigateCounterpartAsync(FileBookmark bookmark, bool fromLocal)
    {
        if (fromLocal)
        {
            if (string.IsNullOrWhiteSpace(bookmark.RemotePath) || !HasRemote || RemoteBrowser is null) return;
            if (!string.IsNullOrWhiteSpace(bookmark.HostId) &&
                !string.Equals(_attached?.HostId, bookmark.HostId, StringComparison.Ordinal))
            {
                StatusMessage = "书签属于其他主机，未切换远程目录。";
                return;
            }
            if (!string.Equals(RemoteBrowser.CurrentPath, bookmark.RemotePath, StringComparison.Ordinal))
                await RemoteBrowser.NavigateAsync(bookmark.RemotePath);
            return;
        }
        if (string.IsNullOrWhiteSpace(bookmark.LocalPath)) return;
        if (!string.Equals(LocalBrowser.CurrentPath, bookmark.LocalPath, StringComparison.Ordinal))
            await LocalBrowser.NavigateAsync(bookmark.LocalPath);
    }
}
