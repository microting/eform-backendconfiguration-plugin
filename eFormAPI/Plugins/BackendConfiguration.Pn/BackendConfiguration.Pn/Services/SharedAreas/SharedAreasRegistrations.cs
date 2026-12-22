#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using Microsoft.Extensions.DependencyInjection;
using TailBite;

/// <summary>Shared areas in every module (p6s1): "Områder" and Halebid's guard on the areas it points at.</summary>
internal static class SharedAreasRegistrations
{
    /// <summary>Needs Halebid's property lock and, for deletes that close controls, the planning registrations.</summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<SharedLocationService>();
    }
}
