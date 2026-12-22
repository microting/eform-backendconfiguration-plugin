using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>
/// Owner decision D6: when a cancel closes an outbreak because the rows left behind it no longer meet its rule, those rows are
/// released (their links soft-removed) so they can count toward a new outbreak, and the property is evaluated again.
/// Default rule on the root: 5 bitten or 1 severe within 7 days, summed per stable.
/// </summary>
[TestFixture]
public class TailBiteCancelReleaseTests : TailBiteTestBase
{
    private const int Manager = 7; // also the worker SeedRegistrationAsync registers as
    private const string WrongPen = "Registreret på forkert sti";

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private TailBiteOutbreakService OutbreakSut(ITailBiteOutbreakNotifier? notifier = null)
        => new(Db, new TailBitePropertyLock(Db), NewAccess(), Clock, CoreHelper(), new TailBiteSnapshotLoader(Db),
            new TailBiteDecisionWriter(Db), notifier);

    private TailBiteRegistrationService RegistrationSut()
        => new(Db, new TailBitePropertyLock(Db), new TailBiteSnapshotLoader(Db), new TailBiteDecisionWriter(Db), NewAccess(Db),
            new TailBitePhotoStorage(new FakeAdhocPhotoStorage(), CoreHelper()), new TailBitePhotoQuery(Db), Clock);

