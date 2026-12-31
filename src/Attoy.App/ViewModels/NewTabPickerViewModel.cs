using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Hosts;
using Attoy.Protocols.Local;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

public sealed record NewTabPickerEntry(string Title, string Subtitle, string Kind, Host? Host = null, string? ShellId = null, Host? QuickHost = null, string Glyph = "");

public static class NewTabSelectionKind
{
    public const string QuickConnect = "quick";
    public const string Host = "host";
    public const string LocalShell = "local";
}

public sealed record NewTabSelection(string Kind, Host? Host = null, string? ShellId = null, Host? QuickHost = null);

/// <summary>New-tab picker model: saved hosts by group, local shells and quick-connect URL detection.</summary>
public sealed partial class NewTabPickerViewModel : ObservableObject
{
    private readonly List<NewTabPickerEntry> _all = [];

    public NewTabPickerViewModel(HostCatalog hosts, IReadOnlyList<LocalShellInfo> shells)
    {
        var hostEntries = hosts.List()
            .Where(host => host.Protocol == HostProtocol.Ssh)
            .OrderBy(host => host.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(host => host.Label, StringComparer.OrdinalIgnoreCase)
            .Select(host => new NewTabPickerEntry(
                host.Label,
                $"{(string.IsNullOrEmpty(host.Group) ? Localization.TCurrent("i18n.new_tab_picker.ungrouped") : host.Group)} · {host.User}@{host.Address}:{host.Port}",
                Localization.TCurrent("i18n.new_tab_picker.kind_host"),
                Host: host,
                Glyph: "🖥"));
        _all.AddRange(hostEntries);
        foreach (var shell in shells)
        {
            _all.Add(new NewTabPickerEntry(shell.Name, shell.Path, Localization.TCurrent("i18n.new_tab_picker.kind_local_shell"), ShellId: shell.Id, Glyph: shell.Glyph));
        }
        if (shells.Count == 0)
            _all.Add(new NewTabPickerEntry(Localization.TCurrent("i18n.new_tab_picker.local_terminal"), Localization.TCurrent("i18n.new_tab_picker.default_local_shell"), Localization.TCurrent("i18n.new_tab_picker.kind_local_shell"), ShellId: null));
        RefreshFilter();
    }

    public ObservableCollection<NewTabPickerEntry> FilteredEntries { get; } = [];
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private NewTabPickerEntry? _selectedEntry;

    partial void OnSearchQueryChanged(string value) => RefreshFilter();

    public void RefreshFilter()
    {
        var query = SearchQuery.Trim();
        FilteredEntries.Clear();
        NewTabPickerEntry? quick = null;
        if (query.Length > 0 && QuickConnectParser.TryParse(query, out var quickHost))
        {
            quick = new NewTabPickerEntry(
                Localization.FormatCurrent("i18n.new_tab_picker.quick_title_format", $"{quickHost.User}@{quickHost.Address}:{quickHost.Port}"),
                Localization.TCurrent("i18n.new_tab_picker.quick_subtitle"),
                Localization.TCurrent("i18n.new_tab_picker.kind_quick"),
                QuickHost: quickHost,
                Glyph: "⚡");
            FilteredEntries.Add(quick);
        }
        foreach (var entry in _all)
        {
            if (query.Length == 0 || entry == quick ||
                entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Kind.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                if (!ReferenceEquals(entry, quick)) FilteredEntries.Add(entry);
            }
        }
        SelectedEntry = FilteredEntries.FirstOrDefault();
    }

    public NewTabSelection? Confirm()
    {
        var entry = SelectedEntry;
        if (entry is null) return null;
        if (entry.QuickHost is not null) return new NewTabSelection(NewTabSelectionKind.QuickConnect, QuickHost: entry.QuickHost);
        if (entry.Host is not null) return new NewTabSelection(NewTabSelectionKind.Host, Host: entry.Host);
        return new NewTabSelection(NewTabSelectionKind.LocalShell, ShellId: entry.ShellId);
    }
}
