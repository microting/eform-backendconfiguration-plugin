#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R3: "Afslut" and "Genåbn" on a shared area, and the one query every area reader shares
/// (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, int, LocationModule?)"/>). A closed area
/// keeps its rows, name and history; every picker and reader stops offering it. On a tenant that never closes an area,
/// every reader returns what it returned before. The module is on; every test works on the tenant's own property.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedAreaCloseTests : AreaTypesTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;
    private const int UserId = 77;

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
    }

    // ------------------------------------------------------------------ helpers

    private static SharedLocationService Service(BackendConfigurationPnDbContext db, CloseLinksAtLocation? close = null)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(UserId);
        return new SharedLocationService(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), close,
            NewAreaTypeService(db), user);
    }

    private async Task<TResult> CallAsync<TResult>(Func<SharedLocationService, Task<TResult>> call)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(Service(db));
    }

    private async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<SharedLocationService, Task> call)
    {
        try
        {
            await CallAsync(async x =>
            {
                await call(x);
                return true;
            });
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys);
        }

        Assert.Fail("expected a refusal");
        return default;
    }

    private static (int, IReadOnlyList<string>) Answer(int status, string key) => (status, new[] { key });

    private async Task<int> AreaAsync(int? parentId, string name, PropertyLocationKind kind, params LocationModule[] modules) =>
        await AreaOnAsync(PropertyId, parentId, name, kind, modules);

    private async Task<int> AreaOnAsync(int propertyId, int? parentId, string name, PropertyLocationKind kind,
        params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = 1,
            QrCode = modules.Contains(T) ? TailBiteDefaults.NewQrCode() : null
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private async Task<PropertyLocation> StoredAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);
    }

    private async Task CloseAsync(int areaId, bool closeControls = false)
    {
        var closed = await CallAsync(x => x.CloseAsync(areaId, closeControls));
        Assert.That(closed.Success, Is.True, closed.Message);
    }

    private async Task ReopenAsync(int areaId)
    {
        var reopened = await CallAsync(x => x.ReopenAsync(areaId));
        Assert.That(reopened.Success, Is.True, reopened.Message);
    }

    private async Task<List<int>> TreeIdsAsync()
    {
        var tree = await CallAsync(x => x.GetTreeAsync(PropertyId));
        Assert.That(tree.Success, Is.True, tree.Message);
        return Flatten(tree.Model).Select(x => x.Id).ToList();
    }

    private static IEnumerable<SharedLocationModel> Flatten(IEnumerable<SharedLocationModel> nodes) =>
        nodes.SelectMany(x => new[] { x }.Concat(Flatten(x.Children)));

    private async Task<List<int>> CompliancePlacesAsync(PropertyLocationKind kind)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await new ComplianceLocationService(db).GetComplianceLocationsAsync(PropertyId, kind, CancellationToken.None))
            .Select(x => x.Id).ToList();
    }

    private async Task<List<int>> ComplianceTreeIdsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var tree = await new ComplianceLocationService(db).GetTreeAsync(PropertyId, CancellationToken.None);
        Assert.That(tree.Success, Is.True, tree.Message);
        IEnumerable<PropertyLocationModel> All(IEnumerable<PropertyLocationModel> nodes) =>
            nodes.SelectMany(x => new[] { x }.Concat(All(x.Children)));
        return All(tree.Model).Select(x => x.Id).ToList();
    }

    private async Task<Dictionary<int, TailBiteArea>> HalebidAreasAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await TailBiteAreas.Query(db).Where(x => x.PropertyId == PropertyId).ToDictionaryAsync(x => x.Id);
    }

    private async Task<int> SeedLinkAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = Tue(1), DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rollout.Create(db);
        var link = new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = PropertyId, ControlTemplateId = areaId, PropertyLocationId = areaId,
            LocationKey = areaId, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Running,
            WrittenName = "Kontrol", LastChange = ControlChange.New, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await link.Create(db);
        return link.Id;
    }

    private async Task SeedOpenOutbreakAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var root = (await TailBiteAreas.RootAsync(db, PropertyId))!.Id;
        var ruleId = await db.TailBiteRules.Where(x => x.PropertyLocationId == root).Select(x => x.Id).SingleAsync();
        await new TailBiteOutbreak
        {
            PropertyId = PropertyId, PropertyLocationId = areaId, RuleId = ruleId, RuleVersion = 1,
            OpenedAt = DateTime.UtcNow.AddDays(-1), OpenedByRegistrationId = 1
        }.Create(db);
    }

    private static CloseLinksAtLocation ClosingSpy(Func<BackendConfigurationPnDbContext> context, List<int> calls) =>
        async areaId =>
        {
            calls.Add(areaId);
            await using var db = context();
            await db.ControlTaskLinks.Where(x => x.PropertyLocationId == areaId)
                .ExecuteUpdateAsync(x => x.SetProperty(l => l.State, ControlState.Closed));
            return [areaId];
        };

    private async Task<int> TypeAsync(string name, PropertyLocationKind kind)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var made = await NewAreaTypeService(db).CreateAsync(new AreaTypeCreateModel { Name = name, Kind = kind, Modules = [C] });
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task SetTypeAsync(int areaId, int typeId)
    {
        var set = await CallAsync(x => x.SetTypeAsync(areaId, new SharedLocationTypeModel { AreaTypeId = typeId }));
        Assert.That(set.Success, Is.True, set.Message);
    }

    // ------------------------------------------------------------------ the shared query, unchanged for open areas

    [Test]
    public async Task LiveAndOpen_WithoutClosedAreas_IsTheOldInlineFilter()
    {
        // Every state an area or a module row can be in, but no closed area.
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        var outdoor = await AreaAsync(null, "Plads", PropertyLocationKind.Outdoor, LocationModule.Adhoc);
        var removed = await AreaAsync(null, "Væk", PropertyLocationKind.Stable, C);
        var unticked = await AreaAsync(null, "Uden række", PropertyLocationKind.Room, C, T);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await (await db.PropertyLocations.SingleAsync(x => x.Id == removed)).Delete(db);
            await (await db.PropertyLocationModules.SingleAsync(x => x.PropertyLocationId == unticked && x.Module == T))
                .Delete(db);
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        List<int> Old(LocationModule? module) => read.PropertyLocations
            .Where(x => x.PropertyId == PropertyId && x.WorkflowState != Removed)
            .Where(x => module == null || x.Modules.Any(m => m.Module == module && m.WorkflowState != Removed))
            .Select(x => x.Id).OrderBy(x => x).ToList();
        foreach (var module in new LocationModule?[] { null, C, T, LocationModule.Adhoc, LocationModule.Chemicals })
        {
            var now = await SharedAreaStore.LiveAndOpen(read, PropertyId, module).Select(x => x.Id).OrderBy(x => x)
                .ToListAsync();
            Assert.That(now, Is.EqualTo(Old(module)), $"module {module?.ToString() ?? "any"}");
        }

        Assert.That(Old(null), Is.SupersetOf(new[] { stable, room, outdoor, unticked }));
        Assert.That(Old(null), Does.Not.Contain(removed));
    }

    [Test]
    public async Task LiveAndOpen_RemovedProperty_NoAreas()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = new Property { Name = Guid.NewGuid().ToString(), CreatedByUserId = 1, UpdatedByUserId = 1 };
        await property.Create(db);
        var area = await AreaOnAsync(property.Id, null, "Stald", PropertyLocationKind.Stable, C);
        Assert.That(await SharedAreaStore.LiveAndOpen(db, property.Id, C).Select(x => x.Id).ToListAsync(),
            Is.EqualTo(new[] { area }));

        await property.Delete(db);

        Assert.That(await SharedAreaStore.LiveAndOpen(db, property.Id, C).AnyAsync(), Is.False);
        Assert.That(await SharedAreaStore.LiveAndOpen(db).AnyAsync(x => x.Id == area), Is.False);
    }

    // ------------------------------------------------------------------ close

    [Test]
    public async Task Close_SubtreeHiddenFromEveryReader_RowsAndNamesKept()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        var other = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, C, T);
        var before = await HalebidAreasAsync();
        Assert.That(await TreeIdsAsync(), Is.SupersetOf(new[] { stable, pen, other }));

        await CloseAsync(stable);

        var closed = await StoredAsync(stable);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(closed.ClosedAt, Is.Not.Null);
            Assert.That(closed.ClosedByUserId, Is.EqualTo(UserId));
            Assert.That(closed.WorkflowState, Is.Not.EqualTo(Removed), "closing is not deleting");
            Assert.That((await StoredAsync(pen)).ClosedAt, Is.EqualTo(closed.ClosedAt), "the subtree closes with it");
            Assert.That((await StoredAsync(other)).ClosedAt, Is.Null);

            // "Områder", part 3's tree, the rollout's places and Halebid all stop offering them.
            Assert.That(await TreeIdsAsync(), Does.Contain(other).And.Not.Contains(stable).And.Not.Contains(pen));
            Assert.That(await ComplianceTreeIdsAsync(), Does.Contain(other).And.Not.Contains(stable).And.Not.Contains(pen));
            Assert.That(await CompliancePlacesAsync(PropertyLocationKind.Stable), Is.EqualTo(new[] { other }));
            Assert.That(await CompliancePlacesAsync(PropertyLocationKind.Room), Is.Empty);
        });

        var halebid = await HalebidAreasAsync();
        Assert.Multiple(() =>
        {
            Assert.That(halebid[stable].WorkflowState, Is.EqualTo(Removed), "the app has no closed state");
            Assert.That(halebid[pen].WorkflowState, Is.EqualTo(Removed));
            Assert.That(halebid[stable].UpdatedAt, Is.GreaterThan(before[stable].UpdatedAt), "the delta sync sees it");
            Assert.That(halebid[pen].ParentId, Is.EqualTo(stable), "history keeps its path");
            Assert.That(halebid[other].WorkflowState, Is.Not.EqualTo(Removed));
            Assert.That(halebid[other].UpdatedAt, Is.EqualTo(before[other].UpdatedAt));
        });

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.PropertyLocationModules.CountAsync(x => (x.PropertyLocationId == stable || x.PropertyLocationId == pen)
                                                                      && x.WorkflowState != Removed), Is.EqualTo(4),
            "the module rows stay");
    }

    [Test]
    public async Task Close_ClosedArea_ChangesNothing()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        await CloseAsync(stable);
        var first = await StoredAsync(stable);

        await CloseAsync(stable);

        var second = await StoredAsync(stable);
        Assert.That((second.ClosedAt, second.Version), Is.EqualTo((first.ClosedAt, first.Version)));
    }

    [Test]
    public async Task Close_LiveControls_409_ThenClosesThemFirst()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        await SeedLinkAsync(room);
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));

        Assert.That(await RefusalAsync(_ => service.CloseAsync(stable, false)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, ComplianceLocationErrors.HasLiveControls)));
        Assert.That(calls, Is.Empty, "live controls are never closed silently");
        Assert.That((await StoredAsync(stable)).ClosedAt, Is.Null);

        var closed = await service.CloseAsync(stable, true);

        Assert.That(closed.Success, Is.True, closed.Message);
        Assert.That(calls, Is.EqualTo(new[] { room }));
        Assert.That((await StoredAsync(room)).ClosedAt, Is.Not.Null);
    }

    [Test]
    public async Task Close_OpenOutbreak_409_NoControlClosed()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        await SeedOpenOutbreakAsync(pen);
        await SeedLinkAsync(stable);
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));

        Assert.That(await RefusalAsync(_ => service.CloseAsync(stable, true)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, SharedLocationErrors.HasOpenOutbreak)));
        Assert.That(calls, Is.Empty);
        Assert.That(await RefusalAsync(x => x.CloseAsync(pen, false)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, SharedLocationErrors.HasOpenOutbreak)));
        Assert.That((await StoredAsync(stable)).ClosedAt, Is.Null);
        Assert.That((await StoredAsync(pen)).ClosedAt, Is.Null);
    }

    [Test]
    public async Task Close_Root_NotFound()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var root = (await TailBiteAreas.RootAsync(db, PropertyId))!.Id;

        Assert.That(await RefusalAsync(x => x.CloseAsync(root, false)),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)));
    }

    // ------------------------------------------------------------------ a closed area

    [TestCase("update")]
    [TestCase("setModules")]
    [TestCase("setType")]
    public async Task Write_OnClosedArea_ReopenFirst(string action)
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable);
        await CloseAsync(stable);

        var refused = await RefusalAsync(x => action switch
        {
            "update" => x.UpdateAsync(stable, new PropertyLocationUpdateModel { Name = "Ny", SortOrder = 1 }),
            "setModules" => x.SetModulesAsync(stable, new SharedLocationModulesModel { Modules = [C] }),
            "setType" => x.SetTypeAsync(stable, new SharedLocationTypeModel { AreaTypeId = type }),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        });

        Assert.That(refused, Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.AreaClosed)));
    }

    [Test]
    public async Task Create_UnderClosedParent_ParentInvalid()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        await CloseAsync(stable);

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { ParentId = stable, Kind = PropertyLocationKind.Room, Name = "Rum" })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.ParentInvalid)));
    }

    [Test]
    public async Task Create_SameNameAsClosedSibling_RefusedNotLinked()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        await CloseAsync(stable);

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = " stald ", Modules = [C] })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.NameTakenByClosed)));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.WorkflowState != Removed
                                                               && x.Kind != PropertyLocationKind.PropertyRoot),
            Is.EqualTo(1));
    }

    [Test]
    public async Task Halebid_SameNameAsClosedSibling_RefusedNotLinked()
    {
        var pen = await SeedHalebidLocationsAsync(PropertyId, "Stald", "Sti 1");
        var stable = (await StoredAsync(pen)).ParentId!.Value;
        var closedRoom = await AreaAsync(stable, "Sti 2", PropertyLocationKind.Room, C);
        await CloseAsync(closedRoom);

        await using var db = CreateFreshBackendConfigurationDbContext();
        await Assert.ThrowsAsync<TailBiteValidationException>(() => TailBiteSetup(db).CreateLocationAsync(SiteId, stable, "Sti 2"));
        Assert.That(await db.PropertyLocationModules.AnyAsync(x => x.PropertyLocationId == closedRoom && x.Module == T),
            Is.False, "Halebid's row is not added to the closed area");
    }

    [Test]
    public async Task Delete_ClosedArea_Deleted()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        await CloseAsync(stable);

        var deleted = await CallAsync(x => x.DeleteAsync(stable, false));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await StoredAsync(room)).WorkflowState, Is.EqualTo(Removed));
    }

    // ------------------------------------------------------------------ reopen

    [Test]
    public async Task Reopen_ReopensTheAreasClosedWithIt_NotOneClosedOnItsOwn()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen1 = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        var pen2 = await AreaAsync(stable, "Sti 2", PropertyLocationKind.Room, C, T);
        await CloseAsync(pen2);
        await CloseAsync(stable);
        var closedHalebid = await HalebidAreasAsync();

        await ReopenAsync(stable);

        await Assert.MultipleAsync(async () =>
        {
            var reopened = await StoredAsync(stable);
            Assert.That((reopened.ClosedAt, reopened.ClosedByUserId), Is.EqualTo(((DateTime?)null, (int?)null)));
            Assert.That((await StoredAsync(pen1)).ClosedAt, Is.Null);
            Assert.That((await StoredAsync(pen2)).ClosedAt, Is.Not.Null, "closed on its own, stays closed");
            Assert.That(await TreeIdsAsync(), Does.Contain(stable).And.Contain(pen1).And.Not.Contains(pen2));
            Assert.That(await CompliancePlacesAsync(PropertyLocationKind.Room), Is.EqualTo(new[] { pen1 }));
        });
        var halebid = await HalebidAreasAsync();
        Assert.That(halebid[stable].WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That(halebid[stable].UpdatedAt, Is.GreaterThan(closedHalebid[stable].UpdatedAt));
        Assert.That(halebid[pen2].WorkflowState, Is.EqualTo(Removed));

        await ReopenAsync(pen2);
        Assert.That(await TreeIdsAsync(), Does.Contain(pen2));
    }

    [Test]
    public async Task Reopen_UnderClosedParent_400()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        await CloseAsync(stable);

        Assert.That(await RefusalAsync(x => x.ReopenAsync(room)),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.ParentClosed)));
        Assert.That((await StoredAsync(room)).ClosedAt, Is.Not.Null);
    }

    [Test]
    public async Task Reopen_WhileTheTypeIsClosed_400()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable);
        await SetTypeAsync(stable, type);
        await CloseAsync(stable);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That((await NewAreaTypeService(db).CloseAsync(type)).Success, Is.True);
        }

        Assert.That(await RefusalAsync(x => x.ReopenAsync(stable)),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, AreaTypeErrors.Closed)));

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That((await NewAreaTypeService(db).ReopenAsync(type)).Success, Is.True);
        }

        await ReopenAsync(stable);
        Assert.That((await StoredAsync(stable)).ClosedAt, Is.Null);
    }

    [Test]
    public async Task Reopen_OpenArea_ChangesNothing()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var before = await StoredAsync(stable);

        await ReopenAsync(stable);

        Assert.That((await StoredAsync(stable)).Version, Is.EqualTo(before.Version));
    }

    // ------------------------------------------------------------------ area types (EJ-9)

    [Test]
    public async Task AreaType_CountLeavesClosedAreasOut_DeleteStillRefused()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable);
        await SetTypeAsync(stable, type);

        async Task<int> CountAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            var index = await NewAreaTypeService(db).IndexAsync();
            return index.Model.Single(x => x.Id == type).PropertyCount;
        }

        Assert.That(await CountAsync(), Is.EqualTo(1));
        await CloseAsync(stable);
        Assert.That(await CountAsync(), Is.Zero, "a closed area is not counted");

        await using var write = CreateFreshBackendConfigurationDbContext();
        var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() => NewAreaTypeService(write).DeleteAsync(type));
        Assert.That(refused!.ErrorKeys, Is.EqualTo(new[] { AreaTypeErrors.InUse }), "the closed area still has the type");
    }

    [Test]
    public async Task AreaType_UsageLineLeavesClosedAreasOut()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable);
        await SetTypeAsync(stable, type);

        async Task<int> PropertiesAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            return (await NewAreaTypeService(db).UsageAsync()).Model.PropertyCount;
        }

        var before = await PropertiesAsync();
        await CloseAsync(stable);

        Assert.That(await PropertiesAsync(), Is.EqualTo(before - 1), "the tenant's property is no longer counted");
    }

    // ------------------------------------------------------------------ "+ / − ‹modul›" on several areas

    [Test]
    public async Task BulkModules_ClosedArea_RefusedAsClosed_OpenOnesChange()
    {
        var closedStable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        var openStable = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, C, LocationModule.Adhoc);
        await CloseAsync(closedStable);

        var result = await CallAsync(x => x.SetModuleOnManyAsync(PropertyId, new SharedLocationBulkModulesModel
        {
            LocationIds = [closedStable, openStable, int.MaxValue], Module = LocationModule.Adhoc, Enabled = false
        }));

        Assert.Multiple(() =>
        {
            Assert.That(result.Changed, Is.EqualTo(new[] { openStable }));
            Assert.That(result.Refused.Select(x => (x.LocationId, x.Reason)), Is.EquivalentTo(new[]
            {
                (closedStable, SharedLocationErrors.AreaClosed),
                (int.MaxValue, ComplianceLocationErrors.LocationNotFound)
            }));
        });
    }

    // ------------------------------------------------------------------ the routes

    [Test]
    public async Task Close_Controller_LiveControlsKeep409_OtherRefusalsAnswer200()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        await SeedLinkAsync(stable);
        var localization = KeyLocalization();
        await using var db = CreateFreshBackendConfigurationDbContext();
        SharedLocationClosingController Controller() => new(Service(db), localization)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var live = Controller();
        var refused = await live.Close(stable, new SharedLocationCloseModel());
        Assert.That(refused.Success, Is.False);
        Assert.That(live.Response.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict), "the dialog asks on the 409");

        await SeedOpenOutbreakAsync(pen);
        var outbreak = Controller();
        refused = await outbreak.Close(pen, null);
        Assert.That(refused.Message, Is.EqualTo(SharedLocationErrors.HasOpenOutbreak));
        Assert.That(outbreak.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK));
    }
}
