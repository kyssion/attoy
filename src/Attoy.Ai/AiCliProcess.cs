using System.Diagnostics;

namespace Attoy.Ai;

/// <summary>Starts CLI executables safely, including Windows npm-style .cmd/.bat shims.</summary>
internal static class AiCliProcess
{
    public static void Configure(ProcessStartInfo startInfo, string executablePath, IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows() || !IsBatchFile(executablePath))
        {
            startInfo.FileName = executablePath;
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            return;
        }
        var command = "\"" + executablePath.Replace("\"", "\"\"") + "\"" +
            (arguments.Count == 0 ? string.Empty : " " + string.Join(" ", arguments.Select(QuoteForCmd)));
        startInfo.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        startInfo.Arguments = "/d /s /c \"" + command + "\"";
    }

    public static bool IsBatchFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".bat", StringComparison.OrdinalIgnoreCase);
    }

    private static string QuoteForCmd(string argument)
    {
        if (argument.Length == 0) return "\"\"";
        var needsQuotes = argument.Any(ch => char.IsWhiteSpace(ch) ||
            ch is '&' or '|' or '<' or '>' or '^' or '(' or ')' or '%' or '!' or '"');
        if (!needsQuotes) return argument;
        return "\"" + argument.Replace("\"", "\\\"") + "\"";
    }
}
