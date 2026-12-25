#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The customer's area types (spec §1, §2): the name key, the colour and default rules, "Afslut", delete and the
/// property count. A change to a type never writes an area or its module rows. The module is on.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AreaTypeServiceTests : AreaTypesTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>One request: a context of its own, as a request has.</summary>
    private async Task<TResult> CallAsync<TResult>(Func<AreaTypeService, Task<TResult>> call, int userId = 42)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(NewAreaTypeService(db, userId));
    }

    private async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<AreaTypeService, Task> call)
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

    private async Task<int> CreateAsync(string name, PropertyLocationKind kind = PropertyLocationKind.Stable,
        string? color = null, params LocationModule[] modules)
    {
        var made = await CallAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = kind, Color = color, Modules = modules.ToList()
        }));
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task<List<AreaTypeModel>> IndexAsync()
    {
        var index = await CallAsync(x => x.IndexAsync());
        Assert.That(index.Success, Is.True, index.Message);
        return index.Model;
    }

    /// <summary>An area of the type, written as "Områder" would, with the given module rows.</summary>
    private async Task<int> AreaAsync(int propertyId, int? typeId, string name, bool removed = false,
        PropertyLocationKind kind = PropertyLocationKind.Stable, params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, Kind = kind, Name = name, SortOrder = 1, AreaTypeId = typeId
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        if (removed)
        {
            await area.Delete(db);
        }

        return area.Id;
    }

    private async Task<AreaType> TypeRowAsync(int id)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaTypes.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private async Task<List<(LocationModule Module, string? State, int Id)>> TypeModuleRowsAsync(int typeId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.AreaTypeModules.AsNoTracking().Where(x => x.AreaTypeId == typeId).OrderBy(x => x.Id)
            .ToListAsync()).Select(x => (x.Module, x.WorkflowState, x.Id)).ToList();
    }

    /// <summary>The area's row and its module rows, as text, to show that nothing on it changed.</summary>
    private async Task<string> AreaSnapshotAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);
        var modules = await db.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == areaId)
            .OrderBy(x => x.Id).Select(x => $"{x.Id}:{x.Module}:{x.WorkflowState}:{x.Version}").ToListAsync();
        var versions = await db.PropertyLocationVersions.CountAsync(x => x.PropertyLocationId == areaId);
        var moduleVersions = await db.PropertyLocationModuleVersions.CountAsync(x =>
            db.PropertyLocationModules.Any(m => m.Id == x.PropertyLocationModuleId && m.PropertyLocationId == areaId));
        return $"{area.Name}|{area.Kind}|{area.AreaTypeId}|{area.Version}|{area.WorkflowState}|{area.UpdatedAt:O}|"
               + $"{string.Join(",", modules)}|{versions}|{moduleVersions}";
    }

    // ------------------------------------------------------------------ create

    [Test]
    public async Task Create_Stable_WithColourAndDefaults_ReturnsId_AndIndexListsIt()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, "#D04D4D", T, C);

        var index = await IndexAsync();
        Assert.That(index, Has.Count.EqualTo(1));
        var type = index.Single();
        Assert.Multiple(() =>
        {
            Assert.That(type.Id, Is.EqualTo(id));
            Assert.That(type.Name, Is.EqualTo("Farestald"));
            Assert.That(type.Kind, Is.EqualTo(PropertyLocationKind.Stable));
            Assert.That(type.Color, Is.EqualTo("#d04d4d"));
            Assert.That(type.SortOrder, Is.EqualTo(1024));
            Assert.That(type.Modules, Is.EqualTo(new[] { C, T }));
            Assert.That(type.ClosedAt, Is.Null);
            Assert.That(type.PropertyCount, Is.EqualTo(0));
        });
        var row = await TypeRowAsync(id);
        Assert.That(row.NameKey, Is.EqualTo("farestald"));
    }

    [Test]
    public async Task Create_SecondOfKind_SortsAfter_IndexOrderedByKindThenSortOrder()
    {
        await CreateAsync("Rum", PropertyLocationKind.Room);
        await CreateAsync("Stald B");
        await CreateAsync("Stald A");
        await CreateAsync("Gård", PropertyLocationKind.Outdoor);

        var index = await IndexAsync();
        Assert.That(index.Select(x => (x.Name, x.SortOrder)), Is.EqualTo(new[]
        {
            ("Stald B", 1024), ("Stald A", 2048), ("Rum", 1024), ("Gård", 1024)
        }));
    }

    [TestCase("Fare stald")]
    [TestCase("FARESTALD")]
    [TestCase("Fare-stald ")]
    public async Task Create_NameKeyCollides_Cases(string name)
    {
        await CreateAsync("Farestald");

        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = PropertyLocationKind.Room
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
        Assert.That(await CountRowsAsync("AreaTypes"), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_ClosedTypeKeepsItsName()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.CloseAsync(id));

        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Fare stald", Kind = PropertyLocationKind.Stable
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
    }

    [Test]
    public async Task Create_AfterDelete_NameFree()
    {
        var id = await CreateAsync("Farestald");
        var deleted = await CallAsync(x => x.DeleteAsync(id));
        Assert.That(deleted.Success, Is.True, deleted.Message);

        var again = await CreateAsync("Farestald");

        Assert.That(again, Is.Not.EqualTo(id));
        Assert.That((await IndexAsync()).Select(x => x.Id), Is.EqualTo(new[] { again }));
        Assert.That(await CountRowsAsync("AreaTypes"), Is.EqualTo(2));
    }

    [Test]
    public async Task Create_Parallel_SameKey_OneRowOneRefusal()
    {
        for (var round = 0; round < 5; round++)
        {
            await ForgetAreaTypes();
            async Task<object> Attempt(string name)
            {
                try
                {
                    return await CallAsync(x => x.CreateAsync(new AreaTypeCreateModel
                    {
                        Name = name, Kind = PropertyLocationKind.Stable, Modules = [C]
                    }));
                }
                catch (ComplianceRequestException e)
                {
                    return e;
                }
            }

            var answers = await Task.WhenAll(Attempt("Farestald"), Attempt("Fare stald"));

            var refusals = answers.OfType<ComplianceRequestException>().ToList();
            Assert.Multiple(() =>
            {
                Assert.That(answers.OfType<Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationDataResult<int>>()
                    .Count(x => x.Success), Is.EqualTo(1), $"round {round}: one create succeeds");
                Assert.That(refusals, Has.Count.EqualTo(1), $"round {round}: one is refused");
                Assert.That(refusals.Single().ErrorKeys, Is.EqualTo(new[] { AreaTypeErrors.NameTaken }));
            });
            Assert.That(await CountRowsAsync("AreaTypes"), Is.EqualTo(1));
            Assert.That(await CountRowsAsync("AreaTypeModules"), Is.EqualTo(1));
        }
    }

    /// <summary>The brief's order: a name that is taken wins over a wrong colour and a module the kind may not carry.</summary>
    [Test]
    public async Task Create_NameTakenWithBadColourAndModule_NameTaken()
    {
        await CreateAsync("Farestald");

        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Fare stald", Kind = PropertyLocationKind.Room, Color = "#000000", Modules = [T]
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(" - ")]
    public async Task Create_NameInvalid_Cases(string name)
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = PropertyLocationKind.Stable
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameInvalid)));
    }

    [Test]
    public async Task Create_Name251_NameInvalid_250Allowed()
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = new string('a', 251), Kind = PropertyLocationKind.Stable
        }));
        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameInvalid)));

        await CreateAsync(new string('a', 250));
    }

    [Test]
    public async Task Create_TailBiteDefaultOnRoom_ModuleNotAllowed()
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Rum", Kind = PropertyLocationKind.Room, Modules = [C, T]
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.ModuleNotAllowed)));
        Assert.That(await CountRowsAsync("AreaTypes"), Is.EqualTo(0));
    }

    [Test]
    public async Task Create_ChemicalsDefault_ModuleNotAllowed()
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Kemirum", Kind = PropertyLocationKind.Stable, Modules = [LocationModule.Chemicals]
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.ModuleNotAllowed)));
    }

    [Test]
    public async Task Create_ColourOnRoom_ColorInvalid()
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Rum", Kind = PropertyLocationKind.Room, Color = "#d04d4d"
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.ColorInvalid)));
    }

    [Test]
    public async Task Create_PropertyRootKind_KindInvalid()
    {
        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Ejendom", Kind = PropertyLocationKind.PropertyRoot
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, ComplianceLocationErrors.KindInvalid)));
    }

    // ------------------------------------------------------------------ update

    [Test]
    public async Task Rename_ToOwnKeyVariant_Allowed()
    {
        var id = await CreateAsync("Farestald");

        var renamed = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Fare-Stald", SortOrder = 1024
        }));

        Assert.That(renamed.Success, Is.True, renamed.Message);
        var row = await TypeRowAsync(id);
        Assert.That((row.Name, row.NameKey), Is.EqualTo(("Fare-Stald", "farestald")));
    }

    [Test]
    public async Task Rename_ToAnotherTypesKey_NameTaken()
    {
        await CreateAsync("Farestald");
        var id = await CreateAsync("Klimastald");

        var refusal = await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "FARE STALD", SortOrder = 1
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
        Assert.That((await TypeRowAsync(id)).Name, Is.EqualTo("Klimastald"));
    }

    [Test]
    public async Task Rename_ChangesNoAreaName()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C);
        var area = await AreaAsync(PropertyId, id, "Stald 1", modules: C);
        var before = await AreaSnapshotAsync(area);

        var renamed = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Farestalde", Color = "#5BA8FF", SortOrder = 7, Modules = [C, T]
        }));

        Assert.That(renamed.Success, Is.True, renamed.Message);
        Assert.That(await AreaSnapshotAsync(area), Is.EqualTo(before));
        var row = await TypeRowAsync(id);
        Assert.That((row.Name, row.Color, row.SortOrder, row.Kind),
            Is.EqualTo(("Farestalde", "#5ba8ff", 7, PropertyLocationKind.Stable)));
    }

    [Test]
    public async Task Update_UntickThenTickDefault_OneRow_AreasUntouched()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C, T);
        var area = await AreaAsync(PropertyId, id, "Stald 1", modules: [C, T]);
        var before = await AreaSnapshotAsync(area);
        var rowsBefore = await TypeModuleRowsAsync(id);

        var untick = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Farestald", SortOrder = 1024, Modules = [C]
        }));
        Assert.That(untick.Success, Is.True, untick.Message);
        var unticked = await TypeModuleRowsAsync(id);
        var tick = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Farestald", SortOrder = 1024, Modules = [C, T]
        }));
        Assert.That(tick.Success, Is.True, tick.Message);

        var rowsAfter = await TypeModuleRowsAsync(id);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(unticked.Single(x => x.Module == T).State, Is.EqualTo(Removed));
            Assert.That(unticked.Single(x => x.Module == C).State, Is.EqualTo(Created));
            Assert.That(rowsAfter.Select(x => x.Id), Is.EqualTo(rowsBefore.Select(x => x.Id)), "the row is revived");
            Assert.That(rowsAfter.Select(x => (x.Module, x.State)), Is.EqualTo(new[] { (C, (string?)Created), (T, Created) }));
            Assert.That((await IndexAsync()).Single().Modules, Is.EqualTo(new[] { C, T }));
            Assert.That(await AreaSnapshotAsync(area), Is.EqualTo(before));
        });
    }

    [Test]
    public async Task Update_NullModules_Unchanged()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C, T);

        var updated = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel { Name = "Farestald", SortOrder = 1 }));

        Assert.That(updated.Success, Is.True, updated.Message);
        Assert.That((await IndexAsync()).Single().Modules, Is.EqualTo(new[] { C, T }));
    }

    [Test]
    public async Task Update_ColourOnRoomType_ColorInvalid_TailBiteOnRoom_ModuleNotAllowed()
    {
        var id = await CreateAsync("Rum", PropertyLocationKind.Room);

        Assert.That(await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Rum", Color = "#d04d4d"
        })), Is.EqualTo(Answer(400, AreaTypeErrors.ColorInvalid)));
        Assert.That(await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Rum", Modules = [T]
        })), Is.EqualTo(Answer(400, AreaTypeErrors.ModuleNotAllowed)));
    }

    /// <summary>Not found wins over every other refusal: a removed type with an invalid name answers NotFound.</summary>
    [Test]
    public async Task Update_RemovedTypeWithInvalidName_NotFound()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.DeleteAsync(id));

        var refusal = await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = " ", Color = "#000000", Modules = [LocationModule.Chemicals]
        }));

        Assert.That(refusal, Is.EqualTo(Answer(404, AreaTypeErrors.NotFound)));
    }

    [Test]
    public async Task Update_ClosedType_Allowed_RemovedType_NotFound()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.CloseAsync(id));

        var updated = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel { Name = "Farestald 2" }));
        Assert.That(updated.Success, Is.True, updated.Message);
        Assert.That((await TypeRowAsync(id)).ClosedAt, Is.Not.Null, "editing keeps it closed");

        await CallAsync(x => x.DeleteAsync(id));
        Assert.That(await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel { Name = "X" })),
            Is.EqualTo(Answer(404, AreaTypeErrors.NotFound)));
    }

    // ------------------------------------------------------------------ close, reopen

    [Test]
    public async Task Close_SetsClosedAtAndUser_TypeStaysOnItsAreas()
    {
        var id = await CreateAsync("Farestald");
        var area = await AreaAsync(PropertyId, id, "Stald 1");
        var before = await AreaSnapshotAsync(area);

        var closed = await CallAsync(x => x.CloseAsync(id), userId: 77);

        Assert.That(closed.Success, Is.True, closed.Message);
        var row = await TypeRowAsync(id);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(row.ClosedAt, Is.Not.Null.And.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(1)));
            Assert.That(row.ClosedByUserId, Is.EqualTo(77));
            Assert.That(row.WorkflowState, Is.EqualTo(Created));
            Assert.That(await AreaSnapshotAsync(area), Is.EqualTo(before));
            var listed = (await IndexAsync()).Single();
            Assert.That(listed.ClosedAt, Is.Not.Null);
            Assert.That(listed.PropertyCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Close_Twice_NoChange()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.CloseAsync(id), userId: 77);
        var first = await TypeRowAsync(id);

        var again = await CallAsync(x => x.CloseAsync(id), userId: 88);

        Assert.That(again.Success, Is.True, again.Message);
        var second = await TypeRowAsync(id);
        Assert.That((second.ClosedAt, second.ClosedByUserId, second.Version),
            Is.EqualTo((first.ClosedAt, first.ClosedByUserId, first.Version)));
    }

    [Test]
    public async Task Reopen_ClearsBoth()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.CloseAsync(id));

        var reopened = await CallAsync(x => x.ReopenAsync(id));

        Assert.That(reopened.Success, Is.True, reopened.Message);
        var row = await TypeRowAsync(id);
        Assert.That((row.ClosedAt, row.ClosedByUserId), Is.EqualTo(((DateTime?)null, (int?)null)));
    }

    // ------------------------------------------------------------------ delete

    [Test]
    public async Task Delete_UsedByLiveArea_InUse()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C);
        await AreaAsync(PropertyId, id, "Stald 1");

        var refusal = await RefusalAsync(x => x.DeleteAsync(id));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.InUse)));
        Assert.That((await TypeRowAsync(id)).WorkflowState, Is.EqualTo(Created));
        Assert.That((await TypeModuleRowsAsync(id)).Single().State, Is.EqualTo(Created));
    }

    [Test]
    public async Task Delete_OnlyRemovedAreasPointAtIt_Deletes()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C, T);
        var area = await AreaAsync(PropertyId, id, "Stald 1", removed: true);

        var deleted = await CallAsync(x => x.DeleteAsync(id));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await TypeRowAsync(id)).WorkflowState, Is.EqualTo(Removed));
            Assert.That((await TypeModuleRowsAsync(id)).Select(x => x.State), Is.All.EqualTo(Removed));
            Assert.That(await IndexAsync(), Is.Empty);
            await using var db = CreateFreshBackendConfigurationDbContext();
            Assert.That((await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == area)).AreaTypeId,
                Is.EqualTo(id), "the removed area keeps its type");
        });
    }

    [Test]
    public async Task Delete_OnlyAreasOfRemovedPropertiesUseIt_CountZero_Deletes()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C);
        var gone = await SeedPropertyAsync("Typegården Væk");
        var area = await AreaAsync(gone, id, "Stald 1");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == gone)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Removed));
        }

        Assert.That((await IndexAsync()).Single().PropertyCount, Is.EqualTo(0), "the list offers \"Slet\"");

        var deleted = await CallAsync(x => x.DeleteAsync(id));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That((await TypeRowAsync(id)).WorkflowState, Is.EqualTo(Removed));
        await using var read = CreateFreshBackendConfigurationDbContext();
        var stored = await read.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == area);
        Assert.That((stored.WorkflowState, stored.AreaTypeId), Is.EqualTo((Created, (int?)id)),
            "the deleted property's area is not closed or changed");
    }

    [Test]
    public async Task Delete_AreaOnLiveAndOnRemovedProperty_StillInUse()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, C);
        var gone = await SeedPropertyAsync("Typegården Væk 2");
        await AreaAsync(gone, id, "Stald 1");
        await AreaAsync(PropertyId, id, "Stald 1");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == gone)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Removed));
        }

        Assert.That((await IndexAsync()).Single().PropertyCount, Is.EqualTo(1));
        Assert.That(await RefusalAsync(x => x.DeleteAsync(id)), Is.EqualTo(Answer(400, AreaTypeErrors.InUse)));
        Assert.That((await TypeRowAsync(id)).WorkflowState, Is.EqualTo(Created));
    }

    [Test]
    public async Task Delete_Removed_NotFound()
    {
        var id = await CreateAsync("Farestald");
        await CallAsync(x => x.DeleteAsync(id));

        Assert.That(await RefusalAsync(x => x.DeleteAsync(id)), Is.EqualTo(Answer(404, AreaTypeErrors.NotFound)));
        Assert.That(await RefusalAsync(x => x.CloseAsync(id)), Is.EqualTo(Answer(404, AreaTypeErrors.NotFound)));
    }

    // ------------------------------------------------------------------ index

    [Test]
    public async Task Index_PropertyCount_DistinctLivePropertiesLiveAreas()
    {
        var id = await CreateAsync("Farestald");
        var other = await CreateAsync("Klimastald");
        var b = await SeedPropertyAsync("Typegården B");
        var c = await SeedPropertyAsync("Typegården C");
        var d = await SeedPropertyAsync("Typegården D");
        await AreaAsync(PropertyId, id, "Stald 1");
        await AreaAsync(PropertyId, id, "Stald 2");
        await AreaAsync(b, id, "Stald 1");
        await AreaAsync(c, id, "Stald 1", removed: true);
        await AreaAsync(c, id, "Ejendom", kind: PropertyLocationKind.PropertyRoot);
        await AreaAsync(d, id, "Stald 1");
        await AreaAsync(b, other, "Stald 2");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == d).ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Removed));
        }

        var index = await IndexAsync();

        Assert.That(index.Select(x => (x.Name, x.PropertyCount)), Is.EqualTo(new[] { ("Farestald", 2), ("Klimastald", 1) }));
    }

    // ------------------------------------------------------------------ what Task 4 uses

    [Test]
    public async Task RequireChoosable_Closed_Closed_Removed_NotFound()
    {
        var id = await CreateAsync("Farestald");
        Assert.That((await CallAsync(x => x.RequireChoosableAsync(id, CancellationToken.None))).Id, Is.EqualTo(id));

        await CallAsync(x => x.CloseAsync(id));
        Assert.That(await RefusalAsync(x => x.RequireChoosableAsync(id, CancellationToken.None)),
            Is.EqualTo(Answer(400, AreaTypeErrors.Closed)));

        await CallAsync(x => x.DeleteAsync(id));
        Assert.That(await RefusalAsync(x => x.RequireChoosableAsync(id, CancellationToken.None)),
            Is.EqualTo(Answer(404, AreaTypeErrors.NotFound)));
    }

    [Test]
    public async Task Defaults_LiveRowsInEnumOrder()
    {
        var id = await CreateAsync("Farestald", PropertyLocationKind.Stable, null, T, C);
        await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel { Name = "Farestald", Modules = [T] }));

        Assert.That(await CallAsync(x => x.DefaultsAsync(id, CancellationToken.None)), Is.EqualTo(new[] { T }));
    }

    [Test]
    public async Task DescribeSkipped_EachSkipInEnumOrder_JoinedWithPeriod()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>(), Arg.Any<object[]>())
            .Returns(x => $"{x.ArgAt<string>(0)}({x.ArgAt<object[]>(1)[0]})");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var service = new AreaTypeService(db, Substitute.For<IUserService>(), localization);

        Assert.Multiple(() =>
        {
            Assert.That(service.DescribeSkipped([]), Is.EqualTo(""));
            Assert.That(service.DescribeSkipped(
                [new SkippedDefault(T, DefaultSkip.NotOnParent), new SkippedDefault(C, DefaultSkip.NotOnProperty)]),
                Is.EqualTo("AreaTypeDefaultNotOnProperty(Compliance). AreaTypeDefaultNotOnParent(Halebid)"));
        });
    }

    // ------------------------------------------------------------------ R2: the "\s - _ ." key and the usage line

    [TestCase("Fare_stald")]
    [TestCase("Fare.stald")]
    [TestCase("fare _ . - stald")]
    public async Task Create_UnderscoreAndFullStopKey_NameTaken(string name)
    {
        await CreateAsync("Farestald");

        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = PropertyLocationKind.Room
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
    }

    [Test]
    public async Task Create_StoresTheNewKey()
    {
        var id = await CreateAsync("Fare_stald.");

        Assert.That((await TypeRowAsync(id)).NameKey, Is.EqualTo("farestald"));
    }

    /// <summary>
    /// A type stored before the key dropped "_" and ".", with that old key: written under a placeholder name, then
    /// given its name and key directly, as today's create refuses it next to a partner.
    /// </summary>
    private async Task<int> LegacyTypeAsync(string name, string storedKey)
    {
        var id = await CreateAsync($"Legacy {Guid.NewGuid():N}");
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.AreaTypes.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
            .SetProperty(t => t.Name, name).SetProperty(t => t.NameKey, storedKey));
        return id;
    }

    [Test]
    public async Task Create_CollidesWithALegacyKeysName_NameTaken()
    {
        await LegacyTypeAsync("Fare_stald", "fare_stald");

        var refusal = await RefusalAsync(x => x.CreateAsync(new AreaTypeCreateModel
        {
            Name = "Farestald", Kind = PropertyLocationKind.Stable
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
    }

    [Test]
    public async Task Update_LegacyPair_KeepsItsStoredKey_AndStaysEditable()
    {
        var farestald = await CreateAsync("Farestald");
        var legacy = await LegacyTypeAsync("Fare_stald", "fare_stald");

        foreach (var (id, name) in new[] { (legacy, "Fare_stald"), (farestald, "Farestald") })
        {
            var saved = await CallAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
            {
                Name = name, Color = "#5ba8ff", SortOrder = 4096
            }));
            Assert.That(saved.Success, Is.True, saved.Message);
        }

        var rows = new[] { await TypeRowAsync(legacy), await TypeRowAsync(farestald) };
        Assert.That(rows.Select(x => (x.NameKey, x.Color)), Is.EqualTo(new[]
        {
            ("fare_stald", "#5ba8ff"), ("farestald", "#5ba8ff")
        }));
    }

    [Test]
    public async Task Rename_LegacyPairToItsOwnKeyVariant_KeepsItsStoredKey()
    {
        await CreateAsync("Farestald");
        var legacy = await LegacyTypeAsync("Fare_stald", "fare_stald");

        var saved = await CallAsync(x => x.UpdateAsync(legacy, new AreaTypeUpdateModel
        {
            Name = "FARE_STALD", SortOrder = 1024
        }));

        Assert.That(saved.Success, Is.True, saved.Message);
        var row = await TypeRowAsync(legacy);
        Assert.That((row.Name, row.NameKey), Is.EqualTo(("FARE_STALD", "fare_stald")));
    }

    [Test]
    public async Task Update_LegacyKeyWithoutCollision_RecomputesTheKey()
    {
        var legacy = await LegacyTypeAsync("Fare_stald", "fare_stald");

        var saved = await CallAsync(x => x.UpdateAsync(legacy, new AreaTypeUpdateModel
        {
            Name = "Fare_stald", SortOrder = 1024
        }));

        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.That((await TypeRowAsync(legacy)).NameKey, Is.EqualTo("farestald"));
    }

    [Test]
    public async Task Rename_OntoALegacyPartnersKey_NameTaken()
    {
        await LegacyTypeAsync("Fare_stald", "fare_stald");
        var id = await CreateAsync("Klimastald");

        var refusal = await RefusalAsync(x => x.UpdateAsync(id, new AreaTypeUpdateModel
        {
            Name = "Fare.stald", SortOrder = 1024
        }));

        Assert.That(refusal, Is.EqualTo(Answer(400, AreaTypeErrors.NameTaken)));
        Assert.That((await TypeRowAsync(id)).Name, Is.EqualTo("Klimastald"));
    }

    [Test]
    public async Task Usage_OpenTypes_AndLivePropertiesWithAnAreaOfAnOpenType()
    {
        var open = await CreateAsync("Farestald");
        var closed = await CreateAsync("Klimastald");
        await CreateAsync("Vaskehal", PropertyLocationKind.Room);
        var b = await SeedPropertyAsync("Brugsgården B");
        var c = await SeedPropertyAsync("Brugsgården C");
        var d = await SeedPropertyAsync("Brugsgården D");
        var e = await SeedPropertyAsync("Brugsgården E");
        await AreaAsync(PropertyId, open, "Stald 1");
        await AreaAsync(PropertyId, open, "Stald 2");
        await AreaAsync(b, open, "Stald 1");
        await AreaAsync(c, closed, "Stald 1");
        await AreaAsync(d, open, "Stald 1");
        await AreaAsync(e, open, "Stald 1", removed: true);
        await AreaAsync(e, open, "Ejendom", kind: PropertyLocationKind.PropertyRoot);
        await CallAsync(x => x.CloseAsync(closed));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == d).ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Removed));
        }

        var usage = await CallAsync(x => x.UsageAsync());

        Assert.That(usage.Success, Is.True, usage.Message);
        Assert.That((usage.Model.TypeCount, usage.Model.PropertyCount), Is.EqualTo((2, 2)));
    }
}
