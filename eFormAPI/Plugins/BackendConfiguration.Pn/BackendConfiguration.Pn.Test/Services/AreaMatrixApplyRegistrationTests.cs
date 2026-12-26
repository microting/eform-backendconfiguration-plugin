#nullable enable
using System;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The matrix's apply (N3) resolves once the shared areas' and the area types' registrations are in, as the plugin's
/// ConfigureServices adds them. The user, the localization and the Halebid lock are registered elsewhere; stand-ins here.
/// </summary>
[TestFixture]
public class AreaMatrixApplyRegistrationTests
{
    [Test]
    public void Registrations_ResolveAreaMatrixApplyService()
    {
        var services = new ServiceCollection();
        SharedAreasRegistrations.Add(services);
        AreaTypesRegistrations.Add(services);
        AreaMatrixApplyRegistrations.Add(services);
        services.AddSingleton(new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseInMemoryDatabase($"area-matrix-apply-registration-{Guid.NewGuid():N}").Options));
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddSingleton(Substitute.For<IUserService>());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.That(scope.ServiceProvider.GetService<AreaMatrixApplyService>(), Is.Not.Null);
    }
}
