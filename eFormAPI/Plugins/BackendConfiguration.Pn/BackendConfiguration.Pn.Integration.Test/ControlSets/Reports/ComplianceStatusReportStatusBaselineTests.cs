#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// 4a's recordings with the 4c services registered: a tenant with the compliance module never switched on sees no
/// change from the control reports. Inherits <see cref="StatusBaselineRecordingTests"/> as 4a's
/// <see cref="StatusBaselineRoutesTests"/> does, so every recording (Overview, Index, EformColumns, the three exports,
/// the M6 follow-up) runs again here with the 4c lines of the plugin's DI registrations; never rewrite a recording from
/// this class. The name starts with ComplianceStatusReport, as every 4c fixture's does.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportStatusBaselineTests : StatusBaselineRecordingTests
{
    private readonly FakeControlReportPdfConverter _fakePdf = new();

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceStatusReportTestBase.AddControlReportServices(services, _fakePdf);
    }

    /// <summary>
    /// Every read recording of 4a once more in one test, after every route and service call of the "Rapporter" tab was
    /// refused: refusing writes nothing, so what the tenant sees is as recorded. (The M6 follow-up is left out of this
    /// replay because it writes; it runs on its own here, by inheritance.)
    /// </summary>
    [Test]
    public async Task StatusBaseline_RecordingsStillMatch_WithTheReportServices()
    {
        foreach (var route in ControlReportRoutes.NewRoutes)
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            Assert.That(await ControlReportRoutes.ReachesActionAsync(db, route), Is.False, route);
        }

        var calls = new Func<IControlReportService, Task>[]
        {
            x => x.GetFormAsync(null, CancellationToken.None),
            x => x.RenderAsync(new ControlReportSpecModel { SetId = 1 }, CancellationToken.None)
        };
        foreach (var call in calls)
        {
            ComplianceRequestException? refused = null;
            try
            {
                await RequestAsync(async (IControlReportService x) =>
                {
                    await call(x);
                    return 0;
                });
            }
            catch (ComplianceRequestException e)
            {
                refused = e;
            }

            Assert.That((refused?.StatusCode, refused?.ErrorKeys.Single()),
                Is.EqualTo(((int?)404, (string?)ComplianceRolloutErrors.ModuleOff)));
        }

        Assert.That(_fakePdf.Converted, Is.Empty);

        foreach (var property in new[] { "p1", "p2", "p3", "all" })
        {
            await Record_Overview(property);
            await Record_Overview_IsTheSameWhenTodayMoves(property);
        }

        foreach (var property in new[] { "p1", "p2", "p3" })
        {
            await Record_Index(property);
            await Record_Index_IsTheSameWhenTodayMoves(property);
            await Record_EformColumns(property);
        }

        foreach (var viewMode in new[]
                 {
                     BackendConfigurationComplianceExportService.ViewModeOverview,
                     BackendConfigurationComplianceExportService.ViewModeDetails,
                     BackendConfigurationComplianceExportService.ViewModeReport
                 })
        {
            await Record_Export(viewMode);
        }
    }
}
