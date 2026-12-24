using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Ssh;
using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

/// <summary>
/// Holds multiple live terminal sessions (local and SSH) as tabs. Sessions stay alive
/// when the user navigates to another page and are closed explicitly or on exit.
/// </summary>
public sealed partial class TerminalWorkspaceViewModel : PageViewModel
{
    public ObservableCollection<TerminalSessionViewModel> Tabs { get; } = [];

    [ObservableProperty] private TerminalSessionViewModel? _selectedTab;
    [ObservableProperty] private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;
    [ObservableProperty] private TerminalPreferences _preferences = TerminalPreferences.Default;

    public TerminalWorkspaceViewModel()
    {
        Tabs.CollectionChanged += OnTabsChanged;
    }

    partial void OnColorSchemeChanged(TerminalColorScheme value)
    {
        foreach (var tab in Tabs) tab.ColorScheme = value;
    }

    partial void OnPreferencesChanged(TerminalPreferences value)
    {
        foreach (var tab in Tabs) tab.Preferences = value;
    }

    public override string Title => "终端";
    public override string Subtitle => $"{Tabs.Count} 个会话 · 本地与 SSH 标签页";

    public bool HasNoTabs => Tabs.Count == 0;

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasNoTabs));
        OnPropertyChanged(nameof(Subtitle));
    }

    partial void OnSelectedTabChanged(TerminalSessionViewModel? value)
    {
        if (value is not null && !Tabs.Contains(value))
        {
            SelectedTab = Tabs.Count > 0 ? Tabs[^1] : null;
        }
    }

    public void AddTab(TerminalSessionViewModel session, bool select = true)
    {
        session.ColorScheme = ColorScheme;
        session.Preferences = Preferences;
        Tabs.Add(session);
        if (select) SelectedTab = session;
    }

    /// <summary>Creates and starts a local terminal tab.</summary>
    public LocalTerminalViewModel AddLocalTab()
    {
        var session = new LocalTerminalViewModel(Preferences);
        AddTab(session);
        _ = session.StartAsync();
        return session;
    }

    public SshTerminalViewModel AddSshTab(Host host, SshConnectOptions options)
    {
        var session = new SshTerminalViewModel(host, options, Preferences);
        AddTab(session);
        return session;
    }

    /// <summary>Closes one tab and its underlying session, selecting a neighbour.</summary>
    public void CloseTab(TerminalSessionViewModel session)
    {
        var index = Tabs.IndexOf(session);
        if (index < 0) return;
        var wasSelected = ReferenceEquals(SelectedTab, session);
        Tabs.RemoveAt(index);
        if (Tabs.Count == 0)
        {
            SelectedTab = null;
        }
        else if (wasSelected)
        {
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        }
        try { session.Close(); } catch (Exception) { }
    }

    public void CloseAll()
    {
        foreach (var tab in Tabs.ToList())
        {
            try { tab.Close(); } catch (Exception) { }
        }
        Tabs.Clear();
        SelectedTab = null;
    }

    [RelayCommand]
    private void NewLocalTab() => AddLocalTab();

    [RelayCommand]
    private void CloseSelectedTab()
    {
        if (SelectedTab is { } tab) CloseTab(tab);
    }
}
