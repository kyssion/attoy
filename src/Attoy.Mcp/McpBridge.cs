using System.Net.Http.Headers;
using System.Text;

namespace Attoy.Mcp;

/// <summary>Line-delimited stdio ↔ Streamable HTTP MCP bridge (`attoy mcp-bridge`).</summary>
public sealed class HttpMcpBridge
{
    private readonly Uri _endpoint;
    private readonly string _token;
    private readonly TextWriter? _diagnostics;
    private readonly HttpClient _client;
    private string? _sessionId;

    public HttpMcpBridge(Uri endpoint, string token, TextWriter? diagnostics = null, HttpMessageHandler? handler = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("token is required", nameof(token));
        _token = token;
        _diagnostics = diagnostics;
        _client = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(120) } : new HttpClient(handler);
    }

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(line, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (_sessionId is not null)
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
            try
            {
                using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (_sessionId is null && response.Headers.TryGetValues("Mcp-Session-Id", out var sessionValues))
                    _sessionId = sessionValues.FirstOrDefault();
                if (!response.IsSuccessStatusCode)
                {
                    _diagnostics?.WriteLine($"mcp-bridge: HTTP {(int)response.StatusCode}");
                    continue;
                }
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (body.Length == 0) continue;
                await output.WriteLineAsync(body).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                _diagnostics?.WriteLine("mcp-bridge: " + ex.Message);
            }
        }
    }
}
