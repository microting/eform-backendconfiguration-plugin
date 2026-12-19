#nullable enable
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>The shared calendar's services (part 5), registered alike by the plugin and the test fixtures.</summary>
internal static class SharedCalendarRegistrations
{
    /// <summary>
    /// Needs the week calendar, the SDK core service, the user service, logging and a
    /// <see cref="System.TimeProvider"/>, registered elsewhere.
    /// </summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddScoped<SharedCalendarReader>();
        services.AddScoped<SharedCalendarService>();
    }
}
