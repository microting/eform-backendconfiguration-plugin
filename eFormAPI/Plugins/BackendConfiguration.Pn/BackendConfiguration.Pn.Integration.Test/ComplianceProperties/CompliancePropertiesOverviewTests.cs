#nullable enable
// The overview reads the shared areas (PropertyLocations), a table on NewTableGuard's list, so its tests live in part
// 3's namespace, which the guard exempts. The endpoint is behind ComplianceModuleFilter: a tenant without the module
// never reaches it.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Integration.Test.ComplianceProperties;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7): the overview's area counts and colours, its search and its postcode list.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePropertiesOverviewTests : CompliancePropertiesTestBase
{
    [Test]
    public async Task Index_CountsTheOpenTypedTopLevelAreas_WithTheirTypeColours()
    {
        var street = $"Arealvej {Guid.NewGuid():N}";
        var id = (await Sut().CreateAsync(WithAddressName(Model(street: street)))).Model!.Id;
        var db = BackendConfigurationPnDbContext!;
        async Task<int> TypeAsync(string colour, int sortOrder, bool closed = false)
        {
            var type = new AreaType
            {
                Name = $"Type {Guid.NewGuid():N}", NameKey = Guid.NewGuid().ToString("N"),
                Kind = PropertyLocationKind.Stable, Color = colour, SortOrder = sortOrder,
                ClosedAt = closed ? DateTime.UtcNow : null
            };
            await type.Create(db);
            return type.Id;
        }

        async Task<int> AreaAsync(int? typeId, int? parentId = null, PropertyLocationKind kind = PropertyLocationKind.Stable,
            bool closed = false, int sortOrder = 0)
        {
            var area = new PropertyLocation
            {
                PropertyId = id, ParentId = parentId, Kind = kind, Name = $"Område {Guid.NewGuid():N}",
                AreaTypeId = typeId, SortOrder = sortOrder, ClosedAt = closed ? DateTime.UtcNow : null
            };
            await area.Create(db);
            return area.Id;
        }

        var red = await TypeAsync("#ff0000", 2);
        var blue = await TypeAsync("#0000ff", 1);
        var closedType = await TypeAsync("#00ff00", 0, closed: true);
        var root = await AreaAsync(null, kind: PropertyLocationKind.PropertyRoot);
        var stable = await AreaAsync(red);                 // counts
        await AreaAsync(blue, parentId: root);             // counts: the root is no parent
        await AreaAsync(red, parentId: stable);            // nested: not counted
        await AreaAsync(null);                             // untyped: not counted
        await AreaAsync(red, closed: true);                // closed: not counted
        await AreaAsync(closedType);                       // a closed type: not a column in Opsætning
        var removed = await AreaAsync(blue);
        var removedArea = await db.PropertyLocations.SingleAsync(x => x.Id == removed);
        await removedArea.Delete(db);

        var result = await Sut().IndexAsync(new PropertyOverviewRequest { Search = street });

        var row = result.Model!.Items.Single();
        Assert.That(row.OpenTypedAreaCount, Is.EqualTo(2));
        Assert.That(row.TypeColours, Is.EqualTo(new[] { "#0000ff", "#ff0000" }), "ordered by the type's sort order");
    }

    [Test]
    public async Task Index_SearchesOwnerCvrAndName_FiltersByZip_AndListsEveryZip()
    {
        var owner = $"Ejer {Guid.NewGuid():N}";
        var model = WithAddressName(Model(cvr: Unique(8)));
        model.OwnerName = owner;
        model.ZipCode = "7400";
        model.City = "Herning";
        model = WithAddressName(model);
        var id = (await Sut().CreateAsync(model)).Model!.Id;

        var byOwner = await Sut().IndexAsync(new PropertyOverviewRequest { Search = owner.ToUpperInvariant() });
        var byCvr = await Sut().IndexAsync(new PropertyOverviewRequest { Search = model.Cvr });
        var byZip = await Sut().IndexAsync(new PropertyOverviewRequest { Zip = "7400" });
        var all = await Sut().IndexAsync(new PropertyOverviewRequest());

        Assert.Multiple(() =>
        {
            Assert.That(byOwner.Model!.Items.Select(x => x.Id), Is.EqualTo(new[] { id }));
            Assert.That(byCvr.Model!.Items.Select(x => x.Id), Does.Contain(id));
            Assert.That(byZip.Model!.Items.All(x => x.ZipCode == "7400"), Is.True);
            Assert.That(byZip.Model.ZipCodes.Select(x => x.Zip), Is.EqualTo(all.Model!.ZipCodes.Select(x => x.Zip)),
                "the postcode list does not shrink with the filter");
            Assert.That(all.Model.ZipCodes.Single(x => x.Zip == "7400").City, Is.EqualTo("Herning"));
            Assert.That(byOwner.Model.Total, Is.EqualTo(all.Model.Items.Count));
        });
    }
}
