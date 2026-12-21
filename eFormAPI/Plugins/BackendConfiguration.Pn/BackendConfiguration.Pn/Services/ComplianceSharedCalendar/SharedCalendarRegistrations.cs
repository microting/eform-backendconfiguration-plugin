#nullable enable
using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>The shared calendar's services (part 5), registered alike by the plugin and the test fixtures.</summary>
internal static class SharedCalendarRegistrations
{
    /// <summary>
    /// Needs the week calendar, the SDK core service, the user service, logging and a
    /// <see cref="System.TimeProvider"/>, registered elsewhere. The brake reads the host's configuration when there is
    /// one. The brake and the cache are singletons: their state is the pod's.
    /// </summary>
    internal static void Add(IServiceCollection services)
    {
        services.AddScoped<SharedCalendarReader>();
        services.AddScoped<SharedCalendarService>();
        services.AddMemoryCache();
        services.AddSingleton(sp => new SharedCalendarBrake(sp.GetService<IConfiguration>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<SharedCalendarCache>();
    }
}
