using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.App.ViewModels;

public sealed class FileDiffViewModel
{
    public FileDiffViewModel(DiffResult result, string fileName)
    {
        ArgumentNullException.ThrowIfNull(result);
        Lines = result.Lines;
        Title = "差异 · " + fileName;
        Summary = $"新增 {result.Added} 行 · 删除 {result.Removed} 行 · 共 {Lines.Count} 行";
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<DiffLine> Lines { get; }
    public bool HasLines => Lines.Count > 0;
}
