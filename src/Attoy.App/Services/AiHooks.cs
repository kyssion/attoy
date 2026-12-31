using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.Core.Settings;

namespace Attoy.App.Services;

public sealed record AiHookDefinition(string Event, string Command, bool Enabled = true);

/// <summary>Runs user-configured local lifecycle hook commands for AI runs/tool events.</summary>
public sealed class AiHookDispatcher
{
    public const int MaxHooks = 16;
    public const int MaxCommandLength = 2000;
    public static readonly IReadOnlyList<string> EventNames =
    [
        "run_started", "run_completed", "run_failed", "run_cancelled",
        "tool_requested", "tool_approved", "tool_denied", "tool_completed", "tool_failed", "*",
    ];

    private readonly SettingsService? _settings;
    public Func<AiHookDefinition, string, string?, Task>? Runner { get; set; }
    public string LastError { get; private set; } = string.Empty;

    public AiHookDispatcher(SettingsService? settings = null) => _settings = settings;

    public static IReadOnlyList<AiHookDefinition> Parse(string? json, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var list = JsonSerializer.Deserialize<List<AiHookDefinition>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) ?? [];
            var clean = new List<AiHookDefinition>();
            foreach (var item in list)
            {
                var eventName = (item.Event ?? string.Empty).Trim().ToLowerInvariant();
                var command = (item.Command ?? string.Empty).Trim();
                if (!EventNames.Contains(eventName, StringComparer.OrdinalIgnoreCase)) { error = Localization.FormatCurrent("i18n.service.ai_hooks.unsupported_event", item.Event); return []; }
                if (command.Length is 0 or > MaxCommandLength || command.Any(char.IsControl))
                {
                    error = Localization.TCurrent("i18n.service.ai_hooks.command_invalid");
                    return [];
                }
                clean.Add(new AiHookDefinition(eventName, command, item.Enabled));
                if (clean.Count > MaxHooks) { error = Localization.FormatCurrent("i18n.service.ai_hooks.too_many", MaxHooks); return []; }
            }
            return clean;
        }
        catch (JsonException ex)
        {
            error = Localization.FormatCurrent("i18n.service.ai_hooks.json_invalid", ex.Message);
            return [];
        }
    }

    public static string Format(IEnumerable<AiHookDefinition> hooks) =>
        JsonSerializer.Serialize(hooks.ToList(), new JsonSerializerOptions { WriteIndented = true });

    public async Task RunAsync(string eventName, string? toolName = null, bool? success = null, string? detail = null, CancellationToken cancellationToken = default)
    {
        var json = _settings?.GetString("ai_lifecycle_hooks") ?? "[]";
        var hooks = Parse(json, out var error);
        if (error.Length > 0) { LastError = error; return; }
        var selected = hooks.Where(hook => hook.Enabled &&
            (hook.Event == "*" || string.Equals(hook.Event, eventName, StringComparison.OrdinalIgnoreCase))).Take(MaxHooks).ToList();
        if (selected.Count == 0) return;
        var payload = JsonSerializer.Serialize(new
        {
            hookEvent = eventName,
            tool = toolName ?? string.Empty,
            success,
            detail = AiContextSanitizer.Sanitize(detail ?? string.Empty),
            timestamp = DateTimeOffset.UtcNow.ToString("O"),
        });
        foreach (var hook in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Runner is { } runner)
            {
                await runner(hook, eventName, payload);
                continue;
            }
            await RunProcessAsync(hook, eventName, toolName, payload);
        }
    }

    private async Task RunProcessAsync(AiHookDefinition hook, string eventName, string? toolName, string payload)
    {
        Process? process = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (OperatingSystem.IsWindows())
            {
                psi.FileName = "powershell.exe";
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(hook.Command);
            }
            else
            {
                psi.FileName = "/bin/sh";
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(hook.Command);
            }
            psi.Environment["ATTOY_AI_HOOK_EVENT"] = eventName;
            psi.Environment["ATTOY_AI_HOOK_TOOL"] = toolName ?? string.Empty;
            process = Process.Start(psi);
            if (process is null) return;
            await process.StandardInput.WriteAsync(payload);
            process.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                LastError = Localization.FormatCurrent("i18n.service.ai_hooks.timeout", eventName);
                return;
            }
            _ = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0) LastError = Localization.FormatCurrent("i18n.service.ai_hooks.exit_code", process.ExitCode, AppLog.Redact(stderr.Trim()));
            else LastError = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            LastError = Localization.FormatCurrent("i18n.service.ai_hooks.failed", ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }
}
