using System.Text;
using Attoy.Core.I18n;

namespace Attoy.Notes;

/// <summary>
/// Ancestor-chain note merge: fast-forwards when one side descends from the other, performs a
/// bounded line-based three-way merge for concurrent edits, and preserves both sides via a
/// conflict-copy note when overlapping changes or metadata conflicts cannot be merged.
/// </summary>
public static class NoteMergeService
{
    private sealed record Snapshot(
        string Id,
        string ParentId,
        string Title,
        string Content,
        string FolderId,
        IReadOnlyList<string> Tags,
        IReadOnlyList<string> HostIds,
        IReadOnlyList<string> HostGroups,
        bool IsPinned);

    private sealed record Hunk(int Start, int Count, IReadOnlyList<string> Lines);

    private sealed record MergeResult(string Text, int Conflicts);

    public static NoteMergeResult Merge(
        Note local, Note remote,
        IReadOnlyList<NoteRevision>? localRevisions, IReadOnlyList<NoteRevision>? remoteRevisions)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);
        if (SameNote(local, remote))
            return new NoteMergeResult(local, null, 0, []);

        var revisionMap = BuildRevisionMap(local, localRevisions);
        foreach (var pair in BuildRevisionMap(remote, remoteRevisions)) revisionMap.TryAdd(pair.Key, pair.Value);
        var localChain = BuildChain(SnapshotOf(local), revisionMap);
        var remoteChain = BuildChain(SnapshotOf(remote), revisionMap);
        var remoteIds = remoteChain.Select(node => node.Id).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        Snapshot? ancestor = null;
        foreach (var node in localChain)
        {
            if (node.Id.Length == 0 || !remoteIds.Contains(node.Id)) continue;
            ancestor = node;
            break;
        }

        if (ancestor is not null)
        {
            if (SameSnapshot(ancestor, SnapshotOf(local)))
                return new NoteMergeResult(ApplyRemoteIdentity(local, remote), null, 0, []);
            if (SameSnapshot(ancestor, SnapshotOf(remote)))
                return new NoteMergeResult(local, null, 0, []);
        }

        var conflicts = 0;
        var messages = new List<string>();
        string MergeText(string localValue, string remoteValue, string? baseValue, string field)
        {
            if (string.Equals(localValue, remoteValue, StringComparison.Ordinal)) return localValue;
            if (ancestor is not null && string.Equals(localValue, baseValue, StringComparison.Ordinal)) return remoteValue;
            if (ancestor is not null && string.Equals(remoteValue, baseValue, StringComparison.Ordinal)) return localValue;
            conflicts++;
            messages.Add(Localization.FormatCurrent("i18n.notes.merge_conflict_field_format", field));
            return localValue;
        }

        var title = MergeText(local.Title, remote.Title, ancestor?.Title, Localization.TCurrent("i18n.notes.merge_field_title"));
        var folderId = MergeText(local.FolderId, remote.FolderId, ancestor?.FolderId, Localization.TCurrent("i18n.notes.merge_field_folder"));
        var pinned = local.IsPinned == remote.IsPinned
            ? local.IsPinned
            : ancestor is not null && local.IsPinned == ancestor.IsPinned ? remote.IsPinned
            : ancestor is not null && remote.IsPinned == ancestor.IsPinned ? local.IsPinned
            : ConflictValue(local.IsPinned, remote.IsPinned, Localization.TCurrent("i18n.notes.merge_field_pin"));
        IReadOnlyList<string> tags = MergeList(local.Tags, remote.Tags, ancestor?.Tags, Localization.TCurrent("i18n.notes.merge_field_tags"));
        IReadOnlyList<string> hostIds = MergeList(local.HostIds, remote.HostIds, ancestor?.HostIds, Localization.TCurrent("i18n.notes.merge_field_hosts"));
        IReadOnlyList<string> hostGroups = MergeList(local.HostGroups, remote.HostGroups, ancestor?.HostGroups, Localization.TCurrent("i18n.notes.merge_field_host_groups"));

        string body;
        if (string.Equals(local.Content, remote.Content, StringComparison.Ordinal))
            body = local.Content;
        else if (ancestor is not null && string.Equals(local.Content, ancestor.Content, StringComparison.Ordinal))
            body = remote.Content;
        else if (ancestor is not null && string.Equals(remote.Content, ancestor.Content, StringComparison.Ordinal))
            body = local.Content;
        else if (ancestor is not null)
        {
            var merged = ThreeWayMerge(ancestor.Content, local.Content, remote.Content);
            body = merged.Text;
            if (merged.Conflicts > 0)
            {
                conflicts += merged.Conflicts;
                messages.Add(Localization.FormatCurrent("i18n.notes.merge_body_conflicts_format", merged.Conflicts));
            }
        }
        else
        {
            conflicts++;
            messages.Add(Localization.FormatCurrent("i18n.notes.merge_conflict_field_format", Localization.TCurrent("i18n.notes.merge_field_content")));
            body = local.Content;
        }

        var mergedNote = local with
        {
            Title = title,
            Content = body,
            FolderId = folderId,
            Tags = tags,
            HostIds = hostIds,
            HostGroups = hostGroups,
            IsPinned = pinned,
        };
        if (conflicts == 0)
            return new NoteMergeResult(mergedNote, null, 0, messages);

        var copyTitle = remote.Title + " " + Localization.TCurrent("i18n.notes.conflict_copy_suffix");
        if (copyTitle.Length > Note.MaxTitleLength) copyTitle = copyTitle[..Note.MaxTitleLength];
        var copy = remote with
        {
            Id = string.Empty,
            Title = copyTitle,
            Revision = 0,
            RevisionId = string.Empty,
            ParentRevisionId = string.Empty,
            CreatedAt = string.Empty,
            UpdatedAt = string.Empty,
            SortOrder = 0,
        };
        return new NoteMergeResult(mergedNote, copy, conflicts, messages);

        bool ConflictValue(bool localValue, bool remoteValue, string field)
        {
            conflicts++;
            messages.Add(Localization.FormatCurrent("i18n.notes.merge_conflict_field_format", field));
            return localValue;
        }

        IReadOnlyList<string> MergeList(IReadOnlyList<string> localValue, IReadOnlyList<string> remoteValue,
            IReadOnlyList<string>? baseValue, string field)
        {
            var merged = MergeText(string.Join("\n", localValue), string.Join("\n", remoteValue),
                baseValue is null ? null : string.Join("\n", baseValue), field);
            return merged.Length == 0 ? [] : merged.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
    }

    private static Note ApplyRemoteIdentity(Note local, Note remote) => local with
    {
        Title = remote.Title,
        Content = remote.Content,
        FolderId = remote.FolderId,
        Tags = remote.Tags,
        HostIds = remote.HostIds,
        HostGroups = remote.HostGroups,
        IsPinned = remote.IsPinned,
        UpdatedAt = remote.UpdatedAt,
    };

    private static bool SameNote(Note left, Note right) => SameSnapshot(SnapshotOf(left), SnapshotOf(right));

    private static Snapshot SnapshotOf(Note note) => new(
        note.RevisionId ?? string.Empty,
        note.ParentRevisionId ?? string.Empty,
        note.Title ?? string.Empty,
        note.Content ?? string.Empty,
        note.FolderId ?? string.Empty,
        note.Tags ?? [],
        note.HostIds ?? [],
        note.HostGroups ?? [],
        note.IsPinned);

    private static Snapshot SnapshotOf(NoteRevision revision) => new(
        revision.Id,
        revision.ParentId,
        revision.Title,
        revision.Content,
        revision.FolderId,
        revision.Tags,
        revision.HostIds,
        revision.HostGroups,
        revision.IsPinned);

    private static bool SameSnapshot(Snapshot left, Snapshot right) =>
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        string.Equals(left.Content, right.Content, StringComparison.Ordinal) &&
        string.Equals(left.FolderId, right.FolderId, StringComparison.Ordinal) &&
        left.IsPinned == right.IsPinned &&
        left.Tags.SequenceEqual(right.Tags, StringComparer.Ordinal) &&
        left.HostIds.SequenceEqual(right.HostIds, StringComparer.Ordinal) &&
        left.HostGroups.SequenceEqual(right.HostGroups, StringComparer.Ordinal);

    private static Dictionary<string, Snapshot> BuildRevisionMap(Note current, IReadOnlyList<NoteRevision>? revisions)
    {
        var map = new Dictionary<string, Snapshot>(StringComparer.Ordinal);
        foreach (var revision in revisions ?? [])
        {
            if (revision is null || string.IsNullOrWhiteSpace(revision.Id)) continue;
            map[revision.Id] = SnapshotOf(revision);
        }
        if (!string.IsNullOrWhiteSpace(current.RevisionId))
            map[current.RevisionId] = SnapshotOf(current);
        return map;
    }

    private static List<Snapshot> BuildChain(Snapshot current, Dictionary<string, Snapshot> map)
    {
        var chain = new List<Snapshot> { current };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        if (current.Id.Length > 0) visited.Add(current.Id);
        var parentId = current.ParentId;
        while (parentId.Length > 0 && visited.Add(parentId))
        {
            if (!map.TryGetValue(parentId, out var parent)) break;
            chain.Add(parent);
            parentId = parent.ParentId;
        }
        return chain;
    }

    private static MergeResult ThreeWayMerge(string? baseline, string? local, string? remote)
    {
        var newLine = (local ?? string.Empty).Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var baseLines = SplitLines(baseline);
        var localLines = SplitLines(local);
        var remoteLines = SplitLines(remote);
        if ((long)Math.Max(baseLines.Length, Math.Max(localLines.Length, remoteLines.Length)) > 4000 ||
            (long)(baseLines.Length + 1) * (localLines.Length + 1) > 16_000_000)
        {
            return new MergeResult(
                "<<<<<<< local" + newLine + (local ?? string.Empty) + newLine +
                "=======" + newLine + (remote ?? string.Empty) + newLine + ">>>>>>> remote" + newLine, 1);
        }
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
        if ((local ?? string.Empty).EndsWith('\n') && !merged.EndsWith(newLine, StringComparison.Ordinal)) merged += newLine;
        return new MergeResult(merged, conflicts);
    }

    private static List<Hunk> BuildHunks(string[] baseline, string[] changed)
    {
        var n = baseline.Length;
        var m = changed.Length;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = string.Equals(baseline[i], changed[j], StringComparison.Ordinal)
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }
        var hunks = new List<Hunk>();
        var bi = 0;
        var ci = 0;
        while (bi < n || ci < m)
        {
            if (bi < n && ci < m && string.Equals(baseline[bi], changed[ci], StringComparison.Ordinal))
            {
                bi++;
                ci++;
                continue;
            }
            var start = bi;
            var removed = 0;
            var added = new List<string>();
            while (bi < n || ci < m)
            {
                if (bi < n && ci < m && string.Equals(baseline[bi], changed[ci], StringComparison.Ordinal)) break;
                if (bi < n && (ci >= m || lcs[bi + 1, ci] >= lcs[bi, ci + 1]))
                {
                    removed++;
                    bi++;
                }
                else if (ci < m)
                {
                    added.Add(changed[ci++]);
                }
            }
            hunks.Add(new Hunk(start, removed, added));
        }
        return hunks;
    }

    private static List<string> ApplyHunks(string[] baseline, int regionStart, int regionEnd, IReadOnlyList<Hunk> hunks)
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

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) Array.Resize(ref lines, lines.Length - 1);
        return lines;
    }
}
