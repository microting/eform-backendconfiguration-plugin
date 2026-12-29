#nullable enable
using BackendConfiguration.Pn.Services.ComplianceLocations;
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>The planning services (p3s6), registered alike by the plugin and the test fixtures.</summary>
internal static class CompliancePlanningRegistrations
{
    /// <summary>
    /// Needs the rollout services (<see cref="ComplianceRollouts.ComplianceRolloutRegistrations"/>) and the task list,
    /// registered elsewhere. Also registers Task 6's <see cref="CloseLinksAtLocation"/> as the planning's close, so
    /// deleting a shared place closes its controls; the delegate resolves the service only when it is called.
    /// </summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<CompliancePlanningService>();
        services.AddTransient<ICompliancePlanningService>(sp => sp.GetRequiredService<CompliancePlanningService>());
        services.AddTransient<ICompliancePlanningSetupsService, CompliancePlanningSetupsService>();
        services.AddTransient<CloseLinksAtLocation>(sp => placeId =>
            sp.GetRequiredService<CompliancePlanningService>().CloseLinksAtLocationAsync(placeId));
    }
}
