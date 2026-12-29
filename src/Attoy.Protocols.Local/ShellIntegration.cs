using System.Text;

namespace Attoy.Protocols.Local;

/// <summary>
/// Installs Attoy's private bash/zsh startup hooks (OSC 133 prompt/command markers + OSC 7 cwd)
/// without modifying the user's shell startup files. The temp directory is removed on session close.
/// </summary>
public sealed class ShellIntegrationSetup : IDisposable
{
    private readonly string? _tempDirectory;
    private bool _disposed;

    private ShellIntegrationSetup(string? tempDirectory) => _tempDirectory = tempDirectory;

    public static ShellIntegrationSetup None { get; } = new(null);

    public static bool TryApply(LocalShellInfo shell, IReadOnlyList<string> args,
        IDictionary<string, string> environment, out LocalShellInfo updatedShell,
        out IReadOnlyList<string> updatedArgs, out ShellIntegrationSetup setup)
    {
        updatedShell = shell;
        updatedArgs = args;
        setup = None;
        var file = Path.GetFileName(shell.Path).ToLowerInvariant();
        if (file is "pwsh" or "pwsh.exe" or "powershell" or "powershell.exe")
        {
            updatedArgs = [.. args, "-NoLogo", "-NoExit", "-Command", PowerShellIntegration];
            return true;
        }
        var isBash = file is "bash" or "bash.exe";
        var isZsh = file is "zsh" or "zsh.exe";
        if (!isBash && !isZsh) return false;
        if (OperatingSystem.IsWindows() && isZsh) return false;
        try
        {
            var temp = Path.Combine(Path.GetTempPath(), "attoy-shell-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            if (isBash)
            {
                var rc = Path.Combine(temp, "bashrc");
                File.WriteAllText(rc, BashRc, new UTF8Encoding(false));
                updatedArgs = ["--rcfile", rc, "-i"];
            }
            else
            {
                var original = environment.TryGetValue("ZDOTDIR", out var existing) && !string.IsNullOrEmpty(existing)
                    ? existing
                    : Environment.GetEnvironmentVariable("HOME") ?? "~";
                environment["ATTOY_ORIG_ZDOTDIR"] = original;
                environment["ZDOTDIR"] = temp;
                File.WriteAllText(Path.Combine(temp, ".zshrc"), ZshRc, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(temp, ".zprofile"), ZshProfile, new UTF8Encoding(false));
                updatedArgs = args;
            }
            setup = new ShellIntegrationSetup(temp);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_tempDirectory is null) return;
        try { Directory.Delete(_tempDirectory, recursive: true); } catch (Exception) { }
    }

    public const string BashRc = """
        # Attoy shell integration (generated; removed when the session closes)
        if [ -f "${HOME}/.bashrc" ]; then . "${HOME}/.bashrc"; fi

        __attoy_prompt() {
          local __attoy_status=$?
          __attoy_armed=0
          printf '\033]133;D;%s\007' "$__attoy_status"
          printf '\033]133;A\007'
          printf '\033]7;file://%s%s\007' "${HOSTNAME:-localhost}" "$PWD"
          return "$__attoy_status"
        }
        _attoy_base_ps1="${PS1:-\u@\h:\w\$ }"
        PS1="\[\033]133;A\007\]${_attoy_base_ps1}\[\033]133;B\007\]"
        if [ -n "${BASH_VERSINFO:-}" ] && { [ "${BASH_VERSINFO[0]}" -gt 4 ] || { [ "${BASH_VERSINFO[0]}" -eq 4 ] && [ "${BASH_VERSINFO[1]:-0}" -ge 4 ]; }; }; then
          PS0="\[\033]133;C\007\]${PS0:-}"
          if [ -n "${PROMPT_COMMAND:-}" ]; then
            PROMPT_COMMAND="__attoy_prompt; ${PROMPT_COMMAND}"
          else
            PROMPT_COMMAND="__attoy_prompt"
          fi
        else
          __attoy_disarm() { local __attoy_status=$?; __attoy_armed=0; return "$__attoy_status"; }
          __attoy_arm() { __attoy_armed=1; }
          __attoy_debug() {
            case "${BASH_COMMAND:-}" in
              *__attoy_disarm*) return 0 ;;
            esac
            if [ "${__attoy_armed:-0}" = 1 ] && [ -z "${COMP_POINT:-}" ]; then
              __attoy_armed=0
              printf '\033]133;C\007'
            fi
          }
          _attoy_debug_file="${TMPDIR:-/tmp}/attoy-debug-trap-$$"
          trap -p DEBUG > "$_attoy_debug_file" 2>/dev/null
          _attoy_prev_debug=""
          if [ -s "$_attoy_debug_file" ]; then IFS= read -r _attoy_prev_debug < "$_attoy_debug_file"; fi
          command rm -f -- "$_attoy_debug_file"
          _attoy_user_debug=""
          if [ -n "$_attoy_prev_debug" ]; then
            eval "set -- ${_attoy_prev_debug#trap -- }"
            _attoy_user_debug="${1:-}"
          fi
          if [ -n "$_attoy_user_debug" ]; then
            trap -- "${_attoy_user_debug}
        __attoy_debug" DEBUG
          else
            trap -- '__attoy_debug' DEBUG
          fi
          unset _attoy_prev_debug _attoy_user_debug _attoy_debug_file
          _attoy_armed=0
          if [ -n "${PROMPT_COMMAND:-}" ]; then
            PROMPT_COMMAND="__attoy_disarm; __attoy_prompt; ${PROMPT_COMMAND}; __attoy_arm"
          else
            PROMPT_COMMAND="__attoy_disarm; __attoy_prompt; __attoy_arm"
          fi
        fi
        """;

    public const string PowerShellIntegration = "$global:__AttoyOriginalPrompt = $function:prompt; $global:__AttoyLastExit = 0; function global:prompt { $attoyEsc = [char]27; $attoyBel = [char]7; $attoyStatus = if ($null -ne $global:LASTEXITCODE) { $global:LASTEXITCODE } else { 0 }; $attoyUri = $null; if ($pwd.Provider.Name -eq 'FileSystem') { $attoyPath = $pwd.ProviderPath.Replace('\','/'); if ($attoyPath -match '^[A-Za-z]:') { $attoyUri = '/' + $attoyPath } elseif ($attoyPath.StartsWith('/')) { $attoyUri = $attoyPath } }; $attoyReport = \"$attoyEsc]133;D;$attoyStatus$attoyBel$attoyEsc]133;A$attoyBel\"; if ($attoyUri) { $attoyReport += \"$attoyEsc]7;file://localhost$attoyUri$attoyBel\" }; $attoyPrompt = & $global:__AttoyOriginalPrompt; return \"$attoyReport$attoyPrompt$attoyEsc]133;B$attoyBel\" }; if (Get-Command Set-PSReadLineKeyHandler -ErrorAction SilentlyContinue) { Set-PSReadLineKeyHandler -Key Enter -ScriptBlock { [Console]::Write(\"`e]133;C`a\"); [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine() } }";

    public const string ZshRc = """
        # Attoy shell integration (generated; removed when the session closes)
        __attoy_orig_zdotdir="${ATTOY_ORIG_ZDOTDIR:-$HOME}"
        if [ -f "${__attoy_orig_zdotdir}/.zshrc" ]; then
          ZDOTDIR="${__attoy_orig_zdotdir}" source "${__attoy_orig_zdotdir}/.zshrc"
        fi
        autoload -Uz add-zsh-hook 2>/dev/null

        __attoy_precmd() {
          local __attoy_status=$?
          printf '\033]133;D;%s\007' "$__attoy_status"
          printf '\033]133;A\007'
          printf '\033]7;file://%s%s\007' "${HOST:-localhost}" "$PWD"
        }
        __attoy_preexec() {
          printf '\033]133;C\007'
        }
        if typeset -f add-zsh-hook >/dev/null 2>&1; then
          add-zsh-hook precmd __attoy_precmd
          add-zsh-hook preexec __attoy_preexec
        fi
        PS1=$'%{\e]133;A\a%}'"${PS1}"$'%{\e]133;B\a%}'
        """;

    public const string ZshProfile = """
        # Attoy shell integration (generated)
        __attoy_orig_zdotdir="${ATTOY_ORIG_ZDOTDIR:-$HOME}"
        if [ -f "${__attoy_orig_zdotdir}/.zprofile" ]; then
          source "${__attoy_orig_zdotdir}/.zprofile"
        fi
        """;
}
