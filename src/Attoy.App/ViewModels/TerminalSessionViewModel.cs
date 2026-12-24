using Attoy.App.Services;
using Attoy.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.ViewModels;

/// <summary>Base for pages that render an interactive terminal session.</summary>
public abstract partial class TerminalSessionViewModel : PageViewModel
{
    private readonly SynchronizationContext? _ui;

    protected TerminalSessionViewModel(TerminalPreferences? preferences = null)
    {
        _ui = SynchronizationContext.Current;
        _preferences = preferences ?? TerminalPreferences.Default;
        Engine = new TerminalEmulator(80, 24, _preferences.ScrollbackLines);
        Engine.Bell += () => BellRequested?.Invoke();
        Engine.DirectoryChanged += directory => DirectoryChanged?.Invoke(directory);
    }

    public event Action? BellRequested;
    public event Action<string>? DirectoryChanged;

    /// <summary>Optional workspace input router used for split-pane broadcast.</summary>
    public Func<TerminalSessionViewModel, byte[], Task>? InputRouter { get; set; }

    public Task SendRoutedInputAsync(byte[] data) =>
        InputRouter is { } router ? router(this, data) : SendInputAsync(data);

    public TerminalEmulator Engine { get; }

    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private TerminalColorScheme _colorScheme = TerminalSchemes.DefaultDark;
    [ObservableProperty] private TerminalPreferences _preferences;
    [ObservableProperty] private string? _customTitle;

    partial void OnPreferencesChanged(TerminalPreferences value)
    {
        Engine.SetScrollbackLimit(value.ScrollbackLines);
        NotifyRedraw();
    }

    partial void OnCustomTitleChanged(string? value) => OnPropertyChanged(nameof(Title));

    public virtual bool CanReconnect => false;
    public virtual bool CanCancel => false;
    public virtual bool NeedsCloseConfirmation => false;
    public virtual string ConnectionLog => string.Empty;
    public virtual bool CanExportDiagnostics => false;
    public virtual Task ExportDiagnosticsAsync(string path) => Task.CompletedTask;
    public virtual Task ReconnectAsync() => Task.CompletedTask;
    public virtual void CancelConnect() { }
    public virtual void ReportFontSizeChanged(double size)
    {
        if (Math.Abs(Preferences.FontSize - size) < 0.01) return;
        UserFontSizeChanged?.Invoke(size);
    }
    public event Action<double>? UserFontSizeChanged;

    /// <summary>Creates another session with the same target/settings (used by duplicate/split).</summary>
    public virtual TerminalSessionViewModel? DuplicateSession() => null;

    public void Rename(string? name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        CustomTitle = trimmed;
    }

    protected void NotifyConnectionControls()
    {
        OnPropertyChanged(nameof(CanReconnect));
        OnPropertyChanged(nameof(CanCancel));
    }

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
        var responses = Engine.TakeResponses();
        if (responses.Length > 0) _ = SendInputAsync(responses);
        NotifyRedraw();
    }

    protected void NotifyRedraw() => RedrawRequested?.Invoke();
}
