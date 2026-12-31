using System.Collections.ObjectModel;
using Attoy.App.Services;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public enum SplitOrientation
{
    Columns,
    Rows,
}

public enum TerminalPaneLayout
{
    Automatic,
    Grid,
    SingleColumn,
    MainRight,
    MainBottom,
}

public sealed partial class TerminalPaneViewModel : ObservableObject
{
    public TerminalPaneViewModel(TerminalSessionViewModel session)
    {
        Sessions.Add(session);
        _activeSession = session;
        _title = session.Title;
    }

    public ObservableCollection<TerminalSessionViewModel> Sessions { get; } = [];
    [ObservableProperty] private TerminalSessionViewModel? _activeSession;
    public TerminalSessionViewModel Session => ActiveSession ?? Sessions.FirstOrDefault()!;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _title;
    public event Action? ActiveSessionChanged;
    public int TabCount => Sessions.Count;

    partial void OnActiveSessionChanged(TerminalSessionViewModel? value)
    {
        if (value is not null)
        {
            _title = value.Title;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Session));
        }
        OnPropertyChanged(nameof(TabCount));
        ActiveSessionChanged?.Invoke();
    }

    public void AddSession(TerminalSessionViewModel session, bool activate = true)
    {
        if (Sessions.Contains(session)) return;
        Sessions.Add(session);
        OnPropertyChanged(nameof(TabCount));
        if (activate || ActiveSession is null) ActiveSession = session;
        else if (ReferenceEquals(ActiveSession, session)) ActiveSession = session;
    }

    public TerminalSessionViewModel? RemoveSession(TerminalSessionViewModel session)
    {
        var index = Sessions.IndexOf(session);
        if (index < 0 || Sessions.Count <= 1) return null;
        var wasActive = ReferenceEquals(ActiveSession, session);
        Sessions.RemoveAt(index);
        OnPropertyChanged(nameof(TabCount));
        if (wasActive) ActiveSession = Sessions[Math.Min(index, Sessions.Count - 1)];
        else OnPropertyChanged(nameof(Session));
        return ActiveSession;
    }

    public void RefreshTitle() => Title = Session.Title;

    public void CloseAll()
    {
        foreach (var session in Sessions.ToList())
        {
            try { session.Close(); } catch (Exception) { }
        }
        Sessions.Clear();
        ActiveSession = null;
        OnPropertyChanged(nameof(TabCount));
    }
}

/// <summary>One workspace tab; holds one or more split terminal panes and the active pane.</summary>
public sealed partial class TerminalTabViewModel : ObservableObject
{
    public ObservableCollection<TerminalPaneViewModel> Panes { get; } = [];

    [ObservableProperty] private TerminalPaneViewModel? _activePane;
    [ObservableProperty] private SplitOrientation _splitOrientation = SplitOrientation.Columns;
    [ObservableProperty] private TerminalPaneLayout _layout = TerminalPaneLayout.Automatic;
    [ObservableProperty] private int _gridColumns = 2;
    [ObservableProperty] private bool _isMaximized;
    [ObservableProperty] private string? _colorTag;
    [ObservableProperty] private bool _isLocked;
    [ObservableProperty] private bool _hasBellAlert;
    [ObservableProperty] private bool _hasOutputActivity;
    [ObservableProperty] private bool _hasFinishedActivity;
    [ObservableProperty] private bool _hasFailedActivity;
    [ObservableProperty] private double _columnRatio = 0.5;
    [ObservableProperty] private double _rowRatio = 0.5;
    [ObservableProperty] private string _indexLabel = string.Empty;
    [ObservableProperty] private string _connectionGroupKey = string.Empty;
    [ObservableProperty] private bool _showGroupHeader;
    [ObservableProperty] private string _groupHeader = string.Empty;

    public TerminalTabViewModel(TerminalSessionViewModel session)
    {
        AddPane(session);
    }

    public TerminalSessionViewModel? ActiveSession => ActivePane?.Session;
    public string TabTitle => ActiveSession?.Title ?? Localization.TCurrent("i18n.vm.terminal_tab.default_title");
    public string ConnectionTargetSummary => ActiveSession is SshTerminalViewModel ssh
        ? $"{ssh.HostProtocol}://{ssh.HostUser}@{ssh.HostAddress}:{ssh.HostPort}"
        : Localization.TCurrent("i18n.vm.terminal_tab.local_terminal");
    public string TabSubtitle => ActiveSession?.Subtitle ?? string.Empty;
    public string TabIcon => ActiveSession is SshTerminalViewModel ? "🖥" : ">_";
    public int PaneCount => Panes.Count;

    public event Action? ActivePaneChanged;

    public bool HasColor => !string.IsNullOrEmpty(ColorTag);
    public bool IsBellVisible => HasBellAlert && !IsActiveTab;
    public bool IsOutputBadgeVisible => !IsActiveTab && (HasOutputActivity || HasFinishedActivity || HasFailedActivity);
    public string OutputBadgeColor => HasFailedActivity ? "#DC2626" : HasFinishedActivity ? "#16A34A" : "#2563EB";
    public string OutputBadgeTooltip => HasFailedActivity
        ? Localization.TCurrent("i18n.vm.terminal_tab.badge_failed_tooltip")
        : HasFinishedActivity
            ? Localization.TCurrent("i18n.vm.terminal_tab.badge_finished_tooltip")
            : Localization.TCurrent("i18n.vm.terminal_tab.badge_output_tooltip");
    [ObservableProperty] private bool _isActiveTab;
    public IBrush AccentBrush => ColorTag switch
    {
        "red" => new SolidColorBrush(Color.Parse("#DC2626")),
        "orange" => new SolidColorBrush(Color.Parse("#EA580C")),
        "green" => new SolidColorBrush(Color.Parse("#16A34A")),
        "blue" => new SolidColorBrush(Color.Parse("#2563EB")),
        "purple" => new SolidColorBrush(Color.Parse("#7C3AED")),
        "gray" => new SolidColorBrush(Color.Parse("#6B7280")),
        _ => Brushes.Transparent,
    };

