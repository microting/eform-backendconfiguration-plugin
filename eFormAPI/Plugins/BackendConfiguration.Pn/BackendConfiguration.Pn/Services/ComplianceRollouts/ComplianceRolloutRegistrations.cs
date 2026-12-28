#nullable enable
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.AddTransient<ControlChangeApplier>();
        services.AddTransient<ControlOrphanAdopter>();
        services.AddTransient<NotStartedControlDeleter>();
        // The plugin registers it next to the task list; a fixture that does not gets the same.
        services.TryAddTransient<IControlTaskUpdateModelSource>(sp =>
            (IControlTaskUpdateModelSource)sp.GetRequiredService<IBackendConfigurationTaskListService>());
        // The run's plan (E2) reads the set's tasks; the plugin registers it with the sets.
        services.TryAddTransient<IComplianceControlSetService, ComplianceControlSetService>();
        services.AddTransient<IComplianceRolloutService, ComplianceRolloutService>();
    }
}
