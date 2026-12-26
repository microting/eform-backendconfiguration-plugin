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
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Areas with a type (spec §2): "Områder" creates an area from one of the customer's types, and an area's type can be
/// set or cleared. Without a type nothing changes. A type's skipped defaults are named in the answer. The module is
/// on. Every test works on the tenant's own property, which is new for every test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedLocationTypeTests : AreaTypesTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A localization that answers "key(argument)", so a test can read which module a note names.</summary>
    private static IBackendConfigurationLocalizationService NamingLocalization()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x.ArgAt<string>(0));
        localization.GetString(Arg.Any<string>(), Arg.Any<object[]>())
            .Returns(x => $"{x.ArgAt<string>(0)}({string.Join(",", x.ArgAt<object[]>(1))})");
        return localization;
    }

    private static AreaTypeService Types(BackendConfigurationPnDbContext db)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(42);
        return new AreaTypeService(db, user, NamingLocalization());
    }

    private static SharedLocationService Service(BackendConfigurationPnDbContext db, bool withTypes = true) =>
        new(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null, withTypes ? Types(db) : null);

    /// <summary>One request: a context of its own, as a request has.</summary>
    private async Task<TResult> CallAsync<TResult>(Func<SharedLocationService, Task<TResult>> call, bool withTypes = true)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(Service(db, withTypes));
    }

    private async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<SharedLocationService, Task> call,
        bool withTypes = true)
    {
        try
        {
            await CallAsync(async x =>
            {
                await call(x);
                return true;
            }, withTypes);
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys);
        }

        Assert.Fail("expected a refusal");
        return default;
    }

    private static (int, IReadOnlyList<string>) Answer(int status, string key) => (status, new[] { key });

    private async Task<int> TypeAsync(string name, PropertyLocationKind kind, params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var made = await Types(db).CreateAsync(new AreaTypeCreateModel { Name = name, Kind = kind, Modules = modules.ToList() });
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task CloseTypeAsync(int typeId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That((await Types(db).CloseAsync(typeId)).Success, Is.True);
    }

    /// <summary>An area with the given live module rows (and type), written as another module or part 3 would.</summary>
    private async Task<int> AreaAsync(int? parentId, string name, PropertyLocationKind kind, int? typeId,
        params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = PropertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = 1, AreaTypeId = typeId,
            QrCode = modules.Contains(T) ? TailBiteDefaults.NewQrCode() : null
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private async Task<OperationDataResult<int>> CreateAsync(SharedLocationCreateModel model, bool withTypes = true)
    {
        var made = await CallAsync(x => x.CreateAsync(PropertyId, model), withTypes);
        Assert.That(made.Success, Is.True, made.Message);
        return made;
    }

    private async Task<List<LocationModule>> LiveModulesAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed)
            .OrderBy(x => x.Module).Select(x => x.Module).ToListAsync();
    }

    private async Task<PropertyLocation> StoredAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);
    }

    private async Task<int> VersionsAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocationVersions.CountAsync(x => x.PropertyLocationId == areaId);
    }

    private async Task<int> LiveAreaCountAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocations.CountAsync(x => x.PropertyId == PropertyId && x.WorkflowState != Removed
                                                          && x.Kind != PropertyLocationKind.PropertyRoot);
    }

    /// <summary>Every row of the property's areas and their modules, with their versions, as text.</summary>
    private async Task<string> AreasSnapshotAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var areas = await db.PropertyLocations.AsNoTracking().Where(x => x.PropertyId == PropertyId).OrderBy(x => x.Id)
            .Select(x => $"{x.Id}:{x.ParentId}:{x.Kind}:{x.Name}:{x.SortOrder}:{x.QrCode}:{x.AreaTypeId}:{x.Version}:{x.WorkflowState}:{x.UpdatedAt:O}")
            .ToListAsync();
        var ids = await db.PropertyLocations.AsNoTracking().Where(x => x.PropertyId == PropertyId).Select(x => x.Id)
            .ToListAsync();
        var modules = await db.PropertyLocationModules.AsNoTracking().Where(x => ids.Contains(x.PropertyLocationId))
            .OrderBy(x => x.Id)
            .Select(x => $"{x.Id}:{x.PropertyLocationId}:{x.Module}:{x.WorkflowState}:{x.Version}:{x.UpdatedAt:O}")
            .ToListAsync();
        var versions = await db.PropertyLocationVersions.CountAsync(x => ids.Contains(x.PropertyLocationId));
        var moduleVersions = await db.PropertyLocationModuleVersions.CountAsync(x =>
            db.PropertyLocationModules.Any(m => m.Id == x.PropertyLocationModuleId && ids.Contains(m.PropertyLocationId)));
        return string.Join("\n", areas) + "\n--\n" + string.Join("\n", modules) + $"\n--\n{versions}|{moduleVersions}";
    }

    private async Task<List<SharedLocationModel>> TreeAsync()
    {
        var tree = await CallAsync(x => x.GetTreeAsync(PropertyId));
        Assert.That(tree.Success, Is.True, tree.Message);
        return tree.Model;
    }

    private static IEnumerable<SharedLocationModel> Flatten(IEnumerable<SharedLocationModel> nodes) =>
        nodes.SelectMany(x => new[] { x }.Concat(Flatten(x.Children)));

    private async Task<int> RootIdAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await TailBiteAreas.RootAsync(db, PropertyId))!.Id;
    }

    // ------------------------------------------------------------------ the tree

    [Test]
    public async Task Tree_CarriesAreaTypeId_NullForUntyped()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        var typed = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, type, C);
        var untyped = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, null, C);

        var nodes = Flatten(await TreeAsync()).ToDictionary(x => x.Id);

        Assert.That(nodes[typed].AreaTypeId, Is.EqualTo(type));
        Assert.That(nodes[untyped].AreaTypeId, Is.Null);
        var json = JsonSerializer.SerializeToElement(nodes[untyped], new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(json.GetProperty("areaTypeId").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    // ------------------------------------------------------------------ create from a type

    [Test]
    public async Task CreateFromType_TakesKindAndDefaults_MessageEmpty()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);

        var made = await CreateAsync(new SharedLocationCreateModel
        {
            Kind = PropertyLocationKind.Room, Name = "Stald 1", AreaTypeId = type
        });

        var stored = await StoredAsync(made.Model);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Stable, (int?)type)),
            "the type's kind, not the request's");
        Assert.That(await LiveModulesAsync(made.Model), Is.EqualTo(new[] { C, T }));
        Assert.That(stored.QrCode, Is.Not.Null.And.Not.Empty, "Halebid uses it: a QR code");
        Assert.That(made.Message, Is.EqualTo(""));
    }

    [Test]
    public async Task CreateFromType_HalebidNotOnProperty_NamedInAnswer()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);

        var made = await CreateAsync(new SharedLocationCreateModel { Name = "Stald 1", AreaTypeId = type });

        Assert.That(made.Message, Is.EqualTo($"{AreaTypeErrors.DefaultNotOnProperty}(Halebid)"));
        Assert.That(await LiveModulesAsync(made.Model), Is.EqualTo(new[] { C }));
        Assert.That((await StoredAsync(made.Model)).QrCode, Is.Null);
    }

    [Test]
    public async Task CreateFromType_ParentLacksTailBite_NamedNotOnParent()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var parent = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, null, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);

        var made = await CreateAsync(new SharedLocationCreateModel { ParentId = parent, Name = "Afsnit", AreaTypeId = type });

        Assert.That(made.Message, Is.EqualTo($"{AreaTypeErrors.DefaultNotOnParent}(Halebid)"));
        Assert.That(await LiveModulesAsync(made.Model), Is.EqualTo(new[] { C }));
        Assert.That((await StoredAsync(made.Model)).ParentId, Is.EqualTo(parent));
    }

    [TestCase("top, no Halebid")]
    [TestCase("parent without Halebid")]
    public async Task CreateFromType_AllDefaultsSkipped_FallsBackAndNamesThem(string where)
    {
        int? parent = null;
        var note = AreaTypeErrors.DefaultNotOnProperty;
        if (where == "parent without Halebid")
        {
            await SeedHalebidPropertyAsync(PropertyId);
            parent = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, null, C);
            note = AreaTypeErrors.DefaultNotOnParent;
        }

        var type = await TypeAsync("Halebidstald", PropertyLocationKind.Stable, T);

        var made = await CreateAsync(new SharedLocationCreateModel { ParentId = parent, Name = "Afsnit", AreaTypeId = type });

        Assert.That(await LiveModulesAsync(made.Model), Is.EqualTo(new[] { C }), "6a's default");
        Assert.That(made.Message, Is.EqualTo($"{note}(Halebid)"), "every skip is still named");
    }

    [Test]
    public async Task CreateFromType_ExplicitModules_FilteredAndNamed()
    {
        var room = await TypeAsync("Mælkerum", PropertyLocationKind.Room, C);
        var filtered = await CreateAsync(new SharedLocationCreateModel
        {
            Name = "Rum", AreaTypeId = room, Modules = [T, C, T]
        });
        Assert.That(await LiveModulesAsync(filtered.Model), Is.EqualTo(new[] { C }));
        Assert.That(filtered.Message, Is.EqualTo($"{AreaTypeErrors.DefaultNotOnProperty}(Halebid)"),
            "skipped and named, not refused");

        await SeedHalebidPropertyAsync(PropertyId);
        var stable = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);
        var chosen = await CreateAsync(new SharedLocationCreateModel { Name = "Stald", AreaTypeId = stable, Modules = [T] });
        Assert.That(await LiveModulesAsync(chosen.Model), Is.EqualTo(new[] { T }), "the list wins over the defaults");
        Assert.That(chosen.Message, Is.EqualTo(""));
    }

    [Test]
    public async Task CreateFromType_ExplicitModules_KindForbids_SkippedAndNamedForKind()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var room = await TypeAsync("Mælkerum", PropertyLocationKind.Room, C);
        var outdoor = await TypeAsync("Gyllebeholder", PropertyLocationKind.Outdoor, C);

        var withCompliance = await CreateAsync(new SharedLocationCreateModel
        {
            Name = "Rum", AreaTypeId = room, Modules = [C, T]
        });
        Assert.That(await LiveModulesAsync(withCompliance.Model), Is.EqualTo(new[] { C }),
            "Halebid is not a module a room type may carry, so a room from the type does not get it");
        Assert.That((await StoredAsync(withCompliance.Model)).QrCode, Is.Null, "no Halebid row, so no QR code");
        Assert.That(withCompliance.Message, Is.EqualTo($"{AreaTypeErrors.DefaultNotForKind}(Halebid)"));

        var onlyHalebid = await CreateAsync(new SharedLocationCreateModel
        {
            Name = "Gylle", AreaTypeId = outdoor, Modules = [T]
        });
        Assert.That(await LiveModulesAsync(onlyHalebid.Model), Is.EqualTo(new[] { C }), "6a's default");
        Assert.That(onlyHalebid.Message, Is.EqualTo($"{AreaTypeErrors.DefaultNotForKind}(Halebid)"));
        Assert.That(await HalebidAreaIdsAsync(), Does.Not.Contain(withCompliance.Model).And.Not.Contain(onlyHalebid.Model));
    }

    private async Task<List<int>> HalebidAreaIdsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await TailBiteAreas.Query(db).Where(x => x.PropertyId == PropertyId).Select(x => x.Id).ToListAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CreateFromType_ExplicitEmptyModules_RefusedNeedsModule(bool halebid)
    {
        if (halebid)
        {
            await SeedHalebidPropertyAsync(PropertyId);
        }

        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Name = "Stald", AreaTypeId = type, Modules = [] })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, SharedLocationErrors.NeedsModule)),
            "as the untyped create: no silent fallback to 6a's default");
        Assert.That(await LiveAreaCountAsync(), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateFromType_LockedTypeRow_DeleteWaitsAndIsRefusedInUse()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);

        // The create's transaction holds the type row (RequireChoosableAsync reads it FOR UPDATE) until it commits.
        // Run under the execution strategy, as the services do: the retrying strategy refuses a bare transaction.
        await using var createDb = CreateFreshBackendConfigurationDbContext();
        Task<string>? delete = null;
        var area = await createDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await createDb.Database.BeginTransactionAsync();
            await Types(createDb).RequireChoosableAsync(type, CancellationToken.None);
            var created = await AreaAsyncIn(createDb);

            delete = Task.Run(async () =>
            {
                await using var db = CreateFreshBackendConfigurationDbContext();
                try
                {
                    return (await Types(db).DeleteAsync(type)).Success ? "deleted" : "failed";
                }
                catch (ComplianceRequestException e)
                {
                    return string.Join(",", e.ErrorKeys);
                }
            });
            // A bounded look: one second is ample for an unlocked delete to finish against a local container.
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.That(delete.IsCompleted, Is.False, "the delete waits for the type row");

            await transaction.CommitAsync();
            return created;
        });

        Assert.That(await delete!.WaitAsync(TimeSpan.FromSeconds(30)), Is.EqualTo(AreaTypeErrors.InUse),
            "the delete sees the committed area");
        Assert.That((await StoredAsync(area)).AreaTypeId, Is.EqualTo(type));

        async Task<int> AreaAsyncIn(BackendConfigurationPnDbContext db)
        {
            var location = new PropertyLocation
            {
                PropertyId = PropertyId, Kind = PropertyLocationKind.Stable, Name = "Stald", SortOrder = 1, AreaTypeId = type
            };
            await location.Create(db);
            return location.Id;
        }
    }

    [TestCase("untyped same kind")]
    [TestCase("same type missing row")]
    [TestCase("same type nothing new")]
    [TestCase("other type")]
    [TestCase("other kind")]
    public async Task CreateFromType_SameName_Cases(string sibling)
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);
        var other = await TypeAsync("Klimastald", PropertyLocationKind.Stable, C);
        var existing = sibling switch
        {
            "untyped same kind" => await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, T),
            "same type missing row" => await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, type, T),
            "same type nothing new" => await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, type, C, T),
            "other type" => await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, other, C),
            "other kind" => await AreaAsync(null, "Stald 1", PropertyLocationKind.Room, null, C),
            _ => throw new ArgumentOutOfRangeException(nameof(sibling))
        };
        var request = new SharedLocationCreateModel { Name = " stald 1 ", AreaTypeId = type };

        if (sibling is "untyped same kind" or "same type missing row")
        {
            var made = await CreateAsync(request);
            Assert.That(made.Model, Is.EqualTo(existing), "the same area, never a duplicate");
            Assert.That((await StoredAsync(existing)).AreaTypeId, Is.EqualTo(type));
            Assert.That(await LiveModulesAsync(existing), Is.EqualTo(new[] { C, T }));
        }
        else
        {
            var before = await AreasSnapshotAsync();
            Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId, request)),
                Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.NameTaken)));
            Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before));
        }

        Assert.That(await LiveAreaCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task CreateFromType_ClosedType_AreaTypeClosed()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        await CloseTypeAsync(type);

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Name = "Stald", AreaTypeId = type })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, AreaTypeErrors.Closed)));
        Assert.That(await LiveAreaCountAsync(), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateFromType_DeletedType_AreaTypeNotFound()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That((await Types(db).DeleteAsync(type)).Success, Is.True);
        }

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Name = "Stald", AreaTypeId = type })),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, AreaTypeErrors.NotFound)));
        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Name = "Stald", AreaTypeId = int.MaxValue })),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, AreaTypeErrors.NotFound)));
        Assert.That(await LiveAreaCountAsync(), Is.EqualTo(0));
    }

    [Test]
    public async Task CreateFromType_TypesNotRegistered_AreaTypeNotFound()
    {
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, C);

        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Name = "Stald 2", AreaTypeId = type }), withTypes: false),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, AreaTypeErrors.NotFound)));
        Assert.That(await RefusalAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = type }),
                withTypes: false),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, AreaTypeErrors.NotFound)));
        Assert.That(await LiveAreaCountAsync(), Is.EqualTo(1));
        Assert.That((await StoredAsync(area)).AreaTypeId, Is.Null);
    }

    [Test]
    public async Task Create_WithoutType_AsIn6a()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var shared = await AreaAsync(null, "Stald 2", PropertyLocationKind.Stable, null, C, T);
        var answers = new List<(bool, string?, bool, string?)>();
        foreach (var withTypes in new[] { false, true })
        {
            var suffix = withTypes ? " med typer" : "";
            var top = await CallAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald 1" + suffix }), withTypes);
            var under = await CallAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { ParentId = shared, Kind = PropertyLocationKind.Room, Name = "Sti 1" + suffix }),
                withTypes);
            answers.Add((top.Success, top.Message, under.Success, under.Message));
            Assert.That(await LiveModulesAsync(top.Model), Is.EqualTo(new[] { C }));
            Assert.That(await LiveModulesAsync(under.Model), Is.EqualTo(new[] { C, T }));
            var stored = await StoredAsync(under.Model);
            Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Room, (int?)null)));
            Assert.That(stored.QrCode, Is.Not.Null.And.Not.Empty);
        }

        Assert.That(answers[1], Is.EqualTo(answers[0]), "with the types registered, the answer of 6a");
        Assert.That(answers[0].Item1, Is.True);
        Assert.That(await RefusalAsync(x => x.CreateAsync(PropertyId,
                new SharedLocationCreateModel { Kind = PropertyLocationKind.PropertyRoot, Name = "Rod" })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, ComplianceLocationErrors.KindInvalid)),
            "without a type the request's kind is still checked");
    }

    // ------------------------------------------------------------------ set type

    [Test]
    public async Task SetType_SameKind_SetsTypeAndVersionRow()
    {
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, C);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);
        var versions = await VersionsAsync(area);

        var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = type }));

        Assert.That(result.Success, Is.True, result.Message);
        var stored = await StoredAsync(area);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Stable, (int?)type)));
        Assert.That(await VersionsAsync(area), Is.EqualTo(versions + 1), "a version row");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var last = await db.PropertyLocationVersions.AsNoTracking().Where(x => x.PropertyLocationId == area)
            .OrderByDescending(x => x.Id).FirstAsync();
        Assert.That(last.AreaTypeId, Is.EqualTo(type));
    }

    [Test]
    public async Task SetType_Null_ClearsKeepsKind()
    {
        var type = await TypeAsync("Mælkerum", PropertyLocationKind.Room, C);
        var area = await AreaAsync(null, "Rum", PropertyLocationKind.Room, type, C);

        var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = null }));

        Assert.That(result.Success, Is.True, result.Message);
        var stored = await StoredAsync(area);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Room, (int?)null)));
    }

    [Test]
    public async Task SetType_OtherKind_UsedInHalebid_KindLockedByTailBite()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, T);
        var room = await TypeAsync("Rum", PropertyLocationKind.Room, C);
        var before = await AreasSnapshotAsync();

        Assert.That(await RefusalAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = room })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, AreaTypeErrors.KindLockedByTailBite)));
        var stored = await StoredAsync(area);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Stable, (int?)null)),
            "the kind stays a stable");
        Assert.That(await LiveModulesAsync(area), Is.EqualTo(new[] { T }), "module rows untouched");
        Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before), "nothing is written");
    }

    [Test]
    public async Task SetType_OtherKind_NeitherComplianceNorHalebid_ChangesKind()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Lager", PropertyLocationKind.Stable, null, LocationModule.Adhoc);
        var room = await TypeAsync("Rum", PropertyLocationKind.Room, C);

        var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = room }));

        Assert.That(result.Success, Is.True, result.Message);
        var stored = await StoredAsync(area);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Room, (int?)room)));
        Assert.That(await LiveModulesAsync(area), Is.EqualTo(new[] { LocationModule.Adhoc }), "module rows untouched");
    }

    [Test]
    public async Task SetType_OtherKind_HalebidRowRemoved_ChangesKind()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, T, LocationModule.Adhoc);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyLocationModules.Where(x => x.PropertyLocationId == area && x.Module == T)
                .ExecuteUpdateAsync(x => x.SetProperty(m => m.WorkflowState, Removed));
        }

        var room = await TypeAsync("Rum", PropertyLocationKind.Room, C);

        var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = room }));

        Assert.That(result.Success, Is.True, "Halebid no longer uses it: " + result.Message);
        Assert.That((await StoredAsync(area)).Kind, Is.EqualTo(PropertyLocationKind.Room));
    }

    [Test]
    public async Task KindLockedByTailBite_HasDanishText()
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        await using var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.Resources.localization.json");
        Assert.That(stream, Is.Not.Null);
        using var json = await JsonDocument.ParseAsync(stream!);
        var danish = json.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("Key").GetString() == AreaTypeErrors.KindLockedByTailBite)
            .Select(e => e.GetProperty("LocalizedValue").GetProperty("da").GetString()).Single();
        Assert.That(danish, Is.EqualTo("Halebid bruger området, så dets slags kan ikke ændres. Vælg en type af samme slags."));
    }

    [Test]
    public async Task SetType_OtherKind_UsedInCompliance_KindLockedByCompliance()
    {
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, null, C);
        var room = await TypeAsync("Rum", PropertyLocationKind.Room, C);
        var before = await AreasSnapshotAsync();

        Assert.That(await RefusalAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = room })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, AreaTypeErrors.KindLockedByCompliance)));
        Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before), "nothing is written");
    }

    [Test]
    public async Task SetType_ClosedType_Refused_SameClosedTypeAgain_NoOp()
    {
        var current = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        var closed = await TypeAsync("Klimastald", PropertyLocationKind.Stable, C);
        var area = await AreaAsync(null, "Stald 1", PropertyLocationKind.Stable, current, C);
        await CloseTypeAsync(closed);
        await CloseTypeAsync(current);
        var before = await AreasSnapshotAsync();

        Assert.That(await RefusalAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = closed })),
            Is.EqualTo(Answer(StatusCodes.Status400BadRequest, AreaTypeErrors.Closed)));
        var again = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = current }));
        Assert.That(again.Success, Is.True, again.Message);
        Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before), "the same type again changes nothing");
    }

    [Test]
    public async Task SetType_OnHalebidArea_TailBiteTreeAndQrUnchanged()
    {
        var pen = await SeedHalebidLocationsAsync(PropertyId, "Stald", "Sti 1");
        var stable = (await StoredAsync(pen)).ParentId!.Value;
        var penKind = (await StoredAsync(pen)).Kind;
        var stableKind = (await StoredAsync(stable)).Kind;
        var stableType = await TypeAsync("Farestald", stableKind, C);
        var penType = await TypeAsync("Fareafsnit", penKind, C);

        async Task<string> HalebidAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            var tree = await TailBiteSetup(db).GetTreeAsync(SiteId, PropertyId);
            var qr = await db.PropertyLocations.AsNoTracking().Where(x => x.PropertyId == PropertyId).OrderBy(x => x.Id)
                .Select(x => $"{x.Id}:{x.QrCode}").ToListAsync();
            // TreeVersion is the newest UpdatedAt, which the area's version row moves (as a rename does): the app
            // reloads the same tree. Everything it shows stays as it was.
            return JsonSerializer.Serialize(tree with { TreeVersion = 0 }) + "|" + string.Join(",", qr);
        }

        var before = await HalebidAsync();
        foreach (var (area, type) in new[] { (stable, stableType), (pen, penType) })
        {
            var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = type }));
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That((await StoredAsync(area)).AreaTypeId, Is.EqualTo(type));
        }

        Assert.That(await HalebidAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task SetType_Root_LocationNotFound()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var root = await RootIdAsync();
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        var before = await AreasSnapshotAsync();

        Assert.That(await RefusalAsync(x => x.SetTypeAsync(root, new SharedLocationTypeModel { AreaTypeId = type })),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)));
        Assert.That(await RefusalAsync(x => x.SetTypeAsync(int.MaxValue, new SharedLocationTypeModel { AreaTypeId = type })),
            Is.EqualTo(Answer(StatusCodes.Status404NotFound, ComplianceLocationErrors.LocationNotFound)));
        Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task SetType_ModulesNameParentUntouched()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var parent = await AreaAsync(null, "Stald", PropertyLocationKind.Stable, null, C, T);
        var area = await AreaAsync(parent, "Sti 1", PropertyLocationKind.Room, null, C, T);
        var type = await TypeAsync("Fareafsnit", PropertyLocationKind.Room, C);
        var before = await StoredAsync(area);
        await using var read = CreateFreshBackendConfigurationDbContext();
        var rowsBefore = await read.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == area)
            .OrderBy(x => x.Id).Select(x => $"{x.Id}:{x.Module}:{x.WorkflowState}:{x.Version}").ToListAsync();

        var result = await CallAsync(x => x.SetTypeAsync(area, new SharedLocationTypeModel { AreaTypeId = type }));

        Assert.That(result.Success, Is.True, result.Message);
        var after = await StoredAsync(area);
        Assert.That((after.Name, after.ParentId, after.SortOrder, after.QrCode, after.Kind),
            Is.EqualTo((before.Name, before.ParentId, before.SortOrder, before.QrCode, before.Kind)));
        await using var reread = CreateFreshBackendConfigurationDbContext();
        Assert.That(await reread.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == area)
            .OrderBy(x => x.Id).Select(x => $"{x.Id}:{x.Module}:{x.WorkflowState}:{x.Version}").ToListAsync(),
            Is.EqualTo(rowsBefore));
    }

    [Test]
    public async Task TypeRenameOrDefaultsChange_LeavesAreasUntouched()
    {
        await SeedHalebidPropertyAsync(PropertyId);
        var type = await TypeAsync("Farestald", PropertyLocationKind.Stable, C, T);
        var made = await CreateAsync(new SharedLocationCreateModel { Name = "Stald 1", AreaTypeId = type });
        Assert.That(made.Message, Is.EqualTo(""));
        var before = await AreasSnapshotAsync();

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var updated = await Types(db).UpdateAsync(type,
                new AreaTypeUpdateModel { Name = "Farestald omdøbt", Modules = [C], SortOrder = 7 });
            Assert.That(updated.Success, Is.True, updated.Message);
        }

        Assert.That(await AreasSnapshotAsync(), Is.EqualTo(before));
    }

    // ------------------------------------------------------------------ the routes

    [Test]
    public async Task Routes_ThroughControllers()
    {
        var type = await TypeAsync("Mælkerum", PropertyLocationKind.Room, C);
        var stableType = await TypeAsync("Farestald", PropertyLocationKind.Stable, C);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var shared = Service(db);
        var locations = new ComplianceLocationsController(Substitute.For<IComplianceLocationService>(),
            Substitute.For<IBackendConfigurationLocalizationService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var areaTypes = new AreaTypesController(Types(db), NamingLocalization())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var body = JsonSerializer.Deserialize<SharedLocationCreateModel>(
            $$"""{"parentId":null,"kind":1,"name":"Rum","areaTypeId":{{type}}}""", web)!;
        var made = await locations.Create(PropertyId, body, shared);
        Assert.That(made.Success, Is.True, made.Message);
        Assert.That(made.Message, Is.EqualTo(""));
        var stored = await StoredAsync(made.Model);
        Assert.That((stored.Kind, stored.AreaTypeId), Is.EqualTo((PropertyLocationKind.Room, (int?)type)));

        var cleared = await areaTypes.SetLocationType(made.Model,
            JsonSerializer.Deserialize<SharedLocationTypeModel>("""{"areaTypeId":null}""", web), shared);
        Assert.That(cleared.Success, Is.True, cleared.Message);
        Assert.That((await StoredAsync(made.Model)).AreaTypeId, Is.Null);

        var refused = await areaTypes.SetLocationType(made.Model,
            JsonSerializer.Deserialize<SharedLocationTypeModel>($$"""{"areaTypeId":{{stableType}}}""", web), shared);
        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.EqualTo(AreaTypeErrors.KindLockedByCompliance));
        Assert.That(areaTypes.Response.StatusCode, Is.EqualTo(StatusCodes.Status200OK), "a refusal answers HTTP 200");

        var missing = await areaTypes.SetLocationType(made.Model, null, shared);
        Assert.That(missing.Success, Is.False);
        Assert.That(missing.Message, Is.EqualTo(ComplianceTemplateErrors.RequestBodyRequired));
    }
}
