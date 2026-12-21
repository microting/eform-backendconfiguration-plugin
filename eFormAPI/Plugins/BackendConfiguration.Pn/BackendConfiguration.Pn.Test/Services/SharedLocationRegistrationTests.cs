#nullable enable
using System;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// "Områder" and its guard come from the registrations the plugin's ConfigureServices calls: without them every
/// shared-area route answers 500. ConfigureServices itself needs a live eForm core (it seeds eForms), so the test
/// builds the helper, with what the plugin registers elsewhere standing in for the rest.
/// </summary>
[TestFixture]
public class SharedLocationRegistrationTests
{
    [Test]
    public void Registrations_ResolveSharedLocationServiceAndTailBiteAreaGuard()
    {
        var services = new ServiceCollection();
        SharedAreasRegistrations.Add(services);
        // Registered elsewhere: the database context by the host, the lock by the plugin's Halebid block.
        services.AddSingleton(new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseInMemoryDatabase($"shared-location-registration-{Guid.NewGuid():N}").Options));
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.Multiple(() =>
        {
            Assert.That(scope.ServiceProvider.GetService<ITailBiteAreaGuard>(), Is.InstanceOf<TailBiteAreaGuard>());
            Assert.That(scope.ServiceProvider.GetService<SharedLocationService>(), Is.Not.Null);
        });
    }
}
