#nullable enable
// Part 3's namespace: these Kemi tests drive "Områder" (SharedLocationService), which reads and writes ControlSets and
// ControlTaskLinks; NewTableGuard exempts exactly that namespace.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Grpc.Chemicals;
using BackendConfiguration.Pn.Infrastructure.Models.Chemicals;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.ChemicalReporting;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using global::Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R15 (Kemi 6b): Kemi's places are shared areas. A Kemi place is a live, open area that Kemi uses with a live details
/// row; Kemi's own writes and "Områder" act on the same rows. Each test makes its own property. The Kemi service and
/// "Områder" each run on a fresh context, so no test reads another's tracked rows.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ChemicalSharedAreasTests : ChemicalTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule K = LocationModule.Chemicals;
    private static readonly ChemicalCaller Web = ChemicalCaller.Web(TestUserId);

    private readonly List<BackendConfigurationPnDbContext> _contexts = [];

    [TearDown]
    public async Task DisposeContexts()
    {
        foreach (var context in _contexts)
        {
            await context.DisposeAsync();
        }

        _contexts.Clear();
    }

    // ------------------------------------------------------------------ helpers

    private BackendConfigurationPnDbContext Fresh()
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _contexts.Add(db);
        return db;
    }

    private ChemicalInventoryService Kemi() => CreateInventoryService(Fresh(), null);

    private SharedLocationService Areas(CloseLinksAtLocation? close = null)
    {
        var db = Fresh();
        return new SharedLocationService(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), close);
    }

    private async Task<int> AreaAsync(int propertyId, int? parentId, string name, params LocationModule[] modules)
    {
        var db = Fresh();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = parentId is null ? PropertyLocationKind.Stable : PropertyLocationKind.Room,
            Name = name, SortOrder = 1024,
        };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        if (modules.Contains(K))
        {
            await ChemicalPlaces.AddAsync(db, area.Id, TestUserId);
        }

        return area.Id;
    }

    private async Task<PropertyLocation> StoredAreaAsync(int areaId) =>
        await Fresh().PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == areaId);

    private async Task<List<LocationModule>> LiveModulesAsync(int areaId) =>
        await Fresh().PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed)
            .OrderBy(x => x.Module).Select(x => x.Module).ToListAsync();

    private async Task<ChemicalPlaceDetail?> DetailRowAsync(int areaId) =>
        await Fresh().ChemicalPlaceDetails.AsNoTracking().SingleOrDefaultAsync(x => x.PropertyLocationId == areaId);

    private async Task<List<ChemicalLocationModel>> KemiListAsync(int propertyId) =>
        (await Kemi().GetAllPropertiesLocationsAsync(Web)).Locations.Where(l => l.PropertyId == propertyId).ToList();

    private async Task CloseAreaAsync(int areaId)
    {
        var closed = await Areas().CloseAsync(areaId, closeControls: false);
        Assert.That(closed.Success, Is.True, closed.Message);
    }

    private static async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<Task> call)
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => call());
        return (e!.StatusCode, e.ErrorKeys);
    }

    private async Task<int> SeedLiveControlAsync(int propertyId, int areaId)
    {
        var db = Fresh();
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rollout.Create(db);
        var link = new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = propertyId, ControlTemplateId = areaId, PropertyLocationId = areaId,
            LocationKey = areaId, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Running,
            WrittenName = "Kontrol", LastChange = ControlChange.New, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await link.Create(db);
        return link.Id;
    }

    private static CloseLinksAtLocation Spy(List<int> calls) => areaId =>
    {
        calls.Add(areaId);
        return Task.FromResult<IReadOnlyList<int>>([areaId]);
    };

    private async Task<int> OpenPlacementAsync(int areaId)
    {
        var chemical = await ChemicalRegisterSeed.AddChemicalAsync(ChemicalsDbContext!, $"Kemi {Guid.NewGuid():N}", "1-1");
        return (await CreatePlacementAsync(areaId, chemical.ChemicalId)).Id;
    }

    // ------------------------------------------------------------------ Kemi's create

    [Test]
    public async Task Create_SameNameAsAnOpenTopLevelArea_LinksIt_AndAddsNoArea()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C);

        var created = await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "lade", "Bag døren", null));

        Assert.That(created.Id, Is.EqualTo(lade));
        Assert.That((created.Name, created.Path, created.Description), Is.EqualTo(("Lade", "Lade", "Bag døren")));
        Assert.That(created.AlsoUsedIn, Is.EqualTo(new[] { C }));
        Assert.That(await LiveModulesAsync(lade), Is.EqualTo(new[] { C, K }));
        Assert.That(await Fresh().PropertyLocations.CountAsync(x => x.PropertyId == property.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_WithNoSuchArea_MakesATopLevelRoomWithNoType()
    {
        var property = await CreatePropertyAsync();

        var created = await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "Kemirum", "", null));

        var area = await StoredAreaAsync(created.Id);
        Assert.That((area.Kind, area.ParentId, area.AreaTypeId, area.Name),
            Is.EqualTo((PropertyLocationKind.Room, (int?)null, (int?)null, "Kemirum")));
        Assert.That(await LiveModulesAsync(created.Id), Is.EqualTo(new[] { K }));
        Assert.That(created.AlsoUsedIn, Is.Empty);
        Assert.That(created.Path, Is.EqualTo("Kemirum"), "a top-level place's path is its name");
    }

    [Test]
    public async Task Create_NameOfAClosedArea_IsRefusedAsAreaClosed()
    {
        var property = await CreatePropertyAsync();
        var shed = await AreaAsync(property.Id, null, "Skur", C);
        await CloseAreaAsync(shed);

        var ex = await Assert.ThrowsAsync<ChemicalAreaClosedException>(async () =>
            await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "Skur", "", null)));

        Assert.That(ex!.Message, Does.Contain("afsluttet område"));
        Assert.That(await LiveModulesAsync(shed), Is.EqualTo(new[] { C }), "a closed area is never linked");
    }

    [Test]
    public async Task Create_NameKemiAlreadyUses_IsAPlainConflict()
    {
        var property = await CreatePropertyAsync();
        await CreateLocationAsync(property.Id, "Kemirum");

        var ex = await Assert.ThrowsAsync<ChemicalConflictException>(async () =>
            await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "KEMIRUM", "", null)));

        Assert.That(ex, Is.Not.InstanceOf<ChemicalAreaClosedException>());
    }

    [Test]
    public async Task Create_SameNameAsAnAreaBelowAStable_IsNotLinked()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C);
        var nested = await AreaAsync(property.Id, stable, "Kemirum", C);

        var created = await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "Kemirum", "", null));

        Assert.That(created.Id, Is.Not.EqualTo(nested), "only open top-level areas of the name are joined");
        Assert.That(await LiveModulesAsync(nested), Is.EqualTo(new[] { C }));
    }

    // ------------------------------------------------------------------ update, archive, reorder

    [Test]
    public async Task Rename_OfASharedPlace_IsRefused_ItsDescriptionStillChanges()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);

        var ex = await Assert.ThrowsAsync<ChemicalPreconditionException>(async () =>
            await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(lade, "Laden", "", null)));
        var described = await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(lade, "Lade", "Ved porten", null));

        Assert.That(ex!.Message, Does.Contain("Compliance (ny) › Områder"));
        Assert.That((await StoredAreaAsync(lade)).Name, Is.EqualTo("Lade"));
        Assert.That(described.Description, Is.EqualTo("Ved porten"));
    }

    [Test]
    public async Task Rename_OfAKemiOnlyPlace_RenamesTheArea()
    {
        var property = await CreatePropertyAsync();
        var place = await CreateLocationAsync(property.Id, "Kemirum");

        var renamed = await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(place.Id, "Kemiskab", "", null));

        Assert.That((renamed.Name, renamed.Path), Is.EqualTo(("Kemiskab", "Kemiskab")));
        Assert.That((await StoredAreaAsync(place.Id)).Name, Is.EqualTo("Kemiskab"));
    }

    [Test]
    public async Task TwoNestedKemirum_UnderDifferentStables_CanBothBeEdited_AndShowTheirPaths()
    {
        var property = await CreatePropertyAsync();
        var first = await AreaAsync(property.Id, null, "Stald 1", C);
        var second = await AreaAsync(property.Id, null, "Stald 2", C);
        var a = await AreaAsync(property.Id, first, "Kemirum", K);
        var b = await AreaAsync(property.Id, second, "Kemirum", K);

        var editedA = await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(a, "Kemirum", "Venstre", null));
        var editedB = await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(b, "Kemirum", "Højre", null));

        Assert.That((editedA.Path, editedA.Description), Is.EqualTo(("Stald 1 › Kemirum", "Venstre")));
        Assert.That((editedB.Path, editedB.Description), Is.EqualTo(("Stald 2 › Kemirum", "Højre")));
    }

    [Test]
    public async Task Archive_OfASharedPlace_UnticksKemi_AndKeepsTheArea()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);

        var archived = await Kemi().ArchiveLocationAsync(Web, lade);

        Assert.That(archived.Archived, Is.True);
        Assert.That((await StoredAreaAsync(lade)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That(await LiveModulesAsync(lade), Is.EqualTo(new[] { C }));
        Assert.That((await DetailRowAsync(lade))!.WorkflowState, Is.EqualTo(Removed));
    }

    [Test]
    public async Task Archive_OfAKemiOnlyPlace_RemovesTheArea()
    {
        var property = await CreatePropertyAsync();
        var place = await CreateLocationAsync(property.Id, "Kemirum");

        await Kemi().ArchiveLocationAsync(Web, place.Id);

        Assert.That((await StoredAreaAsync(place.Id)).WorkflowState, Is.EqualTo(Removed));
    }

    [Test]
    public async Task Archive_OfAKemiOnlyPlaceWithAnAreaBelow_KeepsTheArea()
    {
        var property = await CreatePropertyAsync();
        var place = await CreateLocationAsync(property.Id, "Kemirum");
        await AreaAsync(property.Id, place.Id, "Hylde", K);

        await Kemi().ArchiveLocationAsync(Web, place.Id);

        Assert.That((await StoredAreaAsync(place.Id)).WorkflowState, Is.Not.EqualTo(Removed), "the child keeps it");
        Assert.That(await LiveModulesAsync(place.Id), Is.Empty);
    }

    [Test]
    public async Task Reorder_WritesOnlyKemisOwnOrder_NeverTheAreas()
    {
        var property = await CreatePropertyAsync();
        var a = await CreateLocationAsync(property.Id, "A", sortOrder: 1);
        var b = await CreateLocationAsync(property.Id, "B", sortOrder: 2);
        var areaOrder = new[] { (await StoredAreaAsync(a.Id)).SortOrder, (await StoredAreaAsync(b.Id)).SortOrder };

        var ordered = await Kemi().ReorderLocationsAsync(Web, property.Id, [b.Id, a.Id]);

        Assert.That(ordered.Select(l => (l.Id, l.SortOrder)), Is.EqualTo(new[] { (b.Id, 1), (a.Id, 2) }));
        Assert.That(new[] { (await StoredAreaAsync(a.Id)).SortOrder, (await StoredAreaAsync(b.Id)).SortOrder },
            Is.EqualTo(areaOrder));
    }

    // ------------------------------------------------------------------ "Områder"

    [Test]
    public async Task Close_WithAnOpenPlacement_IsLiveChemicals_BeforeAnyControlIsClosed()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C, K);
        var room = await AreaAsync(property.Id, stable, "Kemirum", C, K);
        await SeedLiveControlAsync(property.Id, stable);
        await OpenPlacementAsync(room);
        var calls = new List<int>();

        var refusal = await RefusalAsync(() => Areas(Spy(calls)).CloseAsync(stable, closeControls: true));

        Assert.That(refusal, Is.EqualTo((StatusCodes.Status409Conflict, (IReadOnlyList<string>)new[] { SharedLocationErrors.LiveChemicals })));
        Assert.That(calls, Is.Empty, "no control is closed for a refused close");
        Assert.That((await StoredAreaAsync(stable)).ClosedAt, Is.Null);
    }

    [Test]
    public async Task Delete_WithAnOpenPlacementBelow_IsLiveChemicals_BeforeAnyControlIsClosed()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C);
        var room = await AreaAsync(property.Id, stable, "Kemirum", C, K);
        await SeedLiveControlAsync(property.Id, stable);
        await OpenPlacementAsync(room);
        var calls = new List<int>();

        var refusal = await RefusalAsync(() => Areas(Spy(calls)).DeleteAsync(stable, closeControls: true));

        Assert.That(refusal, Is.EqualTo((StatusCodes.Status409Conflict, (IReadOnlyList<string>)new[] { SharedLocationErrors.LiveChemicals })));
        Assert.That(calls, Is.Empty);
        Assert.That((await StoredAreaAsync(room)).WorkflowState, Is.Not.EqualTo(Removed));
    }

    [Test]
    public async Task Delete_RemovesTheDetailsRowsOfTheSubtree()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C, K);
        var room = await AreaAsync(property.Id, stable, "Kemirum", K);

        var deleted = await Areas().DeleteAsync(stable, closeControls: false);

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That((await DetailRowAsync(stable))!.WorkflowState, Is.EqualTo(Removed));
        Assert.That((await DetailRowAsync(room))!.WorkflowState, Is.EqualTo(Removed));
        Assert.That((await KemiListAsync(property.Id)).Select(l => l.Archived), Is.All.True);
    }

    [Test]
    public async Task Close_LeavesEveryKemiListAndPicker_Reopen_BringsThePlaceBack()
    {
        var property = await CreatePropertyAsync();
        var place = await CreateLocationAsync(property.Id, "Kemirum");
        var chemical = await ChemicalRegisterSeed.AddChemicalAsync(ChemicalsDbContext!, $"Kemi {Guid.NewGuid():N}", "2-2");

        await CloseAreaAsync(place.Id);
        var whileClosed = await KemiListAsync(property.Id);
        Assert.That(async () => await Kemi().RegisterPlacementAsync(Web,
                new ChemicalRegisterPlacementCommand(place.Id, chemical.ChemicalId, null, "", null)),
            Throws.InstanceOf<ChemicalNotFoundException>());
        Assert.That(async () => await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(place.Id, "Kemirum", "", null)),
            Throws.InstanceOf<ChemicalNotFoundException>());

        var reopened = await Areas().ReopenAsync(place.Id);
        Assert.That(reopened.Success, Is.True, reopened.Message);
        var afterReopen = await KemiListAsync(property.Id);

        Assert.That(whileClosed.Single(l => l.Id == place.Id).Archived, Is.True);
        Assert.That(afterReopen.Single(l => l.Id == place.Id).Archived, Is.False);
        Assert.That(async () => await Kemi().RegisterPlacementAsync(Web,
                new ChemicalRegisterPlacementCommand(place.Id, chemical.ChemicalId, null, "", null)),
            Throws.Nothing);
    }

    [Test]
    public async Task Untick_WithAnOpenPlacement_IsModuleInUse()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);
        await OpenPlacementAsync(lade);

        var refusal = await RefusalAsync(() =>
            Areas().SetModulesAsync(lade, new SharedLocationModulesModel { Modules = [C] }));

        Assert.That(refusal, Is.EqualTo((StatusCodes.Status409Conflict, (IReadOnlyList<string>)new[] { SharedLocationErrors.ModuleInUse })));
        Assert.That(await LiveModulesAsync(lade), Is.EqualTo(new[] { C, K }));
    }

    [Test]
    public async Task Untick_WithoutPlacements_RemovesKemiAndTheDetailsRow()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);

        var done = await Areas().SetModulesAsync(lade, new SharedLocationModulesModel { Modules = [C] });

        Assert.That(done.Success, Is.True, done.Message);
        Assert.That(await LiveModulesAsync(lade), Is.EqualTo(new[] { C }));
        Assert.That((await DetailRowAsync(lade))!.WorkflowState, Is.EqualTo(Removed));
        Assert.That((await KemiListAsync(property.Id)).Single(l => l.Id == lade).Archived, Is.True);
    }

    [Test]
    public async Task Tick_AfterAnUntick_RevivesTheDetailsRow_WithItsDescriptionAndPhoto()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);
        await Kemi().UpdateLocationAsync(Web, new ChemicalUpdateLocationCommand(lade, "Lade", "Bag døren", null));
        var photo = await Kemi().SaveLocationPhotoAsync(Web, lade, [1, 2], "image/png");
        var rowId = (await DetailRowAsync(lade))!.Id;
        await Areas().SetModulesAsync(lade, new SharedLocationModulesModel { Modules = [C] });

        var ticked = await Areas().SetModulesAsync(lade, new SharedLocationModulesModel { Modules = [C, K] });

        Assert.That(ticked.Success, Is.True, ticked.Message);
        var revived = (await DetailRowAsync(lade))!;
        Assert.That((revived.Id, revived.WorkflowState), Is.EqualTo((rowId, Constants.WorkflowStates.Created)), "one row per area, revived");
        Assert.That((revived.Description, revived.PhotoFileName), Is.EqualTo(("Bag døren", photo.PhotoFileName)));
        Assert.That((await KemiListAsync(property.Id)).Single(l => l.Id == lade).Archived, Is.False);
    }

    [Test]
    public async Task Tick_BelowAnAreaWithoutKemi_IsAllowed_AndTheParentDoesNotBecomeAKemiPlace()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C);
        var room = await AreaAsync(property.Id, stable, "Kemirum", C);

        var ticked = await Areas().SetModulesAsync(room, new SharedLocationModulesModel { Modules = [C, K] });

        Assert.That(ticked.Success, Is.True, ticked.Message);
        Assert.That(await LiveModulesAsync(stable), Is.EqualTo(new[] { C }), "Kemi is exempt from closed upward");
        var places = await KemiListAsync(property.Id);
        Assert.That(places.Select(l => (l.Id, l.Path)), Is.EqualTo(new[] { (room, "Stald 1 › Kemirum") }));
    }

    [Test]
    public async Task Untick_OnAParent_WhileAnAreaBelowKeepsKemi_IsAllowed()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C, K);
        var room = await AreaAsync(property.Id, stable, "Kemirum", C, K);

        var unticked = await Areas().SetModulesAsync(stable, new SharedLocationModulesModel { Modules = [C] });

        Assert.That(unticked.Success, Is.True, unticked.Message);
        Assert.That(await LiveModulesAsync(room), Is.EqualTo(new[] { C, K }));
    }

    [Test]
    public async Task CreateInOmråder_BelowAKemiArea_GetsNoKemiByDefault()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C, K);

        var created = await Areas().CreateAsync(property.Id,
            new SharedLocationCreateModel { ParentId = stable, Kind = PropertyLocationKind.Room, Name = "Rum 1" });

        Assert.That(created.Success, Is.True, created.Message);
        Assert.That(await LiveModulesAsync(created.Model), Is.EqualTo(new[] { C }));
        Assert.That(await DetailRowAsync(created.Model), Is.Null);
    }

    [Test]
    public async Task Tree_OffersKemi_AndShowsItInBrugesI()
    {
        var property = await CreatePropertyAsync();
        var lade = await AreaAsync(property.Id, null, "Lade", C, K);

        var tree = await Areas().GetTreeAsync(property.Id);

        Assert.That(tree.Success, Is.True, tree.Message);
        var node = tree.Model.Single(x => x.Id == lade);
        Assert.That(node.Modules, Is.EqualTo(new[] { C, K }));
        Assert.That(node.AllowedModules, Does.Contain(K));
    }

    [Test]
    public async Task RenameOfAParentInOmråder_ShowsInTheKemiList_WithNoKemiWrite()
    {
        var property = await CreatePropertyAsync();
        var stable = await AreaAsync(property.Id, null, "Stald 1", C);
        var room = await AreaAsync(property.Id, stable, "Kemirum", K);
        var detailVersion = (await DetailRowAsync(room))!.Version;

        var renamed = await Areas().UpdateAsync(stable, new PropertyLocationUpdateModel { Name = "Stald A", SortOrder = 1024 });

        Assert.That(renamed.Success, Is.True, renamed.Message);
        Assert.That((await KemiListAsync(property.Id)).Single(l => l.Id == room).Path, Is.EqualTo("Stald A › Kemirum"));
        Assert.That((await DetailRowAsync(room))!.Version, Is.EqualTo(detailVersion), "no Kemi write");
    }

    // ------------------------------------------------------------------ history, gRPC, the shared write

    [Test]
    public async Task History_OfAClosedPlace_KeepsItsNameAndPhoto()
    {
        var property = await CreatePropertyAsync();
        var place = await CreateLocationAsync(property.Id, "Kemirum");
        await Kemi().SaveLocationPhotoAsync(Web, place.Id, [5, 6], "image/jpeg");
        var placement = await OpenPlacementAsync(place.Id);
        await Kemi().RemovePlacementAsync(Web, new ChemicalRemovePlacementCommand(placement, ChemicalRemovalReasonEnum.Used, null, ""));
        await CloseAreaAsync(place.Id);

        var events = await new ChemicalHistoryService(Fresh(), new ChemicalRegisterReader(ChemicalsDbContext!), Names)
            .GetAllAsync(property.Id, AroundNow());
        var (content, _) = await Kemi().GetLocationPhotoAsync(Web, place.Id);

        Assert.That(events.Single(e => e.Action == ChemicalHistoryActionEnum.Removed).LocationName, Is.EqualTo("Kemirum"));
        Assert.That(content, Is.EqualTo(new byte[] { 5, 6 }));
    }

    [Test]
    public async Task History_HasTheFourPlaceEvents()
    {
        var property = await CreatePropertyAsync();
        var created = await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "Kemirum", "", null));
        var renamed = await Areas().UpdateAsync(created.Id, new PropertyLocationUpdateModel { Name = "Kemiskab", SortOrder = 1024 });
        Assert.That(renamed.Success, Is.True, renamed.Message);
        await Kemi().SaveLocationPhotoAsync(Web, created.Id, [1], "image/jpeg");
        await Kemi().ArchiveLocationAsync(Web, created.Id);

        var events = await new ChemicalHistoryService(Fresh(), new ChemicalRegisterReader(ChemicalsDbContext!), Names)
            .GetAllAsync(property.Id, AroundNow());

        Assert.That(events.Select(e => e.Action), Is.SupersetOf(new[]
        {
            ChemicalHistoryActionEnum.LocationCreated, ChemicalHistoryActionEnum.LocationRenamed,
            ChemicalHistoryActionEnum.LocationPhotoChanged, ChemicalHistoryActionEnum.LocationArchived,
        }));
        var rename = events.Single(e => e.Action == ChemicalHistoryActionEnum.LocationRenamed);
        Assert.That((rename.OldValue, rename.NewValue, rename.LocationId), Is.EqualTo(("Kemirum", "Kemiskab", (int?)created.Id)));
        Assert.That(events.Where(e => e.LocationId == created.Id).Select(e => e.PropertyId), Is.All.EqualTo(property.Id));
    }

    [Test]
    public async Task GrpcCreate_OnTheNameOfAClosedArea_IsAlreadyExists_WithTheAreaClosedDetail()
    {
        var (propertyId, workerId, _) = await WorkerWith(ChemicalPermissionFlagsModel.None with { View = true, ManageLocations = true });
        var shed = await AreaAsync(propertyId, null, "Skur", C);
        await CloseAreaAsync(shed);
        await CreateLocationAsync(propertyId, "Kemirum");
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(workerId);
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(TestUserId);
        var sut = new ChemicalsGrpcService(Kemi(), resolver, userService, NullLogger<ChemicalsGrpcService>.Instance);
        var context = Substitute.For<ServerCallContext>();

        var closed = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.CreateLocation(new ChemicalCreateLocationRequest { PropertyId = propertyId, Name = "Skur" }, context));
        var duplicate = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.CreateLocation(new ChemicalCreateLocationRequest { PropertyId = propertyId, Name = "Kemirum" }, context));

        Assert.That((closed!.StatusCode, closed.Status.Detail), Is.EqualTo((StatusCode.AlreadyExists, ChemicalAreaClosedException.Detail)));
        Assert.That(duplicate!.StatusCode, Is.EqualTo(StatusCode.AlreadyExists));
        Assert.That(duplicate.Status.Detail, Is.Not.EqualTo(ChemicalAreaClosedException.Detail), "a plain duplicate keeps its message");
    }

    [Test]
    public async Task GrpcInventory_SendsPathAndAlsoUsedIn()
    {
        var (propertyId, workerId, _) = await WorkerWith(ChemicalPermissionFlagsModel.None with { View = true });
        var stable = await AreaAsync(propertyId, null, "Stald 1", C, LocationModule.TailBite);
        var room = await AreaAsync(propertyId, stable, "Kemirum", C, K);
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(workerId);
        var sut = new ChemicalsGrpcService(Kemi(), resolver, Substitute.For<IUserService>(), NullLogger<ChemicalsGrpcService>.Instance);

        var inventory = await sut.GetMyInventory(new ChemicalInventoryRequest(), Substitute.For<ServerCallContext>());

        var item = inventory.Locations.Single(l => l.Id == room);
        Assert.That((item.Name, item.Path), Is.EqualTo(("Kemirum", "Stald 1 › Kemirum")));
        Assert.That(item.AlsoUsedIn, Is.EqualTo(new[] { (int)C }));
    }

    [Test]
    public async Task SharedAreaWriter_OnAHalebidProperty_RunsUnderTheLock_AndRollsBackTheWholeWrite()
    {
        var property = await CreatePropertyAsync();
        var db = Fresh();
        await new TailBiteProperty { PropertyId = property.Id, Enabled = true }.Create(db);
        var writer = new SharedAreaWriter(db, new TailBitePropertyLock(db));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.RunAsync(property.Id, async () =>
        {
            var area = new PropertyLocation { PropertyId = property.Id, Kind = PropertyLocationKind.Room, Name = "Kemirum" };
            await area.Create(db);
            await ChemicalPlaces.AddAsync(db, area.Id, TestUserId);
            throw new InvalidOperationException("after both writes");
        }));

        Assert.That(await Fresh().PropertyLocations.AnyAsync(x => x.PropertyId == property.Id), Is.False, "one transaction");
        var created = await Kemi().CreateLocationAsync(Web, new ChemicalCreateLocationCommand(property.Id, "Kemirum", "", null));
        Assert.That(await DetailRowAsync(created.Id), Is.Not.Null, "Kemi's create runs through the lock on a Halebid property");
    }

    private static ChemicalHistoryQuery AroundNow()
    {
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, ChemicalAlertRules.Copenhagen).Date;
        return new ChemicalHistoryQuery(today.AddDays(-1), today.AddDays(1), null, null, null, 0, 100);
    }
}
