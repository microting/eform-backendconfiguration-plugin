#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The writes and shared reads on a property's areas that every module goes through (part 6). The fixture's
/// database is shared by its tests, so each test works on a property id of its own (PropertyId is a loose key).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedAreaStoreTests : ControlSetsTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private static int _nextProperty = 880_000;

    private static int NewPropertyId() => Interlocked.Increment(ref _nextProperty);

    private static async Task<int> AreaAsync(BackendConfigurationPnDbContext db, int propertyId, int? parentId, string name,
        PropertyLocationKind kind, params LocationModule[] modules)
    {
        var area = new PropertyLocation { PropertyId = propertyId, ParentId = parentId, Kind = kind, Name = name };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    [Test]
    public async Task AddModule_AfterRemove_RevivesTheRow()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = NewPropertyId();
        var area = await AreaAsync(db, property, null, "Stald 1", PropertyLocationKind.Stable, LocationModule.Compliance);

        await SharedAreaStore.AddModuleAsync(db, area, LocationModule.TailBite, CancellationToken.None);
        var row = await db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == area && x.Module == LocationModule.TailBite);
        await row.Delete(db);
        db.ChangeTracker.Clear();

        await SharedAreaStore.AddModuleAsync(db, area, LocationModule.TailBite, CancellationToken.None);
        await SharedAreaStore.AddModuleAsync(db, area, LocationModule.TailBite, CancellationToken.None); // a live row: no-op
        db.ChangeTracker.Clear();

        var rows = await db.PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == area && x.Module == LocationModule.TailBite).ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].Id, Is.EqualTo(row.Id), "the removed row is revived, not inserted again");
        Assert.That(rows[0].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
    }

    [Test]
    public async Task SoftDelete_ModuleNull_RemovesAllRowsAndAreas()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = NewPropertyId();
        var stable = await AreaAsync(db, property, null, "Stald 1", PropertyLocationKind.Stable,
            LocationModule.Compliance, LocationModule.TailBite);
        var room = await AreaAsync(db, property, stable, "Rum", PropertyLocationKind.Room, LocationModule.Compliance);
        var pen = await AreaAsync(db, property, room, "Sti 1", PropertyLocationKind.Room, LocationModule.TailBite);

        var subtree = await SharedAreaStore.SubtreeAsync(db, property, stable, CancellationToken.None);
        Assert.That(subtree, Is.EqualTo(new[] { stable, room, pen }), "parents before their children, any module");
        await SharedAreaStore.SoftDeleteAsync(db, subtree, null, CancellationToken.None);
        db.ChangeTracker.Clear();

        var ids = new[] { stable, room, pen };
        Assert.That(await db.PropertyLocations.Where(x => ids.Contains(x.Id)).AllAsync(x => x.WorkflowState == Removed), Is.True);
        Assert.That(await db.PropertyLocationModules.Where(x => ids.Contains(x.PropertyLocationId))
            .AllAsync(x => x.WorkflowState == Removed), Is.True);
    }

    [Test]
    public async Task SoftDelete_OneModule_KeepsAreasOtherModulesUse()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = NewPropertyId();
        // Stald 1 (Halebid) > Rum (Compliance) > Sti 1 (Halebid); Stald 1 > Sti 2 (Halebid)
        var stable = await AreaAsync(db, property, null, "Stald 1", PropertyLocationKind.Stable, LocationModule.TailBite);
        var room = await AreaAsync(db, property, stable, "Rum", PropertyLocationKind.Room, LocationModule.Compliance);
        var pen1 = await AreaAsync(db, property, room, "Sti 1", PropertyLocationKind.Room, LocationModule.TailBite);
        var pen2 = await AreaAsync(db, property, stable, "Sti 2", PropertyLocationKind.Room, LocationModule.TailBite);

        var subtree = await SharedAreaStore.SubtreeAsync(db, property, stable, CancellationToken.None);
        await SharedAreaStore.SoftDeleteAsync(db, subtree, LocationModule.TailBite, CancellationToken.None);
        db.ChangeTracker.Clear();

        var states = await db.PropertyLocations.AsNoTracking().Where(x => x.PropertyId == property)
            .ToDictionaryAsync(x => x.Id, x => x.WorkflowState);
        Assert.That(states[stable], Is.Not.EqualTo(Removed), "kept: Compliance's room is below it");
        Assert.That(states[room], Is.Not.EqualTo(Removed));
        Assert.That(states[pen1], Is.EqualTo(Removed));
        Assert.That(states[pen2], Is.EqualTo(Removed));
        var live = await db.PropertyLocationModules.AsNoTracking()
            .Where(x => subtree.Contains(x.PropertyLocationId) && x.WorkflowState != Removed)
            .Select(x => new { x.PropertyLocationId, x.Module }).ToListAsync();
        Assert.That(live.Select(x => (x.PropertyLocationId, x.Module)),
            Is.EqualTo(new[] { (room, LocationModule.Compliance) }));
    }

    [Test]
    public async Task FindSibling_IgnoresPropertyRoot_AndCase()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = NewPropertyId();
        await AreaAsync(db, property, null, "Ejendom", PropertyLocationKind.PropertyRoot, LocationModule.TailBite);
        var stable = await AreaAsync(db, property, null, "Stald 1", PropertyLocationKind.Stable, LocationModule.Compliance);
        var gone = await AreaAsync(db, property, null, "Stald 2", PropertyLocationKind.Stable, LocationModule.Compliance);
        await (await db.PropertyLocations.SingleAsync(x => x.Id == gone)).Delete(db);

        Assert.That(await SharedAreaStore.FindSiblingAsync(db, property, null, "Ejendom", null, CancellationToken.None),
            Is.Null, "the root is no one's sibling");
        Assert.That((await SharedAreaStore.FindSiblingAsync(db, property, null, " stald 1 ", null, CancellationToken.None))?.Id,
            Is.EqualTo(stable));
        Assert.That(await SharedAreaStore.FindSiblingAsync(db, property, null, "Stald 1", stable, CancellationToken.None),
            Is.Null, "itself is excepted");
        Assert.That(await SharedAreaStore.FindSiblingAsync(db, property, null, "Stald 2", null, CancellationToken.None),
            Is.Null, "a removed area is no sibling");
        Assert.That(await SharedAreaStore.FindSiblingAsync(db, property, stable, "Stald 1", null, CancellationToken.None),
            Is.Null, "another parent");
        Assert.That(await SharedAreaStore.FindSiblingAsync(db, NewPropertyId(), null, "Stald 1", null, CancellationToken.None),
            Is.Null, "another property");
        Assert.That(SharedAreaStore.SameName(" STALD 1", "stald 1 "), Is.True);
        Assert.That(SharedAreaStore.SameName("Stald 1", "Stald 10"), Is.False);
    }

    [Test]
    public async Task ComplianceLocation_CreateAndUpdate_RefusePropertyRoot()
    {
        Assert.That(await RefusalAsync(() => RequestAsync((IComplianceLocationService x) => x.CreateAsync(PropertyId,
                new PropertyLocationCreateModel { Kind = PropertyLocationKind.PropertyRoot, Name = "Ejendom" }))),
            Is.EqualTo((StatusCodes.Status400BadRequest, ComplianceLocationErrors.KindInvalid)));

        // A root that some module made usable by Compliance is still not Compliance's to edit, nor a parent for it.
        int root;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            root = await AreaAsync(db, PropertyId, null, "Ejendom", PropertyLocationKind.PropertyRoot,
                LocationModule.TailBite, LocationModule.Compliance);
        }

        var stable = (await RequestAsync((IComplianceLocationService x) => x.CreateAsync(PropertyId,
            new PropertyLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald Rod" }))).Model;
        Assert.That(await RefusalAsync(() => RequestAsync((IComplianceLocationService x) => x.UpdateAsync(root,
                new PropertyLocationUpdateModel { Name = "Ny" }))),
            Is.EqualTo((StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)));
        Assert.That((await RequestAsync((IComplianceLocationService x) => x.GetTreeAsync(PropertyId))).Model
            .Any(x => x.Id == root), Is.False, "the root is not listed");
        Assert.That(await RefusalAsync(() => RequestAsync((IComplianceLocationService x) => x.UpdateAsync(stable,
                new PropertyLocationUpdateModel { ParentId = root, Name = "Stald Rod" }))),
            Is.EqualTo((StatusCodes.Status400BadRequest, ComplianceLocationErrors.ParentInvalid)));
    }

    private static async Task<(int Status, string Key)> RefusalAsync(Func<Task> call)
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => call());
        return (e!.StatusCode, e.ErrorKeys.Single());
    }
}
