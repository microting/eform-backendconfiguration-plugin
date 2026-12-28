#nullable enable
// The class name starts with ComplianceStatusReport, so the table guards exempt it as they do the other 4c fixtures.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// P5 (Skallen's Status and Rapporter): Status counts the rounds the office registered ("Udført fra kontoret") on
/// every level, and Rapporter's list knows each set's number of properties (one report per CHR). "Today" is pinned.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportP5ListTests : ComplianceStatusReportTestBase
{
    private static readonly DateTime Today = new(2025, 2, 12, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime D(int month, int day) => new(2025, month, day, 0, 0, 0, DateTimeKind.Utc);

    private Task<T> StatusAsync<T>(Func<IComplianceStatusService, Task<T>> call) =>
        RequestAsync((IComplianceStatusService x) =>
        {
            ((ComplianceStatusService)x).UtcNow = () => Today.AddHours(10);
            return call(x);
        });

    private async Task<int> SetOfLinkAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await (from link in db.ControlTaskLinks
                      join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                      where link.Id == linkId
                      select rollout.ControlSetId).SingleAsync();
    }

    [Test]
    public async Task Status_OfficeDone_CountsOnlyDoneRoundsTheOfficeRegistered_OnEveryLevel()
    {
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync($"Vand {Guid.NewGuid():N}"[..16], new SeedField("Aflæst"));
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);
        var setId = await SetOfLinkAsync(linkId);

        // Three due rounds: two done (one of them registered by the office), one not done.
        await SeedRoundAsync(planningId, PropertyId, D(2, 3), done: true);
        var byOffice = await SeedRoundAsync(planningId, PropertyId, D(2, 5), done: true);
        await SeedRoundAsync(planningId, PropertyId, D(2, 7));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new ControlOfficeRegistration
            {
                MicrotingSdkCaseId = byOffice.CaseId, RegisteredByUserId = 1, RegisteredByName = "Ole Kontor",
                RegisteredAt = D(2, 6), CreatedByUserId = 1, UpdatedByUserId = 1
            }.Create(db);
        }

        var list = await StatusAsync(x => x.ListAsync(D(2, 1), D(2, 28), CancellationToken.None));
        Assert.That(list.Success, Is.True, list.Message);
        var row = list.Model.Single(x => x.SetId == setId).Numbers;
        Assert.That((row.Done, row.Due, row.NotDone, row.OfficeDone), Is.EqualTo((2, 3, 1, 1)));

        var tree = (await StatusAsync(x => x.GetSetAsync(setId, D(2, 1), D(2, 28), CancellationToken.None))).Model;
        var property = tree.Properties.Single();
        var control = property.Groups.SelectMany(g => g.Controls.Concat(g.Areas.SelectMany(a => a.Controls))).Single();
        Assert.That((tree.Numbers.OfficeDone, property.Numbers.OfficeDone, control.Numbers.OfficeDone),
            Is.EqualTo((1, 1, 1)));

        // A period without the office's round counts none.
        var early = await StatusAsync(x => x.ListAsync(D(2, 1), D(2, 4), CancellationToken.None));
        Assert.That(early.Model.Single(x => x.SetId == setId).Numbers.OfficeDone, Is.EqualTo(0));
    }

    [Test]
    public async Task Status_OfficeRegistrationRemoved_NotCounted()
    {
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync($"Foder {Guid.NewGuid():N}"[..16], new SeedField("Trug"));
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);
        var setId = await SetOfLinkAsync(linkId);
        var round = await SeedRoundAsync(planningId, PropertyId, D(2, 5), done: true);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var registration = new ControlOfficeRegistration
            {
                MicrotingSdkCaseId = round.CaseId, RegisteredByUserId = 1, RegisteredByName = "Ole Kontor",
                RegisteredAt = D(2, 6), CreatedByUserId = 1, UpdatedByUserId = 1
            };
            await registration.Create(db);
            await registration.Delete(db);
        }

        var list = await StatusAsync(x => x.ListAsync(D(2, 1), D(2, 28), CancellationToken.None));
        var row = list.Model.Single(x => x.SetId == setId).Numbers;
        Assert.That((row.Done, row.OfficeDone), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task ReportForm_EverySetCarriesItsLivePropertyCount()
    {
        var second = await SeedPropertyAsync($"Nabo {Guid.NewGuid():N}"[..14]);
        var removed = await SeedPropertyAsync($"Væk {Guid.NewGuid():N}"[..14]);
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync($"Gylle {Guid.NewGuid():N}"[..16], new SeedField("Niveau"));
        var three = await SetWithAsync($"Tre {Guid.NewGuid():N}", (template, ControlAppliesTo.Property));
        await CreateRolloutAsync(NewRollout(three, group, PropertyId, second, removed));
        var none = await SetWithAsync($"Ingen {Guid.NewGuid():N}", (template, ControlAppliesTo.Property));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == removed)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, "removed"));
        }

        var bare = (await RequestAsync((IControlReportService x) => x.GetFormAsync(null, CancellationToken.None))).Model;
        var withSet = (await RequestAsync((IControlReportService x) => x.GetFormAsync(three, CancellationToken.None)))
            .Model;

        foreach (var form in new[] { bare, withSet })
        {
            Assert.That(form.Sets.Single(x => x.Id == three).PropertyCount, Is.EqualTo(2), "the removed property is out");
            Assert.That(form.Sets.Single(x => x.Id == none).PropertyCount, Is.EqualTo(0), "a set never rolled out");
        }
    }
}
