#nullable enable
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <summary>The Miljøtilsyn setup (E3), registered alike by the plugin and the test fixtures.</summary>
internal static class MiljoetilsynRegistrations
{
    /// <summary>Needs the shared areas (<see cref="SharedAreas.SharedAreasRegistrations"/>).</summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<MiljoetilsynSetupService>();
    }
}
