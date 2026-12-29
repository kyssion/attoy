using System.Collections.ObjectModel;

namespace Attoy.App.ViewModels;

/// <summary>Owns navigation ordering/visibility/filtering so MainWindowViewModel stays focused on coordination.</summary>
public sealed class NavigationController
{
    private readonly ObservableCollection<NavItem> _items;
    private readonly Func<bool> _localOnly;
    private readonly Func<IReadOnlyList<string>> _hiddenPages;
    private readonly Func<IReadOnlyList<string>> _order;

    public NavigationController(
        ObservableCollection<NavItem> items,
        Func<bool> localOnly,
        Func<IReadOnlyList<string>> hiddenPages,
        Func<IReadOnlyList<string>> order)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _localOnly = localOnly;
        _hiddenPages = hiddenPages;
        _order = order;
    }

    public void ApplyPreferences()
    {
        var order = _order();
        if (order.Count > 0)
        {
            var ordered = order.Select(id => _items.FirstOrDefault(item => item.Id == id))
                .Where(item => item is not null).Select(item => item!).ToList();
            ordered.AddRange(_items.Where(item => !order.Contains(item.Id)));
            for (var i = 0; i < ordered.Count; i++)
            {
                var current = _items.IndexOf(ordered[i]);
                if (current != i) _items.Move(current, i);
            }
        }
        var localOnly = _localOnly();
        var hidden = _hiddenPages();
        foreach (var item in _items)
        {
            var hideAllowed = item.Id is not ("hosts" or "settings");
            item.IsVisibleInNav = !item.IsFeatureHidden && !(hideAllowed && hidden.Contains(item.Id)) &&
                                  (!localOnly || item.Id is "terminal" or "settings");
        }
    }

    public IEnumerable<NavItem> Filter(string? query)
    {
        var visible = _items.Where(item => item.IsVisibleInNav);
        if (string.IsNullOrWhiteSpace(query)) return visible;
        return visible.Where(item =>
            item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    public NavItem? Find(string id) => _items.FirstOrDefault(item => item.Id == id);

    public void MarkSelected(string id)
    {
        var selected = Find(id);
        if (selected is null) return;
        foreach (var item in _items) item.IsSelected = ReferenceEquals(item, selected);
    }

    public void ResetSelection()
    {
        foreach (var item in _items) item.IsSelected = false;
    }
}
