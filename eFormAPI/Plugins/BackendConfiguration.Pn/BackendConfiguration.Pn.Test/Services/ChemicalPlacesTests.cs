#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// R15 (Kemi 6b): a Kemi place is a shared area. Its path is built from the areas above it, the property root aside;
/// "Områder" offers Kemi at every depth, flat and outside "closed upward".
/// </summary>
[TestFixture]
public class ChemicalPlacesTests
{
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;
    private const LocationModule K = LocationModule.Chemicals;

    private BackendConfigurationPnDbContext _db = null!;

    [SetUp]
    public void SetUp() =>
        _db = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseInMemoryDatabase($"chemical-places-{Guid.NewGuid():N}").Options);

    [TearDown]
    public void TearDown() => _db.Dispose();

    private PropertyLocation Area(int propertyId, PropertyLocation? parent, string name,
        PropertyLocationKind kind = PropertyLocationKind.Room)
    {
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parent?.Id, Kind = kind, Name = name,
            WorkflowState = Constants.WorkflowStates.Created, UpdatedAt = DateTime.UtcNow,
        };
        _db.PropertyLocations.Add(area);
        _db.SaveChanges();
        return area;
    }

    private void Use(PropertyLocation area, params LocationModule[] modules)
    {
        foreach (var module in modules)
        {
            _db.PropertyLocationModules.Add(new PropertyLocationModule
            {
                PropertyLocationId = area.Id, Module = module, WorkflowState = Constants.WorkflowStates.Created,
            });
        }

        if (modules.Contains(K))
        {
            _db.ChemicalPlaceDetails.Add(new ChemicalPlaceDetail
            {
                PropertyLocationId = area.Id, SortOrder = area.Id, WorkflowState = Constants.WorkflowStates.Created,
            });
        }

        _db.SaveChanges();
    }

    private Property Property()
    {
        var property = new Property { Name = "Gården", WorkflowState = Constants.WorkflowStates.Created };
        _db.Properties.Add(property);
        _db.SaveChanges();
        return property;
    }

    [Test]
    public async Task Paths_JoinTheNamesFromTheTopDown_AndSkipThePropertyRoot()
    {
        var property = Property();
        var root = Area(property.Id, null, "Ejendommen", PropertyLocationKind.PropertyRoot);
        var stable = Area(property.Id, root, "Stald 1", PropertyLocationKind.Stable);
        var section = Area(property.Id, stable, "Sektion A", PropertyLocationKind.Room);
        var room = Area(property.Id, section, "Kemirum");
        var top = Area(property.Id, null, "Lade");

        var paths = await ChemicalPlaces.PathsAsync(_db, [property.Id]);

        Assert.That(paths[room.Id], Is.EqualTo("Stald 1 › Sektion A › Kemirum"));
        Assert.That(paths[stable.Id], Is.EqualTo("Stald 1"), "below the root, an area's path is its name");
        Assert.That(paths[top.Id], Is.EqualTo("Lade"), "a top-level area's path is its name");
    }

    [Test]
    public async Task Load_GivesPathAndAlsoUsedIn_InEnumOrder_WithoutKemiItself()
    {
        var property = Property();
        var stable = Area(property.Id, null, "Stald 1", PropertyLocationKind.Stable);
        Use(stable, C);
        var room = Area(property.Id, stable, "Kemirum");
        Use(room, T, K, C);
        var kemiOnly = Area(property.Id, null, "Skab");
        Use(kemiOnly, K);

        var places = await ChemicalPlaces.LoadAsync(_db, [property.Id]);

        Assert.That(places.Select(p => (p.Id, p.Path)), Is.EquivalentTo(new[] { (room.Id, "Stald 1 › Kemirum"), (kemiOnly.Id, "Skab") }));
        Assert.That(places.Single(p => p.Id == room.Id).AlsoUsedIn, Is.EqualTo(new[] { C, T }));
        Assert.That(places.Single(p => p.Id == kemiOnly.Id).AlsoUsedIn, Is.Empty);
        Assert.That(places.Select(p => p.Archived), Is.All.False);
    }

    [Test]
    public async Task Load_AClosedArea_IsArchived_AndKeepsItsPath()
    {
        var property = Property();
        var room = Area(property.Id, null, "Kemirum");
        Use(room, K);
        room.ClosedAt = DateTime.UtcNow;
        _db.SaveChanges();

        var place = (await ChemicalPlaces.LoadAsync(_db, [property.Id])).Single();

        Assert.That((place.Archived, place.Path), Is.EqualTo((true, "Kemirum")));
    }

    [Test]
    public void AvailableModules_OffersKemi_OnlyWhenTheCallerSaysSo()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SharedLocationService.AvailableModules(false, sharedAreasOn: false), Is.EqualTo(new[] { C }));
            Assert.That(SharedLocationService.AvailableModules(false, sharedAreasOn: false, chemicalsOn: true),
                Is.EqualTo(new[] { C, K }));
            Assert.That(SharedLocationService.AvailableModules(true, sharedAreasOn: false, chemicalsOn: true),
                Is.EqualTo(new[] { C, T, K }));
            Assert.That(SharedLocationService.AvailableModules(true, sharedAreasOn: true, chemicalsOn: true),
                Is.EqualTo(new[] { C, T, K, LocationModule.Adhoc, LocationModule.TankTasks }));
        });
    }

    [Test]
    public void AllowedModules_OffersKemi_BelowAParentWithoutKemi_ButKeepsClosedUpwardForTheRest()
    {
        var available = SharedLocationService.AvailableModules(true, sharedAreasOn: false, chemicalsOn: true);

        Assert.That(SharedLocationService.AllowedModules(available, [C], []), Is.EqualTo(new[] { C, K }));
        Assert.That(SharedLocationService.AllowedModules(available, [], []), Is.EqualTo(new[] { K }));
        Assert.That(SharedLocationService.AllowedModules(available, null, []), Is.EqualTo(new[] { C, T, K }));
    }

    [Test]
    public void ModuleName_IsDanish_ForTheAlsoUsedInText()
    {
        Assert.That(new[] { C, T, LocationModule.Adhoc }.Select(ChemicalPlaces.ModuleName),
            Is.EqualTo(new[] { "Compliance", "Halebid", "Opgaver" }));
    }
}
