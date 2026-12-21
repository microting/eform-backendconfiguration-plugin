#nullable enable
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// DI wiring of the monthly update of saved control reports, as TaskReminderRegistration wires its planner. The
/// updater's TimeProvider is the plugin's (EformBackendConfigurationPlugin.ConfigureServices registers it).
/// </summary>
public static class ControlReportRegistration
{
    public static IServiceCollection AddBackendConfigurationControlReports(this IServiceCollection services)
    {
        services.AddTransient<IControlReportMonthlyRun, ControlReportMonthlyRun>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ControlReportMonthlyUpdater>());
        return services;
    }
}
