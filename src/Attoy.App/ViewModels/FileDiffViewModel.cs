using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.App.ViewModels;

public sealed class FileDiffViewModel
{
    public FileDiffViewModel(DiffResult result, string fileName)
    {
        ArgumentNullException.ThrowIfNull(result);
        Lines = result.Lines;
        Title = Localization.FormatCurrent("i18n.vm.file_diff.title_format", fileName);
        Summary = Localization.FormatCurrent("i18n.vm.file_diff.summary_format", result.Added, result.Removed, Lines.Count);
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<DiffLine> Lines { get; }
    public bool HasLines => Lines.Count > 0;
}
