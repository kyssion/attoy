using System.Text;
using System.Text.Json;
using Attoy.Ai;
using Attoy.App.Services;
using Attoy.Core.Forwards;
using Attoy.Core.Hosts;
using Attoy.Remote;

namespace Attoy.App.Services;

public sealed record AiToolExecutionResult(bool Success, string Output, bool Truncated = false);

public abstract class AiTool
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract string ParametersJsonSchema { get; }
    public abstract AiRiskLevel BaseRisk { get; }

    public virtual AiRiskLevel AssessRisk(string argumentsJson) => BaseRisk;
    public virtual string DescribeImpact(string argumentsJson) => Description;
    public abstract Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default);
}

/// <summary>Bound view of the app services used by AI tools. Only fixed read helpers and an explicit remote executor are exposed.</summary>
public sealed class AiToolHost : IDisposable
{
    private readonly AppServices _services;
    private readonly Func<IRemoteCommandExecutor?> _remoteExecutor;
    private readonly Func<string> _hostLabel;
    private readonly Func<IRemoteCommandRunner?> _remoteStreamRunner;
    private readonly Func<CancellationToken, Task<IFileBackend?>> _fileBackendProvider;

    public AiToolHost(
        AppServices services,
        Func<IRemoteCommandExecutor?>? remoteExecutor = null,
        Func<string>? hostLabel = null,
        Func<IRemoteCommandRunner?>? remoteStreamRunner = null,
        Func<CancellationToken, Task<IFileBackend?>>? fileBackendProvider = null,
        AiWebService? webService = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _remoteExecutor = remoteExecutor ?? (() => null);
        _hostLabel = hostLabel ?? (() => "当前 SSH 会话");
        _remoteStreamRunner = remoteStreamRunner ?? (() => null);
        _fileBackendProvider = fileBackendProvider ?? (_ => Task.FromResult<IFileBackend?>(null));
        Web = webService;
        BackgroundTasks = new AiBackgroundTaskManager();
    }

    public AppServices Services => _services;
    public AiWebService? Web { get; }
    public AiBackgroundTaskManager BackgroundTasks { get; }
    public string HostLabel => _hostLabel();
    public IRemoteCommandExecutor? GetRemoteExecutor() => _remoteExecutor();
    public IRemoteCommandRunner? GetRemoteStreamRunner() => _remoteStreamRunner();
    public Task<IFileBackend?> GetFileBackendAsync(CancellationToken cancellationToken = default) =>
        _fileBackendProvider(cancellationToken);

    public void Dispose() => BackgroundTasks.Dispose();

