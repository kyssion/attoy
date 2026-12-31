using Attoy.App.ViewModels;
using Attoy.Core.Identities;
using Attoy.Core.Security;
using Attoy.Security;

namespace Attoy.App.Services;

/// <summary>Resolves matching autofill rules and vault identities for a terminal password prompt.</summary>
public static class AutofillResolver
{
    public static IReadOnlyList<AutofillCandidate> Resolve(
        AutofillCatalog? catalog, IdentityCatalog? identities, VaultStore? vault, AutofillMatchInput input)
    {
        var candidates = new List<AutofillCandidate>();
        var identityList = identities?.List() ?? [];
        string? ResolveIdentityValue(Identity? identity, AutofillActionKind action)
        {
            if (identity is null || vault is null || !vault.IsUnlocked) return null;
            var secret = IdentitySecret.TryParse(vault.GetSecret(identity.VaultName));
            if (secret is null) return null;
            if (action == AutofillActionKind.Totp)
            {
                if (string.IsNullOrWhiteSpace(secret.OtpSecret)) return null;
                return OtpPromptHelper.TryCompute(secret.OtpSecret, DateTimeOffset.UtcNow, out var code) ? code : null;
            }
            return string.IsNullOrEmpty(secret.Password) ? null : secret.Password;
        }
        var rules = catalog?.List() ?? [];
        foreach (var rule in AutofillEngine.MatchRules(rules, input))
        {
            Identity? identity = null;
            if (!string.IsNullOrEmpty(rule.IdentityId)) identity = identityList.FirstOrDefault(i => i.Id == rule.IdentityId);
            var value = rule.Action == AutofillActionKind.Text
                ? (string.IsNullOrEmpty(rule.Text) ? null : rule.Text)
                : ResolveIdentityValue(identity, rule.Action);
            if (string.IsNullOrEmpty(value)) continue;
            var label = rule.Action == AutofillActionKind.Text
                ? rule.Name
                : $"{rule.Name} · {identity?.Name ?? Localization.TCurrent("i18n.service.autofill.unknown_identity")}" + (rule.Action == AutofillActionKind.Totp ? " (TOTP)" : string.Empty);
            candidates.Add(new AutofillCandidate(Localization.TCurrent("i18n.service.autofill.rule_source"), label, value, rule, identity));
        }
        foreach (var identity in identityList)
        {
            if (!string.IsNullOrWhiteSpace(input.Username) && !string.IsNullOrWhiteSpace(identity.Username) &&
                !string.Equals(input.Username, identity.Username, StringComparison.OrdinalIgnoreCase))
                continue;
            var value = ResolveIdentityValue(identity, AutofillActionKind.Password);
            if (string.IsNullOrEmpty(value)) continue;
            if (candidates.Any(c => c.Value == value && c.Identity?.Id == identity.Id)) continue;
            var label = string.IsNullOrEmpty(identity.Username) ? identity.Name : $"{identity.Name} ({identity.Username})";
            candidates.Add(new AutofillCandidate(Localization.TCurrent("i18n.service.autofill.password_source"), label, value, null, identity));
        }
        return candidates;
    }
}
