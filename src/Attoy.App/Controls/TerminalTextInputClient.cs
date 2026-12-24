using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;

namespace Attoy.App.Controls;

/// <summary>
/// Avalonia text input method client for the self-drawn terminal: reports the caret
/// rectangle for candidate window placement and accepts preedit composition text.
/// </summary>
public sealed class TerminalTextInputClient : TextInputMethodClient
{
    private readonly TerminalControl _owner;

    public TerminalTextInputClient(TerminalControl owner) => _owner = owner;

    public override Visual TextViewVisual => _owner;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => false;
    public override string SurroundingText => string.Empty;
    public override Rect CursorRectangle => _owner.GetImeCursorRect();
    public override TextSelection Selection { get => default; set { } }

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorOffset)
    {
        _owner.SetPreeditText(preeditText ?? string.Empty, cursorOffset);
    }

    public override void ExecuteContextMenuAction(ContextMenuAction action) { }

    /// <summary>Raised when the terminal caret or layout moves so the platform can reposition candidates.</summary>
    public void NotifyCursorRectangleChanged() => RaiseCursorRectangleChanged();
}
