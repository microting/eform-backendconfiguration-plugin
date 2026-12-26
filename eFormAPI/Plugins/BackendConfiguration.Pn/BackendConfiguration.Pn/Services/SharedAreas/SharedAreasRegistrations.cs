#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using ChemicalInventoryService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TailBite;

/// <summary>Shared areas in every module (p6s1): "Områder", and Halebid's and Kemi's guards on the areas they point at.</summary>
internal static class SharedAreasRegistrations
{
    /// <summary>Needs Halebid's property lock and, for deletes that close controls, the planning registrations.</summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.TryAddTransient<IChemicalAreaGuard, ChemicalAreaGuard>();
        services.AddTransient<SharedLocationService>();
        services.AddTransient<ISharedAreasSwitchStep, AdhocSwitchStep>();
        services.AddTransient<ISharedAreasSwitchStep, TankSwitchStep>();
        services.AddTransient<ITankSharedAreaTasks, TankSharedAreaTasks>();
        services.AddTransient<SharedAreasSwitchService>();
    }
}
