using Attoy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Views;

/// <summary>Asks all questions of one keyboard-interactive round in a single dialog.</summary>
public partial class KbiPromptDialog : Window
{
    private readonly List<TextBox> _inputs = [];

    public KbiPromptDialog() : this("host", 22, "user", [new SshPrompt("host", 22, "user", "Password:", true, 1)], 1) { }

    public KbiPromptDialog(string host, int port, string user, IReadOnlyList<SshPrompt> prompts, int attempt)
    {
        InitializeComponent();
        HeaderText.Text = $"{user}@{host}:{port}" + (attempt > 1 ? Localization.FormatCurrent("i18n.view.prompt_attempt_suffix_format", attempt) : "");
        var instruction = prompts.Select(p => p.Instruction).FirstOrDefault(i => !string.IsNullOrWhiteSpace(i));
        if (!string.IsNullOrWhiteSpace(instruction))
        {
            InstructionText.Text = instruction;
            InstructionText.IsVisible = true;
        }
        foreach (var prompt in prompts)
        {
            var title = string.IsNullOrWhiteSpace(prompt.Title) ? prompt.Prompt : $"{prompt.Title} — {prompt.Prompt}";
            FieldsPanel.Children.Add(new TextBlock { Text = title, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            var box = new TextBox();
            if (prompt.IsSecret) box.PasswordChar = '●';
            FieldsPanel.Children.Add(box);
            _inputs.Add(box);
        }
        Opened += (_, _) =>
        {
            if (_inputs.Count > 0) _inputs[0].Focus();
        };
    }

    private void OnOk(object? sender, RoutedEventArgs e) =>
        Close((IReadOnlyList<string>)_inputs.Select(box => box.Text ?? string.Empty).ToArray());

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
