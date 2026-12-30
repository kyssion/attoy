using System.Diagnostics;
using System.Text;
using Attoy.App.Controls;
using Attoy.App.Services;
using Attoy.Terminal;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TerminalEmulator = Attoy.Terminal.TerminalEmulator;

namespace Attoy.App.Views;

/// <summary>Safe asciicast replay window: feeds recorded output into an emulator only, never executes anything.</summary>
public sealed class TerminalReplayWindow : Window
{
    private readonly AsciicastRecording _recording;
    private readonly TerminalControl _terminal = new();
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private TerminalEmulator _emulator;
    private int _index;
    private bool _playing;
    private double _pausedAt;

    public TerminalReplayWindow(AsciicastRecording recording)
    {
        _recording = recording;
        Title = Localization.FormatCurrent("replay.title_format", "终端录制回放 · {0}", string.IsNullOrWhiteSpace(recording.Title) ? Localization.TCurrent("replay.unnamed", "未命名") : recording.Title);
        Width = 900;
        Height = 600;
        MinWidth = 480;
        MinHeight = 320;
        _emulator = new TerminalEmulator(recording.Width, recording.Height, scrollbackLimit: 5000);
        _terminal.Terminal = _emulator;
        _terminal.ColorScheme = TerminalSchemes.DefaultDark;
        _terminal.InputCompatibilityEnabled = false;

        var playPause = new Button { Content = Localization.TCurrent("replay.play_pause", "播放 / 暂停") };
        playPause.Click += (_, _) => TogglePlay();
        var restart = new Button { Content = Localization.TCurrent("replay.restart", "从头播放") };
        restart.Click += (_, _) => Restart();
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(8, 6),
            Children =
            {
                playPause,
                restart,
                _status,
            },
        };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_terminal);
        Content = root;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Tick();
        Opened += (_, _) => { _terminal.Focus(); TogglePlay(); };
        Closed += (_, _) => _timer.Stop();
        UpdateStatus();
    }

    private void TogglePlay()
    {
        if (_playing)
        {
            _pausedAt = CurrentTime;
            _clock.Stop();
            _timer.Stop();
            _playing = false;
        }
        else
        {
            if (_index >= _recording.Events.Count) return;
            _clock.Restart();
            // Restart from paused position by adjusting a start offset via _startOffset.
            _startOffset = _pausedAt;
            _timer.Start();
            _playing = true;
        }
        UpdateStatus();
    }

    private double _startOffset;
    private double CurrentTime => _playing ? _startOffset + _clock.Elapsed.TotalSeconds : _pausedAt;

    private void Restart()
    {
        _timer.Stop();
        _playing = false;
        _pausedAt = 0;
        _startOffset = 0;
        _index = 0;
        _clock.Reset();
        _emulator = new TerminalEmulator(_recording.Width, _recording.Height, scrollbackLimit: 5000);
        _terminal.Terminal = _emulator;
        UpdateStatus();
        TogglePlay();
    }

    private void Tick()
    {
        var now = _startOffset + _clock.Elapsed.TotalSeconds;
        while (_index < _recording.Events.Count && _recording.Events[_index].Time <= now)
        {
            var ev = _recording.Events[_index++];
            if (ev.Type == "o")
            {
                _emulator.Feed(Encoding.UTF8.GetBytes(ev.Data));
                _terminal.NotifyOutput();
            }
            else if (ev.Type == "r")
            {
                var parts = ev.Data.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out var cols) && int.TryParse(parts[1], out var rows))
                    _emulator.Resize(Math.Clamp(cols, 1, 500), Math.Clamp(rows, 1, 300));
            }
        }
        UpdateStatus();
        if (_index >= _recording.Events.Count)
        {
            _pausedAt = CurrentTime;
            _timer.Stop();
            _clock.Stop();
            _playing = false;
            UpdateStatus();
        }
    }

    private void UpdateStatus()
    {
        var time = Math.Min(CurrentTime, _recording.Duration);
        _status.Text = $"{time:0.0}s / {_recording.Duration:0.0}s · {_recording.Width}×{_recording.Height} · {(_playing ? Localization.TCurrent("replay.playing", "播放中") : _index >= _recording.Events.Count ? Localization.TCurrent("replay.finished", "已结束") : Localization.TCurrent("replay.paused", "已暂停"))}";
    }
}
