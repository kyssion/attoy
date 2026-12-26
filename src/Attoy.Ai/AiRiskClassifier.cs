using System.Text.RegularExpressions;

namespace Attoy.Ai;

public enum AiRiskLevel
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Conservative shell-command risk classification used by the AI approval gate.</summary>
public static partial class AiRiskClassifier
{
    private static readonly string[] CriticalPatterns =
    [
        "rm -rf /*", "rm -fr /*", "mkfs", "dd if=", "of=/dev/", "shutdown", "reboot", "poweroff",
        "halt", "init 0", "chmod -r 777 /", "chown -r", "iptables -f", "> /dev/sd", "fork bomb",
    ];

    public static AiRiskLevel ClassifyCommand(string? command)
    {
        var text = (command ?? string.Empty).Trim();
        if (text.Length == 0) return AiRiskLevel.Low;
        var lower = text.ToLowerInvariant();
        if (CriticalPatterns.Any(p => lower.Contains(p)) || lower.Contains(":(){ :|:& };:"))
            return AiRiskLevel.Critical;
        var risk = AiRiskLevel.Low;
        foreach (var segment in SplitSegments(lower))
        {
            risk = Max(risk, ClassifySegment(segment));
            if (risk == AiRiskLevel.Critical) return risk;
        }
        return risk;
    }

    private static AiRiskLevel ClassifySegment(string segment)
    {
        var words = segment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return AiRiskLevel.Low;
        var program = words[0];
        if (program is "sudo" or "su" or "doas")
        {
            var inner = string.Join(' ', words.Skip(1));
            return inner.Length > 0 ? Max(AiRiskLevel.High, ClassifyCommand(inner)) : AiRiskLevel.High;
        }
        if (program == "rm")
        {
            if (words.Any(w => w is "-rf" or "-fr" or "-r" or "-f" || (w.StartsWith('-') && w.Contains('r') && w.Contains('f'))))
                return words.Any(w => w == "/" || w == "/*" || w.EndsWith(" /")) ? AiRiskLevel.Critical : AiRiskLevel.High;
            return AiRiskLevel.High;
        }
        if (program is "chmod" or "chown" or "chgrp" or "kill" or "pkill" or "killall" or "truncate" or "shred")
            return AiRiskLevel.High;
        if (program == "systemctl" && words.Length > 1 && words[1] is "stop" or "restart" or "disable" or "mask")
            return AiRiskLevel.High;
        if (program == "docker" && words.Length > 1 && words[1] is "rm" or "rmi" or "system" or "volume")
            return AiRiskLevel.High;
        if (program == "git" && words.Length > 1 && words[1] is "reset" or "clean" or "push" && words.Any(w => w is "--hard" or "-f" or "--force"))
            return AiRiskLevel.High;
        if (program is "mv" or "cp" or "tee" or "sed" && words.Any(w => w is "-i" or "--in-place"))
            return AiRiskLevel.Medium;
        if (program is "mkdir" or "touch" or "apt" or "apt-get" or "yum" or "dnf" or "pip" or "pip3" or "npm" or "cargo" or "go" or "make" or "dotnet")
            return AiRiskLevel.Medium;
        if (program == "docker" && words.Length > 1 && words[1] is "run" or "exec" or "stop" or "restart" or "pull" or "build")
            return AiRiskLevel.Medium;
        if (program == "kubectl" && words.Length > 1 && words[1] is "apply" or "delete" or "scale" or "edit" or "patch")
            return words[1] == "delete" ? AiRiskLevel.High : AiRiskLevel.Medium;
        if (segment.Contains(" > ") || segment.Contains(">>") || segment.Contains(" | tee"))
            return AiRiskLevel.Medium;
        if (program is "ls" or "cat" or "head" or "tail" or "grep" or "find" or "ps" or "top" or "df" or "du" or "free" or "uname" or "whoami" or "pwd" or "echo" or "wc" or "stat" or "date" or "hostname" or "id" or "env" or "ss" or "netstat" or "ip" or "journalctl" or "less" or "file" or "which" or "command")
            return AiRiskLevel.Low;
        if (program == "git" && words.Length > 1 && words[1] is "status" or "log" or "diff" or "show" or "branch" or "remote")
            return AiRiskLevel.Low;
        if (program == "docker" && words.Length > 1 && words[1] is "ps" or "logs" or "images" or "inspect" or "version")
            return AiRiskLevel.Low;
        if (program == "kubectl" && words.Length > 1 && words[1] is "get" or "describe" or "logs" or "version")
            return AiRiskLevel.Low;
        if (program == "systemctl" && words.Length > 1 && words[1] == "status")
            return AiRiskLevel.Low;
        return AiRiskLevel.Medium;
    }

    private static IEnumerable<string> SplitSegments(string command) =>
        Regex.Split(command, @"(?:&&|\|\||;|\||\n)");

    public static AiRiskLevel ClassifyTool(string toolName) => toolName switch
    {
        "sftp_read" or "sftp_list" or "host_query" or "settings_search" or "note_query" or "terminal_read" => AiRiskLevel.Low,
        "sftp_write" or "sftp_remove" or "note_edit" or "forward_create" or "forward_update" or "settings_set" => AiRiskLevel.Medium,
        "forward_remove" => AiRiskLevel.High,
        "host_edit" or "forward_remove" or "desktop_act" => AiRiskLevel.High,
        "terminal_exec" => AiRiskLevel.High,
        _ => AiRiskLevel.Medium,
    };

    private static AiRiskLevel Max(AiRiskLevel a, AiRiskLevel b) => (AiRiskLevel)Math.Max((int)a, (int)b);
}
