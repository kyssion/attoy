using System.Text;

namespace Attoy.Protocols.Ssh;

/// <summary>
/// Starts the remote user's login shell through a private POSIX wrapper that installs
/// OSC 133 prompt/command markers and OSC 7 cwd reporting for Bash and Zsh without
/// modifying the user's startup files. Unsupported shells fall back to a plain login shell.
/// </summary>
public static class RemoteShellIntegration
{
    public static string BuildCommand() => "sh -c " + PosixQuote(WrapperScript);

    /// <summary>Starts a remote Windows PowerShell session with OSC 133 markers (used when POSIX probe fails).</summary>
    public static string BuildPowerShellCommand() =>
        "powershell -NoLogo -NoExit -Command \"" + PowerShellScript.Replace("\"", "\\\"") + "\"";

    public const string PowerShellScript =
        "$global:__AttoyOriginalPrompt = $function:prompt; function global:prompt { $e=[char]27; $b=[char]7; $s=if ($null -ne $global:LASTEXITCODE) { $global:LASTEXITCODE } else { 0 }; $p=& $global:__AttoyOriginalPrompt; $u=$pwd.ProviderPath.Replace('\\','/'); if ($u -match '^[A-Za-z]:') { $u='/'+$u }; return \"$e]133;D;$s$b$e]133;A$b$e]7;file://localhost$u$b$p$e]133;B$b\" }; if (Get-Command Set-PSReadLineKeyHandler -ErrorAction SilentlyContinue) { Set-PSReadLineKeyHandler -Key Enter -ScriptBlock { [Console]::Write(\"`e]133;C`a\"); [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine() } }";

    private static string PosixQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private const string WrapperScript = """
        if [ -z "${PATH:-}" ]; then PATH=/usr/local/bin:/usr/bin:/bin; export PATH; fi
        _atto_shell=$(command -v getent >/dev/null 2>&1 && getent passwd "$(id -u)" 2>/dev/null | cut -d: -f7 || true)
        if [ -z "$_atto_shell" ] && [ -x /usr/bin/dscl ]; then
          _atto_shell=$(/usr/bin/dscl . -read "/Users/$(/usr/bin/id -un)" UserShell 2>/dev/null | /usr/bin/awk '{print $2}')
        fi
        [ -x "$_atto_shell" ] || _atto_shell=${SHELL:-}
        [ -x "$_atto_shell" ] || _atto_shell=/bin/sh
        case ${_atto_shell##*/} in
          bash)
            _atto_dir=$(mktemp -d "${TMPDIR:-/tmp}/attoy-shell.XXXXXXXX") || exec "$_atto_shell" -l
            umask 077
            cat > "$_atto_dir/bashrc" <<'ATTOY_BASH_RC'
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
        if [ -n "${ATTOY_SHELL_DIR:-}" ]; then command rm -rf -- "$ATTOY_SHELL_DIR"; unset ATTOY_SHELL_DIR; fi
        ATTOY_BASH_RC
            ATTOY_SHELL_DIR=$_atto_dir
            export ATTOY_SHELL_DIR
            exec "$_atto_shell" --rcfile "$_atto_dir/bashrc" -i
            ;;
          zsh)
            _atto_dir=$(mktemp -d "${TMPDIR:-/tmp}/attoy-shell.XXXXXXXX") || exec "$_atto_shell" -l
            umask 077
            cat > "$_atto_dir/.zshenv" <<'ATTOY_ZSH_ENV'
        _atto_user_zdotdir="${ATTOY_ORIG_ZDOTDIR:-$HOME}"
        if [ -r "$_atto_user_zdotdir/.zshenv" ]; then
          ZDOTDIR=$_atto_user_zdotdir
          source "$_atto_user_zdotdir/.zshenv"
          ZDOTDIR=$ATTOY_SHELL_DIR
        fi
        ATTOY_ZSH_ENV
            cat > "$_atto_dir/.zprofile" <<'ATTOY_ZSH_PROFILE'
        _atto_user_zdotdir="${ATTOY_ORIG_ZDOTDIR:-$HOME}"
        if [ -r "$_atto_user_zdotdir/.zprofile" ]; then
          ZDOTDIR=$_atto_user_zdotdir
          source "$_atto_user_zdotdir/.zprofile"
          ZDOTDIR=$ATTOY_SHELL_DIR
        fi
        ATTOY_ZSH_PROFILE
            cat > "$_atto_dir/.zshrc" <<'ATTOY_ZSH_RC'
        _atto_user_zdotdir="${ATTOY_ORIG_ZDOTDIR:-$HOME}"
        if [ "${HISTFILE:-}" = "$ATTOY_SHELL_DIR/.zsh_history" ]; then HISTFILE="$_atto_user_zdotdir/.zsh_history"; fi
        if [ -r "$_atto_user_zdotdir/.zshrc" ]; then
          ZDOTDIR=$_atto_user_zdotdir
          source "$_atto_user_zdotdir/.zshrc"
          ZDOTDIR=$ATTOY_SHELL_DIR
        fi
        autoload -Uz add-zsh-hook 2>/dev/null
        __attoy_precmd() {
          local __attoy_status=$?
          printf '\033]133;D;%s\007' "$__attoy_status"
          printf '\033]133;A\007'
          printf '\033]7;file://%s%s\007' "${HOST:-localhost}" "$PWD"
        }
        __attoy_preexec() { printf '\033]133;C\007'; }
        if typeset -f add-zsh-hook >/dev/null 2>&1; then
          add-zsh-hook precmd __attoy_precmd
          add-zsh-hook preexec __attoy_preexec
        fi
        PS1=$'%{\e]133;A\a%}'"${PS1}"$'%{\e]133;B\a%}'
        ZDOTDIR=$_atto_user_zdotdir
        if [ -n "${ATTOY_SHELL_DIR:-}" ]; then command rm -rf -- "$ATTOY_SHELL_DIR"; unset ATTOY_SHELL_DIR; fi
        unset _atto_user_zdotdir
        ATTOY_ZSH_RC
            ATTOY_ORIG_ZDOTDIR=${ZDOTDIR:-$HOME}
            ATTOY_SHELL_DIR=$_atto_dir
            export ATTOY_ORIG_ZDOTDIR ATTOY_SHELL_DIR
            ZDOTDIR=$_atto_dir
            export ZDOTDIR
            exec "$_atto_shell" -l
            ;;
          *)
            exec "$_atto_shell" -l
            ;;
        esac
        """;

    public static string ScriptForTests => WrapperScript;
}
