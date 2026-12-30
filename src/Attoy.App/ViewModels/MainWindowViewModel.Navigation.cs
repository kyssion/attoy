using Attoy.Core.Hosts;
using CommunityToolkit.Mvvm.Input;

using Attoy.App.Services;

namespace Attoy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public void ExecuteWindowToolbarItem(string id)
    {
        switch (id)
        {
            case "window.new-tab": _ = ShowNewTabPickerAsync(); break;
            case "window.new-local": NewLocalTerminalShortcut(); break;
            case "window.new-window": RequestNewWindow(); break;
            case "window.settings": Select("settings"); break;
            case "window.toggle-theme": ToggleThemeCommand.Execute(null); break;
        }
    }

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
        if (id == "session-logs")
            _sessionLogsPage.Refresh();
        if (id == "monitor")
            _monitorPage.ReloadTargets();
        CurrentPage = _pages[id];
        CurrentPageTitle = Localization.PageTitle(ReadLanguage(), id, CurrentPage.Title);
        CurrentPageSubtitle = CurrentPage.Subtitle;
        UpdateWindowTitle();
    }


}