    public string QueryHosts(string? query)
    {
        var filter = (query ?? string.Empty).Trim();
        var hosts = _services.Hosts.List()
            .Where(host => filter.Length == 0 ||
                           host.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                           host.Address.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                           host.User.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                           host.Group.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                           host.Tags.Any(tag => tag.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(host => host.Label, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
        if (hosts.Count == 0) return "没有匹配的主机。";
        var builder = new StringBuilder();
        foreach (var host in hosts)
        {
            var tags = host.Tags.Count == 0 ? string.Empty : " · 标签 " + string.Join(",", host.Tags);
            var group = string.IsNullOrWhiteSpace(host.Group) ? string.Empty : " · 分组 " + host.Group;
            var credential = string.IsNullOrWhiteSpace(host.CredentialId) ? "无" : "有";
            builder.AppendLine($"- {host.Label} | {host.Protocol} | {host.User}@{host.Address}:{host.Port}{group}{tags} | 认证 {host.AuthMethod} | 保险库凭据 {credential} | ID {host.Id}");
        }
        return builder.ToString().TrimEnd();
    }

    public string SearchSettings(string? query)
    {
        var filter = (query ?? string.Empty).Trim();
        var matches = _services.Settings.Registry.All
            .Where(definition => filter.Length == 0 ||
                                 definition.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                 (definition.Description?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(definition => definition.Key, StringComparer.Ordinal)
            .Take(50)
            .ToList();
        if (matches.Count == 0) return "没有匹配的设置项。";
        var builder = new StringBuilder();
        foreach (var definition in matches)
        {
            var raw = Encoding.UTF8.GetString(_services.Settings.GetRaw(definition.Key));
            if (raw.Length > 200) raw = raw[..200] + "…";
            var description = string.IsNullOrWhiteSpace(definition.Description) ? string.Empty : " · " + definition.Description;
            builder.AppendLine($"- {definition.Key} [{definition.Scope}/{definition.Type}] = {raw}{description}");
        }
        return builder.ToString().TrimEnd();
    }

    public string ListForwards()
    {
        var rules = _services.Forwards.List().OrderBy(rule => rule.Name, StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        if (rules.Count == 0) return "没有保存的端口转发规则。";
        var builder = new StringBuilder();
        foreach (var rule in rules)
        {
            var target = rule.Type is ForwardType.Socks5 ? "SOCKS5" : $"{rule.TargetHost}:{rule.TargetPort}";
            builder.AppendLine($"- {rule.Name} | {rule.Type} | 主机 {rule.HostId} | {rule.BindAddress}:{rule.BindPort} → {target} | AutoStart={rule.AutoStart} | ID {rule.Id}");
        }
        return builder.ToString().TrimEnd();
    }
}

internal static class AiToolArguments
{
    public static bool TryParseObject(string argumentsJson, out JsonElement root, out string error)
    {
        root = default;
        error = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "工具参数必须是 JSON 对象。";
                return false;
            }
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            error = "工具参数不是合法 JSON：" + ex.Message;
            return false;
        }
    }

    public static string? GetString(JsonElement root, string name, int maxLength = 4000)
    {
        if (!root.TryGetProperty(name, out var element)) return null;
        if (element.ValueKind != JsonValueKind.String) return null;
        var value = element.GetString() ?? string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}

public sealed class TerminalExecTool : AiTool
{
    public override string Name => "terminal_exec";
    public override string Description => "在当前已连接的 SSH 会话执行一条 shell 命令；输出有界并按结果返回，非低风险调用需要审批。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"command\":{\"type\":\"string\",\"description\":\"要在当前 SSH 会话执行的 shell 命令\"}},\"required\":[\"command\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override AiRiskLevel AssessRisk(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return AiRiskLevel.High;
        var command = AiToolArguments.GetString(root, "command");
        return command is null ? AiRiskLevel.High : (AiRiskLevel)Math.Max((int)AiRiskLevel.High, (int)AiRiskClassifier.ClassifyCommand(command));
    }

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var command = AiToolArguments.GetString(root, "command", 400) ?? string.Empty;
        return "将在当前 SSH 会话执行命令：" + Format(command);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return new AiToolExecutionResult(false, error);
        var command = AiToolArguments.GetString(root, "command", 4001)?.Trim();
        if (string.IsNullOrWhiteSpace(command))
            return new AiToolExecutionResult(false, "缺少 command 参数。");
        if (command.Length > 4000)
            return new AiToolExecutionResult(false, "command 参数超过 4000 字符上限。");
        var executor = host.GetRemoteExecutor();
        if (executor is null)
            return new AiToolExecutionResult(false, "没有已连接的 SSH 会话，无法执行命令。");
        var result = await executor.RunAsync(command, 64 * 1024, cancellationToken);
        var output = BuildOutput(result);
        var truncated = result.Truncated || output.Length > 12000;
        if (output.Length > 12000) output = output[..12000] + "\n…（输出已截断）";
        return new AiToolExecutionResult(result.Success, output, truncated);
    }

    private static string BuildOutput(RemoteCommandResult result)
    {
        var builder = new StringBuilder();
        builder.Append("exit=").Append(result.ExitCode);
        if (result.Truncated) builder.Append(" (truncated)");
        if (!string.IsNullOrEmpty(result.StandardOutput))
            builder.Append("\n--- stdout ---\n").Append(result.StandardOutput.TrimEnd());
        if (!string.IsNullOrEmpty(result.StandardError))
            builder.Append("\n--- stderr ---\n").Append(result.StandardError.TrimEnd());
        return builder.ToString();
    }

    private static string Format(string text)
    {
        var single = text.Replace('\n', ' ').Replace('\r', ' ');
        return single.Length <= 200 ? single : single[..200] + "…";
    }
}

public sealed class HostQueryTool : AiTool
{
    public override string Name => "host_query";
    public override string Description => "查询已保存主机（名称、协议、地址、用户、分组、标签、认证方式），可按关键字过滤。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\",\"description\":\"可选关键字：名称/地址/用户/分组/标签\"}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(new AiToolExecutionResult(false, error));
        var query = AiToolArguments.GetString(root, "query", 200);
        return Task.FromResult(new AiToolExecutionResult(true, host.QueryHosts(query)));
    }
}

public sealed class SettingsSearchTool : AiTool
{
    public override string Name => "settings_search";
    public override string Description => "搜索已注册设置项的键名、当前值和说明。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\",\"description\":\"可选关键字：设置键名或说明\"}},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(new AiToolExecutionResult(false, error));
        var query = AiToolArguments.GetString(root, "query", 200);
        return Task.FromResult(new AiToolExecutionResult(true, host.SearchSettings(query)));
    }
}

public sealed class ForwardListTool : AiTool
{
    public override string Name => "forward_list";
    public override string Description => "列出已保存的端口转发规则（本地/远程/SOCKS5/HTTP CONNECT）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Low;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out _, out var error))
            return Task.FromResult(new AiToolExecutionResult(false, error));
        return Task.FromResult(new AiToolExecutionResult(true, host.ListForwards()));
    }
}

