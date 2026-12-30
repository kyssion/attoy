using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Attoy.App.Services;

/// <summary>Centralizes local file/folder picker options and error handling across views.</summary>
public static class AppFileDialogService
{
    public static FilePickerFileType FileType(string name, params string[] patterns) =>
        new(name) { Patterns = patterns.ToList() };

    public static async Task<string?> PickOpenFileAsync(TopLevel? top, string title, bool allowMultiple = false,
        IReadOnlyList<FilePickerFileType>? filters = null, CancellationToken cancellationToken = default)
    {
        if (top?.StorageProvider is not { CanOpen: true } storage) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            FileTypeFilter = filters,
        }).WaitAsync(cancellationToken);
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> PickSaveFileAsync(TopLevel? top, string title, string suggestedFileName,
        string? defaultExtension = null, IReadOnlyList<FilePickerFileType>? filters = null,
        bool showOverwritePrompt = true, CancellationToken cancellationToken = default)
    {
        if (top?.StorageProvider is not { CanSave: true } storage) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = defaultExtension,
            FileTypeChoices = filters,
            ShowOverwritePrompt = showOverwritePrompt,
        }).WaitAsync(cancellationToken);
        return file?.TryGetLocalPath();
    }

    public static async Task<string?> PickFolderAsync(TopLevel? top, string title, CancellationToken cancellationToken = default)
    {
        if (top?.StorageProvider is not { CanPickFolder: true } storage) return null;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        }).WaitAsync(cancellationToken);
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<IReadOnlyList<string>> PickOpenFilesAsync(TopLevel? top, string title,
        IReadOnlyList<FilePickerFileType>? filters = null, CancellationToken cancellationToken = default)
    {
        if (top?.StorageProvider is not { CanOpen: true } storage) return [];
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter = filters,
        }).WaitAsync(cancellationToken);
        return files.Select(file => file.TryGetLocalPath()).Where(path => !string.IsNullOrWhiteSpace(path)).Cast<string>().ToList();
    }
}
