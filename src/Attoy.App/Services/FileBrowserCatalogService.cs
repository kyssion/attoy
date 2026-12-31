using Attoy.App.ViewModels;
using Attoy.Remote;

namespace Attoy.App.Services;

/// <summary>Pure catalog helpers for file browsers: built-in places, breadcrumbs, sorting and filtering.</summary>
public static class FileBrowserCatalogService
{
    public static IReadOnlyList<FilePlaceItem> BuiltInPlaces(IFileBackend backend)
    {
        var list = new List<FilePlaceItem>();
        if (backend.IsRemote)
        {
            list.Add(new FilePlaceItem(Localization.TCurrent("i18n.service.file_browser.home_tilde"), ".", false));
            list.Add(new FilePlaceItem(Localization.TCurrent("i18n.service.file_browser.root_slash"), "/", false));
            return list;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        void AddLocal(string label, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                list.Add(new FilePlaceItem(label, backend.Normalize(path), false));
        }
        AddLocal(Localization.TCurrent("i18n.service.file_browser.home"), home);
        AddLocal(Localization.TCurrent("i18n.service.file_browser.desktop"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddLocal(Localization.TCurrent("i18n.service.file_browser.downloads"), string.IsNullOrWhiteSpace(home) ? string.Empty : Path.Combine(home, "Downloads"));
        AddLocal(Localization.TCurrent("i18n.service.file_browser.documents"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddLocal(Localization.TCurrent("i18n.service.file_browser.pictures"), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddLocal(Localization.TCurrent("i18n.service.file_browser.music"), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        AddLocal(Localization.TCurrent("i18n.service.file_browser.videos"), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        var root = string.IsNullOrWhiteSpace(home) ? string.Empty : Path.GetPathRoot(home) ?? string.Empty;
        AddLocal(string.IsNullOrEmpty(root) ? Localization.TCurrent("i18n.service.file_browser.root") : Localization.FormatCurrent("i18n.service.file_browser.root_with_path", root), root);
        return list;
    }

    public static IReadOnlyList<FileBreadcrumb> BuildBreadcrumbs(string? path, bool isRemote)
    {
        var breadcrumbs = new List<FileBreadcrumb>();
        if (string.IsNullOrEmpty(path)) return breadcrumbs;
        if (isRemote)
        {
            if (path == ".") { breadcrumbs.Add(new FileBreadcrumb("~", ".")); return breadcrumbs; }
            if (path == "/") { breadcrumbs.Add(new FileBreadcrumb("/", "/")); return breadcrumbs; }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!path.StartsWith('/'))
            {
                breadcrumbs.Add(new FileBreadcrumb("~", "."));
                var relative = string.Empty;
                foreach (var part in parts)
                {
                    relative = relative.Length == 0 ? part : relative + "/" + part;
                    breadcrumbs.Add(new FileBreadcrumb(part, relative));
                }
                return breadcrumbs;
            }
            breadcrumbs.Add(new FileBreadcrumb("/", "/"));
            var absolute = string.Empty;
            foreach (var part in parts)
            {
                absolute += "/" + part;
                breadcrumbs.Add(new FileBreadcrumb(part, absolute));
            }
            return breadcrumbs;
        }
        var root = Path.GetPathRoot(path) ?? string.Empty;
        if (root.Length == 0)
        {
            breadcrumbs.Add(new FileBreadcrumb(path, path));
            return breadcrumbs;
        }
        breadcrumbs.Add(new FileBreadcrumb(root, root));
        var rest = path[root.Length..];
        var local = root;
        foreach (var part in rest.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            local = Path.Combine(local, part);
            breadcrumbs.Add(new FileBreadcrumb(part, local));
        }
        return breadcrumbs;
    }

    public static IReadOnlyList<FileEntry> Organize(IEnumerable<FileEntry> entries, FileSortMode sortMode, bool sortDescending)
    {
        var candidates = entries
            .Where(entry => entry.Kind != FileEntryKind.Directory || entry.Name is not ("." or ".."))
            .ToList();
        IOrderedEnumerable<FileEntry> Order(IEnumerable<FileEntry> source) => sortMode switch
        {
            FileSortMode.Size => sortDescending
                ? source.OrderByDescending(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : source.OrderBy(entry => entry.Size).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            FileSortMode.Modified => sortDescending
                ? source.OrderByDescending(entry => entry.Modified ?? DateTimeOffset.MinValue).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : source.OrderBy(entry => entry.Modified ?? DateTimeOffset.MinValue).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            _ => sortDescending
                ? source.OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                : source.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
        };
        return Order(candidates.Where(e => e.Kind == FileEntryKind.Directory))
            .Concat(Order(candidates.Where(e => e.Kind != FileEntryKind.Directory)))
            .ToList();
    }

    public static bool IsVisible(FileEntryItem item, string? searchQuery, bool showHidden)
    {
        if (!showHidden && item.Name.StartsWith('.')) return false;
        var query = (searchQuery ?? string.Empty).Trim();
        if (query.Length == 0) return true;
        return item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.Permissions.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
