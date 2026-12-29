#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// EM-4 (EJD-steder B): the property card's "Stalde og områder" is Skallen's one table, and the old "Redigér steder"
/// mode is gone. The table calls the endpoints the places tree and the Miljøtilsyn step 1 tank matrix (E3) call, so
/// these tests drive the services in the table's order and check that the data is what the old flow and the tank
/// matrix leave: places created, renamed, retyped and given modules as before; tanks with the matrix's data; and
/// Afslut / Nedlæg closing an area with its history kept, where the old tree's delete removed it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PropertyAreasTabTests : AreaTypesTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule K = LocationModule.Chemicals;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddTransient<SharedLocationService>();
        MiljoetilsynRegistrations.Add(services);
    }

    [SetUp]
    public async Task ModuleOnWithMiljoetilsyn()
    {
        await SwitchOnAsync();
        // The tank calls need the locked Miljøtilsyn set; its rows do not matter here.
        await using var db = CreateFreshBackendConfigurationDbContext();
        if (!await db.ControlSets.AnyAsync(x => x.SourceKey == MiljoetilsynSetupService.SetSourceKey))
        {
            await new ControlSet
            {
                Name = "Miljøtilsyn", IsLocked = true, SourceKey = MiljoetilsynSetupService.SetSourceKey, SourceVersion = 1
            }.Create(db);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static SharedLocationService Shared(BackendConfigurationPnDbContext db) =>
        new(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null, NewAreaTypeService(db));

    private async Task<T> SharedAsync<T>(Func<SharedLocationService, Task<T>> call)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(Shared(db));
    }

    private Task<T> TanksAsync<T>(Func<MiljoetilsynSetupService, Task<T>> call) => RequestAsync(call);

    private static void Ok(Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationResult result) =>
        Assert.That(result.Success, Is.True, result.Message);

    private async Task<int> NewPropertyAsync() => await SeedPropertyAsync($"Stald {Guid.NewGuid():N}"[..20]);

    private async Task<int> TypeAsync(string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var made = await NewAreaTypeService(db).CreateAsync(new AreaTypeCreateModel
        {
            Name = name, Kind = PropertyLocationKind.Stable, Modules = [C]
        });
        Ok(made);
        return made.Model;
    }

    /// <summary>The live areas of the property as rows: what the old tree and the table read and write.</summary>
    private async Task<List<(string Name, PropertyLocationKind Kind, int? TypeId, bool Top, bool Closed, string Modules)>>
        AreasOfAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var areas = await db.PropertyLocations.AsNoTracking().Include(x => x.Modules)
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed
                        && x.Kind != PropertyLocationKind.PropertyRoot)
            .OrderBy(x => x.Name).ToListAsync();
        return areas.Select(x => (x.Name, x.Kind, x.AreaTypeId, x.ParentId == null, x.ClosedAt != null,
                string.Join(",", x.Modules.Where(m => m.WorkflowState != Removed).Select(m => m.Module).Order())))
            .ToList();
    }

    /// <summary>"+ Nyt område" from a type, a new Betegnelse, a box ticked, then "Brug standard".</summary>
    private async Task<int> AddRenameAndUseStandardAsync(int propertyId, int typeId)
    {
        var created = await SharedAsync(x => x.CreateAsync(propertyId,
            new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Farestald", AreaTypeId = typeId }));
        Ok(created);
        var id = created.Model;
        Ok(await SharedAsync(x => x.UpdateAsync(id, new PropertyLocationUpdateModel { Name = "Farestald 1", SortOrder = 1024 })));
        Ok(await SharedAsync(x => x.SetModulesAsync(id, new SharedLocationModulesModel { Modules = [C, K] })));
        Ok(await SharedAsync(x => x.SetModulesAsync(id, new SharedLocationModulesModel { Modules = [C] })));
        return id;
    }

    // ------------------------------------------------------------------ places

    [Test]
    public async Task Place_CreatedAndEditedInTheTable_HasTheDataTheOldTreeLeft()
    {
        var typeId = await TypeAsync($"Farestald {Guid.NewGuid():N}"[..16]);
        var oldFlow = await NewPropertyAsync();
        var table = await NewPropertyAsync();

        // The old tree: "+ Nyt sted" with the type, rename, "Bruges i" boxes.
        await AddRenameAndUseStandardAsync(oldFlow, typeId);
        // The table: the same calls through "+ Nyt område", Betegnelse, the app boxes and "Brug standard".
        var id = await AddRenameAndUseStandardAsync(table, typeId);
        // Område: the type is taken off and set again.
        Ok(await SharedAsync(x => x.SetTypeAsync(id, new SharedLocationTypeModel { AreaTypeId = null })));
        Ok(await SharedAsync(x => x.SetTypeAsync(id, new SharedLocationTypeModel { AreaTypeId = typeId })));

        var expected = await AreasOfAsync(oldFlow);
        Assert.Multiple(async () =>
        {
            Assert.That(await AreasOfAsync(table), Is.EqualTo(expected));
            Assert.That(expected, Is.EqualTo(new[]
            {
                ("Farestald 1", PropertyLocationKind.Stable, (int?)typeId, true, false, $"{C}")
            }));
        });
    }

    [Test]
    public async Task Place_ClosedInTheTable_KeepsItsRowsAndHistory_AndReopensAsItWas()
    {
        var propertyId = await NewPropertyAsync();
        var typeId = await TypeAsync($"Slagtesvin {Guid.NewGuid():N}"[..16]);
        var id = await AddRenameAndUseStandardAsync(propertyId, typeId);
        var below = await SharedAsync(x => x.CreateAsync(propertyId,
            new SharedLocationCreateModel { ParentId = id, Kind = PropertyLocationKind.Room, Name = "Sektion A" }));
        Ok(below);
        var before = await AreasOfAsync(propertyId);

        // "Afslut" (the card's R3 close): never the old tree's delete.
        Ok(await SharedAsync(x => x.CloseAsync(id, closeControls: false)));

        var tree = await SharedAsync(x => x.GetTreeAsync(propertyId));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var closed = await new PropertyCardService(db).GetClosedAreasAsync(propertyId);
            var areas = await AreasOfAsync(propertyId);
            Assert.Multiple(() =>
            {
                Assert.That(tree.Model, Is.Empty, "the closed area and the one below it leave the table");
                Assert.That(closed.Model.Select(x => (x.Id, x.ReopenBlockedBy)),
                    Is.EqualTo(new[] { (id, (string?)null), (below.Model, (string?)PropertyCardReopenBlock.Parent) }),
                    "both are under Afsluttede, with Genåbn on the top one");
                Assert.That(areas.Select(x => (x.Name, x.Kind, x.TypeId, x.Top, x.Modules)),
                    Is.EqualTo(before.Select(x => (x.Name, x.Kind, x.TypeId, x.Top, x.Modules))),
                    "no row is removed: name, type, place and modules stay");
                Assert.That(areas.All(x => x.Closed), Is.True);
            });
        }

        Ok(await SharedAsync(x => x.ReopenAsync(id)));
        Assert.That(await AreasOfAsync(propertyId), Is.EqualTo(before), "Genåbn brings both back as they were");
    }

    // ------------------------------------------------------------------ tanks

    [Test]
    public async Task Tank_CreatedEditedAndClosedInTheTable_IsWhatTheTankMatrixShowsAndWrites()
    {
        var table = await NewPropertyAsync();
        var matrix = await NewPropertyAsync();

        // The table: "+ Tilføj gyllebeholder", then Betegnelse, Lukket and Alarm, one write each.
        var created = await TanksAsync(x => x.CreateTankAsync(table,
            new MiljoetilsynTankCreateModel { Name = "Gyllebeholder 1", IsOpen = true, HasAlarm = false }));
        Ok(created);
        var tankId = created.Model;
        Ok(await TanksAsync(x => x.UpdateTankAsync(tankId,
            new MiljoetilsynTankSave { Id = tankId, Name = "Beholder øst", IsOpen = true, HasAlarm = false })));
        Ok(await TanksAsync(x => x.UpdateTankAsync(tankId,
            new MiljoetilsynTankSave { Id = tankId, Name = "Beholder øst", IsOpen = false, HasAlarm = false })));
        Ok(await TanksAsync(x => x.UpdateTankAsync(tankId,
            new MiljoetilsynTankSave { Id = tankId, Name = "Beholder øst", IsOpen = false, HasAlarm = true })));

        // The tank matrix: "+ Tilføj beholder", then the same edits through step 1's "Næste".
        var matrixTank = await TanksAsync(x => x.CreateTankAsync(matrix,
            new MiljoetilsynTankCreateModel { Name = "Gyllebeholder 1", IsOpen = true, HasAlarm = false }));
        Ok(matrixTank);
        Ok(await TanksAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties =
            [
                new MiljoetilsynPropertySave
                {
                    PropertyId = matrix,
                    Tanks = [new MiljoetilsynTankSave { Id = matrixTank.Model, Name = "Beholder øst", IsOpen = false, HasAlarm = true }]
                }
            ]
        })));

        var setup = await TanksAsync(x => x.GetSetupAsync([table, matrix]));
        var tree = await SharedAsync(x => x.GetTreeAsync(table));
        Assert.Multiple(async () =>
        {
            Assert.That(setup.Model.Properties.Select(p => p.Tanks.Select(t => (t.Name, t.IsOpen, t.HasAlarm, t.ClosedAt))),
                Is.EqualTo(new[]
                {
                    new[] { ("Beholder øst", false, true, (DateTime?)null) },
                    new[] { ("Beholder øst", false, true, (DateTime?)null) }
                }), "the tank matrix shows the table's tank as its own");
            Assert.That(tree.Model.Select(x => (x.Id, x.Name, x.Kind, x.ParentId)),
                Is.EqualTo(new[] { (tankId, "Beholder øst", PropertyLocationKind.Outdoor, (int?)null) }),
                "the table's row is the tank's area");
            Assert.That(await AreasOfAsync(table), Is.EqualTo(await AreasOfAsync(matrix)));
        });

        // Afslut on a tank row is the matrix's Nedlæg, with the reason; Genåbn is its Genopret.
        Ok(await TanksAsync(x => x.CloseTankAsync(tankId, new MiljoetilsynTankCloseModel { Reason = "Revet ned" })));
        var whileClosed = (await TanksAsync(x => x.GetSetupAsync([table]))).Model.Properties.Single().Tanks.Single();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var closedAreas = (await new PropertyCardService(db).GetClosedAreasAsync(table)).Model;
            var tank = await db.PropertyTanks.AsNoTracking().SingleAsync(x => x.PropertyLocationId == tankId);
            Assert.Multiple(async () =>
            {
                Assert.That((whileClosed.ClosedAt != null, whileClosed.ClosedReason), Is.EqualTo((true, (string?)"Revet ned")));
                Assert.That(closedAreas.Select(x => x.Id), Is.EqualTo(new[] { tankId }), "under Afsluttede");
                Assert.That((await SharedAsync(x => x.GetTreeAsync(table))).Model, Is.Empty);
                Assert.That((tank.WorkflowState, tank.IsOpen, tank.HasAlarm), Is.EqualTo((Constants.WorkflowStates.Created, false, true)),
                    "the tank row and its data are kept");
            });
        }

        Ok(await TanksAsync(x => x.ReopenTankAsync(tankId)));
        var reopened = (await TanksAsync(x => x.GetSetupAsync([table]))).Model.Properties.Single().Tanks.Single();
        Assert.That((reopened.Id, reopened.Name, reopened.IsOpen, reopened.HasAlarm, reopened.ClosedAt, reopened.ClosedReason),
            Is.EqualTo((tankId, "Beholder øst", false, true, (DateTime?)null, (string?)null)));
    }

    [Test]
    public async Task OldTank_FetchedInTheTable_IsTheOldFlowsOutdoorArea_AndClosesWithItsHistory()
    {
        var propertyId = await NewPropertyAsync();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var area = new Area { Type = AreaTypesEnum.Type2 };
            await area.Create(db);
            var rule = new AreaRule { AreaId = area.Id, PropertyId = propertyId, Type = AreaRuleT2TypesEnum.Open };
            await rule.Create(db);
            await new AreaRuleTranslation { AreaRuleId = rule.Id, LanguageId = 1, Name = "Gammel beholder" }.Create(db);
        }

        // "Hent gyllebeholdere": the old flow's list and import, unchanged.
        var offered = await RequestAsync<IComplianceLocationService, Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationDataResult<List<string>>>(
            x => x.GetTankNamesAsync(propertyId));
        Assert.That(offered.Model, Is.EqualTo(new[] { "Gammel beholder" }));
        var imported = await RequestAsync<IComplianceLocationService, Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationDataResult<int>>(
            x => x.ImportTanksAsync(propertyId, ["Gammel beholder"]));
        Ok(imported);

        var id = (await SharedAsync(x => x.GetTreeAsync(propertyId))).Model.Single().Id;
        Ok(await SharedAsync(x => x.CloseAsync(id, closeControls: false)));

        await using var check = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await AreasOfAsync(propertyId), Is.EqualTo(new[]
            {
                ("Gammel beholder", PropertyLocationKind.Outdoor, (int?)null, true, true, $"{C}")
            }), "an outdoor Compliance area, closed and kept");
            Assert.That(await check.PropertyTanks.AnyAsync(x => x.PropertyLocationId == id), Is.False,
                "as before, an old tank is no Miljøtilsyn tank");
        });
    }
}