    [SetUp]
    public async Task SeedDefaults()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(Manager, manager: true);
    }

    // An open outbreak on Stald A, opened by the first registration given, with each registration's row linked to it.
    private async Task<int> OutbreakBehindAsync(params TailBiteRegistration[] regs)
    {
        var o = new TailBiteOutbreak { PropertyId = PropertyId, PropertyLocationId = StableAId, RuleId = RuleId, RuleVersion = 1,
            OpenedAt = Now, OpenedByRegistrationId = regs[0].Id };
        await o.Create(Db);
        var regIds = regs.Select(r => r.Id).ToList();
        foreach (var rowId in await Db.TailBiteRegistrationLocations.Where(r => regIds.Contains(r.RegistrationId)).Select(r => r.Id).ToListAsync())
        {
            await new TailBiteOutbreakLink { OutbreakId = o.Id, RegistrationLocationId = rowId }.Create(Db);
        }
        return o.Id;
    }

    private async Task<TailBiteRegistration> RegAsync(int locationId, int minor, int severe, DateTime? at = null)
        => (await SeedRegistrationAsync(at ?? Now, false, (locationId, minor, severe))).Reg;

    // The registrations whose rows are still (live) linked to the outbreak.
    private async Task<List<int>> LiveLinkedRegistrationIdsAsync(int outbreakId)
    {
        Db.ChangeTracker.Clear();
        return await (from link in Db.TailBiteOutbreakLinks
                      join row in Db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
                      where link.OutbreakId == outbreakId && link.WorkflowState != Constants.WorkflowStates.Removed
                      orderby row.RegistrationId
                      select row.RegistrationId).Distinct().ToListAsync();
    }

    private async Task<List<TailBiteOutbreak>> OutbreaksAsync()
    {
        Db.ChangeTracker.Clear();
        return await Db.TailBiteOutbreaks.OrderBy(o => o.Id).ToListAsync();
    }

    // A severe pig (to be cancelled) and 3 bitten over two more registrations, all behind one open outbreak.
    private async Task<(int OutbreakId, TailBiteRegistration Cancelled, TailBiteRegistration B, TailBiteRegistration C)> SeedCancelCloseAsync()
    {
        var cancelled = await RegAsync(Pen309Id, 0, 1);
        var b = await RegAsync(Pen309Id, 2, 0);
        var c = await RegAsync(Pen310Id, 1, 0);
        return (await OutbreakBehindAsync(cancelled, b, c), cancelled, b, c);
    }

    // Cancelling the severe pig leaves 3 bitten: below the rule, so the cancel closes the outbreak.
    private async Task<(int OutbreakId, TailBiteRegistration Cancelled, TailBiteRegistration B, TailBiteRegistration C)> CancelCloseAsync()
    {
        var seeded = await SeedCancelCloseAsync();
        await OutbreakSut().CancelRegistrationAsync(Manager, seeded.Cancelled.Id, WrongPen);
        return seeded;
    }

    [Test]
    public async Task CancelClose_ReleasesTheLeftoverRows_KeepsTheCancelledOneAndTheHistory()
    {
        var (id, cancelled, b, _) = await CancelCloseAsync();

        var closed = (await OutbreaksAsync()).Single(o => o.Id == id);
        Assert.That(closed.ClosedAt, Is.EqualTo(Now));
        Assert.That(closed.OpenedByRegistrationId, Is.EqualTo(cancelled.Id));
        // Only the cancelled registration stays behind the closed outbreak, for the audit trail.
        Assert.That(await LiveLinkedRegistrationIdsAsync(id), Is.EqualTo(new[] { cancelled.Id }));
        // Soft-removed, not deleted: the link rows and their removal are kept in the version table.
        var bRow = await Db.TailBiteRegistrationLocations.Where(r => r.RegistrationId == b.Id).Select(r => r.Id).SingleAsync();
        Assert.That(await Db.TailBiteOutbreakLinks.CountAsync(k => k.OutbreakId == id), Is.EqualTo(3));
        Assert.That(await Db.TailBiteOutbreakLinkVersions.AnyAsync(v => v.RegistrationLocationId == bRow
            && v.WorkflowState == Constants.WorkflowStates.Removed), Is.True);
    }

    [Test]
    public async Task CancelClose_TheClosedOutbreaksRegistrationsNoLongerShowTheReleasedRows()
    {
        var (id, cancelled, _, _) = await CancelCloseAsync();

        var detail = await OutbreakSut().GetAsync(Manager, id);
        Assert.That(detail.RegistrationIds, Is.EqualTo(new[] { cancelled.Id }));
        Assert.That(detail.Summary.BittenPigs, Is.EqualTo(0));
        var rows = await TailBiteOutbreakRows.Of(Db, [id]).Select(x => x.Registration.Id).Distinct().ToListAsync();
        Assert.That(rows, Is.EqualTo(new[] { cancelled.Id }));
    }

    [Test]
    public async Task CancelThatDoesNotClose_KeepsTheLinks()
    {
        var cancelled = await RegAsync(Pen309Id, 2, 0);
        var rest = await RegAsync(Pen309Id, 1, 1); // 1 severe on its own still fires the rule
        var id = await OutbreakBehindAsync(cancelled, rest);

        await OutbreakSut().CancelRegistrationAsync(Manager, cancelled.Id, WrongPen);

        Assert.That((await OutbreaksAsync()).Single().ClosedAt, Is.Null);
        Assert.That(await LiveLinkedRegistrationIdsAsync(id), Is.EqualTo(new[] { cancelled.Id, rest.Id }));
    }

    [Test]
    public async Task OutbreakClosedByTheManager_KeepsItsLinks_AlsoAfterALaterCancel()
    {
        var cancelled = await RegAsync(Pen309Id, 0, 1);
        var rest = await RegAsync(Pen309Id, 2, 0);
        var id = await OutbreakBehindAsync(cancelled, rest);
        var sut = OutbreakSut();
        await sut.SaveAssessmentAsync(Manager, id, new FactorAnswers(false, false, false, false, false, false), []);
        await sut.CloseAsync(Manager, id);
        Assert.That(await LiveLinkedRegistrationIdsAsync(id), Is.EqualTo(new[] { cancelled.Id, rest.Id }));

        Clock.Advance(TimeSpan.FromHours(1));
        await sut.CancelRegistrationAsync(Manager, cancelled.Id, WrongPen);

        Assert.That(await LiveLinkedRegistrationIdsAsync(id), Is.EqualTo(new[] { cancelled.Id, rest.Id }));
        Assert.That(await OutbreaksAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ReleasedRows_AndOneLaterRegistrationInTheWindow_OpenANewOutbreak()
    {
        var (closedId, _, b, c) = await CancelCloseAsync();
        Clock.Advance(TimeSpan.FromHours(1));

        // 2 + 1 released bitten pigs + 2 new = 5 within the week.
        var later = await RegistrationSut().CreateAsync(Manager, new CreateRegistrationCommand(Guid.NewGuid(), PropertyId, Now,
            [new RegistrationLocationInput(Pen309Id, 2, 0)], [], null));

        var opened = later.Outbreaks.Single();
        Assert.That(opened.Opened, Is.True);
        Assert.That(opened.OutbreakId, Is.Not.EqualTo(closedId));
        Assert.That(await LiveLinkedRegistrationIdsAsync(opened.OutbreakId),
            Is.EqualTo(new[] { b.Id, c.Id, later.RegistrationId }.OrderBy(x => x)));
    }

    [Test]
    public async Task ReleasedRowsAlone_BelowTheRule_OpenNothing()
    {
        var closedId = (await CancelCloseAsync()).OutbreakId;

        var outbreaks = await OutbreaksAsync();
        Assert.That(outbreaks.Select(o => o.Id), Is.EqualTo(new[] { closedId }));
        Assert.That(outbreaks.Single().ClosedAt, Is.Not.Null);
    }

    [Test]
    public async Task ReleasedRows_MeetingTheCurrentRule_OpenANewOutbreakAtOnce()
    {
        // Opened under version 1 (5 bitten); version 2 needs only 2, so the 3 released bitten pigs fire it on their own.
        var (closedId, cancelled, b, c) = await SeedCancelCloseAsync();
        var rule = await Db.TailBiteRules.SingleAsync(r => r.Id == RuleId);
        rule.MinBittenPigs = 2;
        await rule.Update(Db);
        Db.ChangeTracker.Clear();

        var notifier = Substitute.For<ITailBiteOutbreakNotifier>();
        await OutbreakSut(notifier).CancelRegistrationAsync(Manager, cancelled.Id, WrongPen);

        var outbreaks = await OutbreaksAsync();
        Assert.That(outbreaks.Single(o => o.Id == closedId).ClosedAt, Is.Not.Null);
        var reopened = outbreaks.Single(o => o.Id != closedId);
        Assert.That(reopened.ClosedAt, Is.Null);
        Assert.That(reopened.PropertyLocationId, Is.EqualTo(StableAId));
        Assert.That(reopened.RuleVersion, Is.EqualTo(2));
        Assert.That(reopened.OpenedByRegistrationId, Is.EqualTo(b.Id));
        Assert.That(await LiveLinkedRegistrationIdsAsync(reopened.Id), Is.EqualTo(new[] { b.Id, c.Id }));
        // The managers get the same push as when a registration opens an outbreak.
        await notifier.Received(1).NotifyOpenedAsync(PropertyId,
            Arg.Is<IReadOnlyList<OutbreakOutcome>>(x => x.Single().OutbreakId == reopened.Id && x.Single().Opened));
    }

    [Test]
    public async Task CancelClose_NothingReopens_NoPush()
    {
        var (_, cancelled, _, _) = await SeedCancelCloseAsync();
        var notifier = Substitute.For<ITailBiteOutbreakNotifier>();
        await OutbreakSut(notifier).CancelRegistrationAsync(Manager, cancelled.Id, WrongPen);
        await notifier.DidNotReceiveWithAnyArgs().NotifyOpenedAsync(default, default!);
    }

    [Test]
    public async Task OutbreakClosedEarlier_IsUntouchedByALaterCancelClose()
    {
        // An earlier outbreak, closed directly, with its own rows; then a separate outbreak that a cancel closes.
        var old1 = await RegAsync(Pen309Id, 0, 1, Now.AddDays(-30));
        var old2 = await RegAsync(Pen309Id, 2, 0, Now.AddDays(-30));
        var oldId = await OutbreakBehindAsync(old1, old2);
        var o = await Db.TailBiteOutbreaks.SingleAsync(x => x.Id == oldId);
        o.ClosedAt = Now.AddDays(-20);
        await o.Update(Db);
        Db.ChangeTracker.Clear();

        await CancelCloseAsync();

        var old = (await OutbreaksAsync()).Single(x => x.Id == oldId);
        Assert.That(old.ClosedAt, Is.EqualTo(Now.AddDays(-20)));
        Assert.That(await LiveLinkedRegistrationIdsAsync(oldId), Is.EqualTo(new[] { old1.Id, old2.Id }));
    }
}
