using System.Collections.ObjectModel;
using Attoy.App.Services;
using Attoy.Core.Highlights;
using Attoy.Core.Identities;
using Attoy.Core.Settings;
using Attoy.Core.Triggers;
using CommunityToolkit.Mvvm.Input;

namespace Attoy.App.ViewModels;

public sealed partial class SettingsPageViewModel
{
    public void RefreshHighlightRules()
    {
        HighlightRules.Clear();
        if (_highlights is null) return;
        try
        {
            foreach (var rule in _highlights.List()) HighlightRules.Add(new HighlightRuleListItem(rule));
        }
        catch (Exception ex)
        {
            HighlightStatusMessage = "读取高亮规则失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void AddHighlightRule()
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            var rule = new HighlightRule
            {
                Name = HighlightName,
                Pattern = HighlightPattern,
                IsRegex = HighlightRegex,
                CaseSensitive = HighlightCaseSensitive,
                Color = HighlightColor,
                Priority = 10,
            };
            var saved = _highlights.Add(rule);
            RefreshHighlightRules();
            HighlightName = string.Empty;
            HighlightPattern = string.Empty;
            HighlightStatusMessage = $"已添加高亮规则：{saved.Name}";
            HighlightRulesChanged?.Invoke();
        }
        catch (HighlightValidationException ex)
        {
            HighlightStatusMessage = string.Join("；", ex.Errors);
        }
        catch (Exception ex) when (ex is SettingException or Attoy.Core.Records.ConfigStoreException)
        {
            HighlightStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteHighlightRule()
    {
        if (_highlights is null || SelectedHighlightRule is null) { HighlightStatusMessage = "请选择要删除的自定义规则。"; return; }
        try
        {
            _highlights.Delete(SelectedHighlightRule.Id);
            SelectedHighlightRule = null;
            RefreshHighlightRules();
            HighlightStatusMessage = "高亮规则已删除。";
            HighlightRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            HighlightStatusMessage = "删除失败：" + ex.Message;
        }
    }

    public void ImportHighlightRules(string path)
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            var parsed = HighlightRuleImportExport.Parse(File.ReadAllText(path));
            var existing = _highlights.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.IsRegex == rule.IsRegex && e.CaseSensitive == rule.CaseSensitive)) continue;
                _highlights.Add(rule);
                added++;
            }
            RefreshHighlightRules();
            HighlightRulesChanged?.Invoke();
            HighlightStatusMessage = $"已导入 {added} 条高亮规则" + (parsed.Skipped > 0 ? $"，跳过 {parsed.Skipped} 条" : string.Empty) +
                (parsed.Messages.Count > 0 ? " · " + string.Join("；", parsed.Messages.Take(2)) : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HighlightValidationException or System.Text.Json.JsonException)
        {
            HighlightStatusMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportHighlightRules(string path)
    {
        if (_highlights is null) { HighlightStatusMessage = "高亮规则不可用。"; return; }
        try
        {
            File.WriteAllText(path, HighlightRuleImportExport.ExportJson(_highlights.List()));
            HighlightStatusMessage = "已导出高亮规则：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HighlightStatusMessage = "导出失败：" + ex.Message;
        }
    }

    public void RefreshTriggerRules()
    {
        TriggerRules.Clear();
        if (_triggers is null) return;
        try
        {
            foreach (var rule in _triggers.List()) TriggerRules.Add(new TriggerRuleItem(rule));
        }
        catch (Exception ex) { TriggerStatusMessage = "读取触发器失败：" + ex.Message; }
    }

    [RelayCommand]
    private void AddTriggerRule()
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        if (!int.TryParse(TriggerCooldownText.Trim(), out var cooldown) || cooldown is < 0 or > 3600)
        {
            TriggerStatusMessage = "冷却时间必须是 0–3600 的整数。";
            return;
        }
        try
        {
            var rule = new TriggerRule
            {
                Name = TriggerName,
                Pattern = TriggerPattern,
                IsRegex = TriggerRegex,
                CaseSensitive = TriggerCaseSensitive,
                Instant = TriggerInstant,
                OncePerSession = TriggerOncePerSession,
                CooldownSeconds = cooldown,
                Actions = [new TriggerAction { Kind = SelectedTriggerAction.Value, Text = TriggerActionText, AppendEnter = TriggerActionAppendEnter }],
            };
            var saved = _triggers.Add(rule);
            RefreshTriggerRules();
            TriggerName = string.Empty;
            TriggerPattern = string.Empty;
            TriggerActionText = string.Empty;
            TriggerStatusMessage = $"已添加触发器：{saved.Name}";
            TriggerRulesChanged?.Invoke();
        }
        catch (TriggerValidationException ex) { TriggerStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteTriggerRule()
    {
        if (_triggers is null || SelectedTriggerRule is null) { TriggerStatusMessage = "请选择要删除的触发器。"; return; }
        try
        {
            _triggers.Delete(SelectedTriggerRule.Id);
            SelectedTriggerRule = null;
            RefreshTriggerRules();
            TriggerStatusMessage = "触发器已删除。";
            TriggerRulesChanged?.Invoke();
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            TriggerStatusMessage = "删除失败：" + ex.Message;
        }
    }

    public void ImportTriggerRules(string path)
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        try
        {
            var parsed = TriggerImportExport.Parse(File.ReadAllText(path));
            var existing = _triggers.List();
            var added = 0;
            foreach (var rule in parsed.Rules)
            {
                if (existing.Any(e => e.Pattern == rule.Pattern && e.Actions.Count == rule.Actions.Count && e.Actions[0].Kind == rule.Actions[0].Kind)) continue;
                _triggers.Add(rule);
                added++;
            }
            RefreshTriggerRules();
            TriggerRulesChanged?.Invoke();
            TriggerStatusMessage = $"已导入 {added} 条触发器" + (parsed.Skipped > 0 ? $"，跳过 {parsed.Skipped} 条" : string.Empty) +
                (parsed.Messages.Count > 0 ? " · " + string.Join("；", parsed.Messages.Take(2)) : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TriggerValidationException or System.Text.Json.JsonException)
        {
            TriggerStatusMessage = "导入失败：" + ex.Message;
        }
    }

    public void ExportTriggerRules(string path)
    {
        if (_triggers is null) { TriggerStatusMessage = "触发器不可用。"; return; }
        try
        {
            File.WriteAllText(path, TriggerImportExport.ExportJson(_triggers.List()));
            TriggerStatusMessage = "已导出触发器：" + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TriggerStatusMessage = "导出失败：" + ex.Message;
        }
    }

    public void RefreshIdentityAndAutofill()
    {
        Identities.Clear();
        if (_identities is not null)
        {
            try
            {
                foreach (var identity in _identities.List()) Identities.Add(new IdentityListItem(identity));
            }
            catch (Exception ex) { IdentityStatusMessage = "读取密码身份失败：" + ex.Message; }
        }
        var previousIdentity = SelectedAutofillIdentity?.Value ?? string.Empty;
        AutofillIdentityOptions.Clear();
        AutofillIdentityOptions.Add(new AutofillIdentityOption(string.Empty, "无（使用固定文本）"));
        foreach (var item in Identities) AutofillIdentityOptions.Add(new AutofillIdentityOption(item.Id, item.Summary));
        SelectedAutofillIdentity = AutofillIdentityOptions.FirstOrDefault(o => o.Value == previousIdentity) ?? AutofillIdentityOptions[0];

        AutofillRules.Clear();
        if (_autofill is not null)
        {
            try
            {
                foreach (var rule in _autofill.List())
                {
                    var identityLabel = rule.IdentityId is null ? "(固定文本)" : Identities.FirstOrDefault(i => i.Id == rule.IdentityId)?.Summary ?? "(未知身份)";
                    AutofillRules.Add(new AutofillRuleItem(rule, identityLabel));
                }
            }
            catch (Exception ex) { AutofillStatusMessage = "读取自动填充规则失败：" + ex.Message; }
        }
    }

    [RelayCommand]
    private void AddIdentity()
    {
        if (_identities is null) { IdentityStatusMessage = "密码身份不可用。"; return; }
        if (string.IsNullOrWhiteSpace(IdentityName)) { IdentityStatusMessage = "名称不能为空。"; return; }
        if (string.IsNullOrEmpty(IdentityPassword)) { IdentityStatusMessage = "密码不能为空。"; return; }
        if (_vault is null || !_vault.IsUnlocked) { IdentityStatusMessage = "保险库未解锁，无法保存密码身份。"; return; }
        try
        {
            var saved = _identities.Add(new Identity { Name = IdentityName, Username = IdentityUsername });
            _vault.SetSecret(saved.VaultName, IdentitySecret.Serialize(new IdentitySecret(IdentityPassword)));
            IdentityName = string.Empty;
            IdentityUsername = string.Empty;
            IdentityPassword = string.Empty;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = $"已保存密码身份：{saved.Name}";
        }
        catch (Exception ex) when (ex is IdentityValidationException or Attoy.Security.VaultException or Attoy.Core.Records.ConfigStoreException)
        {
            IdentityStatusMessage = "保存失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteIdentity()
    {
        if (_identities is null || SelectedIdentity is null) { IdentityStatusMessage = "请选择要删除的密码身份。"; return; }
        try
        {
            _identities.Delete(SelectedIdentity.Id);
            try { _vault?.DeleteSecret(SelectedIdentity.Identity.VaultName); } catch (Exception) { }
            SelectedIdentity = null;
            RefreshIdentityAndAutofill();
            IdentityStatusMessage = "密码身份已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            IdentityStatusMessage = "删除失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void AddAutofillRule()
    {
        if (_autofill is null) { AutofillStatusMessage = "自动填充规则不可用。"; return; }
        if (!int.TryParse(AutofillPriorityText.Trim(), out var priority) || priority is < -1000 or > 1000)
        {
            AutofillStatusMessage = "优先级必须是 -1000–1000 的整数。";
            return;
        }
        try
        {
            var rule = new AutofillRule
            {
                Name = AutofillName,
                Pattern = AutofillPattern,
                IsRegex = AutofillRegex,
                Action = SelectedAutofillAction.Value,
                IdentityId = string.IsNullOrEmpty(SelectedAutofillIdentity.Value) ? null : SelectedAutofillIdentity.Value,
                Text = AutofillText,
                Scope = AutofillScope,
                SendWithoutConfirm = AutofillSendWithoutConfirm,
                Priority = priority,
            };
            var saved = _autofill.Add(rule);
            AutofillName = string.Empty;
            AutofillPattern = string.Empty;
            AutofillText = string.Empty;
            AutofillScope = string.Empty;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = $"已添加自动填充规则：{saved.Name}";
        }
        catch (AutofillValidationException ex) { AutofillStatusMessage = string.Join("；", ex.Errors); }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = "添加失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void DeleteAutofillRule()
    {
        if (_autofill is null || SelectedAutofillRule is null) { AutofillStatusMessage = "请选择要删除的自动填充规则。"; return; }
        try
        {
            _autofill.Delete(SelectedAutofillRule.Id);
            SelectedAutofillRule = null;
            RefreshIdentityAndAutofill();
            AutofillStatusMessage = "自动填充规则已删除。";
        }
        catch (Exception ex) when (ex is Attoy.Core.Records.ConfigStoreException or Attoy.Core.Records.ConfigConflictException)
        {
            AutofillStatusMessage = "删除失败：" + ex.Message;
        }
    }

}
