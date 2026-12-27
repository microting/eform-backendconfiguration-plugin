#nullable enable
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>The services of part 4b (answer rules and follow-ups), registered alike by the plugin and the test fixtures.</summary>
internal static class ControlRulesRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<IComplianceTemplateSopService, ComplianceTemplateSopService>();
        services.AddTransient<IControlFormFields, ControlFormFields>();
        services.AddTransient<IControlRuleConsequences, ControlRuleConsequences>();
        services.AddTransient<IControlRuleRunner, ControlRuleRunner>();
        // L3: the rules of a logbook entry, over the runner's and the consequences' internal entry methods.
        services.AddTransient<ControlRuleRunner>();
        services.AddTransient<ControlRuleConsequences>();
        services.AddTransient<ILogbookEntryRules, LogbookEntryRules>();
    }
}
