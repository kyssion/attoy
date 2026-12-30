namespace Attoy.App.Services;

public enum CodeTokenKind
{
    Plain,
    Comment,
    String,
    Keyword,
    Number,
    Type,
    Tag,
    Attribute,
}

public sealed record CodeToken(string Text, CodeTokenKind Kind);

/// <summary>Small bounded line-oriented syntax highlighter used by Markdown fenced code blocks.</summary>
public static class CodeSyntaxHighlighter
{
    private sealed record LanguageProfile(
        HashSet<string> Keywords,
        string? LineComment,
        string? BlockOpen,
        string? BlockClose,
        bool Markup = false,
        bool KeyValue = false,
        bool CaseInsensitive = false,
        bool MarkCapitalizedTypes = false,
        bool Markdown = false);

    private static readonly HashSet<string> EmptySet = new(StringComparer.Ordinal);

    private static readonly HashSet<string> CKeywords = Words(
        "abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile while with yield get set init required");

    private static readonly HashSet<string> JsKeywords = Words(
        "async await break case catch class const continue debugger default delete do else enum export extends false finally for from function get if implements import in instanceof interface let new null of package private protected public readonly return set static super switch this throw true try type typeof undefined var void while with yield");

    private static readonly HashSet<string> GoKeywords = Words(
        "break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var nil true false make new len cap append");

    private static readonly HashSet<string> RustKeywords = Words(
        "as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while");

    private static readonly HashSet<string> JavaKeywords = Words(
        "abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for goto if implements import instanceof int interface long native new null package private protected public return short static strictfp super switch synchronized this throw throws transient true try void volatile while var record sealed permits");

    private static readonly HashSet<string> KotlinKeywords = Words(
        "as break class continue do else false for fun if in interface is null object package return super this throw true try typealias typeof val var when while by catch constructor delegate dynamic field file finally get import init param property receiver set setparam where actual abstract annotation companion const crossinline data enum expect external final infix inline inner internal lateinit noinline open operator out override private protected public reified sealed suspend tailrec vararg");

    private static readonly HashSet<string> SwiftKeywords = Words(
        "associatedtype class deinit enum extension fileprivate func import init inout internal let open operator private protocol public static struct subscript typealias var break case continue default defer do else fallthrough for guard if in repeat return switch where while as Any catch false is nil rethrows super self Self throw throws true try");

    private static readonly HashSet<string> PythonKeywords = Words(
        "and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield match case");

    private static readonly HashSet<string> ShellKeywords = Words(
        "if then else elif fi for while until do done case esac function in select time coproc return exit export local readonly declare typeset unset shift source alias unalias echo cd pwd true false");

    private static readonly HashSet<string> SqlKeywords = Words(
        "add all alter and any as asc begin between by case cast check column commit constraint create cross database default delete desc distinct drop else end exists false foreign from full grant group having in index inner insert into is join key left like limit not null offset on or order outer primary references rename replace restrict revoke right rollback select set table then to true union unique update using values view when where with");

    private static readonly HashSet<string> CssKeywords = Words(
        "important inherit initial unset auto none block inline flex grid absolute relative fixed sticky solid dashed dotted transparent currentcolor");

    private static readonly HashSet<string> YamlKeywords = Words(
        "true false null yes no on off");

    private static readonly HashSet<string> JsonKeywords = Words("true false null");

