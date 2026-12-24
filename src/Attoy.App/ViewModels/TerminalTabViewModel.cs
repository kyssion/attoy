using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public enum SplitOrientation
{
    Columns,
    Rows,
}

public sealed partial class TerminalPaneViewModel : ObservableObject
{
    public TerminalPaneViewModel(TerminalSessionViewModel session) => Session = session;
    public TerminalSessionViewModel Session { get; }
    [ObservableProperty] private bool _isActive;
}

/// <summary>One workspace tab; holds one or more split terminal panes and the active pane.</summary>
public sealed partial class TerminalTabViewModel : ObservableObject
{
    public ObservableCollection<TerminalPaneViewModel> Panes { get; } = [];

    [ObservableProperty] private TerminalPaneViewModel? _activePane;
    [ObservableProperty] private SplitOrientation _splitOrientation = SplitOrientation.Columns;
    [ObservableProperty] private bool _isMaximized;

    public TerminalTabViewModel(TerminalSessionViewModel session)
    {
        AddPane(session);
    }

    public TerminalSessionViewModel? ActiveSession => ActivePane?.Session;
    public string TabTitle => ActiveSession?.Title ?? "终端";
    public string TabSubtitle => ActiveSession?.Subtitle ?? string.Empty;
    public int PaneCount => Panes.Count;

    public event Action? ActivePaneChanged;

    public void AddPane(TerminalSessionViewModel session, bool activate = true)
    {
        var pane = new TerminalPaneViewModel(session);
        Panes.Add(pane);
        OnPropertyChanged(nameof(PaneCount));
        if (activate || ActivePane is null) ActivePane = pane;
        else pane.IsActive = ReferenceEquals(pane, ActivePane);
    }

    partial void OnActivePaneChanged(TerminalPaneViewModel? value)
    {
        foreach (var pane in Panes) pane.IsActive = ReferenceEquals(pane, value);
        OnPropertyChanged(nameof(ActiveSession));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(TabSubtitle));
        ActivePaneChanged?.Invoke();
    }

    public void RefreshTitle()
    {
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(TabSubtitle));
        ActivePaneChanged?.Invoke();
    }

    public TerminalPaneViewModel? RemovePane(TerminalPaneViewModel pane)
    {
        var index = Panes.IndexOf(pane);
        if (index < 0) return null;
        var wasActive = ReferenceEquals(ActivePane, pane);
        Panes.RemoveAt(index);
        OnPropertyChanged(nameof(PaneCount));
        try { pane.Session.Close(); } catch (Exception) { }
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
        foreach (var pane in Panes.ToList())
        {
            try { pane.Session.Close(); } catch (Exception) { }
        }
        Panes.Clear();
        OnPropertyChanged(nameof(PaneCount));
        ActivePane = null;
    }
}
