using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.App.ViewModels;
using Attoy.Core.Hosts;
using Attoy.Core.Settings;
using Attoy.Infrastructure.Storage;
using Attoy.Security;

namespace Attoy.Tests.Ai;

[TestClass]
public sealed class AiCliAdapterTests
{
    private static string CreateTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateExecutable(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [TestMethod]
    public void Catalog_has_seven_adapters_and_discovery_uses_path_custom_and_tilde()
    {
        Assert.HasCount(7, AiCliAdapters.All);
        Assert.AreEqual("claude-code,codex,opencode,pi,qoder,codebuddy,antigravity",
            string.Join(",", AiCliAdapters.All.Select(a => a.Id)));
        Assert.AreEqual("claude", AiCliAdapters.Find("claude-code")!.Program);
        Assert.AreEqual("qodercli", AiCliAdapters.Find("QODER")!.Program);
        Assert.IsTrue(AiCliAdapters.Find("codex")!.LoginClearsCredentials);
        Assert.IsFalse(AiCliAdapters.Find("claude-code")!.LoginClearsCredentials);

        var temp = CreateTempDirectory("attoy-cli-discovery");
        try
        {
            var home = Path.Combine(temp, "home");
            var pathBin = Path.Combine(temp, "bin");
            Directory.CreateDirectory(home);
            var claude = CreateExecutable(Path.Combine(pathBin, "claude"), "#!/bin/sh\nexit 0\n");
            var fromPath = AiCliDiscovery.Discover("claude-code", pathEnv: pathBin, homeDirectory: home);
            Assert.IsTrue(fromPath.Installed);
            Assert.AreEqual(Path.GetFullPath(claude), fromPath.ExecutablePath);
            Assert.AreEqual("path", fromPath.Source);

            var missingCustom = AiCliDiscovery.Discover("codex", Path.Combine(home, "missing-codex"), pathBin, home);
            Assert.IsFalse(missingCustom.Installed);
            Assert.AreEqual("custom", missingCustom.Source);

            var codex = CreateExecutable(Path.Combine(home, "tools", "codex"), "#!/bin/sh\nexit 0\n");
            var tilde = AiCliDiscovery.Discover("codex", "~/tools/codex", pathEnv: string.Empty, homeDirectory: home);
            Assert.IsTrue(tilde.Installed);
            Assert.AreEqual(Path.GetFullPath(codex), tilde.ExecutablePath);
            Assert.AreEqual("custom", tilde.Source);

            var common = CreateExecutable(Path.Combine(home, ".local", "bin", "qodercli"), "#!/bin/sh\nexit 0\n");
            var fromCommon = AiCliDiscovery.Discover("qoder", pathEnv: string.Empty, homeDirectory: home);
            Assert.IsTrue(fromCommon.Installed);
            Assert.AreEqual(Path.GetFullPath(common), fromCommon.ExecutablePath);
            Assert.AreEqual("common", fromCommon.Source);

            Assert.ThrowsExactly<AiCliException>(() => AiCliDiscovery.Discover("unknown"));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Settings_page_adds_updates_and_auto_detects_local_cli_provider()
    {
        var temp = CreateTempDirectory("attoy-cli-settings");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(temp, "vault.json"), new MemoryKeyStore());
        var catalog = new AiProviderCatalog(store);
        var fake = CreateExecutable(Path.Combine(temp, "claude"), "#!/bin/sh\nexit 0\n");
        var vm = new SettingsPageViewModel(new SettingsService(store), _ => { }, vault, aiProviders: catalog);
        try
        {
            Assert.HasCount(7, vm.Ai.AiCliAdapterOptions);
            Assert.HasCount(7, vm.Ai.DetectedCliAdapters);
            Assert.IsFalse(vm.Ai.IsAiCliKindSelected);

            vm.Ai.AiProviderName = "Claude Local";
            vm.Ai.SelectedAiProviderKind = vm.Ai.AiProviderKindOptions.Single(o => o.Value == AiProviderKind.LocalCli);
            Assert.IsTrue(vm.Ai.IsAiCliKindSelected);
            vm.Ai.SelectedAiCliAdapter = vm.Ai.AiCliAdapterOptions.Single(o => o.Id == "claude-code");
            vm.Ai.AiCliPath = fake;
            vm.Ai.AiProviderModel = "";
            vm.Ai.AiProviderApiKey = "must-not-be-stored";
            Assert.IsTrue(vm.Ai.HasAiCliStatus);
            StringAssert.Contains(vm.Ai.AiCliStatusMessage, "已发现");
            vm.Ai.AddAiProviderCommand.Execute(null);

            var provider = catalog.List().Single();
            Assert.AreEqual(AiProviderKind.LocalCli, provider.Kind);
            Assert.AreEqual("claude-code", provider.CliAdapterId);
            Assert.AreEqual(fake, provider.CliPath);
            Assert.AreEqual("default", provider.Model);
            Assert.AreEqual(string.Empty, provider.Endpoint);
            Assert.IsFalse(vault.HasSecret(provider.ApiKeyVaultName));

            vm.Ai.SelectedAiProvider = vm.Ai.AiProviders[0];
            Assert.AreEqual("claude-code", vm.Ai.SelectedAiCliAdapter!.Id);
            Assert.AreEqual(fake, vm.Ai.AiCliPath);
            vm.Ai.AiProviderModel = "sonnet";
            vm.Ai.UpdateAiProviderCommand.Execute(null);
            Assert.AreEqual("sonnet", catalog.Get(provider.Id)!.Model);

            vm.Ai.DeleteAiProviderCommand.Execute(null);
            Assert.IsEmpty(catalog.List());
            Assert.IsEmpty(vm.Ai.AiProviders);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Launch_planner_isolates_all_seven_adapters_and_keeps_token_out_of_argv()
    {
        var temp = CreateTempDirectory("attoy-cli-launch");
        try
        {
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);
            const string token = "PRIVATE_TOKEN_12345678901234567890";
            foreach (var adapter in AiCliAdapters.All)
            {
                var workspaceRoot = Path.Combine(temp, "runs-" + adapter.Id);
                var plan = AiCliLaunchPlanner.Plan(new AiCliLaunchRequest
                {
                    AdapterId = adapter.Id,
                    ExecutablePath = Path.Combine(temp, "bin", adapter.Program),
                    WorkspaceRoot = workspaceRoot,
                    Prompt = "hello isolation",
                    Model = "test-model",
                    HomeDirectory = home,
                    ForeignServers = ["foreign.server"],
                    Mcp = new AiCliMcpBinding("attoy_test", "http://127.0.0.1:1234/mcp", token, ["host_query", "terminal_exec"]),
                });
                Assert.AreEqual(adapter.Id, plan.AdapterId);
                Assert.IsTrue(Directory.Exists(plan.WorkingDirectory), adapter.Id);
                StringAssert.StartsWith(plan.WorkingDirectory, Path.GetFullPath(workspaceRoot) + Path.DirectorySeparatorChar);
                Assert.IsFalse(plan.Arguments.Any(a => a.Contains(token, StringComparison.Ordinal)), adapter.Id + " token in argv");
                Assert.IsFalse(string.IsNullOrWhiteSpace(plan.StandardInput));
                foreach (var file in plan.ConfigFiles) Assert.IsTrue(File.Exists(file), adapter.Id + " missing " + file);

                switch (adapter.Id)
                {
                    case "claude-code":
                        Assert.IsTrue(plan.Arguments.Contains("--strict-mcp-config"));
                        Assert.IsTrue(plan.Arguments.Contains("--no-session-persistence"));
                        Assert.IsTrue(plan.Arguments.ToList().IndexOf("--tools") is var toolsIndex && toolsIndex >= 0 && toolsIndex + 1 < plan.Arguments.Count && plan.Arguments[toolsIndex + 1] == "");
                        Assert.IsTrue(plan.ConfigFiles.Any(f => f.EndsWith("mcp.json", StringComparison.Ordinal)));
                        Assert.IsTrue(plan.Arguments.ToList().IndexOf("--allowedTools") is var allowedIndex && allowedIndex >= 0 && plan.Arguments[allowedIndex + 1].Contains("mcp__attoy_test__host_query", StringComparison.Ordinal));
                        var settingsFile = plan.ConfigFiles.Single(f => f.EndsWith("settings.json", StringComparison.Ordinal));
                        using (var settingsDoc = JsonDocument.Parse(File.ReadAllText(settingsFile)))
                            Assert.IsFalse(settingsDoc.RootElement.GetProperty("enabledPlugins").GetProperty("foreign.server").GetBoolean());
                        break;
                    case "codebuddy":
                        Assert.IsTrue(plan.Arguments.Contains("ToolSearch,DeferExecuteTool"));
                        Assert.IsTrue(plan.Arguments.Contains("DeferExecuteTool"));
                        Assert.IsFalse(plan.Arguments.Contains("--disable-slash-commands"));
                        break;
                    case "codex":
                        Assert.IsTrue(plan.Arguments.Contains("exec"));
                        Assert.IsTrue(plan.Arguments.Contains("--ephemeral"));
                        Assert.IsTrue(plan.Arguments.Contains("read-only"));
                        Assert.IsTrue(plan.Arguments.Any(a => a.StartsWith("mcp_servers={\"foreign.server\"={enabled=false},\"attoy_test\"=", StringComparison.Ordinal)));
                        Assert.IsTrue(plan.Environment.ContainsKey("CODEX_HOME"));
                        Assert.AreEqual(token, plan.Environment["ATTOY_CLI_TOKEN"]);
                        break;
                    case "opencode":
                        Assert.IsTrue(plan.Arguments.Contains("--pure"));
                        Assert.AreEqual(":memory:", plan.Environment["OPENCODE_DB"]);
                        using (var configDoc = JsonDocument.Parse(plan.Environment["OPENCODE_CONFIG_CONTENT"]))
                        {
                            Assert.AreEqual("deny", configDoc.RootElement.GetProperty("permission").GetString());
                            Assert.IsFalse(configDoc.RootElement.GetProperty("mcp").GetProperty("foreign.server").GetProperty("enabled").GetBoolean());
                            Assert.AreEqual("http://127.0.0.1:1234/mcp", configDoc.RootElement.GetProperty("mcp").GetProperty("attoy_test").GetProperty("url").GetString());
                        }
                        break;
                    case "qoder":
                        Assert.IsTrue(plan.Arguments.Contains("--strict-mcp-config"));
                        Assert.AreEqual("", plan.Arguments[plan.Arguments.ToList().IndexOf("--tools") + 1]);
                        Assert.IsTrue(plan.Arguments.Contains("mcp__attoy_test__terminal_exec"));
                        break;
                    case "pi":
                        Assert.IsTrue(plan.Arguments.Contains("--no-builtin-tools"));
                        Assert.IsTrue(plan.Arguments.Contains("--extension"));
                        Assert.IsTrue(plan.Arguments.Contains("builtin:mcp"));
                        var piAgent = plan.Environment["PI_CODING_AGENT_DIR"];
                        StringAssert.StartsWith(piAgent, Path.GetFullPath(plan.WorkingDirectory));
                        Assert.IsTrue(File.ReadAllText(Path.Combine(piAgent, "mcp.json")).Contains(token, StringComparison.Ordinal));
                        break;
                    case "antigravity":
                        Assert.IsTrue(plan.Arguments.Any(a => a.StartsWith("--gemini_dir=", StringComparison.Ordinal)));
                        Assert.IsTrue(plan.ConfigFiles.Any(f => f.EndsWith(Path.Combine("config", "agents", "attoy.md"), StringComparison.Ordinal)));
                        Assert.IsTrue(plan.ConfigFiles.Any(f => f.EndsWith("mcp_config.json", StringComparison.Ordinal)));
                        StringAssert.Contains(plan.StandardInput, "\"event\":\"user\"");
                        Assert.AreEqual("1", plan.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"]);
                        break;
                }

                if (!OperatingSystem.IsWindows())
                {
                    var directoryMode = File.GetUnixFileMode(plan.WorkingDirectory);
                    Assert.IsTrue(directoryMode.HasFlag(UnixFileMode.UserRead) && directoryMode.HasFlag(UnixFileMode.UserWrite) && directoryMode.HasFlag(UnixFileMode.UserExecute));
                    Assert.IsFalse(directoryMode.HasFlag(UnixFileMode.GroupRead) || directoryMode.HasFlag(UnixFileMode.OtherRead), adapter.Id + " workspace is not private");
                    foreach (var file in plan.ConfigFiles)
                    {
                        var fileMode = File.GetUnixFileMode(file);
                        Assert.IsTrue(fileMode.HasFlag(UnixFileMode.UserRead) && fileMode.HasFlag(UnixFileMode.UserWrite));
                        Assert.IsFalse(fileMode.HasFlag(UnixFileMode.GroupRead) || fileMode.HasFlag(UnixFileMode.OtherRead), adapter.Id + " config is not private");
                    }
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task OpenCode_probe_detects_v1_v2_and_enumerates_foreign_mcp_servers()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = CreateTempDirectory("attoy-opencode-probe");
        try
        {
            var v2 = CreateExecutable(Path.Combine(temp, "bin", "opencode-v2"), """
                #!/bin/sh
                case "$*" in
                  "--help") printf '%s\n' '  --standalone  run without shared server' '  --version     show version'; exit 0 ;;
                  *"debug config"*) printf '%s\n' '[{"info":{"mcp":{"servers":{"acme":{"type":"remote"},"other":{"type":"remote"}}}}}]'; exit 0 ;;
                esac
                exit 3
                """);
            var v1 = CreateExecutable(Path.Combine(temp, "bin", "opencode-v1"), """
                #!/bin/sh
                case "$*" in
                  "--help") printf '%s\n' '  --pure  run without external configuration'; exit 0 ;;
                  *"debug config --pure"*) printf '%s\n' '{"mcp":{"legacy":{"type":"remote"}}}'; exit 0 ;;
                esac
                exit 3
                """);
            var bad = CreateExecutable(Path.Combine(temp, "bin", "opencode-bad"), """
                #!/bin/sh
                case "$*" in
                  "--help") printf '%s\n' '  --unknown  no isolation flags'; exit 0 ;;
                esac
                exit 3
                """);
            var root = Path.Combine(temp, "probe-root");
            var v2Probe = await AiCliCompatibilityProbe.ProbeOpenCodeAsync(v2, root);
            Assert.IsTrue(v2Probe.Verified, v2Probe.Message);
            Assert.AreEqual("v2", v2Probe.Flavor);
            CollectionAssert.AreEqual(new[] { "acme", "other" }, v2Probe.ForeignMcpServers.ToList());
            var v1Probe = await AiCliCompatibilityProbe.ProbeOpenCodeAsync(v1, root);
            Assert.IsTrue(v1Probe.Verified, v1Probe.Message);
            Assert.AreEqual("v1", v1Probe.Flavor);
            CollectionAssert.AreEqual(new[] { "legacy" }, v1Probe.ForeignMcpServers.ToList());
            var badProbe = await AiCliCompatibilityProbe.ProbeOpenCodeAsync(bad, root);
            Assert.IsFalse(badProbe.Verified);
            StringAssert.Contains(badProbe.Message, "v1/v2");
            Assert.IsFalse(Directory.Exists(root) && Directory.EnumerateDirectories(root).Any(), "probe directories should be cleaned up");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void OpenCode_v2_plan_uses_standalone_agent_permissions_and_disabled_foreign_mcp()
    {
        var temp = CreateTempDirectory("attoy-opencode-v2-plan");
        try
        {
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);
            const string token = "PRIVATE_TOKEN_12345678901234567890";
            var plan = AiCliLaunchPlanner.Plan(new AiCliLaunchRequest
            {
                AdapterId = "opencode",
                Flavor = "v2",
                ExecutablePath = Path.Combine(temp, "bin", "opencode"),
                WorkspaceRoot = Path.Combine(temp, "runs"),
                Prompt = "v2 prompt",
                Model = "test-model",
                HomeDirectory = home,
                ForeignServers = ["foreign.server"],
                Mcp = new AiCliMcpBinding("attoy_test", "http://127.0.0.1:1234/mcp", token, ["host_query", "terminal_exec"]),
            });
            Assert.IsTrue(plan.Arguments.Contains("--standalone"));
            Assert.IsTrue(plan.Arguments.Contains("--thinking"));
            Assert.IsTrue(plan.Arguments.Contains("--title"));
            Assert.IsTrue(plan.Arguments.Contains("attoy"));
            Assert.IsFalse(plan.Arguments.Contains("--pure"));
            Assert.IsFalse(plan.Arguments.Any(a => a.Contains(token, StringComparison.Ordinal)));
            Assert.IsFalse(plan.Environment.ContainsKey("OPENCODE_DB"));
            Assert.AreEqual("1", plan.Environment["OPENCODE_DISABLE_PROJECT_CONFIG"]);
            Assert.AreEqual("1", plan.Environment["OPENCODE_DISABLE_CLAUDE_CODE"]);
            Assert.AreEqual("1", plan.Environment["OPENCODE_DISABLE_AUTOUPDATE"]);
            using var configDoc = JsonDocument.Parse(plan.Environment["OPENCODE_CONFIG_CONTENT"]);
            var root = configDoc.RootElement;
            Assert.AreEqual("deny", root.GetProperty("permissions")[0].GetProperty("effect").GetString());
            var agentPermissions = root.GetProperty("agents").GetProperty("attoy_test").GetProperty("permissions");
            Assert.IsTrue(agentPermissions.EnumerateArray().Any(rule =>
                rule.GetProperty("action").GetString() == "attoy_test_host_query" &&
                rule.GetProperty("effect").GetString() == "allow"));
            Assert.IsTrue(agentPermissions.EnumerateArray().Any(rule =>
                rule.GetProperty("action").GetString() == "attoy_test_terminal_exec" &&
                rule.GetProperty("effect").GetString() == "allow"));
            var servers = root.GetProperty("mcp").GetProperty("servers");
            Assert.AreEqual("remote", servers.GetProperty("attoy_test").GetProperty("type").GetString());
            Assert.AreEqual("http://127.0.0.1:1234/mcp", servers.GetProperty("attoy_test").GetProperty("url").GetString());
            Assert.AreEqual("Bearer " + token, servers.GetProperty("attoy_test").GetProperty("headers").GetProperty("Authorization").GetString());
            Assert.IsTrue(servers.GetProperty("foreign.server").GetProperty("disabled").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task OpenCode_v2_runner_probes_flavor_and_executes_fake_cli()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = CreateTempDirectory("attoy-opencode-v2-run");
        try
        {
            var fake = CreateExecutable(Path.Combine(temp, "bin", "opencode"), """
                #!/bin/sh
                case "$*" in
                  "--help") printf '%s\n' '  --standalone  standalone mode'; exit 0 ;;
                  *"debug config"*) printf '%s\n' '[]'; exit 0 ;;
                esac
                input=$(cat)
                case "$input" in
                  *"v2 question"*) ;;
                  *) exit 8 ;;
                esac
                case "$*" in
                  *"--standalone"*"--agent"*) ;;
                  *) exit 7 ;;
                esac
                printf '%s\n' '{"type":"text","part":{"text":"v2 hello"}}'
                printf '%s\n' '{"type":"step_finish","part":{"reason":"stop","tokens":{"input":2,"output":3}}}'
                """);
            var workspaceRoot = Path.Combine(temp, "workspace");
            var provider = new AiProvider
            {
                Id = "opencode-v2", Name = "OpenCode", Kind = AiProviderKind.LocalCli,
                CliAdapterId = "opencode", CliPath = fake, Model = "default",
            };
            var response = await AiCliRunner.CompleteAsync(
                provider, [new AiChatMessage("system", "be brief"), new AiChatMessage("user", "v2 question")], null, workspaceRoot);
            Assert.AreEqual("v2 hello", response.Content);
            Assert.AreEqual(2, response.PromptTokens);
            Assert.AreEqual(3, response.CompletionTokens);
            Assert.IsFalse(Directory.Exists(workspaceRoot) && Directory.EnumerateFileSystemEntries(workspaceRoot).Any(), "workspace should be cleaned up");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Event_parsers_extract_text_usage_and_classify_errors_for_all_adapters()
    {
        var fixtures = new Dictionary<string, string[]>
        {
            ["claude-code"] =
            [
                """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"hello"}}}""",
                """{"type":"assistant","message":{"content":[{"type":"text","text":"hello"}]}}""",
                """{"type":"result","subtype":"success","result":"hello","usage":{"input_tokens":3,"output_tokens":2}}""",
            ],
            ["codebuddy"] =
            [
                """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"hello"}}}""",
                """{"type":"assistant","message":{"content":[{"type":"text","text":"hello"}]}}""",
                """{"type":"result","subtype":"success","result":"hello","usage":{"input_tokens":3,"output_tokens":2}}""",
            ],
            ["qoder"] =
            [
                """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"hello"}}}""",
                """{"type":"assistant","message":{"content":[{"type":"text","text":"hello"}]}}""",
                """{"type":"result","subtype":"success","result":"hello","usage":{"input_tokens":3,"output_tokens":2}}""",
            ],
            ["codex"] =
            [
                """{"type":"item.completed","item":{"type":"agent_message","text":"hello"}}""",
                """{"type":"turn.completed","usage":{"input_tokens":3,"output_tokens":2}}""",
            ],
            ["opencode"] =
            [
                """{"type":"text","part":{"text":"hello"}}""",
                """{"type":"step_finish","part":{"reason":"stop","tokens":{"input":3,"output":2}}}""",
            ],
            ["pi"] =
            [
                """{"type":"session","version":3,"id":"s"}""",
                """{"type":"message_start","message":{"role":"assistant","content":[]}}""",
                """{"type":"message_update","usage":{"input":3,"output":1},"assistantMessageEvent":{"type":"text_delta","contentIndex":0,"delta":"hel"}}""",
                """{"type":"message_update","usage":{"input":3,"output":2},"assistantMessageEvent":{"type":"text_delta","contentIndex":0,"delta":"lo"}}""",
                """{"type":"message_end","message":{"role":"assistant","content":[{"type":"text","text":"hello"}]},"usage":{"input":3,"output":2}}""",
                """{"type":"agent_settled","aborted":false}""",
            ],
            ["antigravity"] =
            [
                """{"event":"init","conversation_id":"c1"}""",
                """{"event":"step_update","step_update":{"step_type":"agent_response","text_delta":"hel"}}""",
                """{"event":"step_update","step_update":{"step_type":"agent_response","text_delta":"lo"}}""",
                """{"event":"result","result":{"status":"SUCCESS","response":"hello","usage":{"input_tokens":3,"output_tokens":2}}}""",
            ],
        };
        foreach (var adapter in AiCliAdapters.All)
        {
            var parser = new AiCliEventParser(adapter.Id);
            foreach (var line in fixtures[adapter.Id]) parser.FeedLine(line);
            parser.EnsureCompletion();
            Assert.AreEqual("hello", parser.Text, adapter.Id);
            Assert.IsTrue(parser.Done, adapter.Id);
            Assert.AreEqual(3, parser.PromptTokens, adapter.Id);
            Assert.AreEqual(2, parser.CompletionTokens, adapter.Id);
        }

        var login = new AiCliEventParser("codex");
        var loginError = Assert.ThrowsExactly<AiCliException>(() => login.FeedLine("""{"type":"error","message":"Not logged in. Please log in."}"""));
        Assert.AreEqual(AiCliFailureKind.LoginRequired, loginError.Kind);
        Assert.DoesNotContain("Not logged in", loginError.Message);

        var forbidden = new AiCliEventParser("claude-code");
        var forbiddenError = Assert.ThrowsExactly<AiCliException>(() => forbidden.FeedLine("""{"type":"error","message":"HTTP 403 model access forbidden"}"""));
        Assert.AreEqual(AiCliFailureKind.Failed, forbiddenError.Kind);

        Assert.ThrowsExactly<AiCliException>(() => new AiCliEventParser("codex").EnsureCompletion());
        Assert.AreEqual(AiCliAuthState.Configured, AiCliAuthClassifier.Classify("claude-code", """{"loggedIn":true,"email":"private"}""", "", false));
        Assert.AreEqual(AiCliAuthState.SignedOut, AiCliAuthClassifier.Classify("claude-code", """{"loggedIn":false}""", "", true));
        Assert.AreEqual(AiCliAuthState.Configured, AiCliAuthClassifier.Classify("codex", "", "Logged in using an API key", false));
        Assert.AreEqual(AiCliAuthState.SignedOut, AiCliAuthClassifier.Classify("codex", "", "Not logged in", true));
        Assert.AreEqual(AiCliAuthState.Configured, AiCliAuthClassifier.Classify("qoder", """{"logged_in":true}""", "", false));
        Assert.AreEqual(AiCliAuthState.SignedOut, AiCliAuthClassifier.Classify("antigravity", "", "Error: not signed in", true));
        Assert.AreEqual(AiCliAuthState.Configured, AiCliAuthClassifier.Classify("antigravity", "Signed in as user@example.com", "", false));
        Assert.AreEqual(AiCliAuthState.Configured, AiCliAuthClassifier.Classify("opencode", """[{"id":"openai","connections":[{"type":"env","name":"OPENAI_API_KEY"}]}]""", "", false));
        Assert.AreEqual(AiCliAuthState.SignedOut, AiCliAuthClassifier.Classify("opencode", "[]", "", false));
        Assert.AreEqual(AiCliAuthState.Unknown, AiCliAuthClassifier.Classify("pi", "", "", false));
    }

    [TestMethod]
    public async Task Runner_executes_fake_cli_and_client_dispatch_checks_login_and_cleanup()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = CreateTempDirectory("attoy-cli-run");
        try
        {
            var fakeClaude = CreateExecutable(Path.Combine(temp, "bin", "claude"), """
                #!/bin/sh
                case "$*" in
                  *"plugin list --json"*) printf '%s\n' '[]'; exit 0 ;;
                esac
                input=$(cat)
                case "$input" in
                  *"current question"*) ;;
                  *) echo "missing prompt" >&2; exit 8 ;;
                esac
                case "$*" in
                  *PRIVATE_SECRET*) echo "secret in args" >&2; exit 9 ;;
                esac
                printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"hel"}}}'
                printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"lo"}}}'
                printf '%s\n' '{"type":"result","subtype":"success","result":"hello","usage":{"input_tokens":3,"output_tokens":2}}'
                """);
            var fakeAuth = CreateExecutable(Path.Combine(temp, "bin", "auth-claude"), """
                #!/bin/sh
                if [ "$1" = "auth" ] && [ "$2" = "status" ]; then
                  printf '%s\n' '{"loggedIn":true,"email":"private@example.com"}'
                  exit 0
                fi
                exit 2
                """);
            var workspaceRoot = Path.Combine(temp, "workspace");
            var provider = new AiProvider
            {
                Id = "cli1",
                Name = "Claude Code",
                Kind = AiProviderKind.LocalCli,
                CliAdapterId = "claude-code",
                CliPath = fakeClaude,
                Model = "default",
            };
            var client = new HttpAiProviderClient(cliWorkspaceRoot: workspaceRoot);
            var response = await client.CompleteAsync(provider, "stale-key", [new AiChatMessage("system", "be brief"), new AiChatMessage("user", "current question")]);
            Assert.AreEqual("hello", response.Content);
            Assert.AreEqual(3, response.PromptTokens);
            Assert.AreEqual(2, response.CompletionTokens);
            Assert.IsFalse(Directory.Exists(workspaceRoot) && Directory.EnumerateFileSystemEntries(workspaceRoot).Any(), "workspace should be cleaned up");

            var unsupported = await Assert.ThrowsExactlyAsync<AiCliException>(() => AiCliRunner.CompleteAsync(
                provider, [new AiChatMessage("user", "x")], [new AiToolDefinition("host_query", "d", "{}")], workspaceRoot));
            Assert.AreEqual(AiCliFailureKind.Unsupported, unsupported.Kind);
            var missing = await Assert.ThrowsExactlyAsync<AiCliException>(() => AiCliRunner.CompleteAsync(
                provider with { CliPath = Path.Combine(temp, "missing-cli") }, [new AiChatMessage("user", "x")], null, workspaceRoot));
            Assert.AreEqual(AiCliFailureKind.InvalidPath, missing.Kind);

            var auth = await AiCliAuthChecker.CheckAsync("claude-code", fakeAuth);
            Assert.AreEqual(AiCliAuthState.Configured, auth.State);
            StringAssert.Contains(auth.Message, "登录凭据");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Plugin_probe_reads_foreign_plugins_and_runner_fails_closed()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = CreateTempDirectory("attoy-cli-plugins");
        try
        {
            var claude = CreateExecutable(Path.Combine(temp, "bin", "claude"), """
                #!/bin/sh
                case "$*" in
                  *"plugin list --json"*) printf '%s\n' '[{"id":"second@market"},{"id":"acme@market"}]'; exit 0 ;;
                esac
                exit 3
                """);
            var codebuddy = CreateExecutable(Path.Combine(temp, "bin", "codebuddy"), """
                #!/bin/sh
                case "$*" in
                  *"plugin list --json"*) printf '%s\n' '[{"id":"cb@market"}]'; exit 0 ;;
                esac
                exit 3
                """);
            var qoder = CreateExecutable(Path.Combine(temp, "bin", "qodercli"), """
                #!/bin/sh
                case "$*" in
                  *"plugins list --json"*) printf '%s\n' '[{"id":"q1"}]'; exit 0 ;;
                esac
                exit 3
                """);
            var bad = CreateExecutable(Path.Combine(temp, "bin", "bad-claude"), """
                #!/bin/sh
                case "$*" in
                  *"plugin list --json"*) printf '%s\n' 'not-json'; exit 0 ;;
                esac
                exit 3
                """);
            var root = Path.Combine(temp, "probe-root");
            var claudeProbe = await AiCliCompatibilityProbe.ProbeForeignPluginsAsync("claude-code", claude, root);
            Assert.IsTrue(claudeProbe.Verified);
            CollectionAssert.AreEqual(new[] { "acme@market", "second@market" }, claudeProbe.PluginIds.ToList());
            var codebuddyProbe = await AiCliCompatibilityProbe.ProbeForeignPluginsAsync("codebuddy", codebuddy, root);
            Assert.IsTrue(codebuddyProbe.Verified);
            CollectionAssert.AreEqual(new[] { "cb@market" }, codebuddyProbe.PluginIds.ToList());
            var qoderProbe = await AiCliCompatibilityProbe.ProbeForeignPluginsAsync("qoder", qoder, root);
            Assert.IsTrue(qoderProbe.Verified);
            CollectionAssert.AreEqual(new[] { "q1" }, qoderProbe.PluginIds.ToList());

            var badProbe = await AiCliCompatibilityProbe.ProbeForeignPluginsAsync("claude-code", bad, root);
            Assert.IsFalse(badProbe.Verified);
            var piProbe = await AiCliCompatibilityProbe.ProbeForeignPluginsAsync("pi", bad, root);
            Assert.IsTrue(piProbe.Verified);
            Assert.IsEmpty(piProbe.PluginIds);
            Assert.IsFalse(Directory.EnumerateDirectories(root).Any(), "probe directories should be cleaned up");

            var provider = new AiProvider
            {
                Id = "bad-cli", Name = "Bad Claude", Kind = AiProviderKind.LocalCli,
                CliAdapterId = "claude-code", CliPath = bad,
            };
            var failure = await Assert.ThrowsExactlyAsync<AiCliException>(() =>
                AiCliRunner.CompleteAsync(provider, [new AiChatMessage("user", "hi")], null, Path.Combine(temp, "runs")));
            Assert.AreEqual(AiCliFailureKind.Failed, failure.Kind);
            StringAssert.Contains(failure.Message, "插件隔离");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Agent_runner_writes_mcp_config_without_argv_token_and_runs_fake_cli()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = CreateTempDirectory("attoy-cli-agent-run");
        try
        {
            var fakeClaude = CreateExecutable(Path.Combine(temp, "bin", "claude"), """
                #!/bin/sh
                case "$*" in
                  *"plugin list --json"*) printf '%s\n' '[]'; exit 0 ;;
                esac
                config=""
                previous=""
                for arg in "$@"; do
                  if [ "$previous" = "--mcp-config" ]; then config="$arg"; fi
                  previous="$arg"
                done
                case "$*" in
                  *PRIVATE_TOKEN*) exit 9 ;;
                esac
                [ -n "$config" ] || exit 11
                grep -q 'Bearer PRIVATE_TOKEN_12345678901234567890' "$config" || exit 10
                input=$(cat)
                case "$input" in
                  *"agent question"*) ;;
                  *) exit 8 ;;
                esac
                printf '%s\n' '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"agent hello"}}}'
                printf '%s\n' '{"type":"result","subtype":"success","result":"agent hello","usage":{"input_tokens":4,"output_tokens":2}}'
                """);
            var workspaceRoot = Path.Combine(temp, "workspace");
            var provider = new AiProvider
            {
                Id = "cli-agent",
                Name = "Claude Code",
                Kind = AiProviderKind.LocalCli,
                CliAdapterId = "claude-code",
                CliPath = fakeClaude,
                Model = "default",
            };
            var response = await AiCliRunner.CompleteAgentAsync(
                provider,
                [new AiChatMessage("system", "agent system"), new AiChatMessage("user", "agent question")],
                new AiCliMcpBinding("attoy_test", "http://127.0.0.1:1/mcp", "PRIVATE_TOKEN_12345678901234567890", ["host_query"]),
                workspaceRoot);
            Assert.AreEqual("agent hello", response.Content);
            Assert.AreEqual(4, response.PromptTokens);
            Assert.AreEqual(2, response.CompletionTokens);
            Assert.IsFalse(Directory.Exists(workspaceRoot) && Directory.EnumerateFileSystemEntries(workspaceRoot).Any(), "workspace should be cleaned up");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task Assistant_uses_ask_without_vault_key_and_routes_cli_agent_through_bridge()
    {
        var temp = CreateTempDirectory("attoy-cli-assistant");
        using var store = ConfigStore.Open(Path.Combine(temp, "config.db"));
        var vault = VaultStore.OpenOrCreate(Path.Combine(temp, "vault.json"), new MemoryKeyStore());
        var settings = new SettingsService(store);
        var catalog = new AiProviderCatalog(store);
        var services = new AppServices(store, settings, new HostCatalog(store), temp);
        var toolHost = new AiToolHost(services);
        try
        {
            var provider = catalog.Add(new AiProvider
            {
                Name = "CLI", Kind = AiProviderKind.LocalCli, CliAdapterId = "codex", CliPath = Path.Combine(temp, "codex"),
            });
            vault.SetSecret(provider.ApiKeyVaultName, "stale-secret-must-not-be-sent");
            var client = new FakeCliClient();
            var vm = new AiAssistantViewModel(catalog, vault, client, settings: settings);
            Assert.IsTrue(vm.IsSelectedProviderCli);
            StringAssert.Contains(vm.ModeHint, "Ask 模式");
            vm.InputText = "hello";
            await vm.SendCommand.ExecuteAsync(null);
            Assert.AreEqual("cli-answer", vm.Messages[^1].Content);
            Assert.AreEqual(1, client.Calls);
            Assert.IsNull(client.LastApiKey);

            AiCliMcpBinding? bridgeSeen = null;
            var cliRunner = new AiCliAgentRunner(
                new AiToolCatalog([]),
                toolHost,
                new AiApprovalGate(prompt: null),
                Path.Combine(temp, "ai-cli"),
                executor: (_, _, binding, _, _) =>
                {
                    bridgeSeen = binding;
                    return Task.FromResult(new AiChatResponse("cli-agent-answer", 4, 2));
                });
            settings.Set("ai_agent_mode_approved", true);
            var agentVm = new AiAssistantViewModel(catalog, vault, client, settings: settings, cliAgentRunner: cliRunner);
            agentVm.SelectedMode = agentVm.ModeOptions[1];
            Assert.IsTrue(agentVm.IsAgentMode);
            StringAssert.Contains(agentVm.ModeHint, "Agent 模式");
            agentVm.InputText = "run a task";
            await agentVm.SendCommand.ExecuteAsync(null);
            Assert.AreEqual(1, client.Calls);
            Assert.AreEqual("cli-agent-answer", agentVm.Messages[^1].Content);
            Assert.IsNotNull(bridgeSeen);
            StringAssert.StartsWith(bridgeSeen.Endpoint, "http://127.0.0.1:");
            Assert.AreEqual(64, bridgeSeen.Token.Length);
            StringAssert.Contains(agentVm.StatusMessage, "Agent 完成");
        }
        finally
        {
            toolHost.Dispose();
            services.Dispose();
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    private sealed class FakeCliClient : IAiProviderClient
    {
        public int Calls { get; private set; }
        public string? LastApiKey { get; private set; }
        public Task<AiChatResponse> CompleteAsync(AiProvider provider, string? apiKey, IReadOnlyList<AiChatMessage> messages,
            IReadOnlyList<AiToolDefinition>? tools = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastApiKey = apiKey;
            return Task.FromResult(new AiChatResponse("cli-answer", 2, 1));
        }
    }
}
