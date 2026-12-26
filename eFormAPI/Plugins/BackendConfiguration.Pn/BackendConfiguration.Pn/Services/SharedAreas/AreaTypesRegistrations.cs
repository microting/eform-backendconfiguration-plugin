#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The customer's area types and the Opsætning matrix over them. Kept out of <see cref="SharedAreasRegistrations"/>: the service needs the user and the
/// localization, which the shared areas' registrations do not.
/// </summary>
internal static class AreaTypesRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<AreaTypeService>();
        services.AddTransient<AreaMatrixService>();
        services.AddTransient<AreaMatrixApplyService>();
    }
}