public sealed class WebSearchTool : AiTool
{
    public override string Name => "web_search";
    public override string Description => "在本机搜索公共网页（Bing RSS），返回标题、URL 与摘要；查询词会发送给 Bing，不要放入私密信息。同一用户请求的首次联网调用需要审批。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":500},\"limit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":10,\"default\":5}},\"required\":[\"query\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var query = AiToolArguments.GetString(root, "query", 500) ?? string.Empty;
        return "将在本机搜索公共网页，查询词会发送给 Bing：" + AiToolParsing.Format(query, 200);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return new AiToolExecutionResult(false, error);
        var query = AiToolArguments.GetString(root, "query", 501)?.Trim();
        if (string.IsNullOrWhiteSpace(query)) return new AiToolExecutionResult(false, "缺少 query 参数。");
        if (query.Length > AiWebService.MaxQueryLength) return new AiToolExecutionResult(false, "query 超过 500 字符上限。");
        var limit = 5;
        if (root.TryGetProperty("limit", out var limitElement))
        {
            if (limitElement.ValueKind != JsonValueKind.Number || !limitElement.TryGetInt32(out limit) || limit is < 1 or > 10)
                return new AiToolExecutionResult(false, "limit 必须是 1..10 的整数。");
        }
        if (host.Web is null) return new AiToolExecutionResult(false, "联网搜索工具不可用。");
        try
        {
            return new AiToolExecutionResult(true, await host.Web.SearchAsync(query, limit, cancellationToken));
        }
        catch (Exception ex) when (ex is AiWebException or HttpRequestException or TaskCanceledException or IOException)
        {
            return new AiToolExecutionResult(false, "联网搜索失败：" + ex.Message);
        }
    }
}

public sealed class WebFetchTool : AiTool
{
    public override string Name => "web_fetch";
    public override string Description => "在本机读取公共 HTTPS 网页并返回有界文本；URL 会发送给对应网站，不要放入凭据或私密信息。同一用户请求的首次联网调用需要审批。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"url\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":4096}},\"required\":[\"url\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var url = AiToolArguments.GetString(root, "url", 4096) ?? string.Empty;
        return "将在本机读取公共 HTTPS 网页：" + AiToolParsing.Format(url, 300);
    }

    public override async Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return new AiToolExecutionResult(false, error);
        var url = AiToolArguments.GetString(root, "url", AiWebService.MaxUrlLength + 1)?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return new AiToolExecutionResult(false, "缺少 url 参数。");
        try
        {
            _ = AiWebService.ValidatePublicHttpsUrl(url);
        }
        catch (AiWebException ex)
        {
            return new AiToolExecutionResult(false, ex.Message);
        }
        if (host.Web is null) return new AiToolExecutionResult(false, "网页读取工具不可用。");
        try
        {
            return new AiToolExecutionResult(true, await host.Web.FetchAsync(url, cancellationToken));
        }
        catch (Exception ex) when (ex is AiWebException or HttpRequestException or TaskCanceledException or IOException)
        {
            return new AiToolExecutionResult(false, "读取网页失败：" + ex.Message);
        }
    }
}

public sealed class AiToolCatalog
{
    private readonly Dictionary<string, AiTool> _tools = new(StringComparer.Ordinal);

    public AiToolCatalog(IEnumerable<AiTool> tools)
    {
        foreach (var tool in tools)
        {
            if (string.IsNullOrWhiteSpace(tool.Name)) throw new ArgumentException("tool name is required", nameof(tools));
            if (!_tools.TryAdd(tool.Name, tool)) throw new ArgumentException($"duplicate tool: {tool.Name}", nameof(tools));
        }
    }

    public IReadOnlyList<AiTool> All => _tools.Values.ToList();
    public IReadOnlyList<AiToolDefinition> Definitions =>
        _tools.Values.Select(tool => new AiToolDefinition(tool.Name, tool.Description, tool.ParametersJsonSchema)).ToList();

    public bool TryGet(string name, out AiTool tool) => _tools.TryGetValue(name, out tool!);

    /// <summary>The built-in tool set shared by the AI assistant window, MCP server and mcp-serve CLI.</summary>
    public static AiToolCatalog CreateDefault() => new(
    [
        new TerminalExecTool(),
        new TerminalStartTool(),
        new TerminalPollTool(),
        new TerminalStopTool(),
        new HostQueryTool(),
        new HostEditTool(),
        new SettingsSearchTool(),
        new SettingsSetTool(),
        new ForwardListTool(),
        new ForwardCreateTool(),
        new ForwardUpdateTool(),
        new ForwardRemoveTool(),
        new SftpListTool(),
        new SftpReadTool(),
        new SftpWriteTool(),
        new SftpDeleteTool(),
        new SftpUploadTool(),
        new SftpDownloadTool(),
        new WebSearchTool(),
        new WebFetchTool(),
    ]);
}
