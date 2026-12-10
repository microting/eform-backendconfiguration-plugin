using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// WS-Y Task 5: the admin legacy-migration routes. These live in their own class because AdhocRestEndpointMatrixTests
/// and ENDPOINT-COVERAGE.md are not on stable yet; fold them in once PR #1612 has landed.
/// </summary>
[TestFixture]
public class AdhocLegacyMigrationAdminTests
{
    private static AdhocController Sut(IAdhocAdminService admin, bool tenantAdmin)
    {
        var resolver = Substitute.For<IAdhocActorResolver>();
        resolver.ResolveWebAsync().Returns(AdhocActor.WebUser(1, "Jane Doe", tenantAdmin, false));
        return new AdhocController(Substitute.For<IBackendConfigurationAdhocService>(), resolver,
            Substitute.For<IBackendConfigurationLocalizationService>(), admin, Substitute.For<IAdhocKpiService>());
    }

    [Test]
    public void Routes_AreAdminLegacyMigration_PostAndGet()
    {
        var post = typeof(AdhocController).GetMethod(nameof(AdhocController.RequestLegacyMigration))!;
        var get = typeof(AdhocController).GetMethod(nameof(AdhocController.LegacyMigrationStatus))!;

        Assert.That(post.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo("admin/legacy-migration"));
        Assert.That(post.GetCustomAttribute<HttpPostAttribute>(), Is.Not.Null);
        Assert.That(get.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo("admin/legacy-migration"));
        Assert.That(get.GetCustomAttribute<HttpGetAttribute>(), Is.Not.Null);
    }

    [Test]
    public async Task NonAdmin_Gets403_OnPostAndGet_AndNothingIsWritten()
    {
        var admin = Substitute.For<IAdhocAdminService>();
        var sut = Sut(admin, tenantAdmin: false);

        foreach (var result in new[]
                 {
                     await sut.RequestLegacyMigration(new AdhocLegacyMigrationRequestModel { DryRun = false }),
                     await sut.LegacyMigrationStatus(),
                 })
        {
            Assert.That(((StatusCodeResult)result).StatusCode, Is.EqualTo(403));
        }

        await admin.DidNotReceiveWithAnyArgs().RequestLegacyMigrationAsync(default);
        await admin.DidNotReceive().LegacyMigrationStatusAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Admin_Post_WritesTheRequest_WithTheBodysDryRun(bool dryRun)
    {
        var admin = Substitute.For<IAdhocAdminService>();

        var result = await Sut(admin, true).RequestLegacyMigration(new AdhocLegacyMigrationRequestModel { DryRun = dryRun });

        Assert.That(((OperationDataResult<bool>)((OkObjectResult)result).Value!).Success, Is.True);
        await admin.Received(1).RequestLegacyMigrationAsync(dryRun);
    }

    [Test]
    public async Task Admin_Post_WithoutABody_IsADryRun()
    {
        var admin = Substitute.For<IAdhocAdminService>();

        await Sut(admin, true).RequestLegacyMigration(null);

        await admin.Received(1).RequestLegacyMigrationAsync(true);
    }

    [Test]
    public async Task Admin_Get_ReturnsTheStatus()
    {
        var admin = Substitute.For<IAdhocAdminService>();
        admin.LegacyMigrationStatusAsync().Returns(new AdhocLegacyMigrationStatus { Request = "run", LegacyMigrated = true });

        var result = await Sut(admin, true).LegacyMigrationStatus();

        var model = ((OperationDataResult<AdhocLegacyMigrationStatus>)((OkObjectResult)result).Value!).Model;
        Assert.That((model.Request, model.LegacyMigrated), Is.EqualTo(("run", true)));
    }
}
