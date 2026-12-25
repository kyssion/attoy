using Attoy.Core.Triggers;

namespace Attoy.App.Services;

public static class TriggerRuleService
{
    public static TriggerEngine Create(IEnumerable<TriggerRule> rules) => new(rules);
}
