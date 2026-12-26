#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;

/// <summary>
/// "Bruges på N ejendomme · M med egne punkter" on Skabeloner (roadmap S2): the list's counts and the per-property
/// list behind them. A property counts while it is live and has a live control of the template that is not Closed;
/// "med egne punkter" counts those of them with live own points for the template.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateUsageTests : ControlSetsServiceTestBase
{
    // Explicit ids out of the bases' ranges: an auto-increment property would move the counter onto the ids the
    // next SetUp inserts (FieldFrequencyTestBase seeds its property with an explicit id).
    private static int _nextPropertyId = 885_000;

    [SetUp]
    public async Task NoOwnPoints()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlOwnPointForms.ExecuteDeleteAsync();
    }

    private async Task<int> PropertyAsync(string name, bool removed = false)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = new BcProperty
        {
            Id = Interlocked.Increment(ref _nextPropertyId), Name = name, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await property.Create(db);
        if (removed)
        {
            await property.Delete(db);
        }

        return property.Id;
    }

    private async Task<ControlTaskLink> LinkOnAsync(int templateId, int propertyId, ControlState state,
        ControlTaskPart part = ControlTaskPart.Main)
    {
        var link = await LinkAsync(templateId, state);
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == link.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PropertyId, propertyId).SetProperty(x => x.Part, part));
        return link;
    }

    private async Task OwnPointsAsync(int forTemplateId, int propertyId, bool removed = false)
    {
        var ownTemplateId = await TemplateAsync($"Egne punkter {Guid.NewGuid():N}");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var form = new ControlOwnPointForm
        {
            ControlTemplateId = ownTemplateId, ForControlTemplateId = forTemplateId, PropertyId = propertyId,
            LocationKey = 0
        };
        await form.Create(db);
        if (removed)
        {
            await form.Delete(db);
        }
    }

    private async Task<ComplianceTemplateListItemModel> RowAsync(int templateId) =>
        (await TemplatesAsync(x => x.ListAsync(new ComplianceTemplateListRequest()))).Model.Single(x => x.Id == templateId);

    [Test]
    public async Task List_CountsLivePropertiesWithAnOpenControl_AndThoseWithOwnPoints()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler"));
        var unused = await TemplateAsync("Ubrugt", new SeedField("Felt"));
        var north = await PropertyAsync("Nordgården");
        var south = await PropertyAsync("Sydgården");
        var closedOnly = await PropertyAsync("Lukket gård");
        var gone = await PropertyAsync("Nedlagt gård", removed: true);

        await LinkOnAsync(water, north, ControlState.Running);
        await LinkOnAsync(water, north, ControlState.Running, ControlTaskPart.OwnPoints); // the same property once
        await LinkOnAsync(water, south, ControlState.Paused);
        await LinkOnAsync(water, closedOnly, ControlState.Closed);
        await LinkOnAsync(water, gone, ControlState.Running);
        await OwnPointsAsync(water, north);
        await OwnPointsAsync(water, south, removed: true);
        await OwnPointsAsync(water, closedOnly); // own points without an open control are not "in use"

        var row = await RowAsync(water);
        var unusedRow = await RowAsync(unused);
        Assert.Multiple(() =>
        {
            Assert.That(row.PropertyCount, Is.EqualTo(2), "Nordgården and Sydgården");
            Assert.That(row.OwnPointsPropertyCount, Is.EqualTo(1), "Nordgården");
            Assert.That((unusedRow.PropertyCount, unusedRow.OwnPointsPropertyCount), Is.EqualTo((0, 0)));
        });
    }

    [Test]
    public async Task Usage_ListsThePropertiesByName_WithTheirOwnPoints()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler"));
        var south = await PropertyAsync("Sydgården");
        var north = await PropertyAsync("Nordgården");
        await LinkOnAsync(water, south, ControlState.NotStarted);
        await LinkOnAsync(water, north, ControlState.Running);
        await OwnPointsAsync(water, south);

        var usage = (await TemplatesAsync(x => x.GetUsageAsync(water))).Model;

        Assert.That(usage.Select(x => (x.PropertyId, x.PropertyName, x.HasOwnPoints)), Is.EqualTo(new[]
        {
            (north, "Nordgården", false),
            (south, "Sydgården", true)
        }));
        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.GetUsageAsync(987654))), Is.EqualTo(404));
    }
}
