using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>Multi-tab container for the independent dual-pane file window; tabs share one transfer queue.</summary>
public sealed partial class FileDualPaneViewModel : ObservableObject
{
    private readonly TransferQueueViewModel _queue;

    public FileDualPaneViewModel(FilePanelViewModel firstTab)
    {
        _queue = firstTab.TransferQueue;
        Tabs.Add(firstTab);
        _selectedTab = firstTab;
    }

    public ObservableCollection<FilePanelViewModel> Tabs { get; } = [];
    [ObservableProperty] private FilePanelViewModel? _selectedTab;
    public TransferQueueViewModel TransferQueue => _queue;
    public bool CanCloseTab => Tabs.Count > 1;

    partial void OnSelectedTabChanged(FilePanelViewModel? value) => OnPropertyChanged(nameof(CanCloseTab));

    [RelayCommand]
    private void NewLocalTab()
    {
        var initialPath = SelectedTab?.LocalBrowser.CurrentPath;
        var tab = new FilePanelViewModel(initialPath, _queue, SelectedTab?.BookmarkStore);
        if (SelectedTab is { } current)
        {
            tab.ApplyConflictPolicy(current.ConflictPolicyValue);
            tab.FollowTerminalDirectory = current.FollowTerminalDirectory;
            tab.TerminalFollowsFilePanel = current.TerminalFollowsFilePanel;
            tab.DownloadArchiveByServerDate = current.DownloadArchiveByServerDate;
            tab.DownloadDirectory = current.DownloadDirectory;
            tab.PreserveTimes = current.PreserveTimes;
            tab.EditorMaxFileBytes = current.EditorMaxFileBytes;
        }
        _ = tab.InitializeAsync();
        Tabs.Add(tab);
        SelectedTab = tab;
        OnPropertyChanged(nameof(CanCloseTab));
    }

    [RelayCommand]
    private void DuplicateTab()
    {
        if (SelectedTab is not { } current) return;
        var copy = current.CloneForTab(_queue);
        _ = copy.InitializeAsync();
        if (current.HasRemote)
        {
            // Re-attach to the same SSH session asynchronously when available.
            if (current.AttachedSession is { } ssh) _ = copy.AttachAsync(ssh);
        }
        Tabs.Add(copy);
        SelectedTab = copy;
        OnPropertyChanged(nameof(CanCloseTab));
    }

    [RelayCommand]
    private void CloseTab()
    {
        if (Tabs.Count <= 1 || SelectedTab is not { } current) return;
        var index = Tabs.IndexOf(current);
        Tabs.Remove(current);
        SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        OnPropertyChanged(nameof(CanCloseTab));
    }

    public void SelectTab(FilePanelViewModel tab)
    {
        if (Tabs.Contains(tab)) SelectedTab = tab;
    }
}
