#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microting.eForm.Dto;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// The production <see cref="IAdhocLegacyMigrator"/>: gets the SDK context from the Core when a pass starts (the Core
/// does not exist at DI time), and tells the migrator whether legacy photos can be reached (they live in S3).
/// </summary>
public class CoreAdhocLegacyMigrator(
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IAdhocPhotoStorage photos,
    TimeProvider clock) : IAdhocLegacyMigrator
{
    public async Task<AdhocLegacyMigrationReport> RunAsync(bool dryRun, CancellationToken ct)
    {
        var core = await coreHelper.GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var migrator = new AdhocLegacyMigrator(db, sdk, photos, clock, async () =>
            string.Equals(await core.GetSdkSetting(Settings.s3Enabled), "true", StringComparison.OrdinalIgnoreCase));
        return await migrator.RunAsync(dryRun, ct);
    }
}
