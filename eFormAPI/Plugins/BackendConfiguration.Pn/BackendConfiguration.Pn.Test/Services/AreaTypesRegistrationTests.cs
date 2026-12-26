#nullable enable
using System;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The area types come from their own registrations, which the plugin's ConfigureServices calls next to the shared
/// areas'. The user and the localization are registered by the host and the plugin elsewhere; substitutes stand in.
/// </summary>
[TestFixture]
public class AreaTypesRegistrationTests
{
    [Test]
    public void Registrations_ResolveAreaTypeService()
    {
        var services = new ServiceCollection();
        AreaTypesRegistrations.Add(services);
        services.AddSingleton(new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseInMemoryDatabase($"area-types-registration-{Guid.NewGuid():N}").Options));
        services.AddSingleton(Substitute.For<IUserService>());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.That(scope.ServiceProvider.GetService<AreaTypeService>(), Is.Not.Null);
    }
}
