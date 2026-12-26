using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Mcp;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiPresetAndAuditTests
{
    [TestMethod]
    public void Provider_presets_are_valid_and_mcp_presets_cover_fifteen_clients()
    {
        Assert.IsGreaterThanOrEqualTo(10, AiProviderPresets.All.Count);
        foreach (var preset in AiProviderPresets.All)
        {
            var provider = AiProviderValidator.Normalize(new AiProvider
            {
                Id = "ai_" + preset.Id,
                Name = preset.Name,
                Kind = preset.Kind,
                Endpoint = preset.Endpoint,
                Model = preset.SuggestedModel,
            });
            Assert.IsEmpty(AiProviderValidator.Validate(provider), preset.Id);
        }
        Assert.AreEqual("deepseek", AiProviderPresets.Find("deepseek")!.Id);

        Assert.HasCount(15, McpClientPresets.All);
        var claude = McpClientPresets.Render("claude", "http://127.0.0.1:17890/mcp", "tok");
        StringAssert.Contains(claude, "mcpServers");
        StringAssert.Contains(claude, "Bearer tok");
        var codex = McpClientPresets.Render("codex", "http://127.0.0.1:17890/mcp", "tok");
        StringAssert.Contains(codex, "[mcp_servers.attoy]");
        var codebuddy = McpClientPresets.Render("codebuddy", "http://127.0.0.1:17890/mcp", "tok");
        StringAssert.Contains(codebuddy, "codebuddy mcp add");
        var vscode = McpClientPresets.Render("vscode", "http://127.0.0.1:17890/mcp", "tok");
        StringAssert.Contains(vscode, "\"servers\"");
        StringAssert.Contains(McpClientPresets.Render("windsurf", "http://127.0.0.1:17890/mcp", "tok"), "serverUrl");
        StringAssert.Contains(McpClientPresets.Render("opencode", "http://127.0.0.1:17890/mcp", "tok"), "\"mcp\"");
        StringAssert.Contains(McpClientPresets.Render("zcode", "http://127.0.0.1:17890/mcp", "tok"), "\"servers\"");
        StringAssert.Contains(McpClientPresets.Render("deepseek", "http://127.0.0.1:17890/mcp", "tok"), "dsh-mcp-client");
        Assert.ThrowsExactly<ArgumentException>(() => McpClientPresets.Render("missing", "http://127.0.0.1:17890/mcp", "tok"));
    }

    [TestMethod]
    public void Audit_log_applies_thirty_day_retention_and_exports_redacted_lines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-audit-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "ai-audit.jsonl");
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var log = new AiAuditLog(path, maxEntries: 10, retention: TimeSpan.FromDays(30), now: () => now);
        log.Append("host_query", AiRiskLevel.Low, true, true, "h", "{\"query\":\"prod\"}", "ok token=secret123");
        now = now.AddDays(31);
        log.Append("terminal_exec", AiRiskLevel.High, true, true, "h", "{\"command\":\"ls\"}", "done");
        var entries = log.ReadTail(10);
        Assert.HasCount(1, entries);
        Assert.AreEqual("terminal_exec", entries[0].Tool);
        Assert.DoesNotContain("secret123", File.ReadAllText(path));

        var export = Path.Combine(dir, "export.jsonl");
        log.ExportToFile(export);
        Assert.IsTrue(File.Exists(export));
        StringAssert.Contains(File.ReadAllText(export), "terminal_exec");
        Assert.AreEqual(0, log.Prune(now.AddDays(1)));
        Assert.AreEqual(1, log.Prune(now.AddDays(31)));
        Assert.IsEmpty(log.ReadTail(10));
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
