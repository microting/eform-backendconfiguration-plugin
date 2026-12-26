#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The Opsætning matrix's apply (N3). Kept out of <see cref="AreaTypesRegistrations"/> and
/// <see cref="SharedAreasRegistrations"/>: it writes through both, so it is added after them.
/// </summary>
internal static class AreaMatrixApplyRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<AreaMatrixApplyService>();
    }
}
