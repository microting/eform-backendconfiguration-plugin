using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>The registrations tab (roadmap R1): one property's registrations, newest first, paged, manager only.</summary>
[TestFixture]
public class TailBiteRegistrationListTests : TailBiteTestBase
{
    private const int ManagerSite = 7;
    private const int WorkerSite = 8;

    private TailBiteWebQueryService Sut()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetDisplayNameAsync(Arg.Any<int>()).Returns(call => call.Arg<int>() switch
        {
            ManagerSite => "Mette Holm",
            WorkerSite => "Jonas Skov",
            _ => ""
        });
        var access = NewAccess();
        var propertyLock = new TailBitePropertyLock(Db);
        return new(Db, access, resolver, Clock, new TailBiteOutbreakService(Db, propertyLock, access, Clock, CoreHelper(),
                new TailBiteSnapshotLoader(Db), new TailBiteDecisionWriter(Db)),
            new TailBitePhotoQuery(Db), new TailBiteSetupService(Db, propertyLock, access, new TailBiteSnapshotLoader(Db), Clock));
    }

    private Task<RegistrationList> List(RegistrationListQuery? query = null)
        => Sut().RegistrationsAsync(ManagerSite, PropertyId, query ?? new RegistrationListQuery());

    private async Task ManagerOnTreeAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private static IEnumerable<int> Ids(RegistrationList list) => list.Items.Select(i => i.RegistrationId);

    [Test]
    public async Task Pages_NewestFirst_TiesByIdDescending_TotalCountsEveryMatch()
    {
        await ManagerOnTreeAsync();
        var regs = new List<TailBiteRegistration>();
        foreach (var hours in new[] { 5, 4, 3, 3, 1 })
            regs.Add((await SeedRegistrationAsync(Now.AddHours(-hours), false, (Pen309Id, 1, 0))).Reg);
        // Newest first: 1h, then the two at 3h (higher id first), then 4h, 5h.
        var order = new[] { regs[4].Id, regs[3].Id, regs[2].Id, regs[1].Id, regs[0].Id };

        var first = await List(new RegistrationListQuery(Page: 1, PageSize: 2));
        var second = await List(new RegistrationListQuery(Page: 2, PageSize: 2));
        var third = await List(new RegistrationListQuery(Page: 3, PageSize: 2));

        Assert.That(first.Total, Is.EqualTo(5));
        Assert.That(second.Total, Is.EqualTo(5));
        Assert.That(Ids(first), Is.EqualTo(order.Take(2)));
        Assert.That(Ids(second), Is.EqualTo(order.Skip(2).Take(2)));
        Assert.That(Ids(third), Is.EqualTo(order.Skip(4)));
    }

    [Test]
    public async Task PageSize_IsCappedAt200()
    {
        await ManagerOnTreeAsync();
        // 201 registrations: one more than a page may hold.
        for (var i = 0; i < 201; i++)
        {
            var at = Now.AddMinutes(-i - 1);
            var reg = new TailBiteRegistration
            {
                PropertyId = PropertyId, SiteId = ManagerSite, ClientUuid = Guid.NewGuid(),
                RegisteredAt = at, ReceivedAt = at, EffectiveAt = at,
                // Added in bulk, so without PnBase.Create: the live state is set by hand.
                WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created, Version = 1,
                CreatedAt = Now, UpdatedAt = Now
            };
            Db.TailBiteRegistrations.Add(reg);
        }
        await Db.SaveChangesAsync();

        var list = await List(new RegistrationListQuery(PageSize: 1000));

        Assert.That(list.Total, Is.EqualTo(201));
        Assert.That(list.Items, Has.Count.EqualTo(200));
    }

    [Test]
    public async Task LocationFilter_TakesTheWholeSubtree()
    {
        await ManagerOnTreeAsync();
        var (pen309, _) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 1, 0));
        var (pen310, _) = await SeedRegistrationAsync(Now.AddHours(-2), false, (Pen310Id, 1, 0));
        var (section, _) = await SeedRegistrationAsync(Now.AddHours(-3), false, (SectionId, 1, 0));
        var (pen501, _) = await SeedRegistrationAsync(Now.AddHours(-4), false, (Pen501Id, 1, 0));
        // One registration covering a pen in each barn: found from either barn, with both pens.
        var (both, _) = await SeedRegistrationAsync(Now.AddHours(-5), false, (Pen309Id, 1, 0), (Pen501Id, 0, 2));

        var stableA = await List(new RegistrationListQuery(LocationId: StableAId));
        var stableB = await List(new RegistrationListQuery(LocationId: StableBId));
        var onePen = await List(new RegistrationListQuery(LocationId: Pen309Id));
        var root = await List(new RegistrationListQuery(LocationId: RootId));

        Assert.That(Ids(stableA), Is.EqualTo(new[] { pen309.Id, pen310.Id, section.Id, both.Id }));
        Assert.That(stableA.Total, Is.EqualTo(4));
        Assert.That(Ids(stableB), Is.EqualTo(new[] { pen501.Id, both.Id }));
        Assert.That(Ids(onePen), Is.EqualTo(new[] { pen309.Id, both.Id }));
        Assert.That(root.Total, Is.EqualTo(5));
        Assert.That(stableB.Items.Last().Pens, Is.EqualTo(new[]
        {
            new RegistrationListPen(Pen309Id, 1, 0), new RegistrationListPen(Pen501Id, 0, 2),
        }));
    }

    [Test]
    public async Task LocationFilter_ALocationOfAnotherProperty_IsRefused()
    {
        await ManagerOnTreeAsync();
        var other = new Property { Name = "Eksempelgården I/S" };
        await other.Create(Db);
        var foreign = new TailBiteLocation { PropertyId = other.Id, Name = "Stald X", QrCode = TailBiteDefaults.NewQrCode() };
        await foreign.Create(Db);

        await AssertRefusedAlike(
            () => List(new RegistrationListQuery(LocationId: int.MaxValue)),
            () => List(new RegistrationListQuery(LocationId: foreign.Id)));
    }

    [Test]
    public async Task Cancelled_HiddenByDefault_ShownWithIncludeCancelled()
    {
        await ManagerOnTreeAsync();
        var (live, _) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 1, 0));
        var (cancelled, _) = await SeedRegistrationAsync(Now.AddHours(-2), true, (Pen310Id, 2, 0));

        var plain = await List();
        var all = await List(new RegistrationListQuery(IncludeCancelled: true));

        Assert.That(Ids(plain), Is.EqualTo(new[] { live.Id }));
        Assert.That(plain.Total, Is.EqualTo(1));
        Assert.That(Ids(all), Is.EqualTo(new[] { live.Id, cancelled.Id }));
        Assert.That(all.Total, Is.EqualTo(2));
        var shown = all.Items[1];
        Assert.That(shown.Cancelled, Is.True);
        Assert.That(shown.CancelReason, Is.EqualTo("Registreret på forkert sti"));
        Assert.That(all.Items[0].Cancelled, Is.False);
    }

    // Owner decision D4: imported old registrations are never counted, but this list shows them, marked.
    [Test]
    public async Task Imported_IsListedAndFlagged_WithItsOriginalText()
    {
        await ManagerOnTreeAsync();
        var (fresh, _) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 1, 0));
        var (imported, importedRows) = await SeedRegistrationAsync(Now.AddHours(-2), false, (Pen310Id, 0, 0));
        var row = await Db.TailBiteRegistrationLocations.SingleAsync(r => r.Id == importedRows[0]);
        row.CountUnknown = true;
        row.LegacySeverity = TailBiteSeverity.Severe;
        await row.Update(Db);
        var reg = await Db.TailBiteRegistrations.SingleAsync(r => r.Id == imported.Id);
        reg.LegacyCaseId = 4711;
        reg.LegacyRawText = "Halebid sti 310, 3 grise";
        await reg.Update(Db);

        var list = await List();

        Assert.That(Ids(list), Is.EqualTo(new[] { fresh.Id, imported.Id }));
        Assert.That(list.Items[0].Imported, Is.False);
        Assert.That(list.Items[0].LegacyRawText, Is.Null);
        Assert.That(list.Items[1].Imported, Is.True);
        Assert.That(list.Items[1].LegacyRawText, Is.EqualTo("Halebid sti 310, 3 grise"));
        Assert.That(list.Items[1].Pens.Select(p => p.LocationId), Is.EqualTo(new[] { Pen310Id }));
    }

    [Test]
    public async Task Removed_RegistrationIsNeverListed_AndARemovedRowIsNotAPen()
    {
        await ManagerOnTreeAsync();
        var (kept, keptRows) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 1, 0), (Pen310Id, 2, 0));
        var (removed, _) = await SeedRegistrationAsync(Now.AddHours(-2), false, (Pen309Id, 3, 0));
        var (removedCancelled, _) = await SeedRegistrationAsync(Now.AddHours(-3), true, (Pen309Id, 4, 0));
        await removed.Delete(Db);
        await removedCancelled.Delete(Db);
        var gone = await Db.TailBiteRegistrationLocations.SingleAsync(r => r.Id == keptRows[1]);
        await gone.Delete(Db);

        var all = await List(new RegistrationListQuery(IncludeCancelled: true));
        // A registration whose only row in the filter is removed is not found through that location.
        var byPen310 = await List(new RegistrationListQuery(LocationId: Pen310Id, IncludeCancelled: true));

        Assert.That(Ids(all), Is.EqualTo(new[] { kept.Id }));
        Assert.That(all.Total, Is.EqualTo(1));
        Assert.That(all.Items[0].Pens, Is.EqualTo(new[] { new RegistrationListPen(Pen309Id, 1, 0) }));
        Assert.That(byPen310.Total, Is.EqualTo(0));
    }

    // The clock is 2026-10-01 07:00Z, summer time: Copenhagen day 2026-09-30 is [09-29 22:00Z, 09-30 22:00Z).
    [Test]
    public async Task Period_IsCopenhagenCalendarDays_BothEndsIncluded()
    {
        await ManagerOnTreeAsync();
        var (dayBefore, _) = await SeedRegistrationAsync(new DateTime(2026, 9, 29, 21, 59, 59, DateTimeKind.Utc), false, (Pen309Id, 1, 0));
        var (firstMoment, _) = await SeedRegistrationAsync(new DateTime(2026, 9, 29, 22, 0, 0, DateTimeKind.Utc), false, (Pen309Id, 1, 0));
        var (lastMoment, _) = await SeedRegistrationAsync(new DateTime(2026, 9, 30, 21, 59, 59, DateTimeKind.Utc), false, (Pen309Id, 1, 0));
        var (dayAfter, _) = await SeedRegistrationAsync(new DateTime(2026, 9, 30, 22, 0, 0, DateTimeKind.Utc), false, (Pen309Id, 1, 0));

        var day = new DateTime(2026, 9, 30);
        var list = await List(new RegistrationListQuery(From: day, To: day));

        Assert.That(Ids(list), Is.EqualTo(new[] { lastMoment.Id, firstMoment.Id }));
        Assert.That(Ids(list), Does.Not.Contain(dayBefore.Id).And.Not.Contain(dayAfter.Id));
        Assert.That(list.Items[0].EffectiveAt.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    // No period: the last 30 Copenhagen days up to and including today (2026-09-02 .. 2026-10-01).
    [Test]
    public async Task Period_DefaultsToTheLast30Days()
    {
        await ManagerOnTreeAsync();
        var (inside, _) = await SeedRegistrationAsync(new DateTime(2026, 9, 1, 22, 0, 0, DateTimeKind.Utc), false, (Pen309Id, 1, 0));
        await SeedRegistrationAsync(new DateTime(2026, 9, 1, 21, 59, 59, DateTimeKind.Utc), false, (Pen309Id, 1, 0));
        var (today, _) = await SeedRegistrationAsync(Now.AddMinutes(-5), false, (Pen309Id, 1, 0));

        var list = await List();

        Assert.That(Ids(list), Is.EqualTo(new[] { today.Id, inside.Id }));
    }

    [Test]
    public async Task Period_FromAfterTo_IsAValidationError()
    {
        await ManagerOnTreeAsync();
        await Assert.ThrowsAsync<TailBiteValidationException>(() =>
            List(new RegistrationListQuery(From: new DateTime(2026, 9, 30), To: new DateTime(2026, 9, 29))));
    }

    [Test]
    public async Task Rows_CarryNamesActionsPhotosCommentAndOutbreaks_AndSiteFilterNarrows()
    {
        await ManagerOnTreeAsync();
        var (mine, mineRows) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 2, 1), (Pen310Id, 1, 0));
        var (theirs, _) = await SeedRegistrationAsync(Now.AddHours(-2), false, (Pen501Id, 1, 0));
        var theirsEntity = await Db.TailBiteRegistrations.SingleAsync(r => r.Id == theirs.Id);
        theirsEntity.SiteId = WorkerSite;
        await theirsEntity.Update(Db);
        var mineEntity = await Db.TailBiteRegistrations.SingleAsync(r => r.Id == mine.Id);
        mineEntity.Comment = "Uro i stien";
        await mineEntity.Update(Db);
        var gone = new TailBiteActionType { PropertyId = PropertyId, Code = "GONE", Name = "Kæder" };
        await gone.Create(Db);
        await new TailBiteRegistrationAction { RegistrationId = mine.Id, ActionTypeId = gone.Id }.Create(Db);
        await gone.Delete(Db);
        var photo = new TailBiteRegistrationPhoto
        {
            PhotoUuid = Guid.NewGuid(), PropertyId = PropertyId, UploadedBySiteId = ManagerSite,
            RegistrationClientUuid = mine.ClientUuid, SdkUploadedDataId = 91
        };
        await photo.Create(Db);
        var outbreak = new TailBiteOutbreak
        {
            PropertyId = PropertyId, LocationId = StableAId, RuleId = RuleId, RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = mine.Id
        };
        await outbreak.Create(Db);
        await new TailBiteOutbreakLink { OutbreakId = outbreak.Id, RegistrationLocationId = mineRows[0] }.Create(Db);
        await new TailBiteOutbreakLink { OutbreakId = outbreak.Id, RegistrationLocationId = mineRows[1] }.Create(Db);
        // On another location: only one open outbreak per location is allowed (IX_TailBiteOutbreaks_OpenKey).
        var removedOutbreak = new TailBiteOutbreak
        {
            PropertyId = PropertyId, LocationId = SectionId, RuleId = RuleId, RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = mine.Id
        };
        await removedOutbreak.Create(Db);
        await new TailBiteOutbreakLink { OutbreakId = removedOutbreak.Id, RegistrationLocationId = mineRows[0] }.Create(Db);
        await removedOutbreak.Delete(Db);

        var list = await List();
        var bySite = await List(new RegistrationListQuery(SiteId: WorkerSite));

        var item = list.Items[0];
        Assert.That(item.RegistrationId, Is.EqualTo(mine.Id));
        Assert.That(item.SiteName, Is.EqualTo("Mette Holm"));
        Assert.That(item.Comment, Is.EqualTo("Uro i stien"));
        Assert.That(item.ActionTypeIds, Is.EqualTo(new[] { gone.Id }));
        Assert.That(item.PhotoCount, Is.EqualTo(1));
        Assert.That(item.OutbreakIds, Is.EqualTo(new[] { outbreak.Id }));
        Assert.That(list.Items[1].SiteName, Is.EqualTo("Jonas Skov"));
        Assert.That(list.Items[1].OutbreakIds, Is.Empty);
        Assert.That(list.ActionTypes, Is.EqualTo(new[] { new ActionTypeName(gone.Id, "Kæder") }));
        Assert.That(list.Photos.Select(p => (p.PhotoUuid, p.RegistrationId)), Is.EqualTo(new[] { (photo.PhotoUuid, mine.Id) }));
        Assert.That(Ids(bySite), Is.EqualTo(new[] { theirs.Id }));
    }

    [Test]
    public async Task NeedsAnEnabledManager_MissingForeignAndDisabledPropertiesRefusedAlike()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(WorkerSite);
        await AssertRefused(() => Sut().RegistrationsAsync(WorkerSite, PropertyId, new RegistrationListQuery()));
        await AssertRefused(() => Sut().RegistrationsAsync(ManagerSite, PropertyId, new RegistrationListQuery()));
        await AssertRefused(() => Sut().RegistrationsAsync(ManagerSite, int.MaxValue, new RegistrationListQuery()));

        await SeedWorkerAsync(ManagerSite, manager: true);
        var tailBite = await Db.TailBiteProperties.SingleAsync(t => t.PropertyId == PropertyId);
        tailBite.Enabled = false;
        await tailBite.Update(Db);
        await AssertRefused(() => Sut().RegistrationsAsync(ManagerSite, PropertyId, new RegistrationListQuery()));
    }
}
