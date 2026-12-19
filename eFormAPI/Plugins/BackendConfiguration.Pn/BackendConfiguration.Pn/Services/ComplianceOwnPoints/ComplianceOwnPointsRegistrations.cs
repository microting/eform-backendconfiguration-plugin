#nullable enable
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ComplianceOwnPoints;

/// <summary>The own points services (p3s5), registered alike by the plugin and the test fixtures.</summary>
internal static class ComplianceOwnPointsRegistrations
{
    /// <summary>
    /// Needs the rollout services (<c>ComplianceRolloutRegistrations</c>), the task list service and part 2's form
    /// writer. Registering the hook is what makes part 2's template service hide and check own points.
    /// </summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ComplianceOwnPointsService>();
        services.AddTransient<IComplianceOwnPointsService>(sp => sp.GetRequiredService<ComplianceOwnPointsService>());
        services.AddTransient<IOwnPointsTemplateHook>(sp => sp.GetRequiredService<ComplianceOwnPointsService>());
    }
}
