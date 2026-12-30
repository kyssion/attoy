using Avalonia.Input;

namespace Attoy.App.Services;

/// <summary>One user-visible command shared by the command palette, menus and shortcuts.</summary>
public sealed record AppCommand(
    string Id,
    string Title,
    string Subtitle,
    string Category,
    string? DefaultGesture,
    Action Execute,
    Func<bool>? CanExecute = null);

/// <summary>
/// Central registry for commands and their gestures. Feature modules register commands here
/// instead of scattering palette/menu/shortcut wiring across MainWindowViewModel.
/// </summary>
public sealed class CommandRegistry
{
    private readonly List<AppCommand> _commands = [];
    private readonly Dictionary<string, string?> _overrides = new(StringComparer.Ordinal);

    public IReadOnlyList<AppCommand> All => _commands;

    public void Register(AppCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_commands.Any(c => c.Id == command.Id)) return;
        _commands.Add(command);
    }

    public void RemoveWhere(Func<AppCommand, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _commands.RemoveAll(command => predicate(command));
    }

    public AppCommand? Find(string id) => _commands.FirstOrDefault(c => c.Id == id);

    public string? EffectiveGesture(string id)
    {
        if (_overrides.TryGetValue(id, out var overrideGesture)) return overrideGesture;
        return Find(id)?.DefaultGesture;
    }

    public void SetGestureOverride(string id, string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) _overrides.Remove(id);
        else _overrides[id] = gesture.Trim();
    }

    public bool TryExecute(string id)
    {
        var command = Find(id);
        if (command is null) return false;
        if (command.CanExecute is not null && !command.CanExecute()) return false;
        command.Execute();
        return true;
    }

    /// <summary>Find and execute the command bound to this keyboard gesture.</summary>
    public bool TryExecuteGesture(Key key, KeyModifiers modifiers)
    {
        foreach (var command in _commands)
        {
            var gesture = EffectiveGesture(command.Id);
            if (gesture is not null && Matches(gesture, key, modifiers))
            {
                if (command.CanExecute is not null && !command.CanExecute()) return false;
                command.Execute();
                return true;
            }
        }
        return false;
    }

    public static bool TryParseGesture(string? gesture, out Key key, out KeyModifiers modifiers)
    {
        key = Key.None;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(gesture)) return false;
        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        var primary = false;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= KeyModifiers.Control;
                    break;
                case "cmd":
                case "command":
                case "meta":
                case "super":
                    modifiers |= KeyModifiers.Meta;
                    break;
                case "ctrlorcmd":
                case "cmdorctrl":
                case "ctrl/cmd":
                    primary = true;
                    break;
                case "shift":
                    modifiers |= KeyModifiers.Shift;
                    break;
                case "alt":
                case "option":
                    modifiers |= KeyModifiers.Alt;
                    break;
                default:
                    return false;
            }
        }
        if (primary)
            modifiers |= OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var keyText = parts[^1];
        if (keyText.Length == 1 && char.IsDigit(keyText[0]))
            keyText = "D" + keyText;
        return Enum.TryParse(keyText, ignoreCase: true, out key) && key != Key.None;
    }

    public static bool Matches(string gesture, Key key, KeyModifiers modifiers)
    {
        if (!TryParseGesture(gesture, out var expectedKey, out var expectedModifiers)) return false;
        if (expectedKey != key) return false;
        var relevant = KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt;
        return (modifiers & relevant) == expectedModifiers;
    }
}
