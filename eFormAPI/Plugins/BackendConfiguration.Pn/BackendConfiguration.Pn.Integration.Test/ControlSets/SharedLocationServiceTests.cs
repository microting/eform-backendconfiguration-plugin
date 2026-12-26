#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Områder" on shared areas (part 6, p6s1): the whole tree with "Bruges i", ticking closed
/// upward, the untick refusals per module, rename, move and delete in every module, the Halebid lock, and part 3's
/// request shapes on the same routes. The module is on. Every test works on the tenant's own property, which is new
/// for every test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedLocationServiceTests : SharedAreasTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
    }

    // ------------------------------------------------------------------ helpers

    private static SharedLocationService Service(BackendConfigurationPnDbContext db, CloseLinksAtLocation? close = null,
        ITailBitePropertyLock? propertyLock = null) =>
        new(db, new TailBiteAreaGuard(db), propertyLock ?? new TailBitePropertyLock(db), close);

    /// <summary>One request: a context of its own, as a request has.</summary>
    private async Task<T> CallAsync<T>(Func<SharedLocationService, Task<T>> call)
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

    /// <summary>An area with the given live module rows, written as another module or part 3 would.</summary>
    private async Task<int> AreaAsync(int? parentId, string name, PropertyLocationKind kind, params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = PropertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = 1,
            QrCode = modules.Contains(T) ? TailBiteDefaults.NewQrCode() : null
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private async Task<int> RootIdAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await TailBiteAreas.RootAsync(db, PropertyId))!.Id;
    }

    private async Task<int> DefaultRuleIdAsync()
    {
        var root = await RootIdAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.TailBiteRules.Where(x => x.PropertyLocationId == root).Select(x => x.Id).SingleAsync();
    }

    private async Task<List<(LocationModule Module, string? State, int Id)>> RowsAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == areaId)
                .OrderBy(x => x.Module).ToListAsync())
            .Select(x => (x.Module, (string?)x.WorkflowState, x.Id)).ToList();
    }

    private async Task<List<LocationModule>> LiveModulesAsync(int areaId) =>
        (await RowsAsync(areaId)).Where(x => x.State != Removed).Select(x => x.Module).ToList();

    private async Task<PropertyLocation> StoredAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);
    }

    private async Task<List<SharedLocationModel>> TreeAsync()
    {
        var tree = await CallAsync(x => x.GetTreeAsync(PropertyId));
        Assert.That(tree.Success, Is.True, tree.Message);
        return tree.Model;
    }

    private static IEnumerable<SharedLocationModel> Flatten(IEnumerable<SharedLocationModel> nodes) =>
        nodes.SelectMany(x => new[] { x }.Concat(Flatten(x.Children)));

    private async Task<List<TailBiteArea>> HalebidAreasAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await TailBiteAreas.Query(db).Where(x => x.PropertyId == PropertyId).ToListAsync();
    }

    private async Task<int> SeedRolloutAsync()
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
        return rollout.Id;
    }

    private int _nextTemplateId;

    private async Task<int> SeedLinkAsync(int areaId, ControlState state = ControlState.Running)
    {
        var rollout = await SeedRolloutAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = new ControlTaskLink
        {
            ControlRolloutId = rollout, PropertyId = PropertyId, ControlTemplateId = ++_nextTemplateId, PropertyLocationId = areaId,
            LocationKey = areaId, Part = ControlTaskPart.Main, Generation = 1, State = state, WrittenName = "Kontrol",
            LastChange = ControlChange.New, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await link.Create(db);
        return link.Id;
    }

    /// <summary>What Halebid can point at on an area: a rule, an open outbreak, a pig count or a (cancelled) registration.</summary>
    private async Task SeedHalebidPointerAsync(string pointer, int areaId)
    {
        var ruleId = pointer == "open outbreak" ? await DefaultRuleIdAsync() : 0;
        await using var db = CreateFreshBackendConfigurationDbContext();
        var now = DateTime.UtcNow;
        switch (pointer)
        {
            case "tailbite rule":
                await new TailBiteRule { PropertyLocationId = areaId, MinBittenPigs = 2, WindowDays = 7, CountDepth = 2 }
                    .Create(db);
                break;
            case "open outbreak":
                await new TailBiteOutbreak
                {
                    PropertyId = PropertyId, PropertyLocationId = areaId, RuleId = ruleId, RuleVersion = 1,
                    OpenedAt = now.AddDays(-1), OpenedByRegistrationId = 1
                }.Create(db);
                break;
            case "occupancy":
                await new TailBiteOccupancy
                {
                    PropertyLocationId = areaId, PigCount = 300, Source = TailBiteOccupancySource.Manual, ValidFrom = now.Date
                }.Create(db);
                break;
            case "registration":
                var registration = new TailBiteRegistration
                {
                    PropertyId = PropertyId, SiteId = SiteId, ClientUuid = Guid.NewGuid(), RegisteredAt = now,
                    ReceivedAt = now, EffectiveAt = now, CancelledAt = now, CancelledBySiteId = SiteId,
                    CancelReason = "Forkert sti"
                };
                await registration.Create(db);
                await new TailBiteRegistrationLocation
                {
                    RegistrationId = registration.Id, PropertyLocationId = areaId, MinorCount = 1, SevereCount = 0
                }.Create(db);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(pointer), pointer, null);
        }
    }

    private async Task SeedHalebidManagerAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new PropertyWorker
        {
            PropertyId = PropertyId, WorkerId = SiteId, TailBiteManager = true, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(db);
    }

    private static CloseLinksAtLocation ClosingSpy(Func<BackendConfigurationPnDbContext> context, List<int> calls,
        Action? onCall = null) => async areaId =>
    {
        onCall?.Invoke();
        calls.Add(areaId);
        await using var db = context();
        await db.ControlTaskLinks.Where(x => x.PropertyLocationId == areaId)
            .ExecuteUpdateAsync(x => x.SetProperty(l => l.State, ControlState.Closed));
        return [areaId];
    };

    // ------------------------------------------------------------------ the tree

    [Test]
    public async Task Tree_EveryLiveAreaButRoot_WithModulesAndAllowed()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        var section = await AreaAsync(stable, "Sektion A", PropertyLocationKind.Room, T);
        var chemicals = await AreaAsync(stable, "Kemirum", PropertyLocationKind.Room, LocationModule.Chemicals);
        var workshop = await AreaAsync(null, "Værksted", PropertyLocationKind.Room, C);
        var gone = await AreaAsync(null, "Gammel", PropertyLocationKind.Room, C);
        await CallAsync(x => x.DeleteAsync(gone, false));
        await SeedLinkAsync(workshop);
        await SeedLinkAsync(workshop, ControlState.Closed);

        var tree = await TreeAsync();

        Assert.That(tree.Select(x => x.Name), Is.EqualTo(new[] { "Stald 1", "Værksted" }), "no root, no removed area");
        var all = Flatten(tree).ToDictionary(x => x.Id);
        Assert.That(all.Keys, Is.EquivalentTo(new[] { stable, section, chemicals, workshop }));
        Assert.Multiple(() =>
        {
            Assert.That(all[stable].Children.Select(x => x.Id), Is.EquivalentTo(new[] { section, chemicals }));
            Assert.That(all[stable].Modules, Is.EqualTo(new[] { C, T }));
            Assert.That(all[stable].AllowedModules, Is.EqualTo(new[] { C, T, LocationModule.Chemicals }));
            Assert.That(all[section].Modules, Is.EqualTo(new[] { T }));
            Assert.That(all[section].AllowedModules, Is.EqualTo(new[] { C, T, LocationModule.Chemicals }), "what the parent uses, and Kemi");
            Assert.That(all[chemicals].Modules, Is.EqualTo(new[] { LocationModule.Chemicals }));
            Assert.That(all[chemicals].AllowedModules, Is.EqualTo(new[] { C, T, LocationModule.Chemicals }),
                "its own row is listed although the property does not offer Kemi");
            Assert.That(all[workshop].ParentId, Is.Null);
            Assert.That(all[workshop].Kind, Is.EqualTo(PropertyLocationKind.Room));
            Assert.That(all[workshop].LiveControlCount, Is.EqualTo(1), "a closed control is not live");
            Assert.That(all[stable].LiveControlCount, Is.Zero);
        });
    }

    [Test]
    public async Task Tree_HidesHalebidWithoutTailBiteProperty()
    {
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);

        var without = Flatten(await TreeAsync()).ToList();
        await SeedHalebidPropertyAsync(PropertyId);
        var with = Flatten(await TreeAsync()).ToList();
        await SetSwitchStateAsync("sharedOnModuleOn");
        var switchedOn = Flatten(await TreeAsync()).ToList();

        Assert.That(without.Select(x => x.AllowedModules), Is.All.EqualTo(new[] { C, LocationModule.Chemicals }), "no Halebid on the property");
        Assert.That(with.Select(x => x.AllowedModules), Is.EqualTo(new[] { new[] { C, T, LocationModule.Chemicals }, new[] { C, LocationModule.Chemicals } }),
            "the room only what its stable uses");
        Assert.That(switchedOn.Select(x => x.Name), Is.EqualTo(with.Select(x => x.Name)), "the root stays hidden");
        Assert.That(switchedOn.Single(x => x.Id == stable).AllowedModules,
            Is.EqualTo(new[] { C, T, LocationModule.Chemicals, LocationModule.Adhoc, LocationModule.TankTasks }), "6c's switch, never on in 6a");
        Assert.That(switchedOn.Single(x => x.Id != stable).AllowedModules, Is.EqualTo(new[] { C, LocationModule.Chemicals }), "closed upward; Kemi is exempt");
    }

    // ------------------------------------------------------------------ create

    [Test]
    public async Task Create_DefaultModules_FromParent_TopIsCompliance()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var top = (await CallAsync(x => x.CreateAsync(PropertyId,
            new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald 1" }))).Model;
        var shared = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, C, T);

        var underCompliance = (await CallAsync(x => x.CreateAsync(PropertyId,
            new SharedLocationCreateModel { ParentId = top, Kind = PropertyLocationKind.Room, Name = "Rum" }))).Model;
        var underShared = (await CallAsync(x => x.CreateAsync(PropertyId,
            new SharedLocationCreateModel { ParentId = shared, Kind = PropertyLocationKind.Room, Name = "Sti 1" }))).Model;
        var chosen = (await CallAsync(x => x.CreateAsync(PropertyId,
            new SharedLocationCreateModel { ParentId = shared, Kind = PropertyLocationKind.Room, Name = "Sti 2", Modules = [T] })))
            .Model;

        Assert.That(await LiveModulesAsync(top), Is.EqualTo(new[] { C }));
        Assert.That((await StoredAsync(top)).QrCode, Is.Null);
        Assert.That(await LiveModulesAsync(underCompliance), Is.EqualTo(new[] { C }));
        Assert.That(await LiveModulesAsync(underShared), Is.EqualTo(new[] { C, T }));
        Assert.That((await StoredAsync(underShared)).QrCode, Is.Not.Null.And.Not.Empty, "Halebid uses it: a QR code");
        Assert.That(await LiveModulesAsync(chosen), Is.EqualTo(new[] { T }));
        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { ParentId = top, Kind = PropertyLocationKind.Room, Name = "Sti 3", Modules = [T] })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.ModuleNotAllowed)), "closed upward");
        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Kind = PropertyLocationKind.Room, Name = "Tom", Modules = [] })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.NeedsModule)));
        var halebid = (await HalebidAreasAsync()).ToDictionary(x => x.Id);
        Assert.That(halebid[underShared].ParentId, Is.EqualTo(shared));
        Assert.That(halebid.ContainsKey(underCompliance), Is.False);
    }

    [Test]
    public async Task Create_SameNameSibling_AddsRows_ReturnsItsId()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var halebid = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, T);
        var tailBiteRow = (await RowsAsync(halebid)).Single().Id;

        var made = await CallAsync(x => x.CreateAsync(PropertyId,
            new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = " stald 1 " }));

        Assert.That(made.Model, Is.EqualTo(halebid), "the same area, never a duplicate");
        Assert.That((await RowsAsync(halebid)).Select(x => (x.Module, x.State)),
            Is.EqualTo(new[] { (C, (string?)Created), (T, (string?)Created) }));
        Assert.That((await RowsAsync(halebid)).Single(x => x.Module == T).Id, Is.EqualTo(tailBiteRow));
        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "STALD 1" })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.NameTaken)), "it has them all");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.WorkflowState != Removed
                                                               && x.Kind != PropertyLocationKind.PropertyRoot), Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ the root is invisible

    [TestCase("create")]
    [TestCase("update")]
    public async Task Root_AsParent_ParentInvalid(string action)
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var root = await RootIdAsync();
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);

        var answer = action == "create"
            ? await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { ParentId = root, Kind = PropertyLocationKind.Room, Name = "Rum" }))
            : await RefusalAsync(x => x.UpdateAsync(area,
                new PropertyLocationUpdateModel { ParentId = root, Name = "Stald 1", SortOrder = 1 }));

        Assert.That(answer, Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.ParentInvalid)));
        Assert.That((await StoredAsync(area)).ParentId, Is.Null);
    }

    [TestCase("update")]
    [TestCase("setModules")]
    [TestCase("delete")]
    public async Task Root_ById_LocationNotFound(string action)
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var root = await RootIdAsync();
        var before = await RowsAsync(root);

        var answer = action switch
        {
            "update" => await RefusalAsync(x => x.UpdateAsync(root, new PropertyLocationUpdateModel { Name = "Ny", SortOrder = 1 })),
            "setModules" => await RefusalAsync(x => x.SetModulesAsync(root, new SharedLocationModulesModel { Modules = [C, T] })),
            _ => await RefusalAsync(x => x.DeleteAsync(root, true))
        };

        Assert.That(answer, Is.EqualTo(Answer(StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)));
        var stored = await StoredAsync(root);
        Assert.That((stored.WorkflowState, stored.Kind), Is.EqualTo(((string?)Created, PropertyLocationKind.PropertyRoot)));
        Assert.That(await RowsAsync(root), Is.EqualTo(before));
    }

    // ------------------------------------------------------------------ set modules

    [Test]
    public async Task SetModules_UntickThenTick_OneRow()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        var row = (await RowsAsync(area)).Single(x => x.Module == T).Id;

        await CallAsync(x => x.SetModulesAsync(area, new SharedLocationModulesModel { Modules = [C] }));
        Assert.That((await RowsAsync(area)).Single(x => x.Module == T).State, Is.EqualTo(Removed));
        Assert.That((await HalebidAreasAsync()).Single(x => x.Id == area).WorkflowState, Is.EqualTo(Removed),
            "gone from Halebid");
        await CallAsync(x => x.SetModulesAsync(area, new SharedLocationModulesModel { Modules = [T, C, T] }));

        var rows = (await RowsAsync(area)).Where(x => x.Module == T).ToList();
        Assert.That(rows.Select(x => (x.Id, x.State)), Is.EqualTo(new[] { (row, (string?)Created) }),
            "the removed row is revived, never inserted again");
        Assert.That((await StoredAsync(area)).WorkflowState, Is.EqualTo(Created));
    }

    [TestCase("conflict", StatusCodes.Status409Conflict, SharedLocationErrors.ChangedRefresh)]
    [TestCase("not found", StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)]
    public async Task Write_LockRefusal_AnswersAsTheScreen(string refusal, int status, string key)
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        Exception thrown = refusal == "conflict"
            ? new TailBiteConflictException("The change may have been saved; refresh and check before retrying.")
            : new TailBiteNotFoundException("Tail-biting is not set up on this property.");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, propertyLock: new RefusingLock(thrown));

        ComplianceRequestException? answer = null;
        try
        {
            await service.SetModulesAsync(area, new SharedLocationModulesModel { Modules = [C] });
        }
        catch (ComplianceRequestException e)
        {
            answer = e;
        }

        Assert.That(answer, Is.Not.Null, "the lock's refusal is not a 500");
        Assert.That(answer!.StatusCode, Is.EqualTo(status));
        Assert.That(answer.ErrorKeys, Is.EqualTo(new[] { key }));
    }

    [TestCase("compliance live link")]
    [TestCase("tailbite rule")]
    [TestCase("open outbreak")]
    [TestCase("occupancy")]
    [TestCase("registration")]
    [TestCase("kept below")]
    [TestCase("empty list")]
    [TestCase("not allowed")]
    public async Task SetModules_UntickRefused(string why)
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        LocationModule[] belowModules = why switch
        {
            "kept below" => [C, T],
            "compliance live link" => [T],
            _ => [C]
        };
        var below = await AreaAsync(area, "Sektion A", PropertyLocationKind.Room, belowModules);
        List<LocationModule> wanted = [C];
        var target = area;
        (int, IReadOnlyList<string>) expected = Answer(StatusCodes.Status409Conflict, SharedLocationErrors.ModuleInUse);
        switch (why)
        {
            case "compliance live link":
                await SeedLinkAsync(area);
                wanted = [T];
                break;
            case "kept below":
                expected = Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.ModuleKeptBelow);
                break;
            case "empty list":
                wanted = [];
                expected = Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.NeedsModule);
                break;
            case "not allowed":
                // Halebid is ticked top-down: the parent first.
                await CallAsync(x => x.SetModulesAsync(area, new SharedLocationModulesModel { Modules = [C] }));
                target = below;
                wanted = [C, T];
                expected = Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.ModuleNotAllowed);
                break;
            default:
                await SeedHalebidPointerAsync(why, area);
                break;
        }

        var before = await RowsAsync(target);

        var answer = await RefusalAsync(x => x.SetModulesAsync(target, new SharedLocationModulesModel { Modules = wanted }));

        Assert.That(answer, Is.EqualTo(expected));
        Assert.That(await RowsAsync(target), Is.EqualTo(before), "nothing changed");
    }

    [Test]
    public async Task SetModules_TickTailBite_AssignsQr()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        Assert.That((await StoredAsync(stable)).QrCode, Is.Null);

        await CallAsync(x => x.SetModulesAsync(stable, new SharedLocationModulesModel { Modules = [C, T] }));
        await CallAsync(x => x.SetModulesAsync(room, new SharedLocationModulesModel { Modules = [C, T] }));

        var qrCodes = new[] { (await StoredAsync(stable)).QrCode, (await StoredAsync(room)).QrCode };
        Assert.That(qrCodes, Is.All.Not.Null.And.All.Not.Empty);
        Assert.That(qrCodes.Distinct().Count(), Is.EqualTo(2));
        var halebid = (await HalebidAreasAsync()).ToDictionary(x => x.Id);
        Assert.That(halebid[stable].ParentId, Is.EqualTo(await RootIdAsync()), "a top-level area hangs under the root");
        Assert.That(halebid[room].ParentId, Is.EqualTo(stable));
    }

    [Test]
    public async Task SetModules_ParallelWithTailBiteCreate_OneAreaOneRow()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        await SeedHalebidManagerAsync();
        var root = await RootIdAsync();
        for (var i = 1; i <= 5; i++)
        {
            var name = $"Stald {i}";
            var area = await AreaAsync(null, name, PropertyLocationKind.Stable, C);
            await using var halebidDb = CreateFreshBackendConfigurationDbContext();
            var tick = CallAsync(x => x.SetModulesAsync(area, new SharedLocationModulesModel { Modules = [C, T] }));
            var create = Task.Run(async () =>
            {
                try
                {
                    return await TailBiteSetup(halebidDb).CreateLocationAsync(SiteId, root, name);
                }
                catch (TailBiteValidationException)
                {
                    return area; // "Områder" ticked it first: Halebid already uses the name
                }
            });

            await Task.WhenAll(tick, create);

            Assert.That(await create, Is.EqualTo(area), $"{name}: the same area");
            await using var db = CreateFreshBackendConfigurationDbContext();
            Assert.That(await db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.Name == name), Is.EqualTo(1));
            Assert.That((await RowsAsync(area)).Count(x => x.Module == T), Is.EqualTo(1), $"{name}: one Halebid row");
            Assert.That(await LiveModulesAsync(area), Is.EqualTo(new[] { C, T }));
        }
    }

    // ------------------------------------------------------------------ update

    [Test]
    public async Task Update_RenameAndMove_EveryModule()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stableA = await AreaAsync(null, "Stald A", PropertyLocationKind.Stable, C, T);
        var stableB = await AreaAsync(null, "Stald B", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stableA, "Sti 1", PropertyLocationKind.Room, C, T);

        var updated = await CallAsync(x => x.UpdateAsync(pen,
            new PropertyLocationUpdateModel { ParentId = stableB, Name = " Sti 7 ", SortOrder = 4096 }));

        Assert.That(updated.Success, Is.True, updated.Message);
        var stored = await StoredAsync(pen);
        Assert.That((stored.ParentId, stored.Name, stored.SortOrder), Is.EqualTo(((int?)stableB, "Sti 7", 4096)));
        var halebid = (await HalebidAreasAsync()).Single(x => x.Id == pen);
        Assert.That((halebid.ParentId, halebid.Name), Is.EqualTo(((int?)stableB, "Sti 7")), "Halebid sees the move");
        var tree = Flatten(await TreeAsync()).ToDictionary(x => x.Id);
        Assert.That(tree[stableB].Children.Select(x => x.Name), Is.EqualTo(new[] { "Sti 7" }));
        Assert.That(tree[stableA].Children, Is.Empty);

        // To the top: Halebid hangs it under its root.
        await CallAsync(x => x.UpdateAsync(pen, new PropertyLocationUpdateModel { Name = "Sti 7", SortOrder = 1 }));
        Assert.That((await HalebidAreasAsync()).Single(x => x.Id == pen).ParentId, Is.EqualTo(await RootIdAsync()));
    }

    [Test]
    public async Task Update_MoveOntoTakenName_Refused()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stableA = await AreaAsync(null, "Stald A", PropertyLocationKind.Stable, C, T);
        var stableB = await AreaAsync(null, "Stald B", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stableA, "Sti 1", PropertyLocationKind.Room, C);
        await AreaAsync(stableB, "STI 1 ", PropertyLocationKind.Room, T);

        Assert.That(await RefusalAsync(x => x.UpdateAsync(pen,
                new PropertyLocationUpdateModel { ParentId = stableB, Name = "Sti 1", SortOrder = 1 })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.NameTaken)), "move");
        Assert.That(await RefusalAsync(x => x.UpdateAsync(stableA,
                new PropertyLocationUpdateModel { Name = "stald b", SortOrder = 1 })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.NameTaken)), "rename");
        Assert.That(await RefusalAsync(x => x.UpdateAsync(stableA,
                new PropertyLocationUpdateModel { ParentId = pen, Name = "Stald A", SortOrder = 1 })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.ParentInvalid)), "below itself");
        Assert.That((await StoredAsync(pen)).ParentId, Is.EqualTo(stableA));
    }

    [Test]
    public async Task Update_MoveBreaksTailBiteRule_409()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stableA = await AreaAsync(null, "Stald A", PropertyLocationKind.Stable, C, T);
        var stableB = await AreaAsync(null, "Stald B", PropertyLocationKind.Stable, C, T);
        var sectionB = await AreaAsync(stableB, "Sektion B", PropertyLocationKind.Room, C, T);
        var pen = await AreaAsync(stableA, "Sti 1", PropertyLocationKind.Room, C, T);
        // root 0, Stald A 1, Sti 1 2: the rule sums at its own pen; under Sektion B the pen would be at depth 3.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new TailBiteRule { PropertyLocationId = pen, MinBittenPigs = 2, WindowDays = 7, CountDepth = 2 }.Create(db);
        }

        Assert.That(await RefusalAsync(x => x.UpdateAsync(pen,
                new PropertyLocationUpdateModel { ParentId = sectionB, Name = "Sti 1", SortOrder = 1 })),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, SharedLocationErrors.MoveBreaksTailBiteRule)));
        Assert.That((await StoredAsync(pen)).ParentId, Is.EqualTo(stableA));

        // The same depth is fine.
        await CallAsync(x => x.UpdateAsync(pen, new PropertyLocationUpdateModel { ParentId = stableB, Name = "Sti 1", SortOrder = 1 }));
        Assert.That((await StoredAsync(pen)).ParentId, Is.EqualTo(stableB));
    }

    [Test]
    public async Task Update_ParentLacksModule_400()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var halebidStable = await AreaAsync(null, "Stald A", PropertyLocationKind.Stable, C, T);
        var complianceStable = await AreaAsync(null, "Stald B", PropertyLocationKind.Stable, C);
        var section = await AreaAsync(halebidStable, "Sektion", PropertyLocationKind.Room, C);
        await AreaAsync(section, "Sti 1", PropertyLocationKind.Room, T);

        Assert.That(await RefusalAsync(x => x.UpdateAsync(section,
                new PropertyLocationUpdateModel { ParentId = complianceStable, Name = "Sektion", SortOrder = 1 })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.ParentLacksModule)),
            "a pen below the section uses Halebid");
        Assert.That((await StoredAsync(section)).ParentId, Is.EqualTo(halebidStable));
    }

    // ------------------------------------------------------------------ delete

    [Test]
    public async Task Delete_LiveControls_409ThenClose()
    {
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        var room = await AreaAsync(stable, "Rum", PropertyLocationKind.Room, C);
        await SeedLinkAsync(room);
        var calls = new List<int>();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));
        var refused = await RefusalAsync(_ => service.DeleteAsync(stable, false));
        Assert.That(refused, Is.EqualTo(Answer(StatusCodes.Status409Conflict, ComplianceLocationErrors.HasLiveControls)));
        Assert.That(calls, Is.Empty);
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Created));

        var deleted = await service.DeleteAsync(stable, true);

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(calls, Is.EqualTo(new[] { room }));
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await StoredAsync(room)).WorkflowState, Is.EqualTo(Removed));
    }

    [Test]
    public async Task Delete_ClosesLinksOutsideTheLock()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        await SeedLinkAsync(stable);
        var events = new List<string>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var watched = new WatchedLock(new TailBitePropertyLock(db), events);
        var calls = new List<int>();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls, () =>
        {
            Assert.That(db.Database.CurrentTransaction, Is.Null, "no transaction is open while controls close");
            events.Add(watched.Held ? "close inside the lock" : "close");
        }), watched);

        await service.DeleteAsync(stable, true);

        Assert.That(events, Is.EqualTo(new[] { "close", "locked" }));
        Assert.That(calls, Is.EqualTo(new[] { stable }));
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Removed));
    }

    [Test]
    public async Task Delete_OpenOutbreak_409()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        await SeedHalebidPointerAsync("open outbreak", pen);
        await SeedLinkAsync(stable);
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));

        Assert.That(await RefusalAsync(_ => service.DeleteAsync(stable, true)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, SharedLocationErrors.HasOpenOutbreak)));
        Assert.That(calls, Is.Empty, "no control is closed for a delete that is refused");
        Assert.That(await RefusalAsync(x => x.DeleteAsync(pen, false)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, SharedLocationErrors.HasOpenOutbreak)), "no live controls");
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Created));
        Assert.That(await LiveModulesAsync(pen), Is.EqualTo(new[] { C, T }));
    }

    [Test]
    public async Task Delete_RemovesEveryRowAndArea_RulesGone()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var section = await AreaAsync(stable, "Sektion", PropertyLocationKind.Room, T);
        var pen = await AreaAsync(section, "Sti 1", PropertyLocationKind.Room, T);
        var store = await AreaAsync(stable, "Lager", PropertyLocationKind.Room, C);
        await SeedHalebidPointerAsync("tailbite rule", section);
        await SeedHalebidPointerAsync("registration", pen);
        await SeedHalebidPointerAsync("occupancy", pen);

        var deleted = await CallAsync(x => x.DeleteAsync(stable, false));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        foreach (var id in new[] { stable, section, pen, store })
        {
            Assert.That((await StoredAsync(id)).WorkflowState, Is.EqualTo(Removed), $"area {id}");
            Assert.That((await RowsAsync(id)).Select(x => x.State), Is.All.EqualTo(Removed), $"rows of {id}");
        }

        var root = await RootIdAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.TailBiteRules.Where(x => x.PropertyLocationId == section).Select(x => x.WorkflowState).SingleAsync(),
            Is.EqualTo(Removed));
        Assert.That(await db.TailBiteRules.CountAsync(x => x.PropertyLocationId == root && x.WorkflowState != Removed),
            Is.EqualTo(1), "the root's default rule stays");
        Assert.That(await db.TailBiteRegistrationLocations.Where(x => x.PropertyLocationId == pen).Select(x => x.WorkflowState)
            .SingleAsync(), Is.Not.EqualTo(Removed), "a registration is history and keeps its area");
        var halebid = (await HalebidAreasAsync()).ToDictionary(x => x.Id);
        Assert.That(new[] { stable, section, pen }.Select(x => halebid[x].WorkflowState), Is.All.EqualTo(Removed));
        Assert.That((halebid[pen].ParentId, halebid[section].ParentId), Is.EqualTo(((int?)section, (int?)stable)),
            "the history keeps its path");
        Assert.That(Flatten(await TreeAsync()), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Delete_ControlLinkedBelowMeanwhile_409_NoLiveControlOnARemovedArea(bool halebid)
    {
        if (halebid)
        {
            await SeedHalebidPropertyAsync(PropertyId);
        }

        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C);
        await SeedLinkAsync(stable);
        int? child = null;
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        // The close runs between the delete's two reads: a child with a control, made there once, is what a
        // concurrent "Områder" create and a rollout do.
        CloseLinksAtLocation close = async areaId =>
        {
            calls.Add(areaId);
            await using (var closing = CreateFreshBackendConfigurationDbContext())
            {
                await closing.ControlTaskLinks.Where(x => x.PropertyLocationId == areaId)
                    .ExecuteUpdateAsync(x => x.SetProperty(l => l.State, ControlState.Closed));
            }

            if (child is null)
            {
                child = await AreaAsync(stable, "Nyt rum", PropertyLocationKind.Room, C);
                await SeedLinkAsync(child.Value);
            }

            return [areaId];
        };
        var service = Service(db, close);

        Assert.That(await RefusalAsync(_ => service.DeleteAsync(stable, true)),
            Is.EqualTo(Answer(StatusCodes.Status409Conflict, ComplianceLocationErrors.HasLiveControls)));
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Created));
        Assert.That((await StoredAsync(child!.Value)).WorkflowState, Is.EqualTo(Created), "nothing is removed");
        Assert.That(await LiveModulesAsync(child.Value), Is.EqualTo(new[] { C }));

        // Asked again, the new control is closed with the rest and the delete goes through.
        var deleted = await service.DeleteAsync(stable, true);

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(calls, Is.EqualTo(new[] { stable, child.Value }));
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await StoredAsync(child.Value)).WorkflowState, Is.EqualTo(Removed));
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.ControlTaskLinks.AnyAsync(x => x.PropertyLocationId == child && x.State != ControlState.Closed),
            Is.False, "no live control is left on a removed area");
    }

    [Test]
    public async Task Delete_LiveControlsAndLiveHalebidRule_ClosesAndDeletes_No409()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        await SeedHalebidPointerAsync("tailbite rule", stable);
        await SeedLinkAsync(stable);
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));

        var deleted = await service.DeleteAsync(stable, true);

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(calls, Is.EqualTo(new[] { stable }));
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Removed),
            "a live Halebid rule goes with the area; it does not refuse the delete after the controls closed");
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.TailBiteRules.Where(x => x.PropertyLocationId == stable).Select(x => x.WorkflowState)
            .SingleAsync(), Is.EqualTo(Removed));
    }

    [Test]
    public async Task SetModules_Refusal_AnswersHttp200WithTheMessage()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => "msg:" + x.Arg<string>());
        await using var db = CreateFreshBackendConfigurationDbContext();
        var controller = new SharedLocationsController(Service(db), localization)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var refused = await controller.SetModules(area, new SharedLocationModulesModel { Modules = [] });

        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.Not.Empty);
        Assert.That(controller.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK),
            "the host drops the body of a 400 or 409");
    }

    [Test]
    public async Task Delete_OpenOutbreak_Controller_AnswersHttp200WithTheMessage()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, C, T);
        var pen = await AreaAsync(stable, "Sti 1", PropertyLocationKind.Room, C, T);
        await SeedHalebidPointerAsync("open outbreak", pen);
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => "msg:" + x.Arg<string>());
        await using var db = CreateFreshBackendConfigurationDbContext();
        var controller = new ComplianceLocationsController(Substitute.For<IComplianceLocationService>(), localization)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var refused = await controller.Delete(stable, true, Service(db));

        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.EqualTo("msg:" + SharedLocationErrors.HasOpenOutbreak));
        Assert.That(controller.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK),
            "the host drops the body of a 409 and re-sends a DELETE");
        Assert.That((await StoredAsync(stable)).WorkflowState, Is.EqualTo(Created));
    }

    // ------------------------------------------------------------------ part 3's request shapes

    [Test]
    public async Task Routes_PartThreeShapes_StillAccepted()
    {
        var calls = new List<int>();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var shared = Service(db, ClosingSpy(CreateFreshBackendConfigurationDbContext, calls));
        var controller = new ComplianceLocationsController(Substitute.For<IComplianceLocationService>(),
            Substitute.For<IBackendConfigurationLocalizationService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // zn/compliance-sets.spec.ts posts {parentId, kind, name}.
        var body = JsonSerializer.Deserialize<SharedLocationCreateModel>(
            """{"parentId":null,"kind":1,"name":"Stald"}""", web)!;
        Assert.That(body.Modules, Is.Null);
        var made = await controller.Create(PropertyId, body, shared);
        Assert.That(made.Success, Is.True, made.Message);
        var room = await controller.Create(PropertyId, JsonSerializer.Deserialize<SharedLocationCreateModel>(
            $$"""{"parentId":{{made.Model}},"kind":2,"name":"Rum"}""", web), shared);
        Assert.That(room.Success, Is.True, room.Message);
        Assert.That(await LiveModulesAsync(room.Model), Is.EqualTo(new[] { C }));

        // The tree's JSON keeps every field part 3's had.
        var tree = await controller.GetTree(PropertyId, shared);
        var node = JsonSerializer.SerializeToElement(tree.Model.Single(), web);
        var partThree = JsonSerializer.SerializeToElement(new PropertyLocationModel(), web);
        Assert.That(partThree.EnumerateObject().Select(x => x.Name),
            Is.SubsetOf(node.EnumerateObject().Select(x => x.Name)));
        Assert.That(node.GetProperty("children")[0].GetProperty("name").GetString(), Is.EqualTo("Rum"));

        var renamed = await controller.Update(room.Model,
            JsonSerializer.Deserialize<PropertyLocationUpdateModel>(
                $$"""{"parentId":{{made.Model}},"name":"Mælkerum","sortOrder":2048}""", web), shared);
        Assert.That(renamed.Success, Is.True, renamed.Message);

        await SeedLinkAsync(room.Model);
        var refused = await controller.Delete(made.Model, false, shared);
        Assert.That(refused.Success, Is.False);
        Assert.That(controller.Response.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
        var deleted = await controller.Delete(made.Model, true, shared);
        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(calls, Is.EqualTo(new[] { room.Model }));
        Assert.That((await StoredAsync(room.Model)).WorkflowState, Is.EqualTo(Removed));
    }

    /// <summary>Halebid's property lock refusing every write, as when a commit may have landed or the setup is gone.</summary>
    private sealed class RefusingLock(Exception refusal) : ITailBitePropertyLock
    {
        public Task<T> RunLockedAsync<T>(int propertyId, Func<Task<T>> work) => Task.FromException<T>(refusal);

        public Task RunLockedAsync(int propertyId, Func<Task> work) => Task.FromException(refusal);
    }

    /// <summary>Halebid's property lock, telling the test whether its work is running.</summary>
    private sealed class WatchedLock(ITailBitePropertyLock inner, List<string> events) : ITailBitePropertyLock
    {
        public bool Held { get; private set; }

        public Task<T> RunLockedAsync<T>(int propertyId, Func<Task<T>> work) =>
            inner.RunLockedAsync(propertyId, async () =>
            {
                Held = true;
                events.Add("locked");
                try
                {
                    return await work();
                }
                finally
                {
                    Held = false;
                }
            });

        public Task RunLockedAsync(int propertyId, Func<Task> work) =>
            RunLockedAsync(propertyId, async () =>
            {
                await work();
                return true;
            });
    }

    // ------------------------------------------------------------------ R2: "+ / − ‹modul›" on several areas

    private Task<SharedLocationBulkModulesResult> BulkAsync(LocationModule module, bool enabled, params int[] ids) =>
        CallAsync(x => x.SetModuleOnManyAsync(PropertyId, new SharedLocationBulkModulesModel
        {
            LocationIds = ids.ToList(), Module = module, Enabled = enabled
        }));

    [Test]
    public async Task Bulk_TickSubtree_ParentsFirst()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        var section = await AreaAsync(stable, "Sektion A", PropertyLocationKind.Room, C);
        var pen = await AreaAsync(section, "Sti 1", PropertyLocationKind.Room, C);

        var result = await BulkAsync(T, true, pen, section, stable);

        Assert.Multiple(() =>
        {
            Assert.That(result.Changed, Is.EqualTo(new[] { stable, section, pen }));
            Assert.That(result.Unchanged, Is.Empty);
            Assert.That(result.Refused, Is.Empty);
        });
        foreach (var area in new[] { stable, section, pen })
        {
            Assert.That(await LiveModulesAsync(area), Is.EqualTo(new[] { C, T }));
        }
    }

    [Test]
    public async Task Bulk_UntickSubtree_ChildrenFirst()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        var section = await AreaAsync(stable, "Sektion A", PropertyLocationKind.Room, C, T);

        var result = await BulkAsync(T, false, stable, section);

        Assert.That(result.Changed, Is.EqualTo(new[] { section, stable }));
        Assert.That(result.Refused, Is.Empty);
        Assert.That(await LiveModulesAsync(stable), Is.EqualTo(new[] { C }));
        Assert.That(await LiveModulesAsync(section), Is.EqualTo(new[] { C }));
    }

    [Test]
    public async Task Bulk_RefusedRowsAreNamed_TheOthersAreWritten()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var linked = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C, T);
        await SeedLinkAsync(linked);
        var free = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, C, T);
        var onlyCompliance = await AreaAsync(null, "Stald 3", PropertyLocationKind.Stable, C);
        var without = await AreaAsync(null, "Stald 4", PropertyLocationKind.Stable, T);
        var other = await SeedPropertyAsync("Bulkgården");
        int foreign;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var area = new PropertyLocation
            {
                PropertyId = other, Kind = PropertyLocationKind.Stable, Name = "Fremmed", SortOrder = 1
            };
            await area.Create(db);
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = C }.Create(db);
            foreign = area.Id;
        }

        var before = await RowsAsync(linked);

        var result = await BulkAsync(C, false, linked, free, onlyCompliance, without, foreign, int.MaxValue);

        Assert.Multiple(() =>
        {
            Assert.That(result.Changed, Is.EqualTo(new[] { free }));
            Assert.That(result.Unchanged, Is.EqualTo(new[] { without }));
            Assert.That(result.Refused.Select(x => (x.LocationId, x.Reason)), Is.EquivalentTo(new[]
            {
                (linked, SharedLocationErrors.ModuleInUse),
                (onlyCompliance, SharedLocationErrors.NeedsModule),
                (foreign, ComplianceLocationErrors.LocationNotFound),
                (int.MaxValue, ComplianceLocationErrors.LocationNotFound)
            }));
        });
        Assert.That(await RowsAsync(linked), Is.EqualTo(before), "a refused area is left as it was");
        Assert.That(await LiveModulesAsync(free), Is.EqualTo(new[] { T }));
        Assert.That(await LiveModulesAsync(foreign), Is.EqualTo(new[] { C }), "another property's area is not touched");
    }

    [Test]
    public async Task Bulk_TickBelowAParentWithout_ModuleNotAllowed()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        var section = await AreaAsync(stable, "Sektion A", PropertyLocationKind.Room, C);

        var result = await BulkAsync(T, true, section);

        Assert.That(result.Refused.Select(x => (x.LocationId, x.Reason)),
            Is.EqualTo(new[] { (section, SharedLocationErrors.ModuleNotAllowed) }));
        Assert.That(await LiveModulesAsync(section), Is.EqualTo(new[] { C }));
    }

    [Test]
    public async Task Bulk_PropertyNotLive_NotFound()
    {
        var answer = await RefusalAsync(x => x.SetModuleOnManyAsync(int.MaxValue, new SharedLocationBulkModulesModel
        {
            LocationIds = [1], Module = C, Enabled = true
        }));

        Assert.That(answer, Is.EqualTo(Answer(StatusCodes.Status404NotFound, ComplianceLocationErrors.PropertyNotFound)));
    }

    [Test]
    public async Task Bulk_Controller_LocalizesEachRefusal()
    {
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, C);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var controller = new SharedLocationsController(Service(db), PrefixedLocalization())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var answer = await controller.SetModuleOnMany(PropertyId, new SharedLocationBulkModulesModel
        {
            LocationIds = [area], Module = C, Enabled = false
        });

        Assert.That(answer.Success, Is.True, answer.Message);
        Assert.That(answer.Model.Refused.Single().Message, Is.EqualTo("text:" + SharedLocationErrors.NeedsModule));
    }

    private static IBackendConfigurationLocalizationService PrefixedLocalization()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => "text:" + x.ArgAt<string>(0));
        return localization;
    }
}
