using CommunityToolkit.Mvvm.ComponentModel;

namespace Attoy.App.ViewModels;

/// <summary>Base class for pages shown in the main workspace.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
}

public sealed class PlaceholderPageViewModel : PageViewModel
{
    public PlaceholderPageViewModel(string title, string subtitle, string? note = null)
    {
        Title = title;
        Subtitle = subtitle;
        Note = note ?? "此页面将按迁移路线图后续阶段接入。";
    }

    public override string Title { get; }
    public override string Subtitle { get; }
    public string Note { get; }
}
