using Attoy.Core.Hosts;
using Attoy.Core.Proxies;
using Attoy.Core.Settings;
using Attoy.Protocols.Ssh;

namespace Attoy.App.Services;

/// <summary>
/// Resolves a host's jump chain, outbound proxy/ProxyCommand and maps everything
/// into final SSH adapter options (including per-hop credentials from the vault).
/// </summary>
public sealed class SshConnectionPlanner
{
    private readonly AppServices _services;
    private readonly SshHostKeyVerifier? _verifier;
    private readonly SshPromptHandler? _prompt;
    private readonly SshBatchPromptHandler? _batch;

    public SshConnectionPlanner(
        AppServices services,
        SshHostKeyVerifier? verifier = null,
        SshPromptHandler? prompt = null,
        SshBatchPromptHandler? batch = null)
    {
        _services = services;
        _verifier = verifier;
        _prompt = prompt;
        _batch = batch;
    }

    public SshConnectOptions Plan(Host host, SshConnectionCredentials credentials, Action<string>? stageReporter = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(host.Id)) visited.Add("host:" + host.Id);
        var hops = new List<SshConnectOptions>();
        ResolveJumpChain(host.JumpHostId, hops, visited, stageReporter, 0);
        if (hops.Count > 8) throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_planner.jump_chain_max"));
        var proxy = ResolveProxy(host.ProxyProfileId, explicitHostSelection: !string.IsNullOrWhiteSpace(host.ProxyProfileId));
        return SshConnectionFactory.Create(
            host, credentials, _services.DataDirectory, _services.Settings,
            _verifier, _prompt, _batch, stageReporter, proxy, host.ProxyCommand, hops);
    }

    private void ResolveJumpChain(string? jumpRef, List<SshConnectOptions> hops, HashSet<string> visited, Action<string>? stageReporter, int depth)
    {
        if (string.IsNullOrWhiteSpace(jumpRef)) return;
        if (depth > 8) throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_planner.jump_chain_depth"));
        var route = _services.JumpRoutes.Get(jumpRef);
        if (route is not null)
        {
            if (!visited.Add("route:" + route.Id))
                throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_planner.jump_route_cycle", route.Name));
            try
            {
                foreach (var hostId in route.HostIds)
                    AddJumpHost(hostId, hops, visited, stageReporter, depth + 1);
            }
            finally { visited.Remove("route:" + route.Id); }
            return;
        }
        AddJumpHost(jumpRef, hops, visited, stageReporter, depth + 1);
    }

    private void AddJumpHost(string hostId, List<SshConnectOptions> hops, HashSet<string> visited, Action<string>? stageReporter, int depth)
    {
        var hop = _services.Hosts.Get(hostId)
            ?? throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_planner.jump_host_missing", hostId));
        if (!visited.Add("host:" + hop.Id))
            throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_planner.jump_chain_cycle", hop.Label));
        try
        {
            ResolveJumpChain(hop.JumpHostId, hops, visited, stageReporter, depth);
            var credentials = LoadCredentials(hop);
            var proxy = ResolveProxy(hop.ProxyProfileId, explicitHostSelection: !string.IsNullOrWhiteSpace(hop.ProxyProfileId));
            SshPromptHandler? prompt = _prompt;
            SshBatchPromptHandler? batch = _batch;
            if (_prompt is not null)
                prompt = (p, ct) => _prompt(p with { Title = Localization.FormatCurrent("i18n.service.ssh_planner.jump_prompt_title", hop.Label, p.Title) }, ct);
            if (_batch is not null)
                batch = (h, p, u, prompts, attempt, ct) =>
                    _batch(h, p, u, prompts.Select(item => item with { Title = Localization.FormatCurrent("i18n.service.ssh_planner.jump_prompt_title", hop.Label, item.Title) }).ToList(), attempt, ct);
            var options = SshConnectionFactory.Create(
                hop, credentials, _services.DataDirectory, _services.Settings,
                _verifier, prompt, batch, stageReporter, proxy, hop.ProxyCommand, []);
            hops.Add(options);
        }
        finally { visited.Remove("host:" + hop.Id); }
    }

    private SshConnectionCredentials LoadCredentials(Host hop)
    {
        HostCredentialSecret? saved = null;
        var vault = _services.Vault;
        if (vault is { IsUnlocked: true })
        {
            try
            {
                saved = HostCredentialSecret.TryParse(vault.GetSecret(HostCredentialSecret.VaultName(hop.Id)));
                if (saved is null && !string.IsNullOrWhiteSpace(hop.CredentialId))
                    saved = HostCredentialSecret.TryParse(vault.GetSecret(hop.CredentialId));
            }
            catch (Attoy.Security.VaultException) { }
            catch (Exception) { }
        }
        return BuildCredentials(hop, saved);
    }

    /// <summary>Maps stored credentials + Host.AuthMethod into the adapter credential bundle.</summary>
    public static SshConnectionCredentials BuildCredentials(Host host, HostCredentialSecret? saved)
    {
        var identity = host.IdentityFile;
        return host.AuthMethod switch
        {
            HostAuthMethod.Password => new SshConnectionCredentials(saved?.Password, null, null, false),
            HostAuthMethod.PrivateKey => new SshConnectionCredentials(null, identity, saved?.Passphrase, false),
            HostAuthMethod.Agent => new SshConnectionCredentials(null, null, null, true),
            HostAuthMethod.KerberosGssapi => new SshConnectionCredentials(null, null, null, false, UseKerberos: true),
            _ => new SshConnectionCredentials(
                saved?.Password,
                identity,
                saved?.Passphrase,
                saved?.Password is null && string.IsNullOrEmpty(identity) && saved?.Passphrase is null,
                UseKerberos: host.AuthMethod == HostAuthMethod.KerberosGssapi),
        };
    }

    private SshConnectionCredentials LoadLoginFallback(Host hop)
    {
        // LoginCredentialId is resolved separately by the shell session (post-login prompts), not used for SSH auth.
        return BuildCredentials(hop, null);
    }

    private SshOutboundProxy? ResolveProxy(string? hostProfileId, bool explicitHostSelection)
    {
        string? profileId;
        if (explicitHostSelection)
        {
            if (string.Equals(hostProfileId, "direct", StringComparison.OrdinalIgnoreCase)) return null;
            profileId = hostProfileId;
        }
        else
        {
            try { profileId = _services.Settings.GetString("outbound_proxy_profile"); }
            catch (SettingException) { profileId = string.Empty; }
        }
        if (string.IsNullOrWhiteSpace(profileId)) return null;
        var profile = _services.ProxyProfiles.Get(profileId);
        if (profile is null)
        {
            if (explicitHostSelection) throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_planner.proxy_missing", profileId));
            return null;
        }
        ProxyCredentialSecret? secret = null;
        var vault = _services.Vault;
        if (vault is { IsUnlocked: true })
        {
            try { secret = ProxyCredentialSecret.TryParse(vault.GetSecret(ProxyCredentialSecret.VaultName(profile.Id))); }
            catch (Attoy.Security.VaultException) { }
        }
        return new SshOutboundProxy(
            profile.Type == ProxyType.Socks5 ? SshProxyType.Socks5 : SshProxyType.HttpConnect,
            profile.Address, profile.Port, profile.Username, secret?.Password);
    }
}
