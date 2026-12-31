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
        return Localization.FormatCurrent("i18n.ai_tools.forward_format_line",
            rule.Name, rule.Type, rule.BindAddress, rule.BindPort, target, rule.HostId, rule.AutoStart, rule.Id);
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
            error = Localization.TCurrent("i18n.ai_tools.forward_type_invalid");
            return false;
        }
        var bindAddress = root.TryGetProperty("bind_address", out _) ? AiToolArguments.GetString(root, "bind_address", 128) ?? "127.0.0.1" : (partial ? existing.BindAddress : "127.0.0.1");
        var bindPort = existing.BindPort;
        if (root.TryGetProperty("bind_port", out var bp))
        {
            if (bp.ValueKind != JsonValueKind.Number || !bp.TryGetInt32(out bindPort))
            {
                error = Localization.TCurrent("i18n.ai_tools.forward_bind_port_invalid");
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
                error = Localization.TCurrent("i18n.ai_tools.forward_target_port_invalid");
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
    public override string Description => Localization.TCurrent("i18n.ai_tools.forward_create_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\",\"maxLength\":256},\"host_id\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"local\",\"remote\",\"socks5\",\"http\"]},\"bind_address\":{\"type\":\"string\",\"default\":\"127.0.0.1\"},\"bind_port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535},\"target_host\":{\"type\":\"string\"},\"target_port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535},\"auto_start\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"name\",\"host_id\",\"type\",\"bind_port\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override string DescribeImpact(string argumentsJson)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out _)) return Description;
        var name = AiToolArguments.GetString(root, "name", 120) ?? string.Empty;
        return Localization.FormatCurrent("i18n.ai_tools.forward_create_impact", AiToolParsing.Format(name, 120));
    }

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (!AiForwardToolHelpers.TryReadForwardFields(root, ForwardValidator.NewRule(), partial: false, out var rule, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (host.Services.Hosts.Get(rule.HostId) is null)
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.host_not_found", rule.HostId)));
        try
        {
            var saved = host.Services.Forwards.Add(rule);
            return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.forward_create_done", AiForwardToolHelpers.Format(saved))));
        }
        catch (Exception ex) when (ex is ForwardValidationException or ForwardAlreadyExistsException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.forward_create_failed", ex.Message)));
        }
    }
}

public sealed class ForwardUpdateTool : AiTool
{
    public override string Name => "forward_update";
    public override string Description => Localization.TCurrent("i18n.ai_tools.forward_update_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"name\":{\"type\":\"string\"},\"host_id\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"local\",\"remote\",\"socks5\",\"http\"]},\"bind_address\":{\"type\":\"string\"},\"bind_port\":{\"type\":\"integer\"},\"target_host\":{\"type\":\"string\"},\"target_port\":{\"type\":\"integer\"},\"auto_start\":{\"type\":\"boolean\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.Medium;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_id")));
        var existing = host.Services.Forwards.Get(id);
        if (existing is null) return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.forward_not_found", id)));
        if (!AiForwardToolHelpers.TryReadForwardFields(root, existing, partial: true, out var rule, out error))
            return Task.FromResult(AiToolParsing.Fail(error));
        if (host.Services.Hosts.Get(rule.HostId) is null)
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.host_not_found", rule.HostId)));
        try
        {
            var revision = host.Services.Forwards.GetRevision(id) ?? throw new ForwardNotFoundException(id);
            var saved = host.Services.Forwards.Update(rule, revision);
            return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.forward_update_done", AiForwardToolHelpers.Format(saved))));
        }
        catch (Exception ex) when (ex is ForwardValidationException or ForwardNotFoundException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.forward_update_failed", ex.Message)));
        }
    }
}

public sealed class ForwardRemoveTool : AiTool
{
    public override string Name => "forward_remove";
    public override string Description => Localization.TCurrent("i18n.ai_tools.forward_remove_description");
    public override string ParametersJsonSchema => "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"}},\"required\":[\"id\"],\"additionalProperties\":false}";
    public override AiRiskLevel BaseRisk => AiRiskLevel.High;

    public override Task<AiToolExecutionResult> ExecuteAsync(AiToolHost host, string argumentsJson, CancellationToken cancellationToken = default)
    {
        if (!AiToolArguments.TryParseObject(argumentsJson, out var root, out var error))
            return Task.FromResult(AiToolParsing.Fail(error));
        var id = AiToolArguments.GetString(root, "id", 128)?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return Task.FromResult(AiToolParsing.Fail(Localization.TCurrent("i18n.ai_tools.missing_id")));
        var existing = host.Services.Forwards.Get(id);
        if (existing is null) return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.forward_not_found", id)));
        try
        {
            host.Services.Forwards.Delete(id);
            return Task.FromResult(new AiToolExecutionResult(true, Localization.FormatCurrent("i18n.ai_tools.forward_remove_done", existing.Name, id)));
        }
        catch (Exception ex) when (ex is ForwardNotFoundException or ConfigStoreException or ConfigConflictException or ArgumentException)
        {
            return Task.FromResult(AiToolParsing.Fail(Localization.FormatCurrent("i18n.ai_tools.forward_remove_failed", ex.Message)));
        }
    }
}
