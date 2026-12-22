#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Properties;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using NSubstitute;

/// <summary>
/// Compliance part 6, release 6a, Task 0: the recordings that need a fresh database, made before any part 6 code
/// exists. They cover the legacy Halebid flow (area "05. Halebid", OriginalId 1412, <c>AreaRule.TailBite</c>), alone
/// and with the new Halebid on the same property, and the properties list's TailBiteEnabled. Every later task must
/// reproduce these files byte for byte. The other part 6 recordings are in <see cref="PartSixBaselineRecordingTests"/>.
/// <para>A test compares with its file and fails when it is missing (see <see cref="ControlSetsRecording"/>);
/// FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files, then run again without it. A failure means behaviour moved:
/// do not change an expected file unless the move is intended.</para>
/// <para>Each test starts from a fresh database. The legacy flow names its eForm after the property and reuses one of
/// that name, and the properties list records every property and their total.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartSixBaselineLegacyRecordingTests : SharedAreasTestBase
{
    protected override bool ResetDatabasePerTest => true;

    [Test]
    public async Task Record_LegacyHalebid_Rows()
    {
        var seed = await SeedLegacyHalebidAsync();

        await AssertRecordingAsync(await DumpLegacyHalebidAsync(seed), "LegacyHalebid_Rows");
    }

    /// <summary>
    /// The new Halebid on the same property as the legacy flow, with a stable, a pen and one registration. The legacy
    /// rows stay exactly as <see cref="Record_LegacyHalebid_Rows"/> recorded them, so this test compares with that file.
    /// </summary>
    [Test]
    public async Task Record_LegacyHalebid_WithNewHalebidOnSameProperty()
    {
        var seed = await SeedLegacyHalebidAsync();

        var pen = await SeedHalebidLocationsAsync(seed.PropertyId, "Stald 1", "Sti 1");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var registered = await TailBiteRegistrations(db).CreateAsync(SiteId, new CreateRegistrationCommand(
                Guid.NewGuid(), seed.PropertyId, DateTime.UtcNow, [new RegistrationLocationInput(pen, 1, 0)], [], null));
            Assert.That(registered.RegistrationId, Is.Not.Zero);
        }

        await AssertRecordingAsync(await DumpLegacyHalebidAsync(seed), "LegacyHalebid_Rows");
    }

    /// <summary>
    /// The properties list's TailBiteEnabled for four properties: the tenant's own; one with the new Halebid on; one
    /// with the new Halebid switched on and then off; and the legacy Halebid flow, which is not the new Halebid.
    /// </summary>
    [Test]
    public async Task Record_PropertiesList_TailBiteEnabled()
    {
        var on = await SeedPropertyAsync("Nordgården");
        await SeedHalebidPropertyAsync(on);
        var offAgain = await SeedPropertyAsync("Sydgården");
        await SeedHalebidPropertyAsync(offAgain);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await TailBiteSetup(db).DisableAsync(offAgain);
        }

        await SeedLegacyHalebidAsync();

        await using var bc = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        var service = new BackendConfigurationPropertiesService(Substitute.For<IEFormCoreService>(),
            Substitute.For<IUserService>(), bc, Substitute.For<IBackendConfigurationLocalizationService>(), ip,
            Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
            NullLogger<BackendConfigurationPropertiesService>.Instance, Substitute.For<ITailBiteSetupService>());
        var list = await service.Index(new PropertiesRequestModel { Sort = "Id", IsSortDsc = false, NameFilter = "" });
        Assert.That(list.Success, Is.True, list.Message);

        await AssertRecordingAsync(NewRecorder().Json(list), "PropertiesList_TailBiteEnabled");
    }
}
