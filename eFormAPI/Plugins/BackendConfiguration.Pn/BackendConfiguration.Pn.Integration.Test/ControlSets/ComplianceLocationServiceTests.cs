#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text;
using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The shared places of a property as "Compliance (ny)" sees them (p3s2): the tree of stables, rooms and outdoor
/// areas, its module rows, the refusals, the soft delete that closes live controls through Task 10's close action, and
/// the slurry-tank import that only reads the old area rules. The fixture's database is shared by its tests, so every
/// test works on a property of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceLocationServiceTests : ControlSetsTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private Task<T> CallAsync<T>(Func<IComplianceLocationService, Task<T>> call) => RequestAsync(call);

    private async Task<int> CreateAsync(int propertyId, PropertyLocationKind kind, string name, int? parentId = null)
    {
        var made = await CallAsync(x => x.CreateAsync(propertyId,
            new PropertyLocationCreateModel { ParentId = parentId, Kind = kind, Name = name }));
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task<List<PropertyLocationModel>> TreeAsync(int propertyId)
    {
        var tree = await CallAsync(x => x.GetTreeAsync(propertyId));
        Assert.That(tree.Success, Is.True, tree.Message);
        return tree.Model;
    }

    private static Task<int> StatusOfAsync(Func<Task> call) => ComplianceTemplateTestKit.StatusOfAsync(call);

    private static async Task<IReadOnlyList<string>> ErrorKeysOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e.ErrorKeys;
        }

        Assert.Fail("expected a refusal");
        return [];
    }

    /// <summary>A place another module made: the row and that module's row only, no Compliance row.</summary>
    private async Task<int> SeedOtherModulePlaceAsync(int propertyId, string name, int? parentId = null,
        LocationModule module = LocationModule.TailBite)
    {
        var db = BackendConfigurationPnDbContext!;
        var place = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = PropertyLocationKind.Stable, Name = name,
            SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await place.Create(db);
        await AddModuleRowAsync(place.Id, module);
        return place.Id;
    }

    private async Task AddModuleRowAsync(int placeId, LocationModule module) =>
        await new PropertyLocationModule
        {
            PropertyLocationId = placeId, Module = module, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(BackendConfigurationPnDbContext!);

    private async Task<int> SeedRolloutAsync()
    {
        var db = BackendConfigurationPnDbContext!;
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

    private async Task<ControlTaskLink> SeedLinkAsync(int rolloutId, int propertyId, int placeId, ControlState state,
        int controlTemplateId, int areaRulePlanningId = 0)
    {
        var link = new ControlTaskLink
        {
            ControlRolloutId = rolloutId, PropertyId = propertyId, ControlTemplateId = controlTemplateId,
            PropertyLocationId = placeId, LocationKey = placeId, Part = ControlTaskPart.Main, Generation = 1,
            AreaRulePlanningId = areaRulePlanningId, State = state, WrittenName = "Kontrol",
            LastChange = ControlChange.New, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await link.Create(BackendConfigurationPnDbContext!);
        return link;
    }

    private async Task<(PropertyLocation Place, List<PropertyLocationModule> Modules)> ReadAsync(int placeId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var place = await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == placeId);
        var modules = await db.PropertyLocationModules.AsNoTracking().Where(x => x.PropertyLocationId == placeId)
            .OrderBy(x => x.Id).ToListAsync();
        return (place, modules);
    }

    /// <summary>Every column that can change, of every row of the three tables the old area screens own.</summary>
    private async Task<string> AreaRowsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rules = await db.AreaRules.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.AreaId, x.PropertyId, x.WorkflowState, x.Version, x.UpdatedAt, x.EformId, x.FolderId })
            .ToListAsync();
        var translations = await db.AreaRuleTranslations.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.AreaRuleId, x.Name, x.LanguageId, x.WorkflowState, x.Version, x.UpdatedAt })
            .ToListAsync();
        var plannings = await db.AreaRulePlannings.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.AreaRuleId, x.Status, x.ItemPlanningId, x.WorkflowState, x.Version, x.UpdatedAt })
            .ToListAsync();
        return JsonSerializer.Serialize(new { rules, translations, plannings });
    }

    // ------------------------------------------------------------------ the tree

    [Test]
    public async Task Create_NestedKinds_Tree_ShowsCompliancePlacesOnly()
    {
        var property = await SeedPropertyAsync("Nordgården");
        var stable1 = await CreateAsync(property, PropertyLocationKind.Stable, "Stald 1");
        var room = await CreateAsync(property, PropertyLocationKind.Room, "Rum A", stable1);
        var outdoorInRoom = await CreateAsync(property, PropertyLocationKind.Outdoor, "Gård", room);
        var stable2 = await CreateAsync(property, PropertyLocationKind.Stable, "Stald 2");
        var outdoor = await CreateAsync(property, PropertyLocationKind.Outdoor, "Plads");
        var stableUnderOutdoor = await CreateAsync(property, PropertyLocationKind.Stable, "Lade", outdoor);
        // Another module's places: one at the top and one inside a Compliance stable. Neither is listed.
        await SeedOtherModulePlaceAsync(property, "Halebid-stald");
        await SeedOtherModulePlaceAsync(property, "Halebid-sti", stable1);
        // A place of another property is not listed either.
        await CreateAsync(PropertyId, PropertyLocationKind.Stable, "Stald 1");

        var tree = await TreeAsync(property);

        Assert.That(tree.Select(x => x.Name), Is.EqualTo(new[] { "Stald 1", "Stald 2", "Plads" }));
        var stable1Node = tree[0];
        var roomNode = stable1Node.Children.Single();
        var outdoorNode = tree[2];
        Assert.Multiple(() =>
        {
            Assert.That(stable1Node.Id, Is.EqualTo(stable1));
            Assert.That(stable1Node.ParentId, Is.Null);
            Assert.That(stable1Node.Kind, Is.EqualTo(PropertyLocationKind.Stable));
            Assert.That(stable1Node.Modules, Is.EqualTo(new[] { LocationModule.Compliance }));
            Assert.That(stable1Node.LiveControlCount, Is.Zero);
            Assert.That(roomNode.Id, Is.EqualTo(room));
            Assert.That(roomNode.ParentId, Is.EqualTo(stable1));
            Assert.That(roomNode.Kind, Is.EqualTo(PropertyLocationKind.Room));
            Assert.That(roomNode.Children.Single().Id, Is.EqualTo(outdoorInRoom));
            Assert.That(roomNode.Children.Single().Kind, Is.EqualTo(PropertyLocationKind.Outdoor));
            Assert.That(tree[1].Id, Is.EqualTo(stable2));
            Assert.That(tree[1].Children, Is.Empty);
            Assert.That(outdoorNode.Children.Single().Id, Is.EqualTo(stableUnderOutdoor));
            Assert.That(outdoorNode.Children.Single().Kind, Is.EqualTo(PropertyLocationKind.Stable));
            Assert.That(stable1Node.SortOrder, Is.LessThan(tree[1].SortOrder));
        });

        // What Task 8 expands AppliesTo with: the live Compliance places of one kind, never another module's.
        var stables = await CallAsync(x => ((ComplianceLocationService)x)
            .GetComplianceLocationsAsync(property, PropertyLocationKind.Stable, CancellationToken.None));
        Assert.That(stables.Select(x => x.Id), Is.EquivalentTo(new[] { stable1, stable2, stableUnderOutdoor }));
        var outdoors = await CallAsync(x => ((ComplianceLocationService)x)
            .GetComplianceLocationsAsync(property, PropertyLocationKind.Outdoor, CancellationToken.None));
        Assert.That(outdoors.Select(x => x.Id), Is.EquivalentTo(new[] { outdoorInRoom, outdoor }));
    }

    [Test]
    public async Task Tree_CountsLiveControlsPerPlace()
    {
        var property = await SeedPropertyAsync("Tællegården");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald");
        var rollout = await SeedRolloutAsync();
        await SeedLinkAsync(rollout, property, stable, ControlState.Running, 1);
        await SeedLinkAsync(rollout, property, stable, ControlState.NotStarted, 2);
        await SeedLinkAsync(rollout, property, stable, ControlState.Closed, 3);

        var tree = await TreeAsync(property);

        Assert.That(tree.Single().LiveControlCount, Is.EqualTo(2), "a closed control is not live");
    }

    [Test]
    public async Task Create_SetsComplianceModuleRow()
    {
        var property = await SeedPropertyAsync("Østergården");

        var id = await CreateAsync(property, PropertyLocationKind.Room, "  Mælkerum  ");

        var (place, modules) = await ReadAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(place.PropertyId, Is.EqualTo(property));
            Assert.That(place.ParentId, Is.Null);
            Assert.That(place.Kind, Is.EqualTo(PropertyLocationKind.Room));
            Assert.That(place.Name, Is.EqualTo("Mælkerum"), "trimmed");
            Assert.That(place.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(modules.Select(x => (x.Module, x.WorkflowState)),
                Is.EqualTo(new[] { (LocationModule.Compliance, Constants.WorkflowStates.Created) }));
        });
    }

    [Test]
    public async Task Create_OnMissingProperty_OrWithUnknownKind_Refused()
    {
        Assert.That(await StatusOfAsync(() => CallAsync(x => x.CreateAsync(987654,
                new PropertyLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald" }))),
            Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That(await StatusOfAsync(() => CallAsync(x => x.CreateAsync(PropertyId,
                new PropertyLocationCreateModel { Kind = (PropertyLocationKind)9, Name = "Stald" }))),
            Is.EqualTo(StatusCodes.Status400BadRequest));
    }

    // ------------------------------------------------------------------ refusals

    [Test]
    public async Task Update_ParentOnOtherPropertyOrDescendant_Refused()
    {
        var property = await SeedPropertyAsync("Vestergården");
        var other = await SeedPropertyAsync("Naboen");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald");
        var room = await CreateAsync(property, PropertyLocationKind.Room, "Rum", stable);
        var grandChild = await CreateAsync(property, PropertyLocationKind.Outdoor, "Fold", room);
        var foreign = await CreateAsync(other, PropertyLocationKind.Stable, "Nabostald");
        var hidden = await SeedOtherModulePlaceAsync(property, "Halebid");
        var before = await ReadAsync(stable);

        foreach (var parentId in new[] { foreign, room, grandChild, stable, hidden, 987654 })
        {
            Assert.That(await StatusOfAsync(() => CallAsync(x => x.UpdateAsync(stable,
                    new PropertyLocationUpdateModel { ParentId = parentId, Name = "Stald", SortOrder = 5 }))),
                Is.EqualTo(StatusCodes.Status400BadRequest), $"parent {parentId}");
        }

        Assert.That(await StatusOfAsync(() => CallAsync(x => x.CreateAsync(property,
                new PropertyLocationCreateModel { ParentId = foreign, Kind = PropertyLocationKind.Room, Name = "Rum" }))),
            Is.EqualTo(StatusCodes.Status400BadRequest), "create under another property's place");

        var after = await ReadAsync(stable);
        Assert.That((after.Place.ParentId, after.Place.Name, after.Place.SortOrder, after.Place.Version),
            Is.EqualTo((before.Place.ParentId, before.Place.Name, before.Place.SortOrder, before.Place.Version)));

        // A move to a place that is not below it, a new name and a sort order are taken.
        var moved = await CallAsync(x => x.UpdateAsync(grandChild,
            new PropertyLocationUpdateModel { ParentId = stable, Name = "Udeareal", SortOrder = 7 }));
        Assert.That(moved.Success, Is.True, moved.Message);
        var (place, _) = await ReadAsync(grandChild);
        Assert.That((place.ParentId, place.Name, place.SortOrder, place.Kind),
            Is.EqualTo(((int?)stable, "Udeareal", 7, PropertyLocationKind.Outdoor)));
        var toTop = await CallAsync(x => x.UpdateAsync(grandChild,
            new PropertyLocationUpdateModel { ParentId = null, Name = "Udeareal", SortOrder = 7 }));
        Assert.That(toTop.Success, Is.True, toTop.Message);
        Assert.That((await ReadAsync(grandChild)).Place.ParentId, Is.Null);

        Assert.That(await StatusOfAsync(() => CallAsync(x => x.UpdateAsync(hidden,
                new PropertyLocationUpdateModel { Name = "Halebid" }))),
            Is.EqualTo(StatusCodes.Status404NotFound), "another module's place is not Compliance's to edit");
    }

    [Test]
    public async Task Create_DuplicateSiblingName_Refused()
    {
        var property = await SeedPropertyAsync("Søndergården");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald 1");
        var room = await CreateAsync(property, PropertyLocationKind.Room, "Rum", stable);

        foreach (var name in new[] { "Stald 1", " stald 1 " })
        {
            Assert.That(await ErrorKeysOfAsync(() => CallAsync(x => x.CreateAsync(property,
                    new PropertyLocationCreateModel { Kind = PropertyLocationKind.Outdoor, Name = name }))),
                Is.EqualTo(new[] { ComplianceLocationErrors.NameTaken }), name);
        }

        Assert.That(await ErrorKeysOfAsync(() => CallAsync(x => x.UpdateAsync(room,
                new PropertyLocationUpdateModel { ParentId = null, Name = "Stald 1" }))),
            Is.EqualTo(new[] { ComplianceLocationErrors.NameTaken }), "moved next to a sibling of that name");

        // The same name under another parent, on another property, or once the sibling is deleted, is taken.
        await CreateAsync(property, PropertyLocationKind.Room, "Stald 1", stable);
        await CreateAsync(PropertyId, PropertyLocationKind.Stable, "Stald 1");
        var gone = await CreateAsync(property, PropertyLocationKind.Stable, "Stald 2");
        Assert.That((await CallAsync(x => x.DeleteAsync(gone, false))).Success, Is.True);
        await CreateAsync(property, PropertyLocationKind.Stable, "Stald 2");
        // Renaming a place to its own name is no clash.
        Assert.That((await CallAsync(x => x.UpdateAsync(stable,
            new PropertyLocationUpdateModel { Name = "Stald 1", SortOrder = 3 }))).Success, Is.True);
    }

    [Test]
    public async Task Create_Name251_Refused()
    {
        var property = await SeedPropertyAsync("Langgården");

        foreach (var name in new[] { new string('a', 251), "", "   " })
        {
            Assert.That(await ErrorKeysOfAsync(() => CallAsync(x => x.CreateAsync(property,
                    new PropertyLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = name }))),
                Is.EqualTo(new[] { ComplianceLocationErrors.NameInvalid }), $"length {name.Length}");
        }

        var id = await CreateAsync(property, PropertyLocationKind.Stable, new string('a', 250));
        Assert.That(await StatusOfAsync(() => CallAsync(x => x.UpdateAsync(id,
                new PropertyLocationUpdateModel { Name = new string('b', 251) }))),
            Is.EqualTo(StatusCodes.Status400BadRequest));
        Assert.That(await BackendConfigurationPnDbContext!.PropertyLocations.CountAsync(x => x.PropertyId == property),
            Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ delete

    [Test]
    public async Task Delete_WithoutControls_IsSoft_AndRemovesModuleRows()
    {
        var property = await SeedPropertyAsync("Slettegården");
        var shared = await CreateAsync(property, PropertyLocationKind.Stable, "Fælles stald");
        await AddModuleRowAsync(shared, LocationModule.TailBite);
        var child = await CreateAsync(property, PropertyLocationKind.Room, "Rum", shared);
        var otherModuleChild = await SeedOtherModulePlaceAsync(property, "Halebid-sti", shared, LocationModule.Board);
        var alone = await CreateAsync(property, PropertyLocationKind.Outdoor, "Plads");
        var rollout = await SeedRolloutAsync();
        await SeedLinkAsync(rollout, property, child, ControlState.Closed, 1);

        Assert.That((await CallAsync(x => x.DeleteAsync(shared, false))).Success, Is.True);
        Assert.That((await CallAsync(x => x.DeleteAsync(alone, false))).Success, Is.True);

        var sharedRows = await ReadAsync(shared);
        var childRows = await ReadAsync(child);
        var otherRows = await ReadAsync(otherModuleChild);
        var aloneRows = await ReadAsync(alone);
        Assert.Multiple(() =>
        {
            Assert.That(sharedRows.Modules.Select(x => (x.Module, x.WorkflowState)), Is.EqualTo(new[]
            {
                (LocationModule.Compliance, Removed), (LocationModule.TailBite, Constants.WorkflowStates.Created)
            }), "only the Compliance row goes");
            Assert.That(sharedRows.Place.WorkflowState, Is.Not.EqualTo(Removed), "another module still uses it");
            Assert.That(childRows.Modules.Single().WorkflowState, Is.EqualTo(Removed));
            Assert.That(childRows.Place.WorkflowState, Is.EqualTo(Removed), "a child goes with its place");
            Assert.That(otherRows.Modules.Single().WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(otherRows.Place.WorkflowState, Is.Not.EqualTo(Removed), "another module's child stays");
            Assert.That(aloneRows.Place.WorkflowState, Is.EqualTo(Removed), "soft: the row is still there");
            Assert.That(aloneRows.Modules.Single().WorkflowState, Is.EqualTo(Removed));
        });
        Assert.That(await TreeAsync(property), Is.Empty);
        Assert.That(await StatusOfAsync(() => CallAsync(x => x.DeleteAsync(alone, false))),
            Is.EqualTo(StatusCodes.Status404NotFound), "a deleted place is gone");
    }

    [Test]
    public async Task Delete_WithLiveControls_NotConfirmed_Answers409()
    {
        var property = await SeedPropertyAsync("Kontrolgården");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald");
        var room = await CreateAsync(property, PropertyLocationKind.Room, "Rum", stable);
        var rollout = await SeedRolloutAsync();
        await SeedLinkAsync(rollout, property, room, ControlState.Running, 1);
        var calls = new List<int>();

        var service = new ComplianceLocationService(CreateFreshBackendConfigurationDbContext(), Spy(calls));
        var refusal = await ErrorKeysOfAsync(() => service.DeleteAsync(stable, false));
        Assert.That(await StatusOfAsync(() => service.DeleteAsync(room, false)), Is.EqualTo(StatusCodes.Status409Conflict));

        Assert.That(refusal, Is.EqualTo(new[] { ComplianceLocationErrors.HasLiveControls }));
        Assert.That(DanishText(ComplianceLocationErrors.HasLiveControls), Is.EqualTo("Luk kontrollerne på stedet?"));
        Assert.That(calls, Is.Empty, "nothing closed");
        foreach (var id in new[] { stable, room })
        {
            var (place, modules) = await ReadAsync(id);
            Assert.That(place.WorkflowState, Is.Not.EqualTo(Removed));
            Assert.That(modules.Single().WorkflowState, Is.Not.EqualTo(Removed));
        }
    }

    [Test]
    public async Task Delete_WithLiveControls_Confirmed_ClosesEachLink_DeletesNoTask()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        var property = await SeedPropertyAsync("Lukkegården");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald");
        var room = await CreateAsync(property, PropertyLocationKind.Room, "Rum", stable);
        var quiet = await CreateAsync(property, PropertyLocationKind.Room, "Stille rum", stable);
        var rollout = await SeedRolloutAsync();
        var onStable = await SeedLinkAsync(rollout, property, stable, ControlState.NotStarted, 1, TaskId);
        var onRoom = await SeedLinkAsync(rollout, property, room, ControlState.Paused, 2, TaskId);
        await SeedLinkAsync(rollout, property, quiet, ControlState.Closed, 3, TaskId);
        var areaRowsBefore = await AreaRowsAsync();
        var calls = new List<int>();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var deleted = await new ComplianceLocationService(db, Spy(calls)).DeleteAsync(stable, true);

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(calls, Is.EquivalentTo(new[] { stable, room }), "the close action got each place with live controls");
        Assert.That(await AreaRowsAsync(), Is.EqualTo(areaRowsBefore), "no task deleted or changed");
        await using var read = CreateFreshBackendConfigurationDbContext();
        var links = await read.ControlTaskLinks.AsNoTracking().Where(x => x.Id == onStable.Id || x.Id == onRoom.Id)
            .ToListAsync();
        Assert.That(links.Select(x => x.WorkflowState), Has.None.EqualTo(Removed), "links are closed, never deleted");
        foreach (var id in new[] { stable, room, quiet })
        {
            Assert.That((await ReadAsync(id)).Place.WorkflowState, Is.EqualTo(Removed));
        }
    }

    [Test]
    public async Task Delete_ChildAddedMeanwhile_409WritesNothing_ThenDeletesBoth()
    {
        var property = await SeedPropertyAsync("Imensgården");
        var stable = await CreateAsync(property, PropertyLocationKind.Stable, "Stald");
        var rollout = await SeedRolloutAsync();
        await SeedLinkAsync(rollout, property, stable, ControlState.Running, 1);
        int? child = null;
        // The close runs between the delete's first read and its transaction: a child made there (once) is what a
        // concurrent create does.
        CloseLinksAtLocation addChildWhileClosing = async placeId =>
        {
            child ??= await CreateAsync(property, PropertyLocationKind.Room, "Nyt rum", stable);
            return [placeId * 10];
        };

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var service = new ComplianceLocationService(db, addChildWhileClosing);
            ComplianceRequestException? refusal = null;
            try
            {
                await service.DeleteAsync(stable, true);
            }
            catch (ComplianceRequestException e)
            {
                refusal = e;
            }

            Assert.That(refusal, Is.Not.Null, "expected a refusal");
            Assert.That((refusal!.StatusCode, refusal.ErrorKeys),
                Is.EqualTo((StatusCodes.Status409Conflict, new[] { ComplianceLocationErrors.ChangedMeanwhile })));
        }

        Assert.That(DanishText(ComplianceLocationErrors.ChangedMeanwhile),
            Is.EqualTo("Der er kommet et område under stedet imens. Genindlæs siden, og prøv igen."));
        foreach (var id in new[] { stable, child!.Value })
        {
            var (place, modules) = await ReadAsync(id);
            Assert.That(place.WorkflowState, Is.Not.EqualTo(Removed), $"place {id} stays");
            Assert.That(modules.Single().WorkflowState, Is.Not.EqualTo(Removed), $"the Compliance row of {id} stays");
        }

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var deleted = await new ComplianceLocationService(db, addChildWhileClosing).DeleteAsync(stable, true);
            Assert.That(deleted.Success, Is.True, deleted.Message);
        }

        foreach (var id in new[] { stable, child.Value })
        {
            Assert.That((await ReadAsync(id)).Place.WorkflowState, Is.EqualTo(Removed),
                "read again, the child goes with its place");
        }
    }

    private static CloseLinksAtLocation Spy(List<int> calls) => placeId =>
    {
        calls.Add(placeId);
        return Task.FromResult<IReadOnlyList<int>>([placeId * 10]);
    };

    private static string DanishText(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        using var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.Resources.localization.json");
        Assert.That(stream, Is.Not.Null);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        return json.RootElement.EnumerateArray().Where(e => e.GetProperty("Key").GetString() == key)
            .Select(e => e.GetProperty("LocalizedValue").GetProperty("da").GetString()!).Single();
    }

    // ------------------------------------------------------------------ slurry tanks

    [Test]
    public async Task ImportTanks_ListsLiveType2Names_WritesNoAreaRuleRow()
    {
        var property = await SeedPropertyAsync("Gyllegården");
        var other = await SeedPropertyAsync("Nabogården");
        await SeedRuleAsync(property, "03. Flydelag", "Gylletank 1");
        await SeedRuleAsync(property, "03. Flydelag", "Gylletank 2");
        await SeedRuleAsync(property, "03. Flydelag", "Gylletank 3");
        await SeedRuleAsync(property, "03. Flydelag", "Gylletank gammel", removed: true);
        await SeedRuleAsync(property, "01. Log books", "Logbog");
        await SeedRuleAsync(other, "03. Flydelag", "Nabotank");
        // A tank already made a place is not offered again; another kind of place with the name does not count.
        await CreateAsync(property, PropertyLocationKind.Outdoor, "Gylletank 2");
        var barn = await CreateAsync(property, PropertyLocationKind.Stable, "Lade");
        await CreateAsync(property, PropertyLocationKind.Room, "Gylletank 3", barn);
        var areaRowsBefore = await AreaRowsAsync();

        var offered = await CallAsync(x => x.GetTankNamesAsync(property));
        Assert.That(offered.Success, Is.True, offered.Message);
        Assert.That(offered.Model, Is.EqualTo(new[] { "Gylletank 1", "Gylletank 3" }));

        Assert.That(await StatusOfAsync(() => CallAsync(x => x.ImportTanksAsync(property, ["Nabotank"]))),
            Is.EqualTo(StatusCodes.Status400BadRequest), "only an offered name is imported");
        var imported = await CallAsync(x => x.ImportTanksAsync(property, ["Gylletank 1", "Gylletank 3"]));
        Assert.That(imported.Success, Is.True, imported.Message);
        Assert.That(imported.Model, Is.EqualTo(2));

        var tree = await TreeAsync(property);
        var tanks = tree.Where(x => x.Kind == PropertyLocationKind.Outdoor).ToList();
        Assert.That(tanks.Select(x => x.Name), Is.EquivalentTo(new[] { "Gylletank 1", "Gylletank 2", "Gylletank 3" }),
            "imported at the top of the tree");
        Assert.That(tanks.SelectMany(x => x.Modules).Distinct(), Is.EqualTo(new[] { LocationModule.Compliance }));
        Assert.That((await CallAsync(x => x.GetTankNamesAsync(property))).Model, Is.Empty);
        Assert.That(await AreaRowsAsync(), Is.EqualTo(areaRowsBefore), "the import only reads the area rules");
    }

    private async Task SeedRuleAsync(int propertyId, string area, string name, bool removed = false)
    {
        var db = BackendConfigurationPnDbContext!;
        var areaId = await db.AreaTranslations.Where(x => x.Name == area).Select(x => x.AreaId).FirstAsync();
        var danish = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        var rule = new AreaRule
        {
            AreaId = areaId, PropertyId = propertyId, EformName = "Gylleform", RepeatType = 3, RepeatEvery = 1,
            AreaRuleTranslations =
                [new AreaRuleTranslation { LanguageId = danish, Name = name, CreatedByUserId = 1, UpdatedByUserId = 1 }],
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rule.Create(db);
        if (removed)
        {
            await rule.Delete(db);
        }

        Assert.That(await db.Areas.Where(x => x.Id == areaId).Select(x => x.Type).SingleAsync(),
            Is.EqualTo(area == "03. Flydelag" ? AreaTypesEnum.Type2 : AreaTypesEnum.Type1), area);
    }
}
