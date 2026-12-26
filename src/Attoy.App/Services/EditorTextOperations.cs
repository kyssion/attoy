using System.Text;

namespace Attoy.App.Services;

public sealed record EditorTextChange(string Text, int CaretIndex);

/// <summary>Line-oriented text transformations used by the built-in editor.</summary>
public static class EditorTextOperations
{
    private readonly record struct EditorLine(int Start, int End, int FullEnd);

    public static string DetectNewLine(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\r') ? "\r" : "\n";

    public static (int Start, int End, int FullEnd, int LineNumber) GetLineBounds(string text, int position)
    {
        var lines = ParseLines(text);
        var index = LineIndexAt(lines, Math.Clamp(position, 0, text.Length));
        var line = lines[index];
        return (line.Start, line.End, line.FullEnd, index + 1);
    }

    /// <summary>Returns the character index at the start of a 1-based line, or -1 when out of range.</summary>
    public static int GetLineStartIndex(string text, int lineNumber)
    {
        if (lineNumber < 1) return -1;
        var lines = ParseLines(text);
        return lineNumber <= lines.Count ? lines[lineNumber - 1].Start : -1;
    }

    public static int CountLines(string text) => ParseLines(text).Count;

    public static EditorTextChange DuplicateLine(string text, int caretIndex)
    {
        var lines = ParseLines(text);
        var index = LineIndexAt(lines, Math.Clamp(caretIndex, 0, text.Length));
        var line = lines[index];
        var content = text[line.Start..line.End];
        var ending = text[line.End..line.FullEnd];
        var offset = Math.Clamp(caretIndex, line.Start, line.End) - line.Start;
        if (ending.Length > 0)
        {
            var insertAt = line.FullEnd;
            var result = text.Insert(insertAt, content + ending);
            return new EditorTextChange(result, insertAt + offset);
        }
        var separator = DetectNewLine(text);
        var atEnd = line.End;
        var inserted = separator + content;
        var newText = text.Insert(atEnd, inserted);
        return new EditorTextChange(newText, atEnd + separator.Length + offset);
    }

    public static EditorTextChange DeleteLine(string text, int caretIndex)
    {
        var lines = ParseLines(text);
        var index = LineIndexAt(lines, Math.Clamp(caretIndex, 0, text.Length));
        var line = lines[index];
        var start = line.Start;
        var end = line.FullEnd;
        if (start == end && start > 0 && index > 0)
        {
            // Deleting the trailing empty line after a final newline removes that newline.
            start = lines[index - 1].End;
            end = line.Start;
        }
        var result = text.Remove(start, end - start);
        return new EditorTextChange(result, Math.Min(start, result.Length));
    }

    public static EditorTextChange MoveLine(string text, int caretIndex, int direction)
    {
        var lines = ParseLines(text);
        var index = LineIndexAt(lines, Math.Clamp(caretIndex, 0, text.Length));
        if (direction < 0)
        {
            if (index == 0) return new EditorTextChange(text, Math.Clamp(caretIndex, 0, text.Length));
            var previous = lines[index - 1];
            var line = lines[index];
            var previousContent = text[previous.Start..previous.End];
            var content = text[line.Start..line.End];
            var separator1 = text[previous.End..line.Start];
            var separator2 = text[line.End..line.FullEnd];
            var replacement = content + separator1 + previousContent + separator2;
            var result = text[..previous.Start] + replacement + text[line.FullEnd..];
            var offset = Math.Clamp(caretIndex, line.Start, line.End) - line.Start;
            return new EditorTextChange(result, previous.Start + offset);
        }
        else if (direction > 0)
        {
            if (index >= lines.Count - 1) return new EditorTextChange(text, Math.Clamp(caretIndex, 0, text.Length));
            var line = lines[index];
            var next = lines[index + 1];
            var content = text[line.Start..line.End];
            var nextContent = text[next.Start..next.End];
            var separator1 = text[line.End..line.FullEnd];
            var separator2 = text[next.End..next.FullEnd];
            var replacement = nextContent + separator1 + content + separator2;
            var result = text[..line.Start] + replacement + text[next.FullEnd..];
            var offset = Math.Clamp(caretIndex, line.Start, line.End) - line.Start;
            return new EditorTextChange(result, line.Start + nextContent.Length + separator1.Length + offset);
        }
        return new EditorTextChange(text, Math.Clamp(caretIndex, 0, text.Length));
    }

    public static EditorTextChange ToggleComment(string text, int selectionStart, int selectionEnd, string commentPrefix)
    {
        var startPos = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        var endPos = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        if (string.IsNullOrEmpty(commentPrefix)) return new EditorTextChange(text, startPos);
        var lines = ParseLines(text);
        var first = LineIndexAt(lines, startPos);
        var last = endPos == startPos
            ? first
            : endPos > 0 && (text[endPos - 1] == '\n' || text[endPos - 1] == '\r')
                ? LineIndexAt(lines, endPos - 1)
                : LineIndexAt(lines, endPos);
        if (last < first) last = first;
        var targets = new List<int>();
        for (var i = first; i <= last; i++)
        {
            var content = text[lines[i].Start..lines[i].End];
            if (!string.IsNullOrWhiteSpace(content)) targets.Add(i);
        }
        if (targets.Count == 0) return new EditorTextChange(text, startPos);
        var allCommented = targets.All(i =>
        {
            var content = text[lines[i].Start..lines[i].End];
            var indent = content.Length - content.TrimStart().Length;
            return content[indent..].StartsWith(commentPrefix, StringComparison.Ordinal);
        });
        var builder = new StringBuilder(text.Length + targets.Count * (commentPrefix.Length + 1));
        var caret = startPos;
        var cursor = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            builder.Append(text, cursor, line.Start - cursor);
            var content = text[line.Start..line.End];
            if (targets.Contains(i))
            {
                var indent = content.Length - content.TrimStart().Length;
                if (allCommented)
                {
                    var rest = content[indent..];
                    var removeCount = commentPrefix.Length;
                    if (rest.StartsWith(commentPrefix, StringComparison.Ordinal))
                    {
                        if (rest.Length > removeCount && rest[removeCount] == ' ') removeCount++;
                        var updated = content[..indent] + rest[removeCount..];
                        if (i == first) caret = Math.Max(line.Start, caret - (content.Length - updated.Length));
                        builder.Append(updated);
                    }
                    else
                    {
                        builder.Append(content);
                    }
                }
                else
                {
                    var updated = content[..indent] + commentPrefix + " " + content[indent..];
                    builder.Append(updated);
                    if (i == first && startPos >= line.Start + indent) caret += commentPrefix.Length + 1;
                }
            }
            else
            {
                builder.Append(content);
            }
            builder.Append(text, line.End, line.FullEnd - line.End);
            cursor = line.FullEnd;
        }
        builder.Append(text, cursor, text.Length - cursor);
        return new EditorTextChange(builder.ToString(), Math.Clamp(caret, 0, builder.Length));
    }

    private static List<EditorLine> ParseLines(string text)
    {
        var lines = new List<EditorLine>();
        var i = 0;
        var lineStart = 0;
        while (i < text.Length)
        {
            if (text[i] is '\r' or '\n')
            {
                var end = i;
                var fullEnd = i + 1;
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') fullEnd = i + 2;
                lines.Add(new EditorLine(lineStart, end, fullEnd));
                i = fullEnd;
                lineStart = fullEnd;
                continue;
            }
            i++;
        }
        lines.Add(new EditorLine(lineStart, text.Length, text.Length));
        return lines;
    }

    private static int LineIndexAt(List<EditorLine> lines, int position)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (position < lines[i].FullEnd || i == lines.Count - 1) return i;
        }
        return lines.Count - 1;
    }
}
