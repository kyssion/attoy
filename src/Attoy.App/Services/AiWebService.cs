using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Attoy.App.Services;

public sealed class AiWebException : Exception
{
    public AiWebException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Minimal public-web search (Bing RSS) and HTTPS page reader for the AI assistant.
/// Blocks credentials/fragments, non-HTTPS URLs, loopback/private literal addresses and
/// redirects to disallowed hosts; binds response size and returned text.
/// </summary>
public sealed class AiWebService : IDisposable
{
    public const int MaxQueryLength = 500;
    public const int MaxUrlLength = 4096;
    public const int MaxResponseBytes = 2 * 1024 * 1024;
    public const int MaxOutputChars = 20_000;
    private static readonly Regex ScriptStyle = new(
        @"(?is)<(script|style|noscript)[^>]*>.*?</\1>",
        RegexOptions.Compiled);
    private static readonly Regex Comment = new(@"(?s)<!--.*?-->", RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"(?s)<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"[ \t\f\v]+", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new(@"\n{3,}", RegexOptions.Compiled);

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Uri _searchEndpoint;
    private const string UserAgent = "Attoy AI Web (+https://github.com/attoy)";

    public AiWebService(HttpMessageHandler? handler = null, Uri? searchEndpoint = null)
    {
        if (handler is null)
        {
            handler = new HttpClientHandler { AllowAutoRedirect = false };
            _ownsClient = true;
        }
        _client = new HttpClient(handler, disposeHandler: _ownsClient) { Timeout = TimeSpan.FromSeconds(20) };
        _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        _searchEndpoint = searchEndpoint ?? new Uri("https://www.bing.com/search");
    }

    public async Task<string> SearchAsync(string query, int limit = 5, CancellationToken cancellationToken = default)
    {
        var text = (query ?? string.Empty).Trim();
        if (text.Length is < 1 or > MaxQueryLength) throw new AiWebException("query 长度必须在 1–500 字符之间");
        limit = limit is < 1 or > 10 ? 5 : limit;
        var uri = new Uri(_searchEndpoint + (_searchEndpoint.Query.Length > 0 ? "&" : "?") +
            "format=rss&count=" + limit + "&q=" + Uri.EscapeDataString(text));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept", "application/rss+xml, application/xml, text/xml");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new AiWebException($"搜索失败（HTTP {(int)response.StatusCode}）");
        var body = await ReadLimitedAsync(response, cancellationToken).ConfigureAwait(false);
        var xml = Encoding.UTF8.GetString(body);
        try
        {
            var document = XDocument.Parse(xml);
            var items = document.Descendants("item").Take(limit).ToList();
            if (items.Count == 0) return "没有搜索结果。";
            var builder = new StringBuilder();
            var index = 1;
            foreach (var item in items)
            {
                var title = CleanSnippet(item.Element("title")?.Value, 200);
                var link = item.Element("link")?.Value?.Trim() ?? string.Empty;
                var snippet = CleanSnippet(item.Element("description")?.Value, 300);
                builder.Append(index++).Append(". ").Append(title).Append('\n');
                if (link.Length > 0) builder.Append(link).Append('\n');
                if (snippet.Length > 0) builder.Append(snippet).Append('\n');
                builder.Append('\n');
            }
            return builder.ToString().TrimEnd();
        }
        catch (Exception ex) when (ex is System.Xml.XmlException)
        {
            throw new AiWebException("搜索结果无法解析", ex);
        }
    }

    public async Task<string> FetchAsync(string url, CancellationToken cancellationToken = default)
    {
        var current = ValidatePublicHttpsUrl(url);
        for (var redirect = 0; redirect <= 3; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,text/plain;q=0.8,application/json;q=0.7");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirect == 3) throw new AiWebException("重定向次数过多");
                var location = response.Headers.Location ?? throw new AiWebException("重定向缺少 Location");
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                current = ValidatePublicHttpsUrl(next.AbsoluteUri);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new AiWebException($"读取网页失败（HTTP {(int)response.StatusCode}）");
            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxResponseBytes) throw new AiWebException("网页超过 2 MiB 上限");
            var bytes = await ReadLimitedAsync(response, cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "text/plain";
            var text = DecodeBody(bytes);
            if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
                text = ExtractText(text);
            text = text.Trim();
            if (text.Length == 0) return "网页没有可读文本。";
            var header = $"URL: {current.AbsoluteUri}\n\n";
            if (text.Length > MaxOutputChars) text = text[..MaxOutputChars] + "\n…（内容已截断）";
            return header + text;
        }
        throw new AiWebException("重定向次数过多");
    }

    public static Uri ValidatePublicHttpsUrl(string? url)
    {
        var text = (url ?? string.Empty).Trim();
        if (text.Length is < 1 or > MaxUrlLength) throw new AiWebException("url 长度必须在 1–4096 字符之间");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new AiWebException("url 必须是无凭据、无 fragment 的公共 HTTPS 地址");
        if (IsBlockedHost(uri.Host))
            throw new AiWebException("拒绝访问本机或私有网络地址");
        return uri;
    }

    private static bool IsBlockedHost(string host)
    {
        var lower = host.Trim('[', ']').ToLowerInvariant();
        if (lower is "localhost" or "localhost.localdomain" or "metadata.google.internal" ||
            lower.EndsWith(".localhost", StringComparison.Ordinal) || lower.EndsWith(".local", StringComparison.Ordinal) ||
            lower.EndsWith(".internal", StringComparison.Ordinal))
            return true;
        if (!IPAddress.TryParse(lower, out var address)) return false;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 10) return true;
            if (bytes[0] == 127) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) return true;
            if (bytes[0] == 0) return true;
        }
        return false;
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            if (buffer.Length + read > MaxResponseBytes) throw new AiWebException("响应超过 2 MiB 上限");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static string DecodeBody(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static string ExtractText(string html)
    {
        var text = Comment.Replace(html, " ");
        text = ScriptStyle.Replace(text, " ");
        text = Regex.Replace(text, @"(?i)<br\s*/?>|</p>|</div>|</li>|</h[1-6]>", "\n", RegexOptions.Compiled);
        text = Tag.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = text.Replace('\r', '\n');
        text = Whitespace.Replace(text, " ");
        text = string.Join('\n', text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));
        return BlankLines.Replace(text, "\n\n");
    }

    private static string CleanSnippet(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var value = Tag.Replace(WebUtility.HtmlDecode(text), " ");
        value = Whitespace.Replace(value, " ").Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
