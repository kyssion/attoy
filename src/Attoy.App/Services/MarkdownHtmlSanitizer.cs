using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.App.Services;

public sealed record MarkdownHtmlTag(
    string Name, bool IsClosing, bool IsSelfClosing, IReadOnlyDictionary<string, string> Attributes);

/// <summary>Converts a bounded safe subset of HTML into Markdown inline runs without scripting or active URLs.</summary>
public static partial class MarkdownHtmlSanitizer
{
    private static readonly HashSet<string> DangerousTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "iframe", "object", "embed", "svg", "math", "template", "noscript", "form", "title", "head", "meta", "link", "base",
    };

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "header", "footer", "main", "aside", "ul", "ol", "li", "blockquote", "pre",
        "table", "thead", "tbody", "tfoot", "tr", "td", "th", "h1", "h2", "h3", "h4", "h5", "h6", "details", "summary", "figure", "figcaption", "hr",
    };

    private static readonly HashSet<string> FormattingTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "b", "strong", "i", "em", "code", "a",
    };

    [GeneratedRegex("""([A-Za-z_:][A-Za-z0-9_.:-]*)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?""", RegexOptions.Compiled)]
    private static partial Regex AttributeRegex();

    public static bool IsDangerousTag(string name) => DangerousTags.Contains(name);
    public static bool IsBlockTag(string name) => BlockTags.Contains(name);

    public static bool TryReadTag(string text, int start, out MarkdownHtmlTag? tag, out int endIndex)
    {
        tag = null;
        endIndex = start;
        if (string.IsNullOrEmpty(text) || start < 0 || start >= text.Length || text[start] != '<') return false;
        if (start + 1 >= text.Length) return false;
        if (text.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal) ||
            text.AsSpan(start).StartsWith("<!", StringComparison.Ordinal) ||
            text.AsSpan(start).StartsWith("<?", StringComparison.Ordinal))
            return false;
        var i = start + 1;
        var closing = false;
        if (text[i] == '/')
        {
            closing = true;
            i++;
        }
        var nameStart = i;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or ':' or '_')) i++;
        if (i == nameStart) return false;
        var name = text[nameStart..i].ToLowerInvariant();
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var quote = '\0';
        var tagContentStart = i;
        var selfClosing = false;
        while (i < text.Length)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                i++;
                continue;
            }
            if (ch is '"' or '\'')
            {
                quote = ch;
                i++;
                continue;
            }
            if (ch == '>')
            {
                selfClosing = i > start && text[i - 1] == '/';
                var content = text[tagContentStart..i];
                foreach (Match match in AttributeRegex().Matches(content))
                {
                    var key = match.Groups[1].Value;
                    if (key.StartsWith('/') || key.Equals("on", StringComparison.OrdinalIgnoreCase) || IsEventHandler(key)) continue;
                    var value = match.Groups[2].Success ? match.Groups[2].Value
                        : match.Groups[3].Success ? match.Groups[3].Value
                        : match.Groups[4].Success ? match.Groups[4].Value
                        : string.Empty;
                    attributes[key] = WebUtility.HtmlDecode(value) ?? string.Empty;
                }
                tag = new MarkdownHtmlTag(name, closing, selfClosing, attributes);
                endIndex = i + 1;
                return true;
            }
            i++;
        }
        return false;
    }

    private static bool IsEventHandler(string name) =>
        name.Length > 2 && name.StartsWith("on", StringComparison.OrdinalIgnoreCase) && char.IsLetter(name[2]);

    public static string? SanitizeLinkUrl(string? url)
    {
        var value = WebUtility.HtmlDecode(url ?? string.Empty).Trim();
        if (value.Length == 0 || value.Any(char.IsControl)) return null;
        var compact = new string(value.Where(ch => !char.IsWhiteSpace(ch) && !char.IsControl(ch)).ToArray()).ToLowerInvariant();
        if (compact.StartsWith("javascript:", StringComparison.Ordinal) ||
            compact.StartsWith("data:", StringComparison.Ordinal) ||
            compact.StartsWith("vbscript:", StringComparison.Ordinal) ||
            compact.StartsWith("file:", StringComparison.Ordinal))
            return null;
        if (compact.StartsWith("http://", StringComparison.Ordinal) ||
            compact.StartsWith("https://", StringComparison.Ordinal) ||
            compact.StartsWith("mailto:", StringComparison.Ordinal) ||
            value.StartsWith('#') || value.StartsWith('/') ||
            value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith("../", StringComparison.Ordinal))
            return value;
        var schemeEnd = value.IndexOf(':');
        if (schemeEnd >= 0)
        {
            var slash = value.IndexOfAny(['/', '?', '#']);
            if (slash < 0 || schemeEnd < slash) return null;
        }
        return value;
    }

    public static string? SanitizeImageUrl(string? url)
    {
        var value = WebUtility.HtmlDecode(url ?? string.Empty).Trim();
        if (value.Length == 0 || value.Any(char.IsControl)) return null;
        var compact = new string(value.Where(ch => !char.IsWhiteSpace(ch) && !char.IsControl(ch)).ToArray()).ToLowerInvariant();
        if (compact.StartsWith("//", StringComparison.Ordinal)) return null;
        if (compact.Any(ch => ch is '"' or '\'' or '<' or '>')) return null;
        var colon = compact.IndexOf(':');
        if (colon > 0 && compact[..colon].All(ch => char.IsLetterOrDigit(ch) || ch is '+' or '-' or '.')) return null;
        return value;
    }

    public static IReadOnlyList<MarkdownInline> Parse(string? html)
    {
        var text = html ?? string.Empty;
        var builder = new Builder();
        var i = 0;
        while (i < text.Length)
        {
            if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 3;
                continue;
            }
            if (text[i] == '<' && TryReadTag(text, i, out var tag, out var tagEnd))
            {
                var name = tag!.Name;
                if (tag.IsClosing)
                {
                    builder.OnClose(name);
                    i = tagEnd;
                    continue;
                }
                if (DangerousTags.Contains(name))
                {
                    if (tag.IsSelfClosing) { i = tagEnd; continue; }
                    i = SkipDangerousElement(text, tagEnd, name);
                    continue;
                }
                if (name == "br")
                {
                    builder.LineBreak();
                    i = tagEnd;
                    continue;
                }
                if (name == "img")
                {
                    var src = tag.Attributes.TryGetValue("src", out var rawSrc) ? SanitizeImageUrl(rawSrc) : null;
                    if (src is not null)
                    {
                        var alt = tag.Attributes.TryGetValue("alt", out var altValue) ? WebUtility.HtmlDecode(altValue) : string.Empty;
                        builder.Image(alt, src);
                    }
                    i = tagEnd;
                    continue;
                }
                if (name is "b" or "strong" or "i" or "em" or "code" or "a" or "p" or "div" or "li" or "tr" or "td" or "th" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "pre" or "hr" or "ul" or "ol" or "table" or "thead" or "tbody" or "tfoot" or "section" or "article" or "header" or "footer" or "main" or "aside" or "details" or "summary" or "figure" or "figcaption")
                {
                    if (BlockTags.Contains(name)) builder.BlockTag(name);
                    if (!tag.IsSelfClosing && FormattingTags.Contains(name))
                    {
                        string? link = null;
                        if (name == "a" && tag.Attributes.TryGetValue("href", out var href))
                            link = SanitizeLinkUrl(href);
                        builder.Open(name, link);
                    }
                }
                i = tagEnd;
                continue;
            }
            var next = text.IndexOf('<', i);
            if (next < 0) next = text.Length;
            if (next > i) builder.Text(text[i..next]);
            i = next > i ? next : i + 1;
        }
        return builder.Finish();
    }

    public static int SkipDangerousElement(string text, int start, string tagName)
    {
        var depth = 1;
        var i = start;
        while (i < text.Length)
        {
            var next = text.IndexOf('<', i);
            if (next < 0) return text.Length;
            if (!TryReadTag(text, next, out var tag, out var end))
            {
                if (text.AsSpan(next).StartsWith("<!--", StringComparison.Ordinal))
                {
                    var commentEnd = text.IndexOf("-->", next + 4, StringComparison.Ordinal);
                    i = commentEnd < 0 ? text.Length : commentEnd + 3;
                    continue;
                }
                i = next + 1;
                continue;
            }
            if (string.Equals(tag!.Name, tagName, StringComparison.OrdinalIgnoreCase) && !tag.IsSelfClosing)
            {
                if (tag.IsClosing)
                {
                    depth--;
                    if (depth == 0) return end;
                }
                else
                {
                    depth++;
                }
            }
            i = end;
        }
        return text.Length;
    }

    private sealed class Builder
    {
        private readonly List<MarkdownInline> _runs = [];
        private readonly StringBuilder _plain = new();
        private readonly List<(string Tag, bool Bold, bool Italic, bool Code, string? Link)> _stack = [];
        private bool _bold;
        private bool _italic;
        private bool _code;
        private string? _link;

        public void Text(string text) => _plain.Append(text);

        public void BlockTag(string name)
        {
            Flush();
            EnsureBreak();
            if (name == "hr")
            {
                _runs.Add(new MarkdownInline("────────", false, false, false));
                EnsureBreak();
            }
        }

        public void LineBreak()
        {
            Flush();
            _plain.Append('\n');
        }

        public void Image(string alt, string src)
        {
            Flush();
            _runs.Add(new MarkdownInline(alt, _bold, _italic, _code, null, src));
        }

        public void Open(string tag, string? link)
        {
            Flush();
            _stack.Add((tag, _bold, _italic, _code, _link));
            switch (tag)
            {
                case "b" or "strong": _bold = true; break;
                case "i" or "em": _italic = true; break;
                case "code": _code = true; break;
                case "a": _link = link; break;
            }
        }

        public void OnClose(string tag)
        {
            if (BlockTags.Contains(tag))
            {
                Flush();
                EnsureBreak();
            }
            if (!FormattingTags.Contains(tag)) return;
            Flush();
            var index = _stack.FindLastIndex(entry => string.Equals(entry.Tag, tag, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            var previous = _stack[index];
            _stack.RemoveRange(index, _stack.Count - index);
            _bold = previous.Bold;
            _italic = previous.Italic;
            _code = previous.Code;
            _link = previous.Link;
        }

        public IReadOnlyList<MarkdownInline> Finish()
        {
            Flush();
            while (_runs.Count > 0 && string.IsNullOrWhiteSpace(_runs[0].Text) && _runs[0].ImageUrl is null)
                _runs.RemoveAt(0);
            while (_runs.Count > 0 && string.IsNullOrWhiteSpace(_runs[^1].Text) && _runs[^1].ImageUrl is null)
                _runs.RemoveAt(_runs.Count - 1);
            return _runs;
        }

        private void Flush()
        {
            if (_plain.Length == 0) return;
            var decoded = WebUtility.HtmlDecode(_plain.ToString());
            _plain.Clear();
            if (decoded.Length == 0) return;
            _runs.Add(new MarkdownInline(decoded, _bold, _italic, _code, _link));
        }

        private void EnsureBreak()
        {
            if (_plain.Length > 0)
            {
                if (_plain[^1] != '\n') _plain.Append('\n');
                return;
            }
            if (_runs.Count > 0)
            {
                var last = _runs[^1];
                if (last.ImageUrl is null && last.Text.EndsWith('\n')) return;
                if (last.ImageUrl is null)
                {
                    _runs[^1] = last with { Text = last.Text + "\n" };
                    return;
                }
                _runs.Add(new MarkdownInline("\n", false, false, false));
            }
        }
    }

    private static readonly Regex HtmlSectionRegex = new(
        @"^<(h([1-6])|p|div|li|blockquote|pre)\b[^>]*>(.*?)</\1\s*>$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Extracts block-level HTML structure (headings/paragraphs/lists/quotes/pre/hr) from safe HTML blocks.</summary>
    public static IReadOnlyList<MarkdownHtmlSection> ParseSections(string? html)
    {
        var text = html ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return [];
        var result = new List<MarkdownHtmlSection>();
        var paragraph = new List<string>();
        var orderedDepth = 0;
        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            var joined = string.Join("\n", paragraph);
            paragraph.Clear();
            var inlines = Parse(joined);
            if (inlines.Count > 0) result.Add(new MarkdownHtmlSection("p", 0, inlines));
        }
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { FlushParagraph(); continue; }
            if (Regex.IsMatch(line, @"^<ol\b", RegexOptions.IgnoreCase)) orderedDepth++;
            if (Regex.IsMatch(line, @"^</ol\s*>", RegexOptions.IgnoreCase)) orderedDepth = Math.Max(0, orderedDepth - 1);
            if (Regex.IsMatch(line, @"^<hr\b[^>]*/?>$", RegexOptions.IgnoreCase))
            {
                FlushParagraph();
                result.Add(new MarkdownHtmlSection("hr", 0, []));
                continue;
            }
            var match = HtmlSectionRegex.Match(line);
            if (match.Success)
            {
                FlushParagraph();
                var tag = match.Groups[1].Value.ToLowerInvariant();
                var inner = match.Groups[3].Value;
                if (tag == "pre")
                {
                    var plain = WebUtility.HtmlDecode(Regex.Replace(inner, "<[^>]+>", string.Empty));
                    var pre = new List<MarkdownInline>();
                    if (plain.Length > 0) pre.Add(new MarkdownInline(plain, false, false, true));
                    result.Add(new MarkdownHtmlSection("pre", 0, pre));
                }
                else if (tag.StartsWith('h') && int.TryParse(tag[1..], out var level))
                {
                    var inlines = Parse(inner);
                    if (inlines.Count > 0) result.Add(new MarkdownHtmlSection(tag, Math.Clamp(level, 1, 6), inlines));
                }
                else if (tag == "li")
                {
                    var inlines = Parse(inner);
                    if (inlines.Count > 0) result.Add(new MarkdownHtmlSection("li", 0, inlines, orderedDepth > 0));
                }
                else
                {
                    var inlines = Parse(inner);
                    if (inlines.Count > 0) result.Add(new MarkdownHtmlSection(tag is "blockquote" ? "blockquote" : "p", 0, inlines));
                }
                continue;
            }
            if (line.StartsWith('<') && line.EndsWith('>')) continue;
            paragraph.Add(line);
        }
        FlushParagraph();
        if (result.Count == 0)
        {
            var inlines = Parse(text);
            if (inlines.Count > 0) result.Add(new MarkdownHtmlSection("p", 0, inlines));
        }
        return result;
    }
}