    private static readonly Dictionary<string, LanguageProfile> Profiles = new(StringComparer.Ordinal)
    {
        ["csharp"] = new(CKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["c"] = new(CKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["javascript"] = new(JsKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["typescript"] = new(JsKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["go"] = new(GoKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["rust"] = new(RustKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["java"] = new(JavaKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["kotlin"] = new(KotlinKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["swift"] = new(SwiftKeywords, "//", "/*", "*/", MarkCapitalizedTypes: true),
        ["python"] = new(PythonKeywords, "#", null, null, MarkCapitalizedTypes: true),
        ["shell"] = new(ShellKeywords, "#", null, null),
        ["sql"] = new(SqlKeywords, "--", "/*", "*/", CaseInsensitive: true),
        ["css"] = new(CssKeywords, null, "/*", "*/", KeyValue: true),
        ["yaml"] = new(YamlKeywords, "#", null, null, KeyValue: true),
        ["toml"] = new(YamlKeywords, "#", null, null, KeyValue: true),
        ["json"] = new(JsonKeywords, null, null, null),
        ["markup"] = new(EmptySet, null, "<!--", "-->", Markup: true),
        ["markdown"] = new(EmptySet, null, null, null, Markdown: true),
    };

    private sealed class ScanState
    {
        public bool InBlockComment;
        public bool InTag;

        public ScanState Clone() => new() { InBlockComment = InBlockComment, InTag = InTag };
    }

    /// <summary>
    /// Line-oriented incremental cache: retains tokens and scanner state per line so only lines
    /// from the first edit are re-tokenized and multi-line comment/tag state stays correct across
    /// the visible viewport.
    /// </summary>
    public sealed class IncrementalSyntaxCache
    {
        private string? _language;
        private List<string> _lines = [];
        private List<IReadOnlyList<CodeToken>> _tokens = [];
        private List<ScanState> _statesAfter = [];

        public void Update(string? code, string? language)
        {
            var text = code ?? string.Empty;
            var normalized = NormalizeLanguage(language);
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
            var languageChanged = !string.Equals(_language, normalized, StringComparison.Ordinal);
            if (languageChanged)
            {
                _language = normalized;
                _lines = [];
                _tokens = [];
                _statesAfter = [];
            }
            var firstChanged = 0;
            if (!languageChanged)
            {
                var common = Math.Min(_lines.Count, lines.Count);
                while (firstChanged < common && string.Equals(_lines[firstChanged], lines[firstChanged], StringComparison.Ordinal))
                    firstChanged++;
                if (firstChanged == common && lines.Count == _lines.Count) return;
                if (firstChanged > _tokens.Count) firstChanged = _tokens.Count;
            }
            _lines = lines;
            if (normalized is null)
            {
                _tokens = lines.Select(line => (IReadOnlyList<CodeToken>)[new CodeToken(line, CodeTokenKind.Plain)]).ToList();
                _statesAfter = lines.Select(_ => new ScanState()).ToList();
                return;
            }
            var profile = Profiles[normalized];
            var state = firstChanged > 0 && firstChanged - 1 < _statesAfter.Count
                ? _statesAfter[firstChanged - 1].Clone()
                : new ScanState();
            if (_tokens.Count > firstChanged) _tokens.RemoveRange(firstChanged, _tokens.Count - firstChanged);
            if (_statesAfter.Count > firstChanged) _statesAfter.RemoveRange(firstChanged, _statesAfter.Count - firstChanged);
            for (var i = firstChanged; i < lines.Count; i++)
            {
                _tokens.Add(ScanLine(lines[i], profile, state));
                _statesAfter.Add(state.Clone());
            }
        }

        public IReadOnlyList<CodeToken> TokensForLine(int lineIndex) =>
            lineIndex >= 0 && lineIndex < _tokens.Count
                ? _tokens[lineIndex]
                : (IReadOnlyList<CodeToken>)[];
    }

    public static IReadOnlyList<IReadOnlyList<CodeToken>> HighlightLines(string? code, string? language)
    {
        var text = code ?? string.Empty;
        var normalized = NormalizeLanguage(language);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (normalized is null) return lines.Select(line => (IReadOnlyList<CodeToken>)[new CodeToken(line, CodeTokenKind.Plain)]).ToList();
        var profile = Profiles[normalized];
        var state = new ScanState();
        var result = new List<IReadOnlyList<CodeToken>>(lines.Length);
        foreach (var line in lines) result.Add(ScanLine(line, profile, state));
        return result;
    }

    public static string? NormalizeLanguage(string? language)
    {
        var value = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0) return null;
        var firstWord = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return firstWord switch
        {
            "cs" or "csharp" or "c#" => "csharp",
            "c" or "h" or "cpp" or "c++" or "cc" or "hpp" => "c",
            "js" or "javascript" or "jsx" or "mjs" or "cjs" => "javascript",
            "ts" or "typescript" or "tsx" => "typescript",
            "go" or "golang" => "go",
            "rs" or "rust" => "rust",
            "java" => "java",
            "kt" or "kotlin" => "kotlin",
            "swift" => "swift",
            "py" or "python" => "python",
            "sh" or "bash" or "zsh" or "shell" or "console" => "shell",
            "sql" or "mysql" or "postgresql" or "sqlite" => "sql",
            "css" or "scss" or "less" => "css",
            "yaml" or "yml" => "yaml",
            "toml" => "toml",
            "json" or "jsonc" => "json",
            "xml" or "html" or "xaml" or "svg" or "htm" => "markup",
            "md" or "markdown" => "markdown",
            _ => null,
        };
    }

    private static IReadOnlyList<CodeToken> ScanLine(string line, LanguageProfile profile, ScanState state)
    {
        var tokens = new List<CodeToken>();
        if (line.Length == 0) return tokens;
        if (profile.Markdown) return ScanMarkdownLine(line);
        var i = 0;
        if (state.InBlockComment)
        {
            var close = profile.BlockClose ?? string.Empty;
            var end = close.Length > 0 ? line.IndexOf(close, StringComparison.Ordinal) : -1;
            if (end < 0)
            {
                Add(tokens, line, CodeTokenKind.Comment);
                return tokens;
            }
            i = end + close.Length;
            Add(tokens, line[..i], CodeTokenKind.Comment);
            state.InBlockComment = false;
        }

        while (i < line.Length)
        {
            if (profile.Markup && state.InTag)
            {
                ScanMarkupTagContent(line, ref i, tokens, state);
                continue;
            }
            if (profile.BlockOpen is { Length: > 0 } blockOpen && profile.BlockClose is { Length: > 0 } blockClose &&
                string.CompareOrdinal(line, i, blockOpen, 0, blockOpen.Length) == 0)
            {
                var end = line.IndexOf(blockClose, i + blockOpen.Length, StringComparison.Ordinal);
                if (end < 0)
                {
                    Add(tokens, line[i..], CodeTokenKind.Comment);
                    state.InBlockComment = true;
                    break;
                }
                var next = end + blockClose.Length;
                Add(tokens, line[i..next], CodeTokenKind.Comment);
                i = next;
                continue;
            }
            if (profile.Markup && line[i] == '<')
            {
                if (string.CompareOrdinal(line, i, "<!--", 0, 4) == 0)
                {
                    var end = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        Add(tokens, line[i..], CodeTokenKind.Comment);
                        state.InBlockComment = true;
                        break;
                    }
                    var next = end + 3;
                    Add(tokens, line[i..next], CodeTokenKind.Comment);
                    i = next;
                    continue;
                }
                ScanMarkupTagOpen(line, ref i, tokens, state);
                continue;
            }
            if (profile.LineComment is { Length: > 0 } marker && IsLineCommentStart(line, i, marker, profile))
            {
                Add(tokens, line[i..], CodeTokenKind.Comment);
                break;
            }
            var ch = line[i];
            if (ch is '"' or '\'' or '`')
            {
                var start = i;
                i++;
                while (i < line.Length)
                {
                    if (line[i] == '\\' && i + 1 < line.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (line[i] == ch)
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                Add(tokens, line[start..i], CodeTokenKind.String);
                continue;
            }
            if (ch == '#' && profile.LineComment is null && !profile.Markup && IsHexColor(line, i))
            {
                var start = i;
                i++;
                while (i < line.Length && Uri.IsHexDigit(line[i])) i++;
                Add(tokens, line[start..i], CodeTokenKind.Number);
                continue;
            }
            if (char.IsDigit(ch))
            {
                var start = i;
                i++;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '.' or '_' or 'x' or 'X')) i++;
                Add(tokens, line[start..i], CodeTokenKind.Number);
                continue;
            }
            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                i++;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                var word = line[start..i];
                var kind = ClassifyWord(line, start, i, word, profile);
                Add(tokens, word, kind);
                continue;
            }
            var singleStart = i;
            i++;
            while (i < line.Length && !IsSpecialStart(line, i, profile)) i++;
            Add(tokens, line[singleStart..i], CodeTokenKind.Plain);
        }
        return tokens;
    }

    private static IReadOnlyList<CodeToken> ScanMarkdownLine(string line)
    {
        var tokens = new List<CodeToken>();
        var trimmed = line.TrimStart();
        var leading = line[..(line.Length - trimmed.Length)];
        if (leading.Length > 0) Add(tokens, leading, CodeTokenKind.Plain);
        if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
        {
            Add(tokens, trimmed, CodeTokenKind.String);
            return tokens;
        }
        if (trimmed.StartsWith('#'))
        {
            Add(tokens, trimmed, CodeTokenKind.Keyword);
            return tokens;
        }
        if (trimmed.StartsWith('>'))
        {
            Add(tokens, trimmed, CodeTokenKind.Comment);
            return tokens;
        }
        var i = 0;
        while (i < trimmed.Length)
        {
            if (trimmed[i] == '`')
            {
                var end = trimmed.IndexOf('`', i + 1);
                if (end > i)
                {
                    Add(tokens, trimmed[i..(end + 1)], CodeTokenKind.String);
                    i = end + 1;
                    continue;
                }
            }
            if (trimmed[i] == '[')
            {
                var close = trimmed.IndexOf(']', i + 1);
                if (close > i + 1)
                {
                    Add(tokens, trimmed[i..(close + 1)], CodeTokenKind.Tag);
                    i = close + 1;
                    continue;
                }
            }
            if (trimmed[i] is '-' or '*' or '+' && i == 0 && i + 1 < trimmed.Length && trimmed[i + 1] == ' ')
            {
                Add(tokens, trimmed[..2], CodeTokenKind.Keyword);
                i = 2;
                continue;
            }
            var start = i++;
            while (i < trimmed.Length && trimmed[i] is not ('`' or '[')) i++;
            Add(tokens, trimmed[start..i], CodeTokenKind.Plain);
        }
        return tokens;
    }

    private static void ScanMarkupTagOpen(string line, ref int i, List<CodeToken> tokens, ScanState state)
    {
        var start = i;
        i++; // <
        if (i < line.Length && line[i] == '/') i++;
        var nameStart = i;
        while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '_' or '-' or ':' or '.')) i++;
        if (i == nameStart)
        {
            Add(tokens, line[start..Math.Min(line.Length, nameStart + 1)], CodeTokenKind.Plain);
            return;
        }
        Add(tokens, line[start..nameStart], CodeTokenKind.Plain);
        Add(tokens, line[nameStart..i], CodeTokenKind.Tag);
        if (i < line.Length && line[i] == '>')
        {
            Add(tokens, ">", CodeTokenKind.Plain);
            i++;
            return;
        }
        state.InTag = true;
        ScanMarkupTagContent(line, ref i, tokens, state);
    }

    private static void ScanMarkupTagContent(string line, ref int i, List<CodeToken> tokens, ScanState state)
    {
        while (i < line.Length)
        {
            if (line[i] == '>')
            {
                Add(tokens, ">", CodeTokenKind.Plain);
                i++;
                state.InTag = false;
                return;
            }
            if (char.IsWhiteSpace(line[i]) || line[i] is '/' or '=')
            {
                var start = i;
                i++;
                while (i < line.Length && (char.IsWhiteSpace(line[i]) || line[i] is '/' or '=')) i++;
                Add(tokens, line[start..i], CodeTokenKind.Plain);
                continue;
            }
            if (line[i] is '"' or '\'')
            {
                var quote = line[i];
                var start = i++;
                while (i < line.Length && line[i] != quote) i++;
                if (i < line.Length) i++;
                Add(tokens, line[start..i], CodeTokenKind.String);
                continue;
            }
            if (char.IsLetter(line[i]) || line[i] is '_' or ':' or '-')
            {
                var start = i;
                i++;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '_' or ':' or '-' or '.')) i++;
                Add(tokens, line[start..i], CodeTokenKind.Attribute);
                continue;
            }
            var plainStart = i++;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not ('/' or '=' or '>' or '"' or '\'')) i++;
            Add(tokens, line[plainStart..i], CodeTokenKind.Plain);
        }
    }

