#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// MED-delete B: a worker resigned more than five years ago is no longer listed, but the data they collected keeps
/// their name. The control report (Rapporter) shows the round's "Udført af" initials from the worker's name, unchanged.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportResignedWorkerTests : ComplianceStatusReportTestBase
{
    private static readonly DateTime Today = new(2025, 6, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime From = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2025, 5, 31, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Report_RoundDoneByAWorkerResignedOverFiveYearsAgo_KeepsTheWorkersInitials()
    {
        var group = await SeedWorkerTagAsync("Hold Rapport", PropertyId, SiteId);
        var template = await TemplateAsync("Rapportkontrol", [new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)]);
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);
        await SeedAnsweredRoundAsync(planningId, PropertyId, Utc(new DateTime(2025, 3, 4)),
            Utc(new DateTime(2025, 3, 4, 9, 0, 0)), SiteId, new Dictionary<int, string>());
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setId = await (from link in db.ControlTaskLinks
                           join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                           where link.Id == linkId
                           select rollout.ControlSetId).SingleAsync();

        string? siteName;
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            siteName = await sdk.Sites.Where(x => x.Id == SiteId).Select(x => x.Name).SingleAsync();
            // The site's worker resigned five years and a day ago: written as the stored data would hold it. Any worker
            // the fixture already put on the site is resigned the same way.
            var resignedAt = ResignedWorkerRetention.ListedFrom().AddDays(-1);
            await sdk.Workers.Where(w => w.SiteWorkers.Any(sw => sw.SiteId == SiteId))
                .ExecuteUpdateAsync(x => x.SetProperty(w => w.Resigned, true)
                    .SetProperty(w => w.ResignedAtDate, (DateTime?)resignedAt));
            var worker = new Worker
            {
                FirstName = "Gammel", LastName = "Medarbejder", Resigned = true, ResignedAtDate = resignedAt
            };
            await worker.Create(sdk);
            await new SiteWorker { SiteId = SiteId, WorkerId = worker.Id }.Create(sdk);
            Assert.That(await ResignedWorkerRetention.HiddenSiteIdsAsync(sdk, [SiteId]), Does.Contain(SiteId),
                "arrange: the worker is no longer listed");
        }

        ControlReportData data;
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var danish = await sdk.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode!.StartsWith("da"));
            data = await RequestAsync((IControlReportReader x) => x.ReadAsync(
                new ControlReportScope(setId, null, null, new HashSet<int>()), PropertyId, danish, From, To, Today,
                CancellationToken.None));
        }

        var round = data.Controls.Single().Rounds.Single();
        Assert.That(round.Initials, Is.Not.Null.And.EqualTo(ControlNaming.Initials(siteName)),
            "the report still names who did the round");
    }
}
