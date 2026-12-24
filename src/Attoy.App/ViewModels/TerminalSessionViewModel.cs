using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.ViewModels;

/// <summary>Base for pages that render an interactive terminal session.</summary>
public abstract partial class TerminalSessionViewModel : PageViewModel
{
    private readonly SynchronizationContext? _ui;

    protected TerminalSessionViewModel()
    {
        _ui = SynchronizationContext.Current;
        Engine = new TerminalEmulator(80, 24, 5000);
    }

    public TerminalEmulator Engine { get; }

    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;

    /// <summary>Raised on the UI thread after output was fed into the emulator.</summary>
    public event Action? RedrawRequested;

    public abstract Task StartAsync();
    public abstract Task SendInputAsync(byte[] data);
    public abstract void Resize(int columns, int rows);
    public abstract void Close();

    protected void Post(Action action)
    {
        if (_ui is null) action();
        else _ui.Post(_ => action(), null);
    }

    protected void FeedAndRedraw(byte[] chunk)
    {
        Engine.Feed(chunk);
        NotifyRedraw();
    }

    protected void NotifyRedraw() => RedrawRequested?.Invoke();
}