    private static CodeTokenKind ClassifyWord(string line, int start, int end, string word, LanguageProfile profile)
    {
        if (profile.KeyValue)
        {
            var look = end;
            while (look < line.Length && char.IsWhiteSpace(line[look])) look++;
            if (look < line.Length && line[look] is ':' or '=') return CodeTokenKind.Attribute;
        }
        var candidate = profile.CaseInsensitive ? word.ToLowerInvariant() : word;
        if (profile.Keywords.Contains(candidate)) return CodeTokenKind.Keyword;
        if (profile.MarkCapitalizedTypes && char.IsUpper(word[0])) return CodeTokenKind.Type;
        return CodeTokenKind.Plain;
    }

    private static bool IsLineCommentStart(string line, int index, string marker, LanguageProfile profile)
    {
        if (string.CompareOrdinal(line, index, marker, 0, marker.Length) != 0) return false;
        if (marker == "#" && index > 0 && !char.IsWhiteSpace(line[index - 1])) return false;
        if (marker == "--" && profile.CaseInsensitive)
        {
            var after = index + marker.Length;
            if (after < line.Length && !char.IsWhiteSpace(line[after])) return false;
        }
        return true;
    }

    private static bool IsHexColor(string line, int index)
    {
        if (index + 1 >= line.Length || !Uri.IsHexDigit(line[index + 1])) return false;
        var length = 1;
        while (index + length < line.Length && length <= 8 && Uri.IsHexDigit(line[index + length])) length++;
        return length - 1 is 3 or 4 or 6 or 8;
    }

    private static bool IsSpecialStart(string line, int index, LanguageProfile profile)
    {
        var ch = line[index];
        if (ch is '"' or '\'' or '`' || char.IsDigit(ch) || char.IsLetter(ch) || ch == '_') return true;
        if (profile.Markup && ch == '<') return true;
        if (profile.LineComment is { Length: > 0 } marker && IsLineCommentStart(line, index, marker, profile)) return true;
        if (profile.BlockOpen is { Length: > 0 } open && string.CompareOrdinal(line, index, open, 0, open.Length) == 0) return true;
        if (ch == '#' && profile.LineComment is null && !profile.Markup && IsHexColor(line, index)) return true;
        return false;
    }

    private static void Add(List<CodeToken> tokens, string text, CodeTokenKind kind)
    {
        if (text.Length == 0) return;
        if (tokens.Count > 0 && tokens[^1].Kind == kind)
        {
            tokens[^1] = tokens[^1] with { Text = tokens[^1].Text + text };
            return;
        }
        tokens.Add(new CodeToken(text, kind));
    }

    private static HashSet<string> Words(string value) =>
        new(value.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
}