    partial void OnColorTagChanged(string? value)
    {
        OnPropertyChanged(nameof(HasColor));
        OnPropertyChanged(nameof(AccentBrush));
    }

    partial void OnHasBellAlertChanged(bool value) => OnPropertyChanged(nameof(IsBellVisible));
    partial void OnHasOutputActivityChanged(bool value) => NotifyOutputBadge();
    partial void OnHasFinishedActivityChanged(bool value) => NotifyOutputBadge();
    partial void OnHasFailedActivityChanged(bool value) => NotifyOutputBadge();
    partial void OnIsActiveTabChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBellVisible));
        if (value)
        {
            HasOutputActivity = false;
            HasFinishedActivity = false;
            HasFailedActivity = false;
        }
        NotifyOutputBadge();
    }

    private void NotifyOutputBadge()
    {
        OnPropertyChanged(nameof(IsOutputBadgeVisible));
        OnPropertyChanged(nameof(OutputBadgeColor));
        OnPropertyChanged(nameof(OutputBadgeTooltip));
    }

    public void MarkOutput()
    {
        if (IsActiveTab) return;
        HasOutputActivity = true;
    }

    public void MarkCommandCompleted(int? exitCode)
    {
        if (IsActiveTab) return;
        if (exitCode is > 0)
        {
            HasFailedActivity = true;
            HasFinishedActivity = false;
        }
        else
        {
            HasFinishedActivity = true;
            HasFailedActivity = false;
        }
    }

    public void AddPane(TerminalSessionViewModel session, bool activate = true)
    {
        var pane = new TerminalPaneViewModel(session);
        AttachPane(pane);
        Panes.Add(pane);
        OnPropertyChanged(nameof(PaneCount));
        if (activate || ActivePane is null) ActivePane = pane;
        else pane.IsActive = ReferenceEquals(pane, ActivePane);
    }

    public TerminalPaneViewModel AddPane(IReadOnlyList<TerminalSessionViewModel> sessions, int activeTabIndex = 0, bool activate = false)
    {
        if (sessions.Count == 0) throw new ArgumentException("At least one session is required", nameof(sessions));
        var pane = new TerminalPaneViewModel(sessions[0]);
        for (var i = 1; i < sessions.Count; i++)
        {
            SubscribePaneSession(pane, sessions[i]);
            pane.AddSession(sessions[i], activate: false);
        }
        pane.ActiveSession = sessions[Math.Clamp(activeTabIndex, 0, sessions.Count - 1)];
        AttachPane(pane);
        Panes.Add(pane);
        OnPropertyChanged(nameof(PaneCount));
        if (activate || ActivePane is null) ActivePane = pane;
        else pane.IsActive = ReferenceEquals(pane, ActivePane);
        return pane;
    }

    private void AttachPane(TerminalPaneViewModel pane)
    {
        pane.ActiveSessionChanged += () =>
        {
            if (!ReferenceEquals(pane, ActivePane)) return;
            OnPropertyChanged(nameof(ActiveSession));
            OnPropertyChanged(nameof(TabTitle));
            OnPropertyChanged(nameof(TabSubtitle));
            OnPropertyChanged(nameof(TabIcon));
            OnPropertyChanged(nameof(ConnectionTargetSummary));
            ActivePaneChanged?.Invoke();
        };
        foreach (var session in pane.Sessions) SubscribePaneSession(pane, session);
        pane.Sessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(PaneCount));
    }

    private void SubscribePaneSession(TerminalPaneViewModel pane, TerminalSessionViewModel session)
    {
        // Pane tab sessions are added with the pane already created; ActiveSessionChanged is raised on add.
        _ = pane;
        _ = session;
    }

    partial void OnActivePaneChanged(TerminalPaneViewModel? value)
    {
        foreach (var pane in Panes) pane.IsActive = ReferenceEquals(pane, value);
        OnPropertyChanged(nameof(ActiveSession));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(TabSubtitle));
        OnPropertyChanged(nameof(TabIcon));
        OnPropertyChanged(nameof(ConnectionTargetSummary));
        ActivePaneChanged?.Invoke();
    }

    public void RefreshTitle()
    {
        foreach (var pane in Panes) pane.RefreshTitle();
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(TabSubtitle));
        OnPropertyChanged(nameof(TabIcon));
        ActivePaneChanged?.Invoke();
    }

    public TerminalPaneViewModel? RemovePane(TerminalPaneViewModel pane)
    {
        var index = Panes.IndexOf(pane);
        if (index < 0) return null;
        var wasActive = ReferenceEquals(ActivePane, pane);
        Panes.RemoveAt(index);
        OnPropertyChanged(nameof(PaneCount));
        pane.CloseAll();
        if (Panes.Count == 0)
        {
            ActivePane = null;
            return null;
        }
        if (wasActive)
            ActivePane = Panes[Math.Min(index, Panes.Count - 1)];
        return ActivePane;
    }

    public void CloseAll()
    {
        foreach (var pane in Panes.ToList()) pane.CloseAll();
        Panes.Clear();
        OnPropertyChanged(nameof(PaneCount));
        ActivePane = null;
    }
}
