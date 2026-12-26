#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using Microsoft.Extensions.DependencyInjection;

/// <summary>The Medarbejdere view of "Compliance (ny)" (R9) and its photo (N7).</summary>
internal static class ComplianceWorkersRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ComplianceWorkersService>();
        services.AddTransient<ComplianceWorkerPhotoService>();
    }
}
