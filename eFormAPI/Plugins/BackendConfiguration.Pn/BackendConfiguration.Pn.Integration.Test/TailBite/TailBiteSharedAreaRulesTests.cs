using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>
/// Halebid's rules for shared areas (part 6, spec §2): a create links a same-named area Halebid does not use yet, a
/// rename or move of an area another module also uses is refused, and a delete only unticks such an area.
/// </summary>
[TestFixture]
public class TailBiteSharedAreaRulesTests : TailBiteTestBase
{
    private const int ManagerSite = 7;
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string InUse = "This area is still in use in Halebid: a rule, an open outbreak, a pig count or a registration. "
                                 + "It can only be removed from Halebid when nothing points at it.";

    private TailBiteSetupService Sut() => new(Db, new TailBitePropertyLock(Db), NewAccess(), new TailBiteSnapshotLoader(Db), Clock);

    private async Task SeedManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    private Task<PropertyLocation> StoredAsync(int id) => Db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == id);

    private Task<List<PropertyLocationModule>> RowsAsync(int id)
        => Db.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == id).OrderBy(x => x.Module).ToListAsync();

    private async Task<string?> TailBiteRowStateAsync(int id)
        => (await RowsAsync(id)).Single(x => x.Module == LocationModule.TailBite).WorkflowState;

    /// <summary>An area only <paramref name="module"/> uses (Compliance by default), without a QR code unless given one.</summary>
    private async Task<int> OtherModuleAreaAsync(int? parentId, string name, PropertyLocationKind kind = PropertyLocationKind.Room,
        string? qrCode = null, LocationModule module = LocationModule.Compliance)
    {
        var area = new PropertyLocation { PropertyId = PropertyId, ParentId = parentId, Kind = kind, Name = name, QrCode = qrCode };
        await area.Create(Db);
        await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(Db);
        return area.Id;
    }

    /// <summary>Lets <paramref name="module"/> use a Halebid area too.</summary>
    private async Task ShareAsync(int areaId, LocationModule module = LocationModule.Compliance)
        => await new PropertyLocationModule { PropertyLocationId = areaId, Module = module }.Create(Db);

    // ---------- same name, same area ----------

    [TestCase("Stald 1")]
    [TestCase("stald 1 ")]
    [TestCase("STALD 1")]
    public async Task Create_SameName_Cases(string typed)
    {
        await SeedManagerAsync();
        var compliance = await OtherModuleAreaAsync(null, "Stald 1", PropertyLocationKind.Stable);
        Db.ChangeTracker.Clear();

        var id = await Sut().CreateLocationAsync(ManagerSite, RootId, typed);

        Assert.That(id, Is.EqualTo(compliance), "the same area, never a duplicate");
        var stored = await StoredAsync(id);
        Assert.That((stored.Name, stored.ParentId, stored.Kind), Is.EqualTo(("Stald 1", (int?)null, PropertyLocationKind.Stable)));
        Assert.That(stored.QrCode, Is.Not.Null.And.Not.Empty, "a linked area gets a QR code");
        Assert.That((await RowsAsync(id)).Select(x => (x.Module, x.WorkflowState)), Is.EqualTo(new[]
        {
            (LocationModule.Compliance, Constants.WorkflowStates.Created), (LocationModule.TailBite, Constants.WorkflowStates.Created)
        }));
        Assert.That(await Db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.Name.Trim() == "Stald 1"), Is.EqualTo(1));
        var node = (await Sut().GetTreeAsync(ManagerSite, PropertyId)).Locations.Single(x => x.Id == id);
        Assert.That((node.ParentId, node.Removed), Is.EqualTo(((int?)RootId, false)));
    }

    [Test]
    public async Task Create_SameNameHalebidAlreadyUses_TailBiteValidationException()
    {
        await SeedManagerAsync();
        await ShareAsync(StableBId);
        var before = await Db.PropertyLocationModules.CountAsync();

        var only = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().CreateLocationAsync(ManagerSite, RootId, " stald a"));
        Assert.That(only!.Message, Is.EqualTo("Already exists here: Stald A."));
        var shared = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().CreateLocationAsync(ManagerSite, RootId, "STALD B"));
        Assert.That(shared!.Message, Is.EqualTo("Already exists here: Stald B."));
        Assert.That(await Db.PropertyLocationModules.CountAsync(), Is.EqualTo(before));
        Assert.That(await Db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId), Is.EqualTo(7));
    }

    [Test]
    public async Task Create_SameNameAsDeletedHalebidArea_RevivesRow()
    {
        await SeedManagerAsync();
        var compliance = await OtherModuleAreaAsync(null, "Stald 1", PropertyLocationKind.Stable);
        var sut = Sut();
        Assert.That(await sut.CreateLocationAsync(ManagerSite, RootId, "Stald 1"), Is.EqualTo(compliance));
        var row = (await RowsAsync(compliance)).Single(x => x.Module == LocationModule.TailBite);
        await sut.DeleteLocationAsync(ManagerSite, compliance);
        Assert.That(await TailBiteRowStateAsync(compliance), Is.EqualTo(Removed));
        Assert.That((await StoredAsync(compliance)).WorkflowState, Is.Not.EqualTo(Removed), "Compliance still uses it");

        var again = await sut.CreateLocationAsync(ManagerSite, RootId, "stald 1");

        Assert.That(again, Is.EqualTo(compliance));
        var rows = (await RowsAsync(compliance)).Where(x => x.Module == LocationModule.TailBite).ToList();
        Assert.That(rows.Select(x => (x.Id, x.WorkflowState)), Is.EqualTo(new[] { (row.Id, Constants.WorkflowStates.Created) }),
            "the removed row is revived, never inserted again");
    }

    [Test]
    public async Task PenRange_MixOfLinkedAndNew_OneRowEach()
    {
        await SeedManagerAsync();
        var linked502 = await OtherModuleAreaAsync(StableBId, "Sti 502");
        var linked504 = await OtherModuleAreaAsync(StableBId, "sti 504");
        Db.ChangeTracker.Clear();

        var ids = await Sut().CreatePenRangeAsync(ManagerSite, StableBId, "Sti", 502, 504);

        Assert.That(ids.Count, Is.EqualTo(3));
        Assert.That((ids[0], ids[2]), Is.EqualTo((linked502, linked504)));
        Assert.That(ids[1], Is.Not.AnyOf(linked502, linked504));
        foreach (var id in ids)
            Assert.That((await RowsAsync(id)).Count(x => x.Module == LocationModule.TailBite && x.WorkflowState != Removed), Is.EqualTo(1));
        var pens = await Db.PropertyLocations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync();
        Assert.That(pens.All(x => !string.IsNullOrEmpty(x.QrCode)), Is.True);
        Assert.That(pens.Select(x => x.QrCode).Distinct().Count(), Is.EqualTo(3));
        Assert.That(await Db.PropertyLocations.CountAsync(x => x.ParentId == StableBId && x.WorkflowState != Removed), Is.EqualTo(4),
            "Sti 501 and the three pens");

        // A name Halebid already uses still refuses the whole range, as today.
        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().CreatePenRangeAsync(ManagerSite, StableBId, "Sti", 500, 501));
        Assert.That(e!.Message, Is.EqualTo("Already exists here: Sti 501."));
        Assert.That(await Db.PropertyLocations.AnyAsync(x => x.Name == "Sti 500"), Is.False);
    }

    [Test]
    public async Task Link_KeepsExistingQrCode()
    {
        await SeedManagerAsync();
        var compliance = await OtherModuleAreaAsync(SectionId, "Sti 311", qrCode: "qr-from-compliance");

        Assert.That(await Sut().CreateLocationAsync(ManagerSite, SectionId, "Sti 311"), Is.EqualTo(compliance));

        Assert.That((await StoredAsync(compliance)).QrCode, Is.EqualTo("qr-from-compliance"));
    }

    // ---------- rename and move ----------

    [Test]
    public async Task Rename_ToComplianceSiblingName_Refused()
    {
        await SeedManagerAsync();
        await OtherModuleAreaAsync(SectionId, "Foderrum");

        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().RenameLocationAsync(ManagerSite, Pen309Id, " FODERRUM"));

        Assert.That(e!.Message, Is.EqualTo("Already exists here: Foderrum."));
        Assert.That((await StoredAsync(Pen309Id)).Name, Is.EqualTo("Sti 309"));
    }

    [Test]
    public async Task Move_IntoParentWithComplianceSiblingOfSameName_Refused()
    {
        await SeedManagerAsync();
        await OtherModuleAreaAsync(StableBId, "STI 309");

        var e = await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().MoveLocationAsync(ManagerSite, Pen309Id, StableBId));

        Assert.That(e!.Message, Is.EqualTo("Already exists here: STI 309."));
        Assert.That((await StoredAsync(Pen309Id)).ParentId, Is.EqualTo(SectionId));
    }

    [Test]
    public async Task Rename_SharedArea_TailBiteSharedAreaException()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId, LocationModule.Chemicals);
        await ShareAsync(SectionId);

        var e = await Assert.ThrowsAsync<TailBiteSharedAreaException>(() => Sut().RenameLocationAsync(ManagerSite, SectionId, "Sektion 5"));

        Assert.That(e!.Message, Is.EqualTo("The area is also used in Compliance, Kemi. Rename or delete it under Compliance (ny) › Områder."));
        Assert.That(e.Modules, Is.EqualTo(new[] { LocationModule.Compliance, LocationModule.Chemicals }));
        Assert.That((await StoredAsync(SectionId)).Name, Is.EqualTo("Sektion 4"));
    }

    [Test]
    public async Task Move_SharedArea_TailBiteSharedAreaException()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId);

        var e = await Assert.ThrowsAsync<TailBiteSharedAreaException>(() => Sut().MoveLocationAsync(ManagerSite, SectionId, StableBId));

        Assert.That(e!.Message, Is.EqualTo("The area is also used in Compliance. Rename or delete it under Compliance (ny) › Områder."));
        Assert.That((await StoredAsync(SectionId)).ParentId, Is.EqualTo(StableAId));
    }

    [Test]
    public async Task Move_SharedAreaToItsOwnParent_StaysANoOp()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId);
        var before = await StoredAsync(SectionId);

        await Sut().MoveLocationAsync(ManagerSite, SectionId, StableAId);

        var after = await StoredAsync(SectionId);
        Assert.That((after.ParentId, after.SortOrder, after.Version), Is.EqualTo((before.ParentId, before.SortOrder, before.Version)));
    }

    [Test]
    public async Task Rename_AreaWhoseOtherModuleRowIsRemoved_AsToday()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId);
        await (await Db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == SectionId && x.Module == LocationModule.Compliance))
            .Delete(Db);

        await Sut().RenameLocationAsync(ManagerSite, SectionId, "Sektion 5");

        Assert.That((await StoredAsync(SectionId)).Name, Is.EqualTo("Sektion 5"));
    }

    // ---------- delete ----------

    [Test]
    public async Task Delete_SharedArea_Unticks_AreaAndComplianceRowStay()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId);
        // A Halebid-only pen below the shared section is Halebid's alone: its rule goes, as today.
        var penRule = new TailBiteRule { PropertyLocationId = Pen309Id, MinBittenPigs = 2, WindowDays = 7, CountDepth = 3 };
        await penRule.Create(Db);
        Db.ChangeTracker.Clear();

        await Sut().DeleteLocationAsync(ManagerSite, SectionId);
        Db.ChangeTracker.Clear();

        var section = await StoredAsync(SectionId);
        Assert.That((section.WorkflowState, section.Name, section.ParentId), Is.EqualTo((Constants.WorkflowStates.Created, "Sektion 4", (int?)StableAId)));
        var rows = await RowsAsync(SectionId);
        Assert.That(rows.Select(x => (x.Module, x.WorkflowState)), Is.EqualTo(new[]
        {
            (LocationModule.Compliance, Constants.WorkflowStates.Created), (LocationModule.TailBite, Removed)
        }));
        Assert.That((await StoredAsync(Pen309Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await StoredAsync(Pen310Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await Db.TailBiteRules.SingleAsync(x => x.Id == penRule.Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await StoredAsync(StableAId)).WorkflowState, Is.Not.EqualTo(Removed));
        var tree = await Sut().GetTreeAsync(ManagerSite, PropertyId);
        Assert.That(tree.Locations.Single(x => x.Id == SectionId).Removed, Is.True, "gone from Halebid");
        Assert.That(tree.Locations.Single(x => x.Id == StableAId).Removed, Is.False);
    }

    [TestCase("rule")]
    [TestCase("open outbreak")]
    [TestCase("occupancy")]
    [TestCase("registration")]
    public async Task Delete_SharedArea_Refused(string pointer)
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId);
        var now = Clock.GetUtcNow().UtcDateTime;
        switch (pointer)
        {
            case "rule":
                await new TailBiteRule { PropertyLocationId = SectionId, MinBittenPigs = 2, WindowDays = 7, CountDepth = 2 }.Create(Db);
                break;
            case "open outbreak":
                await new TailBiteOutbreak
                {
                    PropertyId = PropertyId, PropertyLocationId = SectionId, RuleId = RuleId, RuleVersion = 1, OpenedAt = now.AddDays(-1),
                    OpenedByRegistrationId = 1
                }.Create(Db);
                break;
            case "occupancy":
                await new TailBiteOccupancy
                {
                    PropertyLocationId = SectionId, PigCount = 300, Source = TailBiteOccupancySource.Manual, ValidFrom = now.Date
                }.Create(Db);
                break;
            case "registration":
                await SeedRegistrationAsync(now.AddHours(-2), false, (SectionId, 1, 0));
                break;
        }
        Db.ChangeTracker.Clear();

        var e = await Assert.ThrowsAsync<TailBiteConflictException>(() => Sut().DeleteLocationAsync(ManagerSite, SectionId));

        Assert.That(e!.Message, Is.EqualTo(InUse));
        Assert.That(await TailBiteRowStateAsync(SectionId), Is.Not.EqualTo(Removed));
        Assert.That((await StoredAsync(Pen309Id)).WorkflowState, Is.Not.EqualTo(Removed), "nothing below it went either");
        Assert.That(await Db.TailBiteRules.CountAsync(x => x.WorkflowState != Removed), Is.EqualTo(pointer == "rule" ? 2 : 1));
        // Stald A itself is used by Halebid alone, but its subtree holds the shared section: the same pointer refuses its delete too.
        var e2 = await Assert.ThrowsAsync<TailBiteConflictException>(() => Sut().DeleteLocationAsync(ManagerSite, StableAId));
        Assert.That(e2!.Message, Is.EqualTo(InUse));
    }

    [Test]
    public async Task Delete_HalebidOnlyAreaWithRegistrations_AsToday()
    {
        await SeedManagerAsync();
        var now = Clock.GetUtcNow().UtcDateTime;
        await SeedRegistrationAsync(now.AddHours(-2), false, (Pen309Id, 2, 1), (SectionId, 1, 0));
        await new TailBiteOccupancy { PropertyLocationId = SectionId, PigCount = 300, Source = TailBiteOccupancySource.Manual, ValidFrom = now.Date }
            .Create(Db);
        var rule = new TailBiteRule { PropertyLocationId = SectionId, MinBittenPigs = 2, WindowDays = 7, CountDepth = 2 };
        await rule.Create(Db);
        Db.ChangeTracker.Clear();

        await Sut().DeleteLocationAsync(ManagerSite, SectionId);
        Db.ChangeTracker.Clear();

        foreach (var id in new[] { SectionId, Pen309Id, Pen310Id })
            Assert.That((await StoredAsync(id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await Db.TailBiteRules.SingleAsync(x => x.Id == rule.Id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That(await Db.TailBiteRegistrationLocations.CountAsync(x => x.WorkflowState != Removed), Is.EqualTo(2), "history stays");
    }

    [Test]
    public async Task Delete_StableWithASharedAreaStoredBelow_NeverRemovesAnAreaAnotherModuleUses()
    {
        await SeedManagerAsync();
        // Stored: Stald A > Foderrum (Compliance only) > Sti 600 (Halebid and Compliance). Halebid sees Sti 600 under the root,
        // but the stored subtree of Stald A holds it.
        var foderrum = await OtherModuleAreaAsync(StableAId, "Foderrum");
        var pen600 = (await AddTailBiteAreaAsync(Db, PropertyId, foderrum, "Sti 600")).Id;
        await ShareAsync(pen600);
        var rule = new TailBiteRule { PropertyLocationId = pen600, MinBittenPigs = 2, WindowDays = 7, CountDepth = 1 };
        await rule.Create(Db);
        Db.ChangeTracker.Clear();

        var e = await Assert.ThrowsAsync<TailBiteConflictException>(() => Sut().DeleteLocationAsync(ManagerSite, StableAId));
        Assert.That(e!.Message, Is.EqualTo(InUse));
        Assert.That(await TailBiteRowStateAsync(StableAId), Is.Not.EqualTo(Removed));

        await (await Db.TailBiteRules.SingleAsync(x => x.Id == rule.Id)).Delete(Db);
        Db.ChangeTracker.Clear();
        await Sut().DeleteLocationAsync(ManagerSite, StableAId);
        Db.ChangeTracker.Clear();

        // The shared pen is only unticked; it and every area above it stay for Compliance.
        Assert.That((await StoredAsync(pen600)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await RowsAsync(pen600)).Select(x => (x.Module, x.WorkflowState)), Is.EqualTo(new[]
        {
            (LocationModule.Compliance, Constants.WorkflowStates.Created), (LocationModule.TailBite, Removed)
        }));
        Assert.That((await StoredAsync(foderrum)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await StoredAsync(StableAId)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That(await TailBiteRowStateAsync(StableAId), Is.EqualTo(Removed));
        Assert.That((await StoredAsync(Pen309Id)).WorkflowState, Is.EqualTo(Removed), "Halebid's own pens go, as today");
    }

    // ---------- the tree ----------

    [Test]
    public async Task Tree_AlsoUsedIn_ListsOtherModules()
    {
        await SeedManagerAsync();
        await ShareAsync(SectionId, LocationModule.TankTasks);
        await ShareAsync(SectionId);
        await ShareAsync(SectionId, LocationModule.Chemicals);
        await (await Db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == SectionId && x.Module == LocationModule.Chemicals))
            .Delete(Db);
        await ShareAsync(Pen501Id, LocationModule.Adhoc);
        await Sut().DeleteLocationAsync(ManagerSite, Pen501Id);
        Db.ChangeTracker.Clear();

        var byId = (await Sut().GetTreeAsync(ManagerSite, PropertyId)).Locations.ToDictionary(x => x.Id);

        Assert.That(byId[SectionId].AlsoUsedIn, Is.EqualTo(new[] { LocationModule.Compliance, LocationModule.TankTasks }));
        Assert.That(byId[StableAId].AlsoUsedIn, Is.Null);
        Assert.That(byId[RootId].AlsoUsedIn, Is.Null);
        Assert.That((byId[Pen501Id].Removed, byId[Pen501Id].AlsoUsedIn), Is.EqualTo((true, (IReadOnlyList<LocationModule>?)null)),
            "an area Halebid no longer uses is not shared with it");
    }
}
