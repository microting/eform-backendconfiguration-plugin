using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.NotificationLog;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>
/// Halebid on the property's shared areas (part 6): the root is the property's PropertyRoot area, a top-level Halebid
/// area is stored without a parent and read under the root, and every area carries a TailBite row. Behaviour is
/// today's; only where the places live changed.
/// </summary>
[TestFixture]
public class TailBiteSharedAreasTests : TailBiteTestBase
{
    private const int ManagerSite = 7;
    private const string Removed = Constants.WorkflowStates.Removed;

    private TailBiteSetupService Sut() => new(Db, new TailBitePropertyLock(Db), NewAccess(), new TailBiteSnapshotLoader(Db), Clock);

    private async Task SeedManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    private Task<PropertyLocation> StoredAsync(int id) => Db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == id);

    private Task<List<PropertyLocationModule>> RowsAsync(int id)
        => Db.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == id).ToListAsync();

    private async Task<int> ComplianceAreaAsync(int? parentId, string name, PropertyLocationKind kind = PropertyLocationKind.Room)
    {
        var area = new PropertyLocation { PropertyId = PropertyId, ParentId = parentId, Kind = kind, Name = name };
        await area.Create(Db);
        await new PropertyLocationModule { PropertyLocationId = area.Id, Module = LocationModule.Compliance }.Create(Db);
        return area.Id;
    }

    private async Task<TailBiteOutbreak> OutbreakAsync(int locationId, DateTime openedAt, DateTime? closedAt = null)
    {
        var o = new TailBiteOutbreak
        {
            PropertyId = PropertyId, PropertyLocationId = locationId, RuleId = RuleId, RuleVersion = 1, OpenedAt = openedAt,
            OpenedByRegistrationId = 1, ClosedAt = closedAt, ClosedBySiteId = closedAt is null ? null : 9
        };
        await o.Create(Db);
        return o;
    }

    // ---------- enable ----------

    [Test]
    public async Task Enable_CreatesPropertyRootWithOnlyTailBiteRow_AndDefaultRuleOnIt()
    {
        await Sut().EnableAsync(0, PropertyId);

        var root = await Db.PropertyLocations.AsNoTracking().SingleAsync(x => x.PropertyId == PropertyId);
        Assert.That((root.Kind, root.ParentId, root.Name), Is.EqualTo((PropertyLocationKind.PropertyRoot, (int?)null, "Ejendom Test")));
        Assert.That(root.QrCode, Is.Not.Empty);
        Assert.That((await RowsAsync(root.Id)).Select(x => (x.Module, x.WorkflowState)),
            Is.EqualTo(new[] { (LocationModule.TailBite, Constants.WorkflowStates.Created) }));
        Assert.That((await Db.TailBiteRules.SingleAsync()).PropertyLocationId, Is.EqualTo(root.Id));
        Assert.That((await TailBiteAreas.RootAsync(Db, PropertyId))!.Id, Is.EqualTo(root.Id));
    }

    [Test]
    public async Task Enable_Twice_OneRoot()
    {
        await Sut().EnableAsync(0, PropertyId);
        Db.ChangeTracker.Clear();
        await Sut().EnableAsync(0, PropertyId);

        Assert.That(await Db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.Kind == PropertyLocationKind.PropertyRoot),
            Is.EqualTo(1));
        Assert.That(await Db.TailBiteRules.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Enable_OffOn_SameRoot()
    {
        var sut = Sut();
        await sut.EnableAsync(0, PropertyId);
        var root = (await TailBiteAreas.RootAsync(Db, PropertyId))!.Id;
        await sut.DisableAsync(PropertyId);
        await sut.EnableAsync(0, PropertyId);

        Assert.That((await TailBiteAreas.RootAsync(Db, PropertyId))!.Id, Is.EqualTo(root));
        Assert.That(await Db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId), Is.EqualTo(1));
        Assert.That((await Db.TailBiteRules.SingleAsync()).PropertyLocationId, Is.EqualTo(root));
        Assert.That((await Db.TailBiteProperties.SingleAsync()).Enabled, Is.True);
    }

    [Test]
    public async Task Enable_RootWithRemovedTailBiteRow_RevivesTheRow()
    {
        var sut = Sut();
        await sut.EnableAsync(0, PropertyId);
        var root = (await TailBiteAreas.RootAsync(Db, PropertyId))!.Id;
        var row = await Db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == root);
        await row.Delete(Db);
        Db.ChangeTracker.Clear();
        Assert.That((await TailBiteAreas.Query(Db).SingleAsync(x => x.Id == root)).WorkflowState, Is.EqualTo(Removed));

        await sut.EnableAsync(0, PropertyId);

        var rows = await RowsAsync(root);
        Assert.That(rows.Select(x => (x.Id, x.WorkflowState)), Is.EqualTo(new[] { (row.Id, Constants.WorkflowStates.Created) }));
        Assert.That((await TailBiteAreas.Query(Db).SingleAsync(x => x.Id == root)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That(await Db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId), Is.EqualTo(1));
    }

    // ---------- tree and writes ----------

    [Test]
    public async Task Rename_Root_ToAStablesName_Succeeds()
    {
        await SeedManagerAsync();
        await Sut().RenameLocationAsync(ManagerSite, RootId, "Stald A");

        Assert.That((await StoredAsync(RootId)).Name, Is.EqualTo("Stald A"));
        Assert.That((await StoredAsync(StableAId)).Name, Is.EqualTo("Stald A"));
    }

    [Test]
    public async Task Rename_Root_ToACompliancePlacesName_Succeeds()
    {
        await SeedManagerAsync();
        await ComplianceAreaAsync(null, "Gylletank", PropertyLocationKind.Outdoor);

        await Sut().RenameLocationAsync(ManagerSite, RootId, "gylletank");

        Assert.That((await StoredAsync(RootId)).Name, Is.EqualTo("gylletank"));
    }

    [Test]
    public async Task Tree_RootThenTopLevelAreasUnderIt_ComplianceOnlyAreasAbsent()
    {
        await SeedManagerAsync();
        var outdoor = await ComplianceAreaAsync(null, "Gylletank", PropertyLocationKind.Outdoor);
        await ComplianceAreaAsync(StableAId, "Foderrum");

        var tree = await Sut().GetTreeAsync(ManagerSite, PropertyId);

        var byId = tree.Locations.ToDictionary(x => x.Id);
        Assert.That(byId.Keys, Is.EquivalentTo(new[] { RootId, StableAId, SectionId, Pen309Id, Pen310Id, StableBId, Pen501Id }));
        Assert.That(byId[RootId].ParentId, Is.Null);
        Assert.That((byId[StableAId].ParentId, byId[StableAId].Depth), Is.EqualTo(((int?)RootId, 1)));
        Assert.That((byId[StableBId].ParentId, byId[Pen501Id].ParentId), Is.EqualTo(((int?)RootId, (int?)StableBId)));
        Assert.That(byId[Pen309Id].Depth, Is.EqualTo(3));
        Assert.That(byId.ContainsKey(outdoor), Is.False);
        Assert.That((await StoredAsync(StableAId)).ParentId, Is.Null, "stored without a parent");
    }

    [Test]
    public async Task Create_UnderRoot_StoresNullParent_KindStable()
    {
        await SeedManagerAsync();
        var id = await Sut().CreateLocationAsync(ManagerSite, RootId, "Stald C");

        var stored = await StoredAsync(id);
        Assert.That((stored.ParentId, stored.Kind, stored.PropertyId), Is.EqualTo(((int?)null, PropertyLocationKind.Stable, PropertyId)));
        Assert.That(stored.QrCode, Is.Not.Empty);
        Assert.That((await RowsAsync(id)).Select(x => x.Module), Is.EqualTo(new[] { LocationModule.TailBite }));
        Assert.That((await TailBiteAreas.Query(Db).SingleAsync(x => x.Id == id)).ParentId, Is.EqualTo(RootId));
        // The name is taken among the stored siblings, case and spaces aside, with today's refusal.
        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().CreateLocationAsync(ManagerSite, RootId, " stald c"));
        Assert.That(e!.Message, Is.EqualTo("Already exists here: Stald C."));
    }

    [Test]
    public async Task Create_Deeper_KindRoom()
    {
        await SeedManagerAsync();
        var id = await Sut().CreateLocationAsync(ManagerSite, SectionId, "Sti 311");

        var stored = await StoredAsync(id);
        Assert.That((stored.ParentId, stored.Kind), Is.EqualTo(((int?)SectionId, PropertyLocationKind.Room)));
        Assert.That((await RowsAsync(id)).Select(x => x.Module), Is.EqualTo(new[] { LocationModule.TailBite }));
    }

    [Test]
    public async Task PenRange_EveryPenHasQrAndTailBiteRow()
    {
        await SeedManagerAsync();
        var ids = await Sut().CreatePenRangeAsync(ManagerSite, StableBId, "Sti", 502, 504);

        var pens = await Db.PropertyLocations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync();
        Assert.That(pens.Select(x => x.Name), Is.EquivalentTo(new[] { "Sti 502", "Sti 503", "Sti 504" }));
        Assert.That(pens.All(x => x.ParentId == StableBId && x.Kind == PropertyLocationKind.Room), Is.True);
        Assert.That(pens.Select(x => x.QrCode).Distinct().Count(), Is.EqualTo(3));
        Assert.That(pens.All(x => !string.IsNullOrEmpty(x.QrCode)), Is.True);
        Assert.That(await Db.PropertyLocationModules.CountAsync(x => ids.Contains(x.PropertyLocationId) && x.Module == LocationModule.TailBite),
            Is.EqualTo(3));
    }

    [Test]
    public async Task Move_ToRoot_StoresNullParent()
    {
        await SeedManagerAsync();
        await Sut().MoveLocationAsync(ManagerSite, SectionId, RootId);

        Assert.That((await StoredAsync(SectionId)).ParentId, Is.Null);
        Assert.That((await TailBiteAreas.Query(Db).SingleAsync(x => x.Id == SectionId)).ParentId, Is.EqualTo(RootId));
        await Sut().MoveLocationAsync(ManagerSite, SectionId, StableBId);
        Assert.That((await StoredAsync(SectionId)).ParentId, Is.EqualTo(StableBId));
        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().MoveLocationAsync(ManagerSite, RootId, StableAId));
        Assert.That(e!.Message, Is.EqualTo("The property's top location cannot be moved."));
    }

    [Test]
    public async Task Delete_HalebidOnlyArea_AsToday_ComplianceAreaInSubtreeStays()
    {
        await SeedManagerAsync();
        var foderrum = await ComplianceAreaAsync(SectionId, "Foderrum");
        var rule = new TailBiteRule { PropertyLocationId = SectionId, MinBittenPigs = 3, WindowDays = 7, CountDepth = 2 };
        await rule.Create(Db);
        Db.ChangeTracker.Clear();

        await Sut().DeleteLocationAsync(ManagerSite, StableAId);
        Db.ChangeTracker.Clear();

        var areas = await TailBiteAreas.Query(Db).Where(x => x.PropertyId == PropertyId).ToDictionaryAsync(x => x.Id);
        foreach (var id in new[] { StableAId, SectionId, Pen309Id, Pen310Id })
            Assert.That(areas[id].WorkflowState, Is.EqualTo(Removed), $"area {id} is gone from Halebid");
        Assert.That((await Db.TailBiteRules.SingleAsync(x => x.Id == rule.Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await Db.TailBiteRules.SingleAsync(x => x.Id == RuleId)).WorkflowState, Is.Not.EqualTo(Removed));
        // Compliance's room stays, and so do the areas above it; the pens beside it go.
        Assert.That((await StoredAsync(foderrum)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await StoredAsync(SectionId)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await StoredAsync(StableAId)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await StoredAsync(Pen309Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await RowsAsync(foderrum)).Single().WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await RowsAsync(SectionId)).Single().WorkflowState, Is.EqualTo(Removed));
        // The root is refused as today.
        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().DeleteLocationAsync(ManagerSite, RootId));
        Assert.That(e!.Message, Is.EqualTo("The property's top location cannot be deleted."));
    }

    // ---------- the projection ----------

    [Test]
    public async Task Snapshot_AreaUnderNonHalebidParent_HangsUnderRoot()
    {
        await SeedManagerAsync();
        // A Halebid pen stored under a Compliance-only room, and one under a Halebid section whose TailBite row is removed.
        var room = await ComplianceAreaAsync(StableBId, "Foderrum");
        var underRoom = (await AddTailBiteAreaAsync(Db, PropertyId, room, "Sti 600")).Id;
        var section = (await AddTailBiteAreaAsync(Db, PropertyId, StableBId, "Sektion 7")).Id;
        var underSection = (await AddTailBiteAreaAsync(Db, PropertyId, section, "Sti 700")).Id;
        await (await Db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == section)).Delete(Db);
        await new TailBiteRule { PropertyLocationId = underRoom, MinBittenPigs = 1, WindowDays = 7, CountDepth = 1 }.Create(Db);
        await SeedRegistrationAsync(Clock.GetUtcNow().UtcDateTime.AddHours(-1), false, (underRoom, 2, 0), (underSection, 1, 0));
        Db.ChangeTracker.Clear();

        var snap = await new TailBiteSnapshotLoader(Db).LoadAsync(PropertyId, Clock.GetUtcNow().UtcDateTime.AddDays(-7),
            Clock.GetUtcNow().UtcDateTime);

        Assert.That(snap.Locations.ContainsKey(room), Is.False);
        Assert.That(snap.Locations[underRoom].ParentId, Is.EqualTo(RootId));
        Assert.That(snap.Locations[underSection].ParentId, Is.EqualTo(RootId));
        Assert.That(OutbreakEvaluator.Depth(snap, underRoom), Is.EqualTo(1));
        // Evaluating rows on them does not throw (no KeyNotFoundException on a missing parent).
        Assert.DoesNotThrow(() => OutbreakEvaluator.Evaluate(snap, Clock.GetUtcNow().UtcDateTime, snap.Rows.Select(r => r.RowId).ToList()));
        var tree = await Sut().GetTreeAsync(ManagerSite, PropertyId);
        Assert.That(tree.Locations.Single(x => x.Id == section).Removed, Is.True);
    }

    [Test]
    public async Task Snapshot_RemovedPenUnderRemovedSection_KeepsItsPath()
    {
        await SeedManagerAsync();
        var outbreak = await OutbreakAsync(Pen309Id, Clock.GetUtcNow().UtcDateTime.AddDays(-20), Clock.GetUtcNow().UtcDateTime.AddDays(-10));
        await Sut().DeleteLocationAsync(ManagerSite, SectionId);
        Db.ChangeTracker.Clear();

        var snap = await new TailBiteSnapshotLoader(Db).LoadTreeAsync(PropertyId);
        Assert.That(snap.Locations[Pen309Id].ParentId, Is.EqualTo(SectionId));
        Assert.That(snap.Locations[SectionId].ParentId, Is.EqualTo(StableAId));
        var areas = await TailBiteAreas.Query(Db).Where(x => x.PropertyId == PropertyId)
            .ToDictionaryAsync(x => x.Id, x => (x.ParentId, x.Name));
        Assert.That(TailBiteComplianceReportService.LocationPath(areas, outbreak.PropertyLocationId),
            Is.EqualTo("Stald A › Sektion 4 › Sti 309"));
    }

    [Test]
    public async Task PropertyOfLocation_And_OfRule_ReadPropertyLocations()
    {
        await SeedManagerAsync();
        var sut = Sut();
        // Through the location: a rename finds the property of a shared area; through the rule: an update finds it.
        await sut.RenameLocationAsync(ManagerSite, Pen309Id, "Sti 309A");
        Assert.That((await StoredAsync(Pen309Id)).Name, Is.EqualTo("Sti 309A"));
        await sut.UpdateRuleAsync(ManagerSite, RuleId, new RuleInput(RootId, 6, 1, 7, 1));
        Assert.That((await Db.TailBiteRules.AsNoTracking().SingleAsync(x => x.Id == RuleId)).MinBittenPigs, Is.EqualTo(6));

        // A Compliance-only area is not Halebid's: refused like a foreign id.
        var room = await ComplianceAreaAsync(StableAId, "Foderrum");
        await AssertRefused(() => sut.RenameLocationAsync(ManagerSite, room, "Nyt navn"));
    }

    [Test]
    public async Task ComplianceTree_IgnoresRootAndHalebidAreas()
    {
        await SeedManagerAsync();
        var room = await ComplianceAreaAsync(StableAId, "Foderrum");
        var outdoor = await ComplianceAreaAsync(null, "Gylletank", PropertyLocationKind.Outdoor);
        Db.ChangeTracker.Clear();

        var tree = await new ComplianceLocationService(Db).GetTreeAsync(PropertyId, CancellationToken.None);

        Assert.That(tree.Success, Is.True, tree.Message);
        Assert.That(tree.Model.Select(x => x.Id), Is.EquivalentTo(new[] { room, outdoor }),
            "Halebid's root and areas are absent; a place under a Halebid area is shown at the top");
        Assert.That(tree.Model.SelectMany(x => x.Children), Is.Empty);
    }

    [Test]
    public async Task Readers_NotificationOverviewAndComplianceReport_PathsWithoutRoot()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(42, manager: true);
        var openedAt = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
        var outbreak = await OutbreakAsync(Pen309Id, openedAt);

        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(42);
        resolver.GetDisplayNameAsync(Arg.Any<int>()).Returns("");
        var counter = Substitute.For<ITailBiteWorkerEmailCounter>();
        counter.CountWorkersWithCallerEmailAsync().Returns(1);
        var report = await new TailBiteComplianceReportService(Db, new TailBiteAccess(Db, resolver, counter), new TailBitePhotoQuery(Db), resolver)
            .BuildAsync(new ComplianceReportRequestModel
            {
                PropertyId = PropertyId, DateFrom = new DateTime(2026, 11, 1), DateTo = new DateTime(2026, 11, 30)
            });
        Assert.That(report!.Outbreaks.Single().LocationPath, Is.EqualTo("Stald A › Sektion 4 › Sti 309"));

        // The notification overview's outbreak subject (Index needs a whole log to reach it).
        var overview = new NotificationLogService(Db, Substitute.For<IEFormCoreService>(),
            Substitute.For<IBackendConfigurationLocalizationService>(), Clock, TestContextLogger<NotificationLogService>.Instance);
        var subjects = await overview.OutbreakSubjectsAsync([outbreak.Id], CancellationToken.None);
        Assert.That(subjects[outbreak.Id].LocationPath, Is.EqualTo("Stald A › Sektion 4 › Sti 309"));
    }
}
