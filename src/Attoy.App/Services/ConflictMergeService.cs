namespace Attoy.App.Services;

public enum ConflictMergeChoice { KeepLeft, KeepRight, KeepBoth }

/// <summary>Resolves standard conflict markers (&lt;&lt;&lt;&lt;&lt;&lt;&lt; / ======= / &gt;&gt;&gt;&gt;&gt;&gt;&gt;) line by line.</summary>
public static class ConflictMergeService
{
    public static string Resolve(string? text, ConflictMergeChoice choice)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var marker = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>();
        var i = 0;
        var markers = 0;
        while (i < lines.Length)
        {
            if (lines[i].StartsWith("<<<<<<<", StringComparison.Ordinal))
            {
                var endBase = -1;
                var endRight = -1;
                for (var j = i + 1; j < lines.Length; j++)
                {
                    if (endBase < 0 && lines[j] == "=======") endBase = j;
                    else if (endBase >= 0 && lines[j].StartsWith(">>>>>>>", StringComparison.Ordinal)) { endRight = j; break; }
                }
                if (endBase > i && endRight > endBase)
                {
                    markers++;
                    var left = lines[(i + 1)..endBase];
                    var right = lines[(endBase + 1)..endRight];
                    switch (choice)
                    {
                        case ConflictMergeChoice.KeepLeft: output.AddRange(left); break;
                        case ConflictMergeChoice.KeepRight: output.AddRange(right); break;
                        default: output.AddRange(left); output.AddRange(right); break;
                    }
                    i = endRight + 1;
                    continue;
                }
            }
            output.Add(lines[i++]);
        }
        var result = string.Join("\n", output);
        return text.Contains("\r\n", StringComparison.Ordinal) ? result.Replace("\n", "\r\n") : result;
    }

    public static bool HasConflicts(string? text) =>
        !string.IsNullOrEmpty(text) && text.Contains("<<<<<<<", StringComparison.Ordinal) && text.Contains(">>>>>>>", StringComparison.Ordinal);
}
