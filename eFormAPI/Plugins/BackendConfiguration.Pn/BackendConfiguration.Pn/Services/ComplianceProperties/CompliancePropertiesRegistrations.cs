#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceProperties;

using System;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7): the overview, the Ny/Redigér dialog, its CVR lookup and "Slet ejendom"; and "Klar til drift"
/// (N5), which the overview and the card share.
/// </summary>
internal static class CompliancePropertiesRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<CompliancePropertiesService>();
        services.AddTransient<CompliancePropertyDeleteService>();
        services.AddTransient<CompliancePropertyCard.PropertyReadinessService>();
        services.AddHttpClient<ICvrLookup, CvrLookup>(http =>
        {
            http.BaseAddress = new Uri(CvrLookup.BaseAddress);
            http.Timeout = CvrLookup.Timeout;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Microting eForm - CVR opslag");
        });
    }
}
