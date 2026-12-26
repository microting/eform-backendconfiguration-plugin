#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using Microsoft.Extensions.DependencyInjection;

/// <summary>The Medarbejdere view of "Compliance (ny)" (R9), its photo (N7), the takeover (R10), the bulk Tildel (R13), the import (N6) and Opsætning (R12).</summary>
internal static class ComplianceWorkersRegistrations
{
    internal static void Add(IServiceCollection services)
    {
        services.AddTransient<ComplianceWorkersService>();
        services.AddTransient<ComplianceWorkerPhotoService>();
        services.AddTransient<ComplianceWorkerCoverageService>();
        services.AddTransient<ComplianceWorkerBulkService>();
        services.AddTransient<Import.ComplianceWorkerImportService>();
        services.AddTransient<ComplianceWorkerFunctionsService>();
    }
}
