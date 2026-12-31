using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Attoy.Ai;

namespace Attoy.Tests.Ai;

/// <summary>Runs real installed CLI binaries against deterministic local loopback mock model endpoints.</summary>
[TestClass]
[DoNotParallelize]
public sealed class RealCliInteropTests
{
    [TestMethod]
    public async Task Real_opencode_v2_runs_through_attoy_runner_against_local_mock_provider()
    {
        var discovery = AiCliDiscovery.Discover("opencode");
        if (!discovery.Installed) Assert.Inconclusive("opencode CLI is not installed in this environment");

        var temp = Path.Combine(Path.GetTempPath(), "attoy-real-opencode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        using var server = new LoopbackOpenAiServer("hello from local mock");
        var envKeys = new[]
        {
            "HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME",
            "ATTOY_MOCK_KEY", "OPENCODE_DISABLE_AUTOUPDATE", "OPENCODE_DISABLE_PROJECT_CONFIG", "OPENCODE_DISABLE_CLAUDE_CODE",
            "OPENCODE_CONFIG_CONTENT",
        };
        var oldEnv = envKeys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            var home = Path.Combine(temp, "home");
            var configHome = Path.Combine(temp, "config");
            var configDir = Path.Combine(configHome, "opencode");
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(configDir);
            var config = new Dictionary<string, object?>
            {
                ["$schema"] = "https://opencode.ai/config.json",
                ["providers"] = new Dictionary<string, object?>
                {
                    ["mock"] = new Dictionary<string, object?>
                    {
                        ["name"] = "Mock",
                        ["env"] = new[] { "ATTOY_MOCK_KEY" },
                        ["package"] = "@opencode/ai/providers/openai-compatible",
                        ["settings"] = new Dictionary<string, object?> { ["baseURL"] = server.BaseUrl },
                        ["models"] = new Dictionary<string, object?>
                        {
                            ["mock-model"] = new Dictionary<string, object?>
                            {
                                ["name"] = "mock-model",
                                ["capabilities"] = new Dictionary<string, object?>
                                {
                                    ["tools"] = false,
                                    ["input"] = new[] { "text" },
                                    ["output"] = new[] { "text" },
                                },
                                ["limit"] = new Dictionary<string, object?> { ["context"] = 10000, ["output"] = 1000 },
                            },
                        },
                    },
                },
            };
            await File.WriteAllTextAsync(Path.Combine(configDir, "opencode.json"),
                JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", configHome);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(temp, "data"));
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(temp, "cache"));
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", Path.Combine(temp, "state"));
            Environment.SetEnvironmentVariable("ATTOY_MOCK_KEY", "local-test-key");
            Environment.SetEnvironmentVariable("OPENCODE_DISABLE_AUTOUPDATE", "1");
            Environment.SetEnvironmentVariable("OPENCODE_DISABLE_PROJECT_CONFIG", "1");
            Environment.SetEnvironmentVariable("OPENCODE_DISABLE_CLAUDE_CODE", "1");
            Environment.SetEnvironmentVariable("OPENCODE_CONFIG_CONTENT", null);

            var workspaceRoot = Path.Combine(temp, "workspace");
            Directory.CreateDirectory(workspaceRoot);
            var provider = new AiProvider
            {
                Id = "opencode-real",
                Name = "OpenCode",
                Kind = AiProviderKind.LocalCli,
                CliAdapterId = "opencode",
                CliPath = discovery.ExecutablePath,
                Model = "mock/mock-model",
            };
            var response = await AiCliRunner.CompleteAsync(
                provider,
                [new AiChatMessage("system", "be concise"), new AiChatMessage("user", "real opencode stdin question")],
                null, workspaceRoot, timeout: TimeSpan.FromSeconds(40));
            Assert.AreEqual("hello from local mock", response.Content);
            Assert.AreEqual(3, response.PromptTokens);
            Assert.AreEqual(4, response.CompletionTokens);
            Assert.IsTrue(server.Requests.Any(body =>
                body.Contains("real opencode stdin question", StringComparison.Ordinal) &&
                body.Contains("be concise", StringComparison.Ordinal)),
                "local mock provider did not receive the real CLI prompt");
            Assert.IsFalse(server.Requests.Any(body => body.Contains("local-test-key", StringComparison.Ordinal)),
                "provider key must stay in the CLI environment, not the HTTP body");
            Assert.IsFalse(Directory.EnumerateFileSystemEntries(workspaceRoot).Any(), "runner workspace should be cleaned up");
        }
        finally
        {
            foreach (var (key, value) in oldEnv) Environment.SetEnvironmentVariable(key, value);
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Windows_cmd_scripted_cli_shims_run_all_seven_adapters()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows-only scripted CLI shim test");
        var temp = Path.Combine(Path.GetTempPath(), "attoy-win-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var workspaceRoot = Path.Combine(temp, "workspace");
            var bin = Path.Combine(temp, "bin");
            Directory.CreateDirectory(workspaceRoot);
            Directory.CreateDirectory(bin);
            foreach (var adapter in AiCliAdapters.All)
            {
                var lines = new List<string>
                {
                    "@echo off",
                    "echo %* | findstr /C:\"plugin\" >nul",
                    "if not errorlevel 1 (",
                    "  echo []",
                    "  exit /b 0",
                    ")",
                };
                if (adapter.Id == "opencode")
                {
                    lines.AddRange(
                    [
                        "echo %* | findstr /C:\"--help\" >nul",
                        "if not errorlevel 1 (",
                        "  echo   --standalone  private server",
                        "  exit /b 0",
                        ")",
                        "echo %* | findstr /C:\"debug config\" >nul",
                        "if not errorlevel 1 (",
                        "  echo []",
                        "  exit /b 0",
                        ")",
                    ]);
                }
                lines.Add("more >nul");
                switch (adapter.Id)
                {
                    case "claude-code":
                    case "codebuddy":
                    case "qoder":
                        lines.Add("echo {\"type\":\"result\",\"subtype\":\"success\",\"result\":\"hello\",\"usage\":{\"input_tokens\":3,\"output_tokens\":2}}");
                        break;
                    case "codex":
                        lines.Add("echo {\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"hello\"}}");
                        lines.Add("echo {\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":3,\"output_tokens\":2}}");
                        break;
                    case "opencode":
                        lines.Add("echo {\"type\":\"text\",\"part\":{\"text\":\"hello\"}}");
                        lines.Add("echo {\"type\":\"step_finish\",\"part\":{\"reason\":\"stop\",\"tokens\":{\"input\":3,\"output\":2}}}");
                        break;
                    case "pi":
                        lines.Add("echo {\"type\":\"session\",\"version\":3,\"id\":\"s\"}");
                        lines.Add("echo {\"type\":\"message_end\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"hello\"}]},\"usage\":{\"input\":3,\"output\":2}}");
                        lines.Add("echo {\"type\":\"agent_settled\",\"aborted\":false}");
                        break;
                    default:
                        lines.Add("echo {\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"response\":\"hello\",\"usage\":{\"input_tokens\":3,\"output_tokens\":2}}}");
                        break;
                }
                lines.Add("exit /b 0");
                var script = Path.Combine(bin, adapter.Program + ".cmd");
                await File.WriteAllLinesAsync(script, lines, new UTF8Encoding(false));
                var provider = new AiProvider
                {
                    Id = "win-" + adapter.Id,
                    Name = adapter.Name,
                    Kind = AiProviderKind.LocalCli,
                    CliAdapterId = adapter.Id,
                    CliPath = script,
                    Model = "default",
                };
                var response = await AiCliRunner.CompleteAsync(provider, [new AiChatMessage("user", "windows shim question")], null, workspaceRoot, timeout: TimeSpan.FromSeconds(20));
                Assert.AreEqual("hello", response.Content, adapter.Id);
                Assert.AreEqual(3, response.PromptTokens, adapter.Id);
                Assert.AreEqual(2, response.CompletionTokens, adapter.Id);
                Assert.IsFalse(Directory.EnumerateFileSystemEntries(workspaceRoot).Any(), adapter.Id + " workspace should be cleaned up");
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private sealed class LoopbackOpenAiServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string _reply;

        public LoopbackOpenAiServer(string reply)
        {
            _reply = reply;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/v1";
            _ = Task.Run(AcceptLoopAsync);
        }

        public string BaseUrl { get; }
        public List<string> Requests { get; } = [];

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (Exception) { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            try
            {
                using var _ = client;
                using var stream = client.GetStream();
                var headerBytes = new List<byte>();
                var buffer = new byte[1];
                while (headerBytes.Count < 64 * 1024)
                {
                    var read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) return;
                    headerBytes.Add(buffer[0]);
                    var count = headerBytes.Count;
                    if (count >= 4 && headerBytes[count - 4] == '\r' && headerBytes[count - 3] == '\n' &&
                        headerBytes[count - 2] == '\r' && headerBytes[count - 1] == '\n') break;
                }
                var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                var contentLength = 0;
                foreach (var line in headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(line["Content-Length:".Length..].Trim(), out var length))
                        contentLength = length;
                }
                var body = new byte[contentLength];
                var offset = 0;
                while (offset < contentLength)
                {
                    var read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), _cts.Token);
                    if (read <= 0) break;
                    offset += read;
                }
                var bodyText = Encoding.UTF8.GetString(body, 0, offset);
                lock (Requests) Requests.Add(bodyText);
                var sse = BuildSse(_reply);
                var header = $"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nContent-Length: {sse.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), _cts.Token);
                await stream.WriteAsync(sse, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
            catch (Exception) { }
        }

        private static byte[] BuildSse(string reply)
        {
            var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var chunks = new object[]
            {
                new
                {
                    id = "chatcmpl-local", @object = "chat.completion.chunk", created, model = "mock-model",
                    choices = new[] { new { index = 0, delta = new { role = "assistant", content = reply }, finish_reason = (string?)null } },
                },
                new
                {
                    id = "chatcmpl-local", @object = "chat.completion.chunk", created, model = "mock-model",
                    choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } },
                    usage = new { prompt_tokens = 3, completion_tokens = 4, total_tokens = 7 },
                },
            };
            var builder = new StringBuilder();
            foreach (var chunk in chunks)
                builder.Append("data: ").Append(JsonSerializer.Serialize(chunk)).Append("\n\n");
            builder.Append("data: [DONE]\n\n");
            return Encoding.UTF8.GetBytes(builder.ToString());
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
