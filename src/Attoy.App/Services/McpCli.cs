using Attoy.Ai;
using Attoy.Core.Platform;
using Attoy.Mcp;

namespace Attoy.App.Services;

/// <summary>Headless CLI entry points: attoy mcp-serve and attoy mcp-bridge.</summary>
public static class McpCli
{
    public static async Task<int> RunServeAsync(string[] args)
    {
        string? dataDir = null;
        var access = McpAccessLevel.Observe;
        var allowShell = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data-dir" when i + 1 < args.Length:
                    dataDir = args[++i];
                    break;
                case "--access" when i + 1 < args.Length:
                    access = args[++i].ToLowerInvariant() switch
                    {
                        "observe" => McpAccessLevel.Observe,
                        "ask" => McpAccessLevel.Ask,
                        "all" => McpAccessLevel.All,
                        _ => throw new ArgumentException(Localization.TCurrent("i18n.service.mcp_cli.invalid_access")),
                    };
                    break;
                case "--allow-shell":
                    allowShell = true;
                    break;
                case "--help":
                case "-h":
                    Console.Error.WriteLine("Usage: attoy mcp-serve [--data-dir <path>] [--access observe|ask|all] [--allow-shell]");
                    return 0;
                default:
                    Console.Error.WriteLine("Unknown mcp-serve option: " + args[i]);
                    return 2;
            }
        }
        var dir = string.IsNullOrWhiteSpace(dataDir)
            ? DataDirectory.EffectiveDirectory(DataDirectory.Current())
            : Path.GetFullPath(dataDir);
        using var services = AppServices.OpenDirectory(dir);
        var host = new AiToolHost(services);
        try
        {
            var catalog = AiToolCatalog.CreateDefault();
            var audit = new AiAuditLog(Path.Combine(dir, "ai-audit.jsonl"));
            // In headless stdio mode there is no UI approval prompt: Ask requires --allow-shell,
            // All allows Medium/High but Critical remains denied without a prompt.
            var adapter = new McpToolHandlerAdapter(catalog, host, new AiApprovalGate(prompt: null), audit, allowShell);
            var server = new McpStdioServer(adapter, access, new McpAuditLogSink(audit), "Attoy", AppVersion.Value);
            await server.RunAsync(Console.In, Console.Out).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mcp-serve failed: " + ex.Message);
            return 1;
        }
        finally
        {
            host.Dispose();
        }
    }

    public static async Task<int> RunBridgeAsync(string[] args)
    {
        var url = "http://127.0.0.1:17890/mcp";
        string? token = Environment.GetEnvironmentVariable("ATTOY_MCP_TOKEN");
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Length:
                    url = args[++i];
                    break;
                case "--token" when i + 1 < args.Length:
                    token = args[++i];
                    break;
                case "--help":
                case "-h":
                    Console.Error.WriteLine("Usage: attoy mcp-bridge [--url http://127.0.0.1:17890/mcp] [--token <token>]");
                    return 0;
                default:
                    Console.Error.WriteLine("Unknown mcp-bridge option: " + args[i]);
                    return 2;
            }
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("mcp-bridge requires --token or ATTOY_MCP_TOKEN");
            return 2;
        }
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            var bridge = new HttpMcpBridge(new Uri(url), token, Console.Error);
            await bridge.RunAsync(Console.In, Console.Out, CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("mcp-bridge failed: " + ex.Message);
            return 1;
        }
    }
}
