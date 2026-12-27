#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceRoleRights;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R17b's new table WorkerFunctionChoices through its only owner, <see cref="WorkerFunctionChoiceStore"/>: a live row
/// only where a flag differs from the role's standard, the row revived (never duplicated) under the unfiltered unique
/// index, and a version per real change. In the new-table namespace (NewTableGuard); it touches no part 8 table.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class WorkerFunctionChoiceStoreTests : TestBaseSetup
{
    private const string Adhoc = WorkerFunctionNames.Adhoc;
    private const string Archive = WorkerFunctionNames.Archive;
    private const string Chemical = WorkerFunctionNames.Chemical;
    private const int Actor = 1;

    private static readonly IReadOnlySet<string> Employee = RoleStandards.For("employee")!;

    private BackendConfigurationPnDbContext Db => BackendConfigurationPnDbContext!;

    private static int NewSiteId() => Random.Shared.Next(1_000_000, int.MaxValue);

    private static Dictionary<string, bool> Flags(bool adhoc, bool archive, bool chemical) =>
        new() { [Adhoc] = adhoc, [Archive] = archive, [Chemical] = chemical };

    private Task RecordAsync(int siteId, Dictionary<string, bool> flags) =>
        WorkerFunctionChoiceStore.RecordAsync(Db, siteId, flags, Employee, Actor);

    private async Task<Dictionary<string, bool>> LiveAsync(int siteId) =>
        (await WorkerFunctionChoiceStore.LiveAsync(Db, [siteId])).GetValueOrDefault(siteId) ?? [];

    [Test]
    public async Task Record_StoresOnlyTheFunctionsThatDifferFromTheStandard()
    {
        var siteId = NewSiteId();

        await RecordAsync(siteId, Flags(adhoc: false, archive: true, chemical: false));

        Assert.That(await LiveAsync(siteId), Is.EqualTo(new Dictionary<string, bool> { [Adhoc] = false, [Archive] = true }));
        Assert.That(await Db.WorkerFunctionChoices.CountAsync(x => x.SiteId == siteId), Is.EqualTo(2));
    }

    [Test]
    public async Task Record_BackToTheStandard_RemovesTheRow_AndAgainRevivesTheSameRow()
    {
        var siteId = NewSiteId();
        await RecordAsync(siteId, Flags(adhoc: true, archive: true, chemical: false));
        var row = await Db.WorkerFunctionChoices.AsNoTracking().SingleAsync(x => x.SiteId == siteId);

        await RecordAsync(siteId, Flags(adhoc: true, archive: false, chemical: false));
        Assert.That(await LiveAsync(siteId), Is.Empty);
        var removed = await Db.WorkerFunctionChoices.AsNoTracking().SingleAsync(x => x.SiteId == siteId);
        Assert.That(removed.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));

        await RecordAsync(siteId, Flags(adhoc: true, archive: true, chemical: false));
        var revived = await Db.WorkerFunctionChoices.AsNoTracking().SingleAsync(x => x.SiteId == siteId);
        Assert.Multiple(() =>
        {
            Assert.That(revived.Id, Is.EqualTo(row.Id), "the unique (SiteId, Function) row is revived, not duplicated");
            Assert.That(revived.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(revived.Enabled, Is.True);
            Assert.That(revived.Version, Is.EqualTo(3));
        });
        Assert.That(await Db.WorkerFunctionChoiceVersions.CountAsync(x => x.WorkerFunctionChoiceId == row.Id),
            Is.EqualTo(3), "a Versions row per write");
    }

    [Test]
    public async Task Record_TheSameFlagsAgain_WritesNoNewVersion()
    {
        var siteId = NewSiteId();
        await RecordAsync(siteId, Flags(adhoc: false, archive: false, chemical: true));
        await RecordAsync(siteId, Flags(adhoc: false, archive: false, chemical: true));

        var rows = await Db.WorkerFunctionChoices.AsNoTracking().Where(x => x.SiteId == siteId).ToListAsync();
        Assert.That(rows.Select(x => x.Version), Is.All.EqualTo(1));
    }

    [Test]
    public async Task Live_IgnoresRemovedRows_AndOtherSites()
    {
        var siteId = NewSiteId();
        var other = NewSiteId();
        await RecordAsync(siteId, Flags(adhoc: false, archive: false, chemical: false));
        await RecordAsync(other, Flags(adhoc: true, archive: true, chemical: true));
        await RecordAsync(siteId, Flags(adhoc: true, archive: false, chemical: false));

        var live = await WorkerFunctionChoiceStore.LiveAsync(Db, [siteId, other]);

        Assert.That(live.ContainsKey(siteId), Is.False);
        Assert.That(live[other], Is.EqualTo(new Dictionary<string, bool> { [Archive] = true, [Chemical] = true }));
        Assert.That(await WorkerFunctionChoiceStore.LiveAsync(Db, []), Is.Empty);
    }
}
