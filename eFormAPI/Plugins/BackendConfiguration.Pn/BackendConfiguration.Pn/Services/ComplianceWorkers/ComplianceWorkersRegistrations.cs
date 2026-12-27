#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using Microsoft.Extensions.DependencyInjection;

/// <summary>The Medarbejdere view of "Compliance (ny)" (R9), its photo (N7), the takeover (R10), the bulk Tildel (R13), the import (N6), Opsætning (R12) and its
/// Rolle-rettigheder switch (R17a) with its role standards sync (R17b).</summary>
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
        services.AddTransient<ComplianceRoleRights.ComplianceRoleRightsService>();
        services.AddTransient<ComplianceRoleRights.ComplianceRoleStandardsSync>();
    }
}
