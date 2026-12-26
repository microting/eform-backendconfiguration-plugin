#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;

/// <summary>
/// "Godkend og overfør" on "Ejendomme › Opsætning" (N3, E1, E3, E7): adds go through the create-from-type path with the
/// Betegnelse names, closes go through R3's close and never close a control, every cell is re-checked against the count
/// the draft saw, and a refused cell or property leaves the others written. Every test works on properties of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AreaMatrixApplyServiceTests : AreaTypesTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
    }

    // ------------------------------------------------------------------ helpers

    // Far above the ids the base classes and AreaMatrixServiceTests give their properties.
    private static int _nextPropertyId = 970000;

    private static string Term() => $"N{Guid.NewGuid():N}"[..10];

    private async Task<int> PropertyAsync(string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = new BcProperty
        {
            Id = Interlocked.Increment(ref _nextPropertyId), Name = name, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await property.Create(db);
        return property.Id;
    }

    private async Task<(int Id, string Name)> TypeAsync(PropertyLocationKind kind = PropertyLocationKind.Stable,
        params LocationModule[] modules)
    {
        var name = $"Slagtesvin {Term()}";
        await using var db = CreateFreshBackendConfigurationDbContext();
        var made = await NewAreaTypeService(db).CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = kind, Modules = modules.Length > 0 ? modules.ToList() : [C]
        });
        Assert.That(made.Success, Is.True, made.Message);
        return (made.Model, name);
    }

    private async Task<int> AreaAsync(int propertyId, int? typeId, string name, bool closed = false,
        int? parentId = null, params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = PropertyLocationKind.Stable, AreaTypeId = typeId,
            SortOrder = 1, Name = name, ClosedAt = closed ? DateTime.UtcNow : null,
            QrCode = modules.Contains(T) ? TailBiteDefaults.NewQrCode() : null
        };
        await area.Create(db);
        foreach (var module in modules.Length > 0 ? modules : [C])
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private static AreaMatrixApplyService Service(BackendConfigurationPnDbContext db)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(77);
        var types = NewAreaTypeService(db, 77);
        var shared = new SharedLocationService(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null,
            types, user);
        return new AreaMatrixApplyService(db, shared, types, user, KeyLocalization());
    }

    private async Task<AreaMatrixApplyResult> ApplyAsync(params AreaMatrixChangeModel[] changes)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await Service(db).ApplyAsync(new AreaMatrixApplyModel { Changes = changes.ToList() });
    }

    private static AreaMatrixChangeModel Change(int propertyId, int typeId, int expected, int target,
        params int[] close) =>
        new()
        {
            PropertyId = propertyId, TypeId = typeId, ExpectedCount = expected, TargetCount = target,
            CloseLocationIds = close.Length > 0 ? close.ToList() : null
        };

    private async Task<List<PropertyLocation>> AreasAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.AsNoTracking().Include(x => x.Modules)
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id).ToListAsync();
    }

    private async Task<PropertyLocation> StoredAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);
    }

    private async Task SeedLinkAsync(int propertyId, int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rollout.Create(db);
        await new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = propertyId, ControlTemplateId = areaId,
            PropertyLocationId = areaId, LocationKey = areaId, Part = ControlTaskPart.Main, Generation = 1,
            State = ControlState.Running, WrittenName = "Kontrol", LastChange = ControlChange.New, CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(db);
    }

    private async Task SeedOpenOutbreakAsync(int propertyId, int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var root = (await TailBiteAreas.RootAsync(db, propertyId))!.Id;
        var ruleId = await db.TailBiteRules.Where(x => x.PropertyLocationId == root).Select(x => x.Id).SingleAsync();
        await new TailBiteOutbreak
        {
            PropertyId = propertyId, PropertyLocationId = areaId, RuleId = ruleId, RuleVersion = 1,
            OpenedAt = DateTime.UtcNow.AddDays(-1), OpenedByRegistrationId = 1
        }.Create(db);
    }

    private static AreaMatrixRefusedCell SingleRefusal(AreaMatrixApplyResult result)
    {
        Assert.That(result.Refused, Has.Count.EqualTo(1), "one refused cell");
        return result.Refused[0];
    }

    // ------------------------------------------------------------------ add (E1)

    [Test]
    public async Task Add_TwoToAnEmptyCell_NamesTheTypeThenTypeTwo_WithTheTypesDefaults()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();

        var result = await ApplyAsync(Change(property, type.Id, 0, 2));

        Assert.That(result.Refused, Is.Empty);
        Assert.That((result.Added, result.Closed), Is.EqualTo((2, 0)));
        var areas = await AreasAsync(property);
        Assert.That(areas.Select(x => x.Name), Is.EqualTo(new[] { type.Name, $"{type.Name} 2" }));
        Assert.That(areas.All(x => x.AreaTypeId == type.Id && x.ParentId == null && x.ClosedAt == null), Is.True);
        Assert.That(areas.Select(x => x.Modules.Where(m => m.WorkflowState != Removed).Select(m => m.Module).ToList()),
            Has.All.EqualTo(new[] { C }), "the type's default modules, copied");
    }

    [Test]
    public async Task Add_NextToAreaOne_NeverRenamesIt_AndSkipsAClosedName()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var first = await AreaAsync(property, type.Id, type.Name);
        await AreaAsync(property, type.Id, $"{type.Name} 2", closed: true);

        var result = await ApplyAsync(Change(property, type.Id, 1, 2));

        Assert.That(result.Refused, Is.Empty);
        Assert.That((await StoredAsync(first)).Name, Is.EqualTo(type.Name), "area 1 is never renamed");
        Assert.That((await AreasAsync(property)).Select(x => x.Name),
            Is.EqualTo(new[] { type.Name, $"{type.Name} 2", $"{type.Name} 3" }));
    }

    [Test]
    public async Task Add_SeesTheCellsAreasBelowTheHalebidRoot()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var root = await AreaAsync(property, null, "root");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var stored = await db.PropertyLocations.SingleAsync(x => x.Id == root);
            stored.Kind = PropertyLocationKind.PropertyRoot;
            await stored.Update(db);
        }

        await AreaAsync(property, type.Id, type.Name, parentId: root);

        var result = await ApplyAsync(Change(property, type.Id, 1, 2));

        Assert.That(result.Refused, Is.Empty);
        Assert.That((await AreasAsync(property)).Where(x => x.ParentId == null && x.Kind != PropertyLocationKind.PropertyRoot)
            .Select(x => x.Name), Is.EqualTo(new[] { $"{type.Name} 2" }), "no second bare name");
    }

    // ------------------------------------------------------------------ close (E3)

    [Test]
    public async Task Close_TheOnlyArea_ClosesItWithoutAChoice()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var area = await AreaAsync(property, type.Id, type.Name);
        var below = await AreaAsync(property, null, "Sti 1", parentId: area);

        var result = await ApplyAsync(Change(property, type.Id, 1, 0));

        Assert.That(result.Refused, Is.Empty);
        Assert.That(result.Closed, Is.EqualTo(1));
        Assert.That((await StoredAsync(area)).ClosedAt, Is.Not.Null);
        Assert.That((await StoredAsync(below)).ClosedAt, Is.Not.Null, "R3's close takes the open areas below");
        Assert.That((await StoredAsync(area)).WorkflowState, Is.Not.EqualTo(Removed), "closed, not deleted");
    }

    [Test]
    public async Task Close_WithLiveControls_IsRefused_NamesTheArea_AndClosesNothing()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var area = await AreaAsync(property, type.Id, type.Name);
        var below = await AreaAsync(property, null, "Sti 1", parentId: area);
        await SeedLinkAsync(property, below);

        var result = await ApplyAsync(Change(property, type.Id, 1, 0));

        var refusal = SingleRefusal(result);
        Assert.That(refusal.Reason, Is.EqualTo(ComplianceLocationErrors.HasLiveControls));
        Assert.That(refusal.Message, Is.EqualTo(ComplianceLocationErrors.HasLiveControls), "localized");
        Assert.That(refusal.Detail, Is.EqualTo(type.Name));
        Assert.That(result.Closed, Is.Zero);
        Assert.That((await StoredAsync(area)).ClosedAt, Is.Null);
        Assert.That((await StoredAsync(below)).ClosedAt, Is.Null);
    }

    [Test]
    public async Task Close_WithAnOpenOutbreak_IsRefused()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        await SeedHalebidPropertyAsync(property);
        var type = await TypeAsync();
        var area = await AreaAsync(property, type.Id, type.Name, modules: [C, T]);
        await SeedOpenOutbreakAsync(property, area);

        var result = await ApplyAsync(Change(property, type.Id, 1, 0));

        Assert.That(SingleRefusal(result).Reason, Is.EqualTo(SharedLocationErrors.HasOpenOutbreak));
        Assert.That((await StoredAsync(area)).ClosedAt, Is.Null);
    }

    [Test]
    public async Task Close_FromTwoOrMore_NeedsTheChoice()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var first = await AreaAsync(property, type.Id, type.Name);
        var second = await AreaAsync(property, type.Id, $"{type.Name} 2");
        var elsewhere = await AreaAsync(property, null, "Kontor");

        Assert.That(SingleRefusal(await ApplyAsync(Change(property, type.Id, 2, 1))).Reason,
            Is.EqualTo(AreaMatrixErrors.ChooseArea), "no choice");
        Assert.That(SingleRefusal(await ApplyAsync(Change(property, type.Id, 2, 1, elsewhere))).Reason,
            Is.EqualTo(AreaMatrixErrors.ChooseArea), "an area outside the cell");
        Assert.That(SingleRefusal(await ApplyAsync(Change(property, type.Id, 2, 1, first, second))).Reason,
            Is.EqualTo(AreaMatrixErrors.ChooseArea), "more than the count goes down");
        Assert.That(SingleRefusal(await ApplyAsync(Change(property, type.Id, 2, 3, first))).Reason,
            Is.EqualTo(AreaMatrixErrors.ChooseArea), "a close with an add");
        Assert.That((await AreasAsync(property)).All(x => x.ClosedAt == null), Is.True, "nothing closed yet");

        var result = await ApplyAsync(Change(property, type.Id, 2, 1, second));

        Assert.That(result.Refused, Is.Empty);
        Assert.That((await StoredAsync(second)).ClosedAt, Is.Not.Null);
        Assert.That((await StoredAsync(first)).ClosedAt, Is.Null);
        Assert.That((await StoredAsync(elsewhere)).ClosedAt, Is.Null);
    }

    // ------------------------------------------------------------------ the re-check (E7)

    [Test]
    public async Task ACountThatMoved_IsRefused_AndNothingIsWritten()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        await AreaAsync(property, type.Id, type.Name);

        var result = await ApplyAsync(Change(property, type.Id, 0, 1));

        Assert.That(SingleRefusal(result).Reason, Is.EqualTo(AreaMatrixErrors.CountChanged));
        Assert.That(await AreasAsync(property), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ATargetOutOfRange_IsRefused_AndASameCount_IsNotListed()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        await AreaAsync(property, type.Id, type.Name);
        var other = await TypeAsync(PropertyLocationKind.Room);

        var result = await ApplyAsync(Change(property, type.Id, 1, 1),
            Change(property, other.Id, 0, AreaMatrixApplyService.MaxCellCount + 1));

        Assert.That(result.Applied, Is.Empty, "the unchanged cell is not listed");
        var refusal = SingleRefusal(result);
        Assert.That((refusal.TypeId, refusal.Reason), Is.EqualTo((other.Id, AreaMatrixErrors.TargetInvalid)));
    }

    [Test]
    public async Task TheSameCellTwice_RefusesTheRequest()
    {
        try
        {
            await ApplyAsync(Change(1, 2, 0, 1), Change(1, 2, 0, 1));
            Assert.Fail("expected a refusal");
        }
        catch (ComplianceRequestException e)
        {
            Assert.That(e.ErrorKeys, Is.EqualTo(new[] { AreaMatrixErrors.DuplicateCell }));
        }
    }

    // ------------------------------------------------------------------ isolation

    [Test]
    public async Task ARefusedCell_IsRolledBackAlone_TheOtherCellsOfThePropertyAreWritten()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var stable = await TypeAsync();
        var room = await TypeAsync(PropertyLocationKind.Room);
        var first = await AreaAsync(property, stable.Id, stable.Name);
        var second = await AreaAsync(property, stable.Id, $"{stable.Name} 2");
        await SeedLinkAsync(property, second);

        // The stable cell closes both: the first close succeeds, the second is refused, so the whole cell rolls back.
        var result = await ApplyAsync(Change(property, stable.Id, 2, 0, first, second), Change(property, room.Id, 0, 1));

        var refusal = SingleRefusal(result);
        Assert.That((refusal.TypeId, refusal.Reason, refusal.Detail),
            Is.EqualTo((stable.Id, ComplianceLocationErrors.HasLiveControls, $"{stable.Name} 2")));
        Assert.That((await StoredAsync(first)).ClosedAt, Is.Null, "the cell's first close is rolled back");
        Assert.That(result.Applied.Select(x => (x.TypeId, x.Added)), Is.EqualTo(new[] { (room.Id, 1) }));
        Assert.That((await AreasAsync(property)).Count(x => x.AreaTypeId == room.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task ARefusedProperty_DoesNotStopAnother_AndPropertiesOutsideTheRequestAreUntouched()
    {
        var term = Term();
        var removed = await PropertyAsync($"{term} Væk");
        var kept = await PropertyAsync($"{term} Gården");
        var outside = await PropertyAsync($"{term} Udenfor");
        var type = await TypeAsync();
        var outsideArea = await AreaAsync(outside, type.Id, type.Name);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await (await db.Properties.SingleAsync(x => x.Id == removed)).Delete(db);
        }

        var result = await ApplyAsync(Change(removed, type.Id, 0, 1), Change(kept, type.Id, 0, 1));

        var refusal = SingleRefusal(result);
        Assert.That((refusal.PropertyId, refusal.Reason),
            Is.EqualTo((removed, ComplianceLocationErrors.PropertyNotFound)));
        Assert.That(result.Applied.Select(x => x.PropertyId), Is.EqualTo(new[] { kept }));
        Assert.That(await AreasAsync(removed), Is.Empty);
        Assert.That((await AreasAsync(outside)).Select(x => (x.Id, x.Name, x.ClosedAt)),
            Is.EqualTo(new[] { (outsideArea, type.Name, (DateTime?)null) }));
    }

    // ------------------------------------------------------------------ the cell dialog's list

    [Test]
    public async Task CellAreas_ListsTheAreasTheCellCounts()
    {
        var property = await PropertyAsync($"{Term()} Gården");
        var type = await TypeAsync();
        var first = await AreaAsync(property, type.Id, type.Name);
        var second = await AreaAsync(property, type.Id, $"{type.Name} 2");
        await AreaAsync(property, type.Id, $"{type.Name} 3", closed: true);
        await AreaAsync(property, type.Id, "Indeni", parentId: first);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var listed = await new AreaMatrixService(db).CellAreasAsync(property, type.Id);

        Assert.That(listed.Success, Is.True);
        Assert.That(listed.Model.Select(x => x.Id), Is.EqualTo(new[] { first, second }));
    }
}
