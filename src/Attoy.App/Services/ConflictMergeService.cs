using System.Text;

namespace Attoy.App.Services;

public enum ConflictMergeChoice { KeepLeft, KeepRight, KeepBoth }

public sealed record ThreeWayMergeResult(string Merged, int Conflicts);

/// <summary>Resolves standard conflict markers and performs a bounded line-based three-way merge.</summary>
public static class ConflictMergeService
{
    private sealed record Hunk(int Start, int Count, IReadOnlyList<string> Lines);

    public static string Resolve(string? text, ConflictMergeChoice choice)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var marker = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>();
        var i = 0;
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

    /// <summary>Line-based three-way merge: non-overlapping local/remote edits merge; overlapping edits emit conflict markers.</summary>
    public static ThreeWayMergeResult ThreeWayMerge(string? baseline, string? local, string? remote)
    {
        var newLine = (local ?? string.Empty).Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var baseLines = SplitLines(baseline);
        var localLines = SplitLines(local);
        var remoteLines = SplitLines(remote);
        var localHunks = BuildHunks(baseLines, localLines);
        var remoteHunks = BuildHunks(baseLines, remoteLines);
        var output = new List<string>();
        var baselineIndex = 0;
        var li = 0;
        var ri = 0;
        var conflicts = 0;
        while (li < localHunks.Count || ri < remoteHunks.Count)
        {
            var nextLocalStart = li < localHunks.Count ? localHunks[li].Start : int.MaxValue;
            var nextRemoteStart = ri < remoteHunks.Count ? remoteHunks[ri].Start : int.MaxValue;
            var regionStart = Math.Min(nextLocalStart, nextRemoteStart);
            while (baselineIndex < regionStart && baselineIndex < baseLines.Length)
                output.Add(baseLines[baselineIndex++]);
            var regionEnd = regionStart;
            var localGroup = new List<Hunk>();
            var remoteGroup = new List<Hunk>();
            var progressed = true;
            while (progressed)
            {
                progressed = false;
                while (li < localHunks.Count && localHunks[li].Start <= regionEnd)
                {
                    var hunk = localHunks[li++];
                    localGroup.Add(hunk);
                    regionEnd = Math.Max(regionEnd, hunk.Start + hunk.Count);
                    progressed = true;
                }
                while (ri < remoteHunks.Count && remoteHunks[ri].Start <= regionEnd)
                {
                    var hunk = remoteHunks[ri++];
                    remoteGroup.Add(hunk);
                    regionEnd = Math.Max(regionEnd, hunk.Start + hunk.Count);
                    progressed = true;
                }
            }
            var localReplacement = ApplyHunks(baseLines, regionStart, regionEnd, localGroup);
            var remoteReplacement = ApplyHunks(baseLines, regionStart, regionEnd, remoteGroup);
            if (localReplacement.SequenceEqual(remoteReplacement))
                output.AddRange(localReplacement);
            else if (localGroup.Count == 0)
                output.AddRange(remoteReplacement);
            else if (remoteGroup.Count == 0)
                output.AddRange(localReplacement);
            else
            {
                conflicts++;
                output.Add("<<<<<<< local");
                output.AddRange(localReplacement);
                output.Add("=======");
                output.AddRange(remoteReplacement);
                output.Add(">>>>>>> remote");
            }
            baselineIndex = Math.Min(regionEnd, baseLines.Length);
        }
        while (baselineIndex < baseLines.Length) output.Add(baseLines[baselineIndex++]);
        var merged = string.Join(newLine, output);
        if ((local ?? string.Empty).EndsWith('\n')) merged += newLine;
        return new ThreeWayMergeResult(merged, conflicts);
    }

    private static List<string> ApplyHunks(string[] baseline, int regionStart, int regionEnd,
        IReadOnlyList<Hunk> hunks)
    {
        if (hunks.Count == 0) return baseline[regionStart..Math.Min(regionEnd, baseline.Length)].ToList();
        var result = new List<string>();
        var cursor = regionStart;
        foreach (var hunk in hunks.OrderBy(h => h.Start))
        {
            while (cursor < hunk.Start && cursor < baseline.Length) result.Add(baseline[cursor++]);
            result.AddRange(hunk.Lines);
            cursor = Math.Max(cursor, hunk.Start + hunk.Count);
        }
        while (cursor < regionEnd && cursor < baseline.Length) result.Add(baseline[cursor++]);
        return result;
    }

    private static List<Hunk> BuildHunks(string[] baseline, string[] changed)
    {
        var diff = TextDiffService.Compute(string.Join("\n", baseline), string.Join("\n", changed));
        var hunks = new List<Hunk>();
        if (diff.Error is not null) return hunks;
        var oldIndex = 0;
        var index = 0;
        while (index < diff.Lines.Count)
        {
            var line = diff.Lines[index];
            if (line.Kind == DiffLineKind.Equal)
            {
                oldIndex++;
                index++;
                continue;
            }
            var start = oldIndex;
            var removed = 0;
            var added = new List<string>();
            while (index < diff.Lines.Count && diff.Lines[index].Kind != DiffLineKind.Equal)
            {
                if (diff.Lines[index].Kind == DiffLineKind.Removed) { removed++; oldIndex++; }
                else added.Add(diff.Lines[index].Text);
                index++;
            }
            hunks.Add(new Hunk(start, removed, added));
        }
        return hunks;
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) Array.Resize(ref lines, lines.Length - 1);
        return lines;
    }
}
