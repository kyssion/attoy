using System.Text.Json;
using Attoy.Ai;
using Attoy.Core.Forwards;
using Attoy.Core.Records;

namespace Attoy.App.Services;

internal static class AiForwardToolHelpers
{
    public static bool TryParseType(string? value, out ForwardType type)
    {
        type = ForwardType.Local;
        switch ((value ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "local":
                type = ForwardType.Local;
                return true;
            case "remote":
                type = ForwardType.Remote;
                return true;
            case "socks5":
            case "socks":
                type = ForwardType.Socks5;
                return true;
            case "http":
            case "http-connect":
            case "http_connect":
                type = ForwardType.HttpConnect;
                return true;
            default:
                return false;
        }
    }

    public static string Format(ForwardRule rule)
    {
        var target = rule.Type is ForwardType.Socks5 or ForwardType.HttpConnect ? rule.Type.ToString() : $"{rule.TargetHost}:{rule.TargetPort}";
        return $"{rule.Name} | {rule.Type} | {rule.BindAddress}:{rule.BindPort} → {target} | 主机 {rule.HostId} | AutoStart={rule.AutoStart} | ID {rule.Id}";
    }

    public static bool TryReadForwardFields(JsonElement root, ForwardRule existing, bool partial, out ForwardRule rule, out string error)
    {
        error = string.Empty;
        rule = existing;
        var name = root.TryGetProperty("name", out _) ? AiToolArguments.GetString(root, "name", 300) ?? string.Empty : (partial ? existing.Name : string.Empty);
        var hostId = root.TryGetProperty("host_id", out _) ? AiToolArguments.GetString(root, "host_id", 256) ?? string.Empty : (partial ? existing.HostId : string.Empty);
        var typeText = root.TryGetProperty("type", out _) ? AiToolArguments.GetString(root, "type", 32) : (partial ? existing.Type.ToString().ToLowerInvariant() : "local");
        if (!TryParseType(typeText, out var type))
        {
            error = "type 必须是 local/remote/socks5/http。";
            return false;
        }
        var bindAddress = root.TryGetProperty("bind_address", out _) ? AiToolArguments.GetString(root, "bind_address", 128) ?? "127.0.0.1" : (partial ? existing.BindAddress : "127.0.0.1");
        var bindPort = existing.BindPort;
        if (root.TryGetProperty("bind_port", out var bp))
        {
            if (bp.ValueKind != JsonValueKind.Number || !bp.TryGetInt32(out bindPort))
            {
                error = "bind_port 必须是整数。";
                return false;
            }
        }
        else if (!partial) bindPort = 0;
        var targetHost = root.TryGetProperty("target_host", out _) ? AiToolArguments.GetString(root, "target_host", 512) ?? string.Empty : (partial ? existing.TargetHost : string.Empty);
        var targetPort = existing.TargetPort;
        if (root.TryGetProperty("target_port", out var tp))
        {
            if (tp.ValueKind != JsonValueKind.Number || !tp.TryGetInt32(out targetPort))
            {
                error = "target_port 必须是整数。";
                return false;
            }
        }
        else if (!partial) targetPort = 0;
        var autoStart = root.TryGetProperty("auto_start", out var autoEl) ? autoEl.ValueKind == JsonValueKind.True : (partial && existing.AutoStart);
        rule = existing with
        {
            Name = name,
            HostId = hostId,
            Type = type,
            BindAddress = bindAddress,
            BindPort = bindPort,
            TargetHost = targetHost,
            TargetPort = targetPort,
            AutoStart = autoStart,
        };
        if (!partial && string.IsNullOrEmpty(rule.Id)) rule = rule with { Id = ForwardValidator.NewRule().Id };
        return true;
    }
}

public sealed class ForwardCreateTool : AiTool
{
    public override string Name => "forward_create";
    public override string Description => "创建一条保存的端口转发规则（local/remote/SOCKS5/HTTP CONNECT）；只保存规则，不会自动启动监听。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\",\"maxLength\":256},\"host_id\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"local\",\"remote\",\"socks5\",\"http\"]},\"bind_address\":{\"type\":\"string\",\"default\":\"127.0.0.1\"},\"bind_port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535},\"target_host\":{\"type\":\"string\"},\"target_port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535},\"auto_start\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"name\",\"host_id\",\"type\",\"bind_port\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var name = AiToolArguments.GetString(root, "name", 120) ?? string.Empty;
        return "将保存一条端口转发规则：" + AiToolParsing.Format(name, 120);
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (!AiForwardToolHelpers.TryReadForwardFields(root, ForwardValidator.NewRule(), partial: false, out var rule, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (host.Services.Hosts.Get(rule.HostId) is null)
            return Task.FromResult(AiToolParsing.Fail($"主机不存在：{rule.HostId}"));
        try
        {
            var saved = host.Services.Forwards.Add(rule);
            return Task.FromResult(new AiToolExecutionResult(true, "已创建转发规则：" + AiForwardToolHelpers.Format(saved)));
        }
        catch (Exception ex) when (ex is ForwardValidationException or ForwardAlreadyExistsException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail("创建转发规则失败：" + ex.Message));
        }
    }
}

public sealed class ForwardUpdateTool : AiTool
{
    public override string Name => "forward_update";
    public override string Description => "修改一条已保存的端口转发规则（仅修改提供的字段）；不会自动启动或重启监听。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"name\":{\"type\":\"string\"},\"host_id\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"local\",\"remote\",\"socks5\",\"http\"]},\"bind_address\":{\"type\":\"string\"},\"bind_port\":{\"type\":\"integer\"},\"target_host\":{\"type\":\"string\"},\"target_port\":{\"type\":\"integer\"},\"auto_start\":{\"type\":\"boolean\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(AiToolParsing.Fail("缺少 id 参数。"));
        var existing = host.Services.Forwards.Get(id);
        if (existing is null) return Task.FromResult(AiToolParsing.Fail($"转发规则不存在：{id}"));
        if (!AiForwardToolHelpers.TryReadForwardFields(root, existing, partial: true, out var rule, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (host.Services.Hosts.Get(rule.HostId) is null)
            return Task.FromResult(AiToolParsing.Fail($"主机不存在：{rule.HostId}"));
        try
        {
            var revision = host.Services.Forwards.GetRevision(id) ?? throw new ForwardNotFoundException(id);
            var saved = host.Services.Forwards.Update(rule, revision);
            return Task.FromResult(new AiToolExecutionResult(true, "已更新转发规则：" + AiForwardToolHelpers.Format(saved)));
        }
        catch (Exception ex) when (ex is ForwardValidationException or ForwardNotFoundException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail("更新转发规则失败：" + ex.Message));
        }
    }
}

public sealed class ForwardRemoveTool : AiTool
{
    public override string Name => "forward_remove";
    public override string Description => "删除一条已保存的端口转发规则（会停止该规则并移除记录）。";
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(AiToolParsing.Fail("缺少 id 参数。"));
        var existing = host.Services.Forwards.Get(id);
        if (existing is null) return Task.FromResult(AiToolParsing.Fail($"转发规则不存在：{id}"));
        try
        {
            host.Services.Forwards.Delete(id);
            return Task.FromResult(new AiToolExecutionResult(true, $"已删除转发规则：{existing.Name}（{id}）"));
        }
        catch (Exception ex) when (ex is ForwardNotFoundException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail("删除转发规则失败：" + ex.Message));
        }
    }
}
