#nullable enable
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>The rollout services (p3s3), registered alike by the plugin and the test fixtures.</summary>
internal static class ComplianceRolloutRegistrations
{
    /// <summary>Needs <see cref="ITaskWizardCoreCreator"/> and the calendar service, registered elsewhere.</summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ControlDesiredStateBuilder>();
        services.AddTransient<ControlTaskWriter>();
        services.AddTransient<ControlTaskCreator>();
        services.AddTransient<IComplianceRolloutService, ComplianceRolloutService>();
    }
}
