using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Attoy.App.Services;

public sealed record EditorTextChange(string Text, int CaretIndex, int? SelectionStart = null, int? SelectionEnd = null);

public sealed record EditorFoldRange(int StartLine, int EndLine)
{
    public int Span => EndLine - StartLine;
}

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

    /// <summary>Infers the file's indentation unit (a tab or 1–8 spaces); defaults to four spaces.</summary>
    public static string DetectIndentUnit(string text)
    {
        if (string.IsNullOrEmpty(text)) return "    ";
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var tabLines = 0;
        var spaceCounts = new Dictionary<int, int>();
        var spaceLines = 0;
        foreach (var rawLine in normalized.Split('\n'))
        {
            if (rawLine.Length == 0) continue;
            if (rawLine[0] == '\t')
            {
                tabLines++;
                continue;
            }
            if (rawLine[0] != ' ') continue;
            var spaces = 0;
            while (spaces < rawLine.Length && rawLine[spaces] == ' ') spaces++;
            if (spaces >= rawLine.Length) continue; // whitespace-only line
            if (rawLine[spaces] == '\t')
            {
                tabLines++;
                continue;
            }
            spaceLines++;
            spaceCounts[spaces] = spaceCounts.TryGetValue(spaces, out var count) ? count + 1 : 1;
        }
        if (tabLines > 0 && tabLines >= spaceLines) return "\t";
        if (spaceCounts.Count == 0) return "    ";
        var width = spaceCounts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key)
            .First().Key;
        return new string(' ', Math.Clamp(width, 1, 8));
    }

    public static EditorTextChange IndentSelection(
        string text, int selectionStart, int selectionEnd, int indentSize = 4, bool outdent = false,
        string? indentUnit = null)
    {
        indentSize = Math.Clamp(indentSize, 1, 16);
        var unit = string.IsNullOrEmpty(indentUnit) ? new string(' ', indentSize) : indentUnit;
        var startPos = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        var endPos = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        if (startPos == endPos)
        {
            var lines = ParseLines(text);
            var line = lines[LineIndexAt(lines, startPos)];
            if (!outdent)
            {
                var updated = text.Insert(startPos, unit);
                var caret = startPos + unit.Length;
                return new EditorTextChange(updated, caret, caret, caret);
            }
            var lineStart = line.Start;
            if (unit == "\t" && startPos > lineStart && text[startPos - 1] == '\t')
            {
                var tabRemoved = text.Remove(startPos - 1, 1);
                return new EditorTextChange(tabRemoved, startPos - 1, startPos - 1, startPos - 1);
            }
            var removeStart = startPos;
            while (removeStart > lineStart && startPos - removeStart < indentSize &&
                   (text[removeStart - 1] == ' ' || unit != "\t" && text[removeStart - 1] == '\t'))
                removeStart--;
            if (removeStart == startPos) return new EditorTextChange(text, startPos, startPos, startPos);
            var removed = text.Remove(removeStart, startPos - removeStart);
            return new EditorTextChange(removed, removeStart, removeStart, removeStart);
        }
        var allLines = ParseLines(text);
        var first = LineIndexAt(allLines, startPos);
        var last = endPos > 0 && (text[endPos - 1] == '\n' || text[endPos - 1] == '\r')
            ? LineIndexAt(allLines, endPos - 1)
            : LineIndexAt(allLines, endPos);
        if (last < first) last = first;
        var builder = new StringBuilder(text.Length + (last - first + 1) * Math.Max(unit.Length, indentSize));
        var cursor = 0;
        var newSelectionStart = -1;
        var newSelectionEnd = -1;
        var newCaret = -1;
        for (var i = 0; i < allLines.Count; i++)
        {
            var line = allLines[i];
            builder.Append(text, cursor, line.Start - cursor);
            var content = text[line.Start..line.End];
            if (i >= first && i <= last)
            {
                var updated = outdent ? RemoveIndent(content, indentSize, unit) : unit + content;
                if (i == first)
                {
                    newSelectionStart = builder.Length + (outdent ? Math.Min(indentSize, content.Length - updated.Length) : 0);
                    if (startPos == endPos) newSelectionStart = builder.Length + (outdent ? content.Length - updated.Length : unit.Length);
                }
                builder.Append(updated);
                if (i == last)
                {
                    newSelectionEnd = builder.Length;
                    if (startPos == endPos) newSelectionEnd = newSelectionStart;
                }
                if (i == first) newCaret = builder.Length - updated.Length + (outdent ? 0 : unit.Length);
            }
            else
            {
                builder.Append(content);
            }
            builder.Append(text, line.End, line.FullEnd - line.End);
            cursor = line.FullEnd;
        }
        builder.Append(text, cursor, text.Length - cursor);
        var result = builder.ToString();
        newSelectionStart = Math.Clamp(newSelectionStart < 0 ? startPos : newSelectionStart, 0, result.Length);
        newSelectionEnd = Math.Clamp(newSelectionEnd < 0 ? newSelectionStart : newSelectionEnd, newSelectionStart, result.Length);
        newCaret = Math.Clamp(newCaret < 0 ? newSelectionEnd : newCaret, 0, result.Length);
        return new EditorTextChange(result, newCaret, newSelectionStart, newSelectionEnd);
    }

    private static string RemoveIndent(string content, int indentSize, string? unit = null)
    {
        if (!string.IsNullOrEmpty(unit) && content.StartsWith(unit, StringComparison.Ordinal))
            return content[unit.Length..];
        var removed = 0;
        var i = 0;
        while (i < content.Length && removed < indentSize && content[i] == ' ')
        {
            i++;
            removed++;
        }
        if (i == 0 && content.Length > 0 && content[0] == '\t') return content[1..];
        return content[i..];
    }

    public static bool IsMatchingPair(char opening, char closing) =>
        (opening == '(' && closing == ')') ||
        (opening == '[' && closing == ']') ||
        (opening == '{' && closing == '}');

    /// <summary>Finds all multiline {...} blocks outside strings and comments, sorted by start line.</summary>
    public static IReadOnlyList<EditorFoldRange> FindFoldRanges(string text)
    {
        var ranges = new List<EditorFoldRange>();
        if (string.IsNullOrEmpty(text)) return ranges;
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var lineCount = normalized.EndsWith('\n') ? lines.Length - 1 : lines.Length;
        var stack = new Stack<int>();
        var inBlockComment = false;
        for (var i = 0; i < lineCount; i++)
        {
            var braces = ScanFoldBraces(lines[i], ref inBlockComment);
            var lineNumber = i + 1;
            foreach (var brace in braces)
            {
                if (brace == '{')
                {
                    stack.Push(lineNumber);
                }
                else if (brace == '}' && stack.Count > 0)
                {
                    var start = stack.Pop();
                    if (lineNumber > start) ranges.Add(new EditorFoldRange(start, lineNumber));
                }
            }
        }
        ranges.Sort((left, right) =>
        {
            var order = left.StartLine.CompareTo(right.StartLine);
            return order != 0 ? order : left.EndLine.CompareTo(right.EndLine);
        });
        return ranges;
    }

    private static string ScanFoldBraces(string line, ref bool inBlockComment)
    {
        var braces = new StringBuilder();
        var quote = '\0';
        var index = 0;
        while (index < line.Length)
        {
            var ch = line[index];
            var next = index + 1 < line.Length ? line[index + 1] : '\0';
            if (inBlockComment)
            {
                if (ch == '*' && next == '/')
                {
                    inBlockComment = false;
                    index += 2;
                    continue;
                }
                index++;
                continue;
            }
            if (quote != '\0')
            {
                if (ch == '\\' && index + 1 < line.Length)
                {
                    index += 2;
                    continue;
                }
                if (ch == quote) quote = '\0';
                index++;
                continue;
            }
            if (ch == '/' && next == '/') break;
            if (ch == '/' && next == '*')
            {
                inBlockComment = true;
                index += 2;
                continue;
            }
            if (ch is '"' or '\'' or '`')
            {
                quote = ch;
                index++;
                continue;
            }
            if (ch is '{' or '}') braces.Append(ch);
            index++;
        }
        return braces.ToString();
    }

    public static EditorTextChange InsertNewLineWithIndent(
        string text, int selectionStart, int selectionEnd, int indentSize = 4,
        string? newLine = null, bool indentAfterColon = false, string? indentUnit = null)
    {
        indentSize = Math.Clamp(indentSize, 1, 16);
        var unit = string.IsNullOrEmpty(indentUnit) ? new string(' ', indentSize) : indentUnit;
        var startPos = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        var endPos = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        var separator = string.IsNullOrEmpty(newLine) ? DetectNewLine(text) : newLine;
        var lineBounds = GetLineBounds(text, startPos);
        var lineText = text.Substring(lineBounds.Start, lineBounds.End - lineBounds.Start);
        var indentLength = 0;
        while (indentLength < lineText.Length && (lineText[indentLength] == ' ' || lineText[indentLength] == '\t'))
            indentLength++;
        var baseIndent = lineText[..indentLength];
        var before = text.Substring(lineBounds.Start, startPos - lineBounds.Start).TrimEnd(' ', '\t');
        var lastChar = before.Length > 0 ? before[^1] : '\0';
        var opensBlock = lastChar is '(' or '[' or '{' || (indentAfterColon && lastChar == ':');
        var innerIndent = opensBlock ? baseIndent + unit : baseIndent;

        var endBounds = GetLineBounds(text, endPos);
        var sameLine = endBounds.LineNumber == lineBounds.LineNumber;
        var lineRemainderEnd = sameLine ? endBounds.End : endPos;
        var remainder = sameLine ? text[endPos..lineRemainderEnd] : string.Empty;
        var trimmedRemainder = remainder.TrimStart(' ', '\t');
        var closingChar = trimmedRemainder.Length > 0 ? trimmedRemainder[0] : '\0';
        var splitsClosingBracket = sameLine && IsMatchingPair(lastChar, closingChar);

        if (splitsClosingBracket)
        {
            var leadingWhitespaceLength = remainder.Length - trimmedRemainder.Length;
            var trailing = text[(endPos + leadingWhitespaceLength)..lineRemainderEnd];
            var splitResult = text[..startPos] + separator + innerIndent + separator + baseIndent +
                              trailing + text[lineRemainderEnd..];
            var splitCaret = startPos + separator.Length + innerIndent.Length;
            return new EditorTextChange(splitResult, splitCaret, splitCaret, splitCaret);
        }

        var result = text[..startPos] + separator + innerIndent + text[endPos..];
        var caret = startPos + separator.Length + innerIndent.Length;
        return new EditorTextChange(result, caret, caret, caret);
    }

    public static bool TryFindMatchingBracket(string text, int caretIndex, out int openIndex, out int closeIndex)
    {
        openIndex = -1;
        closeIndex = -1;
        if (string.IsNullOrEmpty(text)) return false;
        var candidate = -1;
        if (caretIndex >= 0 && caretIndex < text.Length && IsBracketChar(text[caretIndex]))
            candidate = caretIndex;
        else if (caretIndex > 0 && caretIndex <= text.Length && IsBracketChar(text[caretIndex - 1]))
            candidate = caretIndex - 1;
        if (candidate < 0) return false;
        if (IsOpeningBracket(text[candidate]))
        {
            if (!FindMatchingClose(text, candidate, out var close)) return false;
            openIndex = candidate;
            closeIndex = close;
            return true;
        }
        if (!FindMatchingOpen(text, candidate, out var open)) return false;
        openIndex = open;
        closeIndex = candidate;
        return true;
    }

    public static bool HasBracketAtCaret(string text, int caretIndex)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (caretIndex >= 0 && caretIndex < text.Length && IsBracketChar(text[caretIndex])) return true;
        return caretIndex > 0 && caretIndex <= text.Length && IsBracketChar(text[caretIndex - 1]);
    }

    private static bool FindMatchingClose(string text, int openIndex, out int closeIndex)
    {
        closeIndex = -1;
        var expected = new Stack<char>();
        expected.Push(ClosingFor(text[openIndex]));
        var i = openIndex + 1;
        var inBlockComment = false;
        while (i < text.Length)
        {
            var ch = text[i];
            if (inBlockComment)
            {
                if (ch == '*' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    inBlockComment = false;
                    i += 2;
                    continue;
                }
                i++;
                continue;
            }
            if (ch == '/' && i + 1 < text.Length)
            {
                if (text[i + 1] == '/')
                {
                    while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                    continue;
                }
                if (text[i + 1] == '*')
                {
                    inBlockComment = true;
                    i += 2;
                    continue;
                }
            }
            if (ch is '"' or '\'' or '`')
            {
                i = SkipQuoted(text, i, ch);
                continue;
            }
            if (IsOpeningBracket(ch))
            {
                expected.Push(ClosingFor(ch));
            }
            else if (IsClosingBracket(ch))
            {
                if (expected.Count == 0 || expected.Peek() != ch) return false;
                expected.Pop();
                if (expected.Count == 0)
                {
                    closeIndex = i;
                    return true;
                }
            }
            i++;
        }
        return false;
    }

    private static bool FindMatchingOpen(string text, int closeIndex, out int openIndex)
    {
        openIndex = -1;
        var expected = new Stack<char>();
        expected.Push(OpeningFor(text[closeIndex]));
        for (var i = closeIndex - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (IsClosingBracket(ch))
            {
                expected.Push(OpeningFor(ch));
            }
            else if (IsOpeningBracket(ch))
            {
                if (expected.Count == 0 || expected.Peek() != ch) return false;
                expected.Pop();
                if (expected.Count == 0)
                {
                    openIndex = i;
                    return true;
                }
            }
        }
        return false;
    }

    private static int SkipQuoted(string text, int quoteIndex, char quote)
    {
        var i = quoteIndex + 1;
        while (i < text.Length)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }
            if (ch == quote) return i + 1;
            if (ch == '\n' || ch == '\r') return i;
            i++;
        }
        return i;
    }

    private static bool IsBracketChar(char ch) => IsOpeningBracket(ch) || IsClosingBracket(ch);
    private static bool IsOpeningBracket(char ch) => ch is '(' or '[' or '{';
    private static bool IsClosingBracket(char ch) => ch is ')' or ']' or '}';
    private static char ClosingFor(char ch) => ch == '(' ? ')' : ch == '[' ? ']' : '}';
    private static char OpeningFor(char ch) => ch == ')' ? '(' : ch == ']' ? '[' : '{';

    public static bool TryFormatJson(string text, out string formatted, out string error)
    {
        formatted = text;
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var newLine = DetectNewLine(text);
            var pretty = JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }).Replace("\r\n", "\n").Replace('\r', '\n');
            if (newLine != "\n") pretty = pretty.Replace("\n", newLine);
            var hadTrailingNewLine = text.EndsWith('\n') || text.EndsWith('\r');
            if (hadTrailingNewLine) pretty += newLine;
            formatted = pretty;
            return true;
        }
        catch (JsonException ex)
        {
            error = Localization.FormatCurrent("i18n.service.editor.json_parse_failed", ex.Message);
            return false;
        }
    }

    private enum XmlTokenKind { Start, SelfClosing, End, Comment, CData, Declaration, ProcessingInstruction, Doctype, Text }

    private readonly record struct XmlToken(XmlTokenKind Kind, int Start, int End);

    private sealed class XmlFrame
    {
        public int SourcePosition { get; init; }
        public int OutputPosition { get; init; }
        public bool Preserve { get; set; }
    }

    private static readonly Regex XmlSpacePreserveRegex =
        new(@"\bxml:space\s*=\s*(?:""preserve""|'preserve')", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Formats XML with stable 2-space indentation while preserving comments, namespaces,
    /// CDATA, entity spelling, attribute quoting, blank lines and mixed/xml:space="preserve" content.
    /// </summary>
    public static bool TryFormatXml(string text, out string formatted, out string error, int indentWidth = 2)
    {
        formatted = text;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = Localization.TCurrent("i18n.service.editor.xml_empty");
            return false;
        }
        var newLine = DetectNewLine(text);
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreWhitespace = false,
                IgnoreProcessingInstructions = false,
                CheckCharacters = true,
            };
            using var reader = XmlReader.Create(new StringReader(normalized), settings);
            while (reader.Read()) { }
        }
        catch (XmlException ex)
        {
            error = Localization.FormatCurrent("i18n.service.editor.xml_parse_position", ex.LineNumber, ex.LinePosition, ex.Message);
            return false;
        }
        var tokens = TokenizeXml(normalized, out var tokenizeError);
        if (tokenizeError is not null)
        {
            error = Localization.FormatCurrent("i18n.service.editor.xml_parse_failed", tokenizeError);
            return false;
        }
        var indent = new string(' ', Math.Clamp(indentWidth, 1, 16));
        var builder = new StringBuilder(normalized.Length + 64);
        var stack = new Stack<XmlFrame>();
        var rootSeen = false;
        var blankLines = 0;
        foreach (var token in tokens)
        {
            var raw = normalized[token.Start..token.End];
            if (token.Kind is XmlTokenKind.Text or XmlTokenKind.CData)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    blankLines = Math.Max(0, raw.Count(ch => ch == '\n') - 1);
                    continue;
                }
                if (stack.Count == 0)
                {
                    error = Localization.TCurrent("i18n.service.editor.xml_text_outside_root");
                    return false;
                }
                stack.Peek().Preserve = true;
                continue;
            }
            if (token.Kind == XmlTokenKind.End)
            {
                if (stack.Count == 0)
                {
                    error = Localization.TCurrent("i18n.service.editor.xml_extra_end_tag");
                    return false;
                }
                var frame = stack.Pop();
                if (frame.Preserve || frame.OutputPosition == builder.Length)
                {
                    builder.Length = frame.OutputPosition;
                    builder.Append(normalized, frame.SourcePosition, token.End - frame.SourcePosition);
                    blankLines = 0;
                    continue;
                }
            }
            if (blankLines > 0)
            {
                builder.Append('\n', blankLines);
                blankLines = 0;
            }
            if (builder.Length > 0)
            {
                builder.Append('\n');
                for (var d = 0; d < stack.Count; d++) builder.Append(indent);
            }
            builder.Append(raw);
            if (token.Kind == XmlTokenKind.Start)
            {
                if (stack.Count == 0)
                {
                    if (rootSeen)
                    {
                        error = Localization.TCurrent("i18n.service.editor.xml_multiple_roots");
                        return false;
                    }
                    rootSeen = true;
                }
                if (stack.Count >= 256)
                {
                    error = Localization.TCurrent("i18n.service.editor.xml_too_deep");
                    return false;
                }
                stack.Push(new XmlFrame
                {
                    SourcePosition = token.End,
                    OutputPosition = builder.Length,
                    Preserve = XmlSpacePreserveRegex.IsMatch(raw),
                });
            }
            else if (token.Kind == XmlTokenKind.SelfClosing && stack.Count == 0)
            {
                if (rootSeen)
                {
                    error = Localization.TCurrent("i18n.service.editor.xml_multiple_roots");
                    return false;
                }
                rootSeen = true;
            }
        }
        if (stack.Count > 0)
        {
            error = Localization.TCurrent("i18n.service.editor.xml_unclosed_element");
            return false;
        }
        if (!rootSeen)
        {
            error = Localization.TCurrent("i18n.service.editor.xml_missing_root");
            return false;
        }
        builder.Append('\n');
        var result = builder.ToString();
        if (newLine != "\n") result = result.Replace("\n", newLine);
        formatted = result;
        return true;
    }

    private static List<XmlToken> TokenizeXml(string text, out string? error)
    {
        error = null;
        var tokens = new List<XmlToken>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] != '<')
            {
                var next = text.IndexOf('<', i);
                if (next < 0) next = text.Length;
                tokens.Add(new XmlToken(XmlTokenKind.Text, i, next));
                i = next;
                continue;
            }
            if (text.AsSpan(i).StartsWith("<!--"))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_comment"); return tokens; }
                tokens.Add(new XmlToken(XmlTokenKind.Comment, i, end + 3));
                i = end + 3;
                continue;
            }
            if (text.AsSpan(i).StartsWith("<![CDATA["))
            {
                var end = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                if (end < 0) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_cdata"); return tokens; }
                tokens.Add(new XmlToken(XmlTokenKind.CData, i, end + 3));
                i = end + 3;
                continue;
            }
            if (text.AsSpan(i).StartsWith("<?"))
            {
                var end = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                if (end < 0) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_pi"); return tokens; }
                var afterPrefix = i + 2;
                var isDeclaration = text.AsSpan(afterPrefix).StartsWith("xml") &&
                    afterPrefix + 3 < text.Length && char.IsWhiteSpace(text[afterPrefix + 3]);
                tokens.Add(new XmlToken(isDeclaration ? XmlTokenKind.Declaration : XmlTokenKind.ProcessingInstruction, i, end + 2));
                i = end + 2;
                continue;
            }
            if (text.AsSpan(i).StartsWith("</"))
            {
                var end = text.IndexOf('>', i + 2);
                if (end < 0) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_end_tag"); return tokens; }
                tokens.Add(new XmlToken(XmlTokenKind.End, i, end + 1));
                i = end + 1;
                continue;
            }
            if (text.AsSpan(i).StartsWith("<!"))
            {
                var j = i + 2;
                var quote = '\0';
                var bracketDepth = 0;
                while (j < text.Length)
                {
                    var ch = text[j];
                    if (quote != '\0')
                    {
                        if (ch == quote) quote = '\0';
                    }
                    else if (ch is '"' or '\'') quote = ch;
                    else if (ch == '[') bracketDepth++;
                    else if (ch == ']' && bracketDepth > 0) bracketDepth--;
                    else if (ch == '>' && bracketDepth == 0) break;
                    j++;
                }
                if (j >= text.Length) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_declaration"); return tokens; }
                tokens.Add(new XmlToken(XmlTokenKind.Doctype, i, j + 1));
                i = j + 1;
                continue;
            }
            // Start or self-closing tag; scan until '>' outside quotes.
            var k = i + 1;
            var attributeQuote = '\0';
            while (k < text.Length)
            {
                var ch = text[k];
                if (attributeQuote != '\0')
                {
                    if (ch == attributeQuote) attributeQuote = '\0';
                }
                else if (ch is '"' or '\'') attributeQuote = ch;
                else if (ch == '>') break;
                k++;
            }
            if (k >= text.Length) { error = Localization.TCurrent("i18n.service.editor.xml_unclosed_start_tag"); return tokens; }
            var lastMeaningful = k - 1;
            while (lastMeaningful > i && char.IsWhiteSpace(text[lastMeaningful])) lastMeaningful--;
            var selfClosing = lastMeaningful > i && text[lastMeaningful] == '/';
            tokens.Add(new XmlToken(selfClosing ? XmlTokenKind.SelfClosing : XmlTokenKind.Start, i, k + 1));
            i = k + 1;
        }
        return tokens;
    }

    /// <summary>
    /// Re-indents brace-based source using brace depth while ignoring strings, chars and comments.
    /// Only leading whitespace is normalized; line content is preserved. Uses spaces (indentSize).
    /// </summary>
    public static string FormatIndentation(string text, int indentSize = 4)
    {
        if (string.IsNullOrEmpty(text)) return text;
        indentSize = Math.Clamp(indentSize, 1, 16);
        var newLine = DetectNewLine(text);
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var hasTrailingNewLine = normalized.EndsWith('\n');
        var rawLines = normalized.Split('\n');
        var lineCount = hasTrailingNewLine ? rawLines.Length - 1 : rawLines.Length;
        var output = new List<string>(Math.Max(0, lineCount));
        var depth = 0;
        var inBlockComment = false;
        for (var index = 0; index < lineCount; index++)
        {
            var content = rawLines[index].Trim();
            if (content.Length == 0)
            {
                output.Add(string.Empty);
                continue;
            }
            ScanBraces(content, ref inBlockComment, out var leadingCloses, out var delta);
            var indentDepth = Math.Max(0, depth - leadingCloses);
            output.Add(new string(' ', indentDepth * indentSize) + content);
            depth = Math.Max(0, depth + delta);
        }
        var formatted = string.Join(newLine, output);
        return hasTrailingNewLine ? formatted + newLine : formatted;
    }

    private static void ScanBraces(string line, ref bool inBlockComment, out int leadingCloses, out int delta)
    {
        leadingCloses = 0;
        delta = 0;
        var leading = true;
        var quote = '\0';
        var index = 0;
        while (index < line.Length)
        {
            var ch = line[index];
            var next = index + 1 < line.Length ? line[index + 1] : '\0';
            if (inBlockComment)
            {
                if (ch == '*' && next == '/')
                {
                    inBlockComment = false;
                    leading = false;
                    index += 2;
                    continue;
                }
                index++;
                continue;
            }
            if (quote != '\0')
            {
                if (ch == '\\' && index + 1 < line.Length)
                {
                    index += 2;
                    continue;
                }
                if (ch == quote) quote = '\0';
                index++;
                continue;
            }
            if (ch == '/' && next == '/') break;
            if (ch == '/' && next == '*')
            {
                inBlockComment = true;
                leading = false;
                index += 2;
                continue;
            }
            if (ch is '"' or '\'' or '`')
            {
                quote = ch;
                leading = false;
                index++;
                continue;
            }
            if (ch == '{')
            {
                delta++;
                leading = false;
            }
            else if (ch == '}')
            {
                delta--;
                if (leading) leadingCloses++;
            }
            else if (!char.IsWhiteSpace(ch))
            {
                leading = false;
            }
            index++;
        }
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
    /// <summary>Finds brace folds plus region markers and multi-line block comments.</summary>
    public static IReadOnlyList<EditorFoldRange> FindExtendedFoldRanges(string text)
    {
        var ranges = FindFoldRanges(text).ToList();
        if (string.IsNullOrEmpty(text)) return ranges;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lineCount = text.Replace("\r\n", "\n").EndsWith('\n') ? lines.Length - 1 : lines.Length;
        var regionStack = new Stack<int>();
        var commentStart = -1;
        for (var i = 0; i < lineCount; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#region", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("// region", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("//region", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("<!-- region", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
            {
                regionStack.Push(i + 1);
            }
            else if (trimmed.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) ||
                     trimmed.StartsWith("// endregion", StringComparison.OrdinalIgnoreCase) ||
                     trimmed.StartsWith("<!-- /region", StringComparison.OrdinalIgnoreCase))
            {
                if (regionStack.Count > 0)
                {
                    var start = regionStack.Pop();
                    if (i + 1 > start) ranges.Add(new EditorFoldRange(start, i + 1));
                }
            }
            var openIndex = line.IndexOf("/*", StringComparison.Ordinal);
            var closeIndex = line.IndexOf("*/", StringComparison.Ordinal);
            if (commentStart < 0 && openIndex >= 0 && (closeIndex < 0 || closeIndex < openIndex))
            {
                commentStart = i + 1;
            }
            else if (commentStart >= 0 && closeIndex >= 0)
            {
                if (i + 1 > commentStart) ranges.Add(new EditorFoldRange(commentStart, i + 1));
                commentStart = -1;
            }
        }
        return ranges.Distinct().OrderBy(r => r.StartLine).ThenBy(r => r.EndLine).ToList();
    }

    public static IReadOnlyList<EditorFoldRange> FindIndentFoldRanges(string text, int indentWidth = 2)
    {
        var ranges = new List<EditorFoldRange>();
        if (string.IsNullOrEmpty(text)) return ranges;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var stack = new Stack<(int Indent, int Line)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#') || line.TrimStart().StartsWith("//")) continue;
            var indent = line.TakeWhile(ch => ch == ' ').Count();
            while (stack.Count > 0 && indent <= stack.Peek().Indent)
            {
                var open = stack.Pop();
                if (i > open.Line) ranges.Add(new EditorFoldRange(open.Line, i));
            }
            var content = line.TrimEnd();
            if (content.EndsWith(':') || content.EndsWith('[') || content.EndsWith('(') || content.EndsWith('{'))
                stack.Push((indent, i + 1));
        }
        return ranges;
    }

    /// <summary>Combines brace/region/comment folds with indentation-based folds for all languages.</summary>
    public static IReadOnlyList<EditorFoldRange> FindAllFoldRanges(string text, string? languageId = null)
    {
        var ranges = FindExtendedFoldRanges(text).ToList();
        if (string.IsNullOrEmpty(text)) return ranges;
        ranges.AddRange(FindIndentFoldRanges(text, 2));
        return ranges.Distinct().OrderBy(r => r.StartLine).ThenBy(r => r.EndLine).ToList();
    }

    public static bool TryFormatYaml(string text, out string formatted, out string error)
    {
        formatted = text;
        error = string.Empty;
        if (text.Contains("\t", StringComparison.Ordinal))
        {
            error = Localization.TCurrent("i18n.service.editor.yaml_tab_indent");
            return false;
        }
        var newLine = DetectNewLine(text);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var indents = new List<int> { 0 };
        var output = new List<string>();
        var blank = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                if (!blank && output.Count > 0) output.Add(string.Empty);
                blank = true;
                continue;
            }
            blank = false;
            var leading = line.TakeWhile(ch => ch == ' ').Count();
            var content = line.TrimStart();
            if (content.StartsWith('#'))
            {
                output.Add(new string(' ', DepthFor(indents, leading) * 2) + content);
                continue;
            }
            while (indents.Count > 1 && leading < indents[^1]) indents.RemoveAt(indents.Count - 1);
            if (leading > indents[^1]) indents.Add(leading);
            var depth = indents.Count - 1;
            if (content.Contains(": ", StringComparison.Ordinal) || content.EndsWith(':'))
            {
                var colon = content.IndexOf(':');
                if (colon > 0 && colon + 1 < content.Length && content[colon + 1] != ' ' && content[colon + 1] != ':')
                    content = content[..(colon + 1)] + " " + content[(colon + 1)..].TrimStart();
            }
            output.Add(new string(' ', depth * 2) + content.Replace(":  ", ": "));
        }
        while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
        formatted = string.Join(newLine, output) + (text.EndsWith('\n') ? newLine : string.Empty);
        return true;
    }

    private static int DepthFor(List<int> indents, int leading)
    {
        var depth = 0;
        for (var i = 1; i < indents.Count; i++) if (leading >= indents[i]) depth = i;
        return depth;
    }

    public static bool TryFormatToml(string text, out string formatted, out string error)
    {
        formatted = text;
        error = string.Empty;
        var newLine = DetectNewLine(text);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>();
        var blank = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                if (!blank && output.Count > 0) output.Add(string.Empty);
                blank = true;
                continue;
            }
            blank = false;
            if (line.StartsWith('#') || line.StartsWith('['))
            {
                output.Add(line);
                continue;
            }
            var comment = line.IndexOf('#');
            var code = comment >= 0 ? line[..comment].TrimEnd() : line;
            var suffix = comment >= 0 ? " " + line[comment..] : string.Empty;
            var eq = code.IndexOf('=');
            if (eq > 0)
            {
                var key = code[..eq].TrimEnd();
                var value = code[(eq + 1)..].TrimStart();
                output.Add($"{key} = {value}{suffix}");
            }
            else output.Add(line);
        }
        while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
        formatted = string.Join(newLine, output) + (text.EndsWith('\n') ? newLine : string.Empty);
        return true;
    }

    public static bool TryFormatCss(string text, out string formatted, out string error)
    {
        error = string.Empty;
        formatted = text;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var newLine = DetectNewLine(text);
        var output = new List<string>();
        var line = new StringBuilder();
        var depth = 0;
        var i = 0;
        var length = text.Length;
        void AppendLine(string content)
        {
            var trimmed = content.Trim();
            if (trimmed.Length > 0) output.Add(new string(' ', Math.Max(0, depth) * 2) + trimmed);
        }
        void FlushDeclaration()
        {
            var raw = line.ToString();
            line.Clear();
            if (string.IsNullOrWhiteSpace(raw)) return;
            AppendLine(FormatCssDeclaration(raw.Trim()));
        }
        // Declarations are always terminated with ';' in formatted output.
        while (i < length)
        {
            var ch = text[i];
            if (ch == '/' && i + 1 < length && text[i + 1] == '*')
            {
                var endComment = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (endComment < 0) { error = Localization.TCurrent("i18n.service.editor.css_unclosed_comment"); return false; }
                line.Append(text, i, endComment + 2 - i);
                i = endComment + 2;
                continue;
            }
            if (ch is '"' or '\'')
            {
                var quote = ch;
                line.Append(ch);
                i++;
                var closed = false;
                while (i < length)
                {
                    var c = text[i++];
                    line.Append(c);
                    if (c == '\\' && i < length) { line.Append(text[i++]); continue; }
                    if (c == quote) { closed = true; break; }
                }
                if (!closed) { error = Localization.TCurrent("i18n.service.editor.css_unclosed_string"); return false; }
                continue;
            }
            if (ch == '{')
            {
                var selector = line.ToString().Trim();
                line.Clear();
                if (selector.Length > 0) output.Add(new string(' ', depth * 2) + selector + " {");
                else output.Add(new string(' ', depth * 2) + "{");
                depth++;
                i++;
                continue;
            }
            if (ch == '}')
            {
                FlushDeclaration();
                if (depth == 0) { error = Localization.TCurrent("i18n.service.editor.css_brace_mismatch"); return false; }
                depth--;
                output.Add(new string(' ', depth * 2) + "}");
                i++;
                continue;
            }
            if (ch == ';')
            {
                FlushDeclaration();
                i++;
                continue;
            }
            if (ch is '\r' or '\n' or '\t')
            {
                if (line.Length > 0 && !char.IsWhiteSpace(line[^1])) line.Append(' ');
                i++;
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (line.Length > 0 && !char.IsWhiteSpace(line[^1])) line.Append(' ');
                i++;
                continue;
            }
            line.Append(ch);
            i++;
        }
        FlushDeclaration();
        if (depth != 0) { error = Localization.TCurrent("i18n.service.editor.css_brace_mismatch"); return false; }
        formatted = string.Join(newLine, output) + (text.EndsWith('\n') ? newLine : string.Empty);
        return true;
    }

    private static string FormatCssDeclaration(string raw)
    {
        var colon = -1;
        var inQuote = '\0';
        var inComment = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (inComment)
            {
                if (c == '*' && i + 1 < raw.Length && raw[i + 1] == '/') { inComment = false; i++; }
                continue;
            }
            if (inQuote != '\0')
            {
                if (c == '\\') { i++; continue; }
                if (c == inQuote) inQuote = '\0';
                continue;
            }
            if (c is '"' or '\'') { inQuote = c; continue; }
            if (c == '/' && i + 1 < raw.Length && raw[i + 1] == '*') { inComment = true; i++; continue; }
            if (c == ':') { colon = i; break; }
        }
        if (colon <= 0) return raw;
        var name = raw[..colon].TrimEnd();
        var value = raw[(colon + 1)..].TrimStart();
        if (!value.EndsWith(';')) value += ";";
        return name + ": " + value;
    }

    private enum SqlTokenKind { Word, Number, String, Symbol, LineComment, BlockComment }

    private sealed record SqlToken(SqlTokenKind Kind, string Text);

    public static bool TryFormatSql(string text, out string formatted, out string error)
    {
        formatted = text;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!TryTokenizeSql(text, out var tokens, out error))
        {
            formatted = text;
            return false;
        }
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "from", "where", "and", "or", "order", "by", "group", "having", "limit", "offset", "insert", "into",
            "values", "update", "set", "delete", "create", "table", "alter", "drop", "join", "left", "right", "inner", "outer",
            "full", "cross", "on", "as", "distinct", "union", "all", "case", "when", "then", "else", "end", "not", "null", "is",
            "in", "exists", "primary", "key", "foreign", "references", "default", "index", "view", "begin", "commit", "rollback",
            "returning", "asc", "desc", "true", "false", "with", "over", "partition", "window", "using", "replace", "if", "like",
            "between", "cast", "count", "sum", "avg", "min", "max", "coalesce", "nullif", "current_timestamp", "now",
        };
        var majorSingle = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "select", "from", "where", "having", "limit", "offset", "values", "set", "returning", "update", "delete", "create", "alter", "drop", "with",
        };
        var newLine = DetectNewLine(text);
        var lines = new List<string>();
        var line = new StringBuilder();
        void Flush()
        {
            var value = line.ToString().TrimEnd();
            if (value.Length > 0) lines.Add(value);
            line.Clear();
        }
        void AppendText(string value, bool spaceBefore)
        {
            if (line.Length > 0 && spaceBefore && line[^1] != ' ' && line[^1] != '(' && line[^1] != '.') line.Append(' ');
            line.Append(value);
        }
        void AppendClause(string clause)
        {
            if (line.Length > 0) Flush();
            line.Append(clause);
        }
        static bool WordIs(SqlToken token, string value) => token.Kind == SqlTokenKind.Word && token.Text.Equals(value, StringComparison.OrdinalIgnoreCase);
        var i = 0;
        while (i < tokens.Count)
        {
            var token = tokens[i];
            if (token.Kind == SqlTokenKind.Word)
            {
                var u = token.Text.ToUpperInvariant();
                if (u is "GROUP" or "ORDER" && i + 1 < tokens.Count && WordIs(tokens[i + 1], "by"))
                {
                    AppendClause(u + " BY");
                    i += 2;
                    continue;
                }
                if (u is "LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS")
                {
                    var j = i + 1;
                    var phrase = u;
                    if (j < tokens.Count && WordIs(tokens[j], "outer")) { phrase += " OUTER"; j++; }
                    if (j < tokens.Count && WordIs(tokens[j], "join")) { AppendClause(phrase + " JOIN"); i = j + 1; continue; }
                }
                if (u == "OUTER" && i + 1 < tokens.Count && WordIs(tokens[i + 1], "join"))
                {
                    AppendClause("OUTER JOIN");
                    i += 2;
                    continue;
                }
                if (u == "JOIN")
                {
                    AppendClause("JOIN");
                    i++;
                    continue;
                }
                if (u == "UNION")
                {
                    var phrase = "UNION";
                    if (i + 1 < tokens.Count && WordIs(tokens[i + 1], "all")) { phrase += " ALL"; i++; }
                    AppendClause(phrase);
                    i++;
                    continue;
                }
                if (u is "INSERT" or "DELETE" && i + 1 < tokens.Count && WordIs(tokens[i + 1], u == "INSERT" ? "into" : "from"))
                {
                    AppendClause(u + " " + (u == "INSERT" ? "INTO" : "FROM"));
                    i += 2;
                    continue;
                }
                if (u is "AND" or "OR")
                {
                    Flush();
                    line.Append("  ").Append(u);
                    i++;
                    continue;
                }
                if (majorSingle.Contains(token.Text))
                {
                    AppendClause(u);
                    i++;
                    continue;
                }
                AppendText(keywords.Contains(token.Text) ? u : token.Text, true);
                i++;
                continue;
            }
            if (token.Kind == SqlTokenKind.Symbol)
            {
                switch (token.Text)
                {
                    case ",":
                        while (line.Length > 0 && line[^1] == ' ') line.Length--;
                        line.Append(", ");
                        break;
                    case ";":
                        while (line.Length > 0 && line[^1] == ' ') line.Length--;
                        line.Append(';');
                        Flush();
                        break;
                    case ".":
                        while (line.Length > 0 && line[^1] == ' ') line.Length--;
                        line.Append('.');
                        break;
                    case "(":
                        if (line.Length > 0 && line[^1] != ' ' && !"(".Contains(line[^1])) line.Append(' ');
                        line.Append('(');
                        break;
                    case ")":
                        while (line.Length > 0 && line[^1] == ' ') line.Length--;
                        line.Append(')');
                        break;
                    default:
                        // Binary operators and punctuation get surrounding spaces.
                        if (line.Length > 0 && line[^1] != ' ' && line[^1] != '(') line.Append(' ');
                        line.Append(token.Text);
                        line.Append(' ');
                        break;
                }
                i++;
                continue;
            }
            if (token.Kind == SqlTokenKind.LineComment)
            {
                if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
                line.Append(token.Text.TrimEnd());
                Flush();
                i++;
                continue;
            }
            if (token.Kind == SqlTokenKind.BlockComment)
            {
                if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
                line.Append(token.Text);
                if (token.Text.Contains('\n')) Flush();
                i++;
                continue;
            }
            AppendText(token.Text, true);
            i++;
        }
        while (line.Length > 0 && line[^1] == ' ') line.Length--;
        Flush();
        var result = string.Join(newLine, lines).TrimEnd();
        formatted = result + (text.EndsWith('\n') ? newLine : string.Empty);
        return true;
    }

    private static bool TryTokenizeSql(string text, out List<SqlToken> tokens, out string error)
    {
        tokens = [];
        error = string.Empty;
        var i = 0;
        var parens = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            if (ch == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                var end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                tokens.Add(new SqlToken(SqlTokenKind.LineComment, text[i..end]));
                i = end;
                continue;
            }
            if (ch == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { error = Localization.TCurrent("i18n.service.editor.sql_unclosed_comment"); return false; }
                tokens.Add(new SqlToken(SqlTokenKind.BlockComment, text[i..(end + 2)]));
                i = end + 2;
                continue;
            }
            if (ch is '\'' or '"' or '`')
            {
                var quote = ch;
                var start = i++;
                var closed = false;
                while (i < text.Length)
                {
                    if (text[i] == quote)
                    {
                        if (i + 1 < text.Length && text[i + 1] == quote) { i += 2; continue; }
                        i++;
                        closed = true;
                        break;
                    }
                    if (text[i] == '\\' && i + 1 < text.Length) { i += 2; continue; }
                    i++;
                }
                if (!closed) { error = Localization.TCurrent("i18n.service.editor.sql_unclosed_quote"); return false; }
                tokens.Add(new SqlToken(SqlTokenKind.String, text[start..i]));
                continue;
            }
            if (char.IsLetter(ch) || ch is '_' or '@' or '#' or ':' )
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '@' or '#' or '$')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Word, text[start..i]));
                continue;
            }
            if (char.IsDigit(ch))
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '.')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Number, text[start..i]));
                continue;
            }
            var two = i + 1 < text.Length ? text.Substring(i, 2) : string.Empty;
            if (two is ">=" or "<=" or "<>" or "!=" or "||" or "::" or "->" or "=>")
            {
                tokens.Add(new SqlToken(SqlTokenKind.Symbol, two));
                i += 2;
                continue;
            }
            if (ch == '(') parens++;
            else if (ch == ')') { parens--; if (parens < 0) { error = Localization.TCurrent("i18n.service.editor.sql_paren_mismatch"); return false; } }
            tokens.Add(new SqlToken(SqlTokenKind.Symbol, ch.ToString()));
            i++;
        }
        if (parens != 0) { error = Localization.TCurrent("i18n.service.editor.sql_paren_mismatch"); return false; }
        return true;
    }

}