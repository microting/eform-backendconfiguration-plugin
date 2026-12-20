#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using PropertyWorker = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PropertyWorker;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Concurrent rollout requests that have to make the "00. Logbøger" folder (Review Focus 1). Each fixture gets a
/// database of its own, because a test removes the tenant's Logbøger area, which other fixtures' properties use.
/// </summary>
public abstract class LogbookFolderRaceTestBase : ComplianceRolloutTestBase
{
    protected const string Removed = Constants.WorkflowStates.Removed;
    protected const string Logbooks = "00. Logbøger";

    /// <summary>A property linked to the tenant's worker, with no area and no folder.</summary>
    protected async Task<int> BarePropertyAsync(string name)
    {
        var tag = new PlanningTag { Name = name, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await tag.Create(ItemsPlanningPnDbContext!);
        var bc = BackendConfigurationPnDbContext!;
        var property = new BcProperty { Name = name, ItemPlanningTagId = tag.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await property.Create(bc);
        await new PropertyWorker { PropertyId = property.Id, WorkerId = SiteId, CreatedByUserId = 1, UpdatedByUserId = 1 }
            .Create(bc);
        return property.Id;
    }

    /// <summary>
    /// The tenant has no Logbøger area at all: the first request seeds it from the plugin's seed data, with its fixed
    /// id, so a second seeding would fail on the primary key. Only while nothing in the database uses the area.
    /// </summary>
    protected async Task RemoveLogbookAreaAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var areaIds = await db.AreaTranslations.Where(x => x.Name == Logbooks).Select(x => x.AreaId)
            .Distinct().ToListAsync();
        await db.ProperyAreaFolders.Where(x => areaIds.Contains(x.AreaProperty.AreaId)).ExecuteDeleteAsync();
        await db.AreaProperties.Where(x => areaIds.Contains(x.AreaId)).ExecuteDeleteAsync();
        await db.AreaTranslations.Where(x => areaIds.Contains(x.AreaId)).ExecuteDeleteAsync();
        await db.Areas.Where(x => areaIds.Contains(x.Id)).ExecuteDeleteAsync();
        Assert.That(await db.AreaTranslations.AnyAsync(x => x.Name == Logbooks), Is.False);
    }

    /// <summary>The property's one live Logbøger folder, after asserting there is exactly one area link and folder.</summary>
    protected async Task<int> TheOneLogbookFolderAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var logbookAreas = await db.AreaProperties
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed
                        && x.Area.AreaTranslations.Any(t => t.Name == Logbooks))
            .Select(x => x.Id).ToListAsync();
        Assert.That(logbookAreas, Has.Count.EqualTo(1), "one Logbøger area on the property");
        var folders = await db.ProperyAreaFolders
            .Where(x => logbookAreas.Contains(x.ProperyAreaAsignmentId) && x.WorkflowState != Removed)
            .Select(x => x.FolderId).ToListAsync();
        Assert.That(folders, Has.Count.EqualTo(1), "one Logbøger folder");
        return folders[0];
    }

    /// <summary>The control tasks of the property, all in one folder.</summary>
    protected async Task<List<int>> ControlTaskFoldersAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings
            .Where(x => x.PropertyId == propertyId && x.AreaRule.CreatedInGuide && x.WorkflowState != Removed)
            .Select(x => x.FolderId).Distinct().ToListAsync();
    }
}

/// <summary>Two requests for the same property at once, on a property that has no "00. Logbøger" folder yet.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutLogbookFolderTests : LogbookFolderRaceTestBase
{
    private async Task TwoConcurrentRunsMakeOneFolderAsync(string name)
    {
        var property = await BarePropertyAsync(name);
        var group = await SeedWorkerTagAsync($"Hold {name}", property, SiteId);
        for (var i = 1; i <= 4; i++)
        {
            await PlaceAsync(property, PropertyLocationKind.Room, $"Rum {i}");
        }

        var room = await TemplateAsync($"Rumkontrol {name}", new SeedField("Temperatur", FieldFrequencyUnit.Week, 1));
        var water = await TemplateAsync($"Vandsystem {name}", new SeedField("Vandmåler", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(await SetWithAsync($"Sæt {name}",
            (water, ControlAppliesTo.Property), (room, ControlAppliesTo.EachRoom)), group, property));
        var run = await StartRunAsync(rolloutId);

        var results = await Task.WhenAll(
            RunPropertyAsync(rolloutId, run.RunId, property), RunPropertyAsync(rolloutId, run.RunId, property));

        Assert.That(results.Select(x => x.Model.Failed), Is.All.Zero,
            string.Join("; ", results.SelectMany(x => x.Model.Messages)));
        Assert.That(results.Sum(x => x.Model.New), Is.EqualTo(5));
        Assert.That(results.Sum(x => x.Model.Unchanged), Is.EqualTo(5), "the loser reports Unchanged");
        var folder = await TheOneLogbookFolderAsync(property);
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(room)), Has.Count.EqualTo(4));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Has.Count.EqualTo(1));
        Assert.That(await ControlTaskFoldersAsync(property), Is.EqualTo(new[] { folder }),
            "every control task is in that folder");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property), Is.EqualTo(5));
    }

    [Test]
    [Order(2)]
    public async Task RunProperty_TwoConcurrentRequests_PropertyWithoutLogbookFolder_OneFolder() =>
        await TwoConcurrentRunsMakeOneFolderAsync("Uden mappe");

    /// <summary>First, while nothing in this fixture's database uses the Logbøger area yet.</summary>
    [Test]
    [Order(1)]
    public async Task RunProperty_TwoConcurrentRequests_TenantWithoutLogbookArea_OneFolder()
    {
        await RemoveLogbookAreaAsync();
        await TwoConcurrentRunsMakeOneFolderAsync("Uden område");
    }
}

/// <summary>
/// Requests for two different properties at once in a tenant without the Logbøger area: the area is seeded once,
/// so the lock around the folder resolve is one per tenant database, not one per property.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutLogbookAreaAcrossPropertiesTests : LogbookFolderRaceTestBase
{
    [Test]
    public async Task RunProperty_TwoPropertiesAtOnce_TenantWithoutLogbookArea_OneArea()
    {
        await RemoveLogbookAreaAsync();
        var first = await BarePropertyAsync("Nord");
        var second = await BarePropertyAsync("Syd");
        var group = await SeedWorkerTagAsync("Fælles hold", first, SiteId);
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Tvillingesæt", (water, ControlAppliesTo.Property)), group, first, second));
        var run = await StartRunAsync(rolloutId);

        var results = await Task.WhenAll(
            RunPropertyAsync(rolloutId, run.RunId, first), RunPropertyAsync(rolloutId, run.RunId, second));

        Assert.That(results.Select(x => x.Model.Failed), Is.All.Zero,
            string.Join("; ", results.SelectMany(x => x.Model.Messages)));
        Assert.That(results.Select(x => x.Model.New), Is.All.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AreaTranslations.Where(x => x.Name == Logbooks).Select(x => x.AreaId).Distinct()
            .CountAsync(), Is.EqualTo(1), "the Logbøger area is seeded once");
        var form = await CheckListOfAsync(water);
        foreach (var property in new[] { first, second })
        {
            var folder = await TheOneLogbookFolderAsync(property);
            Assert.That(await TasksOfFormAsync(property, form), Has.Count.EqualTo(1));
            Assert.That(await ControlTaskFoldersAsync(property), Is.EqualTo(new[] { folder }));
        }
    }
}
