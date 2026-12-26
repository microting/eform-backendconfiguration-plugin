#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.CompliancePropertyCard;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R6: the property card's own reads. The header with the structured address, "Afsluttede (n)" with the same reopen
/// rules as <see cref="SharedLocationService.ReopenAsync"/>, and the Program summary. Read-only; the module is on.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PropertyCardServiceTests : AreaTypesTestBase
{
    private const LocationModule C = LocationModule.Compliance;

    [SetUp]
    public async Task ModuleOn() => await SwitchOnAsync();

    // ------------------------------------------------------------------ helpers

    private async Task<TResult> CardAsync<TResult>(Func<PropertyCardService, Task<TResult>> call)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(new PropertyCardService(db));
    }

    private static SharedLocationService Shared(BackendConfigurationPnDbContext db) =>
        new(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null, NewAreaTypeService(db));

    private async Task<int> AreaAsync(int? parentId, string name, PropertyLocationKind kind = PropertyLocationKind.Stable,
        int? propertyId = null)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId ?? PropertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = 1
        };
        await area.Create(db);
        await new PropertyLocationModule { PropertyLocationId = area.Id, Module = C }.Create(db);
        return area.Id;
    }

    private async Task CloseAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var closed = await Shared(db).CloseAsync(areaId, closeControls: false);
        Assert.That(closed.Success, Is.True, closed.Message);
    }

    private async Task<int> ClosedTypeOnAsync(int areaId, string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var types = NewAreaTypeService(db);
        var made = await types.CreateAsync(new AreaTypeCreateModel { Name = name, Kind = PropertyLocationKind.Stable, Modules = [C] });
        Assert.That(made.Success, Is.True, made.Message);
        var set = await Shared(db).SetTypeAsync(areaId, new SharedLocationTypeModel { AreaTypeId = made.Model });
        Assert.That(set.Success, Is.True, set.Message);
        return made.Model;
    }

    private async Task CloseTypeAsync(int typeId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That((await NewAreaTypeService(db).CloseAsync(typeId)).Success, Is.True);
    }

    private async Task<Dictionary<int, PropertyCardClosedAreaModel>> ClosedAsync()
    {
        var closed = await CardAsync(x => x.GetClosedAreasAsync(PropertyId));
        Assert.That(closed.Success, Is.True, closed.Message);
        return closed.Model.ToDictionary(x => x.Id);
    }

    /// <summary>The refusal key(s) <see cref="SharedLocationService.ReopenAsync"/> answers, or null when it reopened.</summary>
    private async Task<string?> ReopenAnswerAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        try
        {
            var reopened = await Shared(db).ReopenAsync(areaId);
            Assert.That(reopened.Success, Is.True, reopened.Message);
            return null;
        }
        catch (ComplianceRequestException e)
        {
            return string.Join(",", e.ErrorKeys);
        }
    }

    private async Task<int> RolloutAsync(string name, string setName, bool covers)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var set = new ControlSet { Name = setName, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = name, DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rollout.Create(db);
        if (covers)
        {
            await new ControlRolloutProperty { ControlRolloutId = rollout.Id, PropertyId = PropertyId }.Create(db);
        }

        return rollout.Id;
    }

    /// <summary>A link is unique per (property, template, place, part, generation): every one gets its own template.</summary>
    private int _nextTemplateId;

    private async Task LinkAsync(int rolloutId, int propertyId, ControlState state, bool removed = false)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = new ControlTaskLink
        {
            ControlRolloutId = rolloutId, PropertyId = propertyId, ControlTemplateId = ++_nextTemplateId, LocationKey = 0,
            Part = ControlTaskPart.Main, Generation = 1, State = state, WrittenName = "Kontrol",
            LastChange = ControlChange.New, ClosedAt = state == ControlState.Closed ? DateTime.UtcNow : null,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await link.Create(db);
        if (removed)
        {
            await link.Delete(db);
        }
    }

    // ------------------------------------------------------------------ header

    [Test]
    public async Task Card_ReturnsTheStructuredAndTheFreeAddress()
    {
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == PropertyId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Address, "Kortvej 6, 7100 Vejle")
                .SetProperty(x => x.Street, "Kortvej 6").SetProperty(x => x.ZipCode, "7100")
                .SetProperty(x => x.City, "Vejle").SetProperty(x => x.CHR, "R6CHR1").SetProperty(x => x.CVR, "R6CVR1")
                .SetProperty(x => x.OwnerName, "R6 Ejer ApS"));
        }

        var card = await CardAsync(x => x.GetAsync(PropertyId));

        Assert.That(card.Success, Is.True, card.Message);
        Assert.Multiple(() =>
        {
            Assert.That(card.Model.Id, Is.EqualTo(PropertyId));
            Assert.That(card.Model.Address, Is.EqualTo("Kortvej 6, 7100 Vejle"));
            Assert.That(card.Model.Street, Is.EqualTo("Kortvej 6"));
            Assert.That(card.Model.ZipCode, Is.EqualTo("7100"));
            Assert.That(card.Model.City, Is.EqualTo("Vejle"));
            Assert.That(card.Model.Chr, Is.EqualTo("R6CHR1"));
            Assert.That(card.Model.Cvr, Is.EqualTo("R6CVR1"));
            Assert.That(card.Model.OwnerName, Is.EqualTo("R6 Ejer ApS"));
        });
    }

    [Test]
    public async Task EveryRead_OnARemovedOrMissingProperty_404()
    {
        var removed = await SeedPropertyAsync("R6 fjernet ejendom");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == removed).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        foreach (var id in new[] { removed, int.MaxValue })
        {
            foreach (var read in new Func<PropertyCardService, Task>[]
                     {
                         x => x.GetAsync(id), x => x.GetClosedAreasAsync(id), x => x.GetControlsAsync(id)
                     })
            {
                var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() => CardAsync(async x =>
                {
                    await read(x);
                    return true;
                }));
                Assert.That(refused!.StatusCode, Is.EqualTo(404));
                Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { ComplianceLocationErrors.PropertyNotFound }));
            }
        }
    }

    // ------------------------------------------------------------------ "Afsluttede (n)"

    [Test]
    public async Task ClosedAreas_ListsOnlyClosedLiveAreas_ParentsBeforeChildren()
    {
        var open = await AreaAsync(null, "R6 åben stald");
        var stable = await AreaAsync(null, "R6 lukket stald");
        var section = await AreaAsync(stable, "R6 sektion", PropertyLocationKind.Room);
        var gone = await AreaAsync(null, "R6 slettet stald");
        await CloseAsync(stable);
        await CloseAsync(gone);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyLocations.Where(x => x.Id == gone).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var closed = (await CardAsync(x => x.GetClosedAreasAsync(PropertyId))).Model;
        var ids = closed.Select(x => x.Id).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(ids, Does.Not.Contain(open));
            Assert.That(ids, Does.Not.Contain(gone), "a removed area is not closed, it is gone");
            Assert.That(ids, Does.Contain(stable));
            Assert.That(ids.IndexOf(section), Is.EqualTo(ids.IndexOf(stable) + 1), "the section follows its stable");
            var row = closed.Single(x => x.Id == section);
            Assert.That(row.ParentId, Is.EqualTo(stable));
            Assert.That(row.Kind, Is.EqualTo(PropertyLocationKind.Room));
            Assert.That(row.Name, Is.EqualTo("R6 sektion"));
        });
    }

    [Test]
    public async Task ClosedAreas_ReopenBlockedBy_MatchesWhatReopenAnswers()
    {
        // A stable closed with its section; a section closed on its own under an open stable; a stable whose own type
        // is closed; a stable whose co-closed child has a closed type.
        var plain = await AreaAsync(null, "R6 stald uden type");
        var plainChild = await AreaAsync(plain, "R6 sektion i stald uden type", PropertyLocationKind.Room);
        var openParent = await AreaAsync(null, "R6 åben forælder");
        var lone = await AreaAsync(openParent, "R6 sektion lukket alene", PropertyLocationKind.Room);
        var ownType = await AreaAsync(null, "R6 stald med lukket type");
        var childType = await AreaAsync(null, "R6 stald med lukket type under");
        var typedChild = await AreaAsync(childType, "R6 sti med lukket type");
        var own = await ClosedTypeOnAsync(ownType, "R6 type A");
        var below = await ClosedTypeOnAsync(typedChild, "R6 type B");
        foreach (var id in new[] { plain, lone, ownType, childType })
        {
            await CloseAsync(id);
        }

        await CloseTypeAsync(own);
        await CloseTypeAsync(below);

        var closed = await ClosedAsync();

        Assert.Multiple(() =>
        {
            Assert.That(closed[plain].ReopenBlockedBy, Is.Null);
            Assert.That(closed[plainChild].ReopenBlockedBy, Is.EqualTo(PropertyCardReopenBlock.Parent));
            Assert.That(closed[lone].ReopenBlockedBy, Is.Null);
            Assert.That(closed[ownType].ReopenBlockedBy, Is.EqualTo(PropertyCardReopenBlock.Type));
            Assert.That(closed[childType].ReopenBlockedBy, Is.EqualTo(PropertyCardReopenBlock.Type),
                "a co-closed child's closed type blocks the reopen too");
            Assert.That(closed[typedChild].ReopenBlockedBy, Is.EqualTo(PropertyCardReopenBlock.Parent));
        });

        var expected = new Dictionary<string, string?>
        {
            [PropertyCardReopenBlock.Parent] = SharedLocationErrors.ParentClosed,
            [PropertyCardReopenBlock.Type] = AreaTypeErrors.Closed,
        };
        // The refused ones first: a refusal changes nothing, a reopen would change the rows after it.
        var mine = new[] { plain, plainChild, lone, ownType, childType, typedChild };
        foreach (var row in mine.Select(x => closed[x]).OrderBy(x => x.ReopenBlockedBy is null))
        {
            Assert.That(await ReopenAnswerAsync(row.Id),
                Is.EqualTo(row.ReopenBlockedBy is { } block ? expected[block] : null), row.Name);
        }
    }

    [Test]
    public async Task ClosedAreas_OtherPropertiesAreasAreLeftOut()
    {
        var other = await SeedPropertyAsync("R6 anden ejendom");
        var elsewhere = await AreaAsync(null, "R6 stald på anden ejendom", propertyId: other);
        await CloseAsync(elsewhere);

        Assert.That((await ClosedAsync()).Keys, Does.Not.Contain(elsewhere));
    }

    // ------------------------------------------------------------------ "Kontroller"

    [Test]
    public async Task Controls_CountsLiveControlsPerRollout_OnThisPropertyOnly()
    {
        var other = await SeedPropertyAsync("R6 ejendom med egne kontroller");
        var kontrolplan = await RolloutAsync("R6 Kontrolplan", "R6 Sæt A", covers: true);
        var empty = await RolloutAsync("R6 Tom udrulning", "R6 Sæt B", covers: true);
        var leftover = await RolloutAsync("R6 Gammel udrulning", "R6 Sæt C", covers: false);
        var elsewhere = await RolloutAsync("R6 Andet sted", "R6 Sæt D", covers: false);
        await LinkAsync(kontrolplan, PropertyId, ControlState.Running);
        await LinkAsync(kontrolplan, PropertyId, ControlState.Running);
        await LinkAsync(kontrolplan, PropertyId, ControlState.Closed);
        await LinkAsync(kontrolplan, PropertyId, ControlState.Running, removed: true);
        await LinkAsync(leftover, PropertyId, ControlState.Running);
        await LinkAsync(elsewhere, other, ControlState.Running);

        var controls = await CardAsync(x => x.GetControlsAsync(PropertyId));

        Assert.That(controls.Success, Is.True, controls.Message);
        var mine = controls.Model.Rollouts.Where(x => x.Name.StartsWith("R6 ")).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(mine.Select(x => (x.RolloutId, x.Name, x.ControlSetName, x.LiveControlCount)), Is.EqualTo(new[]
            {
                (leftover, "R6 Gammel udrulning", "R6 Sæt C", 1),
                (kontrolplan, "R6 Kontrolplan", "R6 Sæt A", 2),
                (empty, "R6 Tom udrulning", "R6 Sæt B", 0),
            }));
            Assert.That(controls.Model.LiveControlCount, Is.EqualTo(controls.Model.Rollouts.Sum(x => x.LiveControlCount)));
            Assert.That(controls.Model.Rollouts.Select(x => x.RolloutId), Does.Not.Contain(elsewhere));
        });
    }
}
