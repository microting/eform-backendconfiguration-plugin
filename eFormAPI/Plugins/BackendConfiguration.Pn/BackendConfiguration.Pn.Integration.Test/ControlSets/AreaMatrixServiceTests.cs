#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;

/// <summary>
/// "Ejendomme › Opsætning" (R5, E7): a cell counts the open, top-level areas of an open type on a live property;
/// "+n uden type" counts the other open areas; a top-level area of a closed type is counted nowhere. Every test works
/// on properties of its own, found by a search term no other test uses.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AreaMatrixServiceTests : AreaTypesTestBase
{
    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
    }

    // ------------------------------------------------------------------ helpers

    // The base class gives its properties ids of its own (FieldFrequencyTestBase); an auto-increment id taken here would
    // be the next one it gives, so these properties take ids far above its range.
    private static int _nextPropertyId = 990000;

    private static string Term() => $"M{Guid.NewGuid():N}"[..12];

    private async Task<int> PropertyAsync(string name, string? address = null, string? chr = null, string? cvr = null)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = new BcProperty
        {
            Id = Interlocked.Increment(ref _nextPropertyId), Name = name, Address = address, CHR = chr, CVR = cvr, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await property.Create(db);
        return property.Id;
    }

    private async Task<int> TypeAsync(string name, PropertyLocationKind kind, int sortOrder, string? color = null,
        bool closed = false)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var type = new AreaType
        {
            Name = name, NameKey = AreaTypeRules.NameKey(name), Kind = kind, SortOrder = sortOrder, Color = color,
            ClosedAt = closed ? DateTime.UtcNow : null
        };
        await type.Create(db);
        return type.Id;
    }

    private async Task<int> AreaAsync(int propertyId, int? parentId, int? typeId,
        PropertyLocationKind kind = PropertyLocationKind.Stable, bool closed = false, bool removed = false)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = kind, AreaTypeId = typeId, SortOrder = 1,
            Name = $"Område {Guid.NewGuid():N}"[..20], ClosedAt = closed ? DateTime.UtcNow : null
        };
        await area.Create(db);
        await new PropertyLocationModule { PropertyLocationId = area.Id, Module = LocationModule.Compliance }.Create(db);
        if (removed)
        {
            await area.Delete(db);
        }

        return area.Id;
    }

    private async Task RemoveAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = await db.PropertyLocations.SingleAsync(x => x.Id == areaId);
        await area.Delete(db);
    }

    private async Task CloseAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = await db.PropertyLocations.SingleAsync(x => x.Id == areaId);
        area.ClosedAt = DateTime.UtcNow;
        await area.Update(db);
    }

    private async Task<AreaMatrixModel> MatrixAsync(string? search, int page = 0,
        int pageSize = AreaMatrixService.MaxPageSize)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var result = await new AreaMatrixService(db).GetAsync(search, page, pageSize);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<AreaMatrixRowModel> RowAsync(string term)
    {
        var matrix = await MatrixAsync(term);
        Assert.That(matrix.Rows, Has.Count.EqualTo(1), "one property matches the term");
        return matrix.Rows[0];
    }

    // ------------------------------------------------------------------ the cell rule

    [Test]
    public async Task TopLevelTypedAreas_CountInTheirCell_BelowNoneTheRootARemovedOrAClosedParent()
    {
        var term = Term();
        var property = await PropertyAsync($"{term} Gården");
        var stable = await TypeAsync("Farestald", PropertyLocationKind.Stable, 1);
        var root = await AreaAsync(property, null, null, PropertyLocationKind.PropertyRoot);
        await AreaAsync(property, null, stable);
        await AreaAsync(property, root, stable);
        var removedParent = await AreaAsync(property, null, null);
        await AreaAsync(property, removedParent, stable);
        await RemoveAsync(removedParent);
        // An open area below a closed one: only reachable outside "Afslut", which closes the subtree. It shows at the
        // top of the area tree, so it is top level here too.
        var closedParent = await AreaAsync(property, null, null);
        await AreaAsync(property, closedParent, stable);
        await CloseAsync(closedParent);

        var row = await RowAsync(term);

        Assert.That(row.Cells, Is.EqualTo(new Dictionary<int, int> { [stable] = 4 }));
        Assert.That(row.UntypedCount, Is.EqualTo(0), "the root is never counted");
    }

    [Test]
    public async Task UntypedAndNestedAreas_CountAsUdenType_WhateverTheNestedAreasType()
    {
        var term = Term();
        var property = await PropertyAsync($"{term} Gården");
        var stable = await TypeAsync("Farestald", PropertyLocationKind.Stable, 1);
        var closedType = await TypeAsync("Gammel stald", PropertyLocationKind.Stable, 2, closed: true);
        var top = await AreaAsync(property, null, stable);
        await AreaAsync(property, null, null, PropertyLocationKind.Room);
        await AreaAsync(property, top, stable);
        await AreaAsync(property, top, closedType);
        await AreaAsync(property, top, null);

        var row = await RowAsync(term);

        Assert.That(row.Cells, Is.EqualTo(new Dictionary<int, int> { [stable] = 1 }));
        Assert.That(row.UntypedCount, Is.EqualTo(4));
    }

    [Test]
    public async Task ClosedRemovedAndClosedTypeTopLevelAreas_CountNowhere_AndAClosedTypeIsNoColumn()
    {
        var term = Term();
        var property = await PropertyAsync($"{term} Gården");
        var stable = await TypeAsync("Farestald", PropertyLocationKind.Stable, 1);
        var closedType = await TypeAsync("Gammel stald", PropertyLocationKind.Stable, 2, closed: true);
        await AreaAsync(property, null, stable, closed: true);
        await AreaAsync(property, null, stable, removed: true);
        await AreaAsync(property, null, null, closed: true);
        await AreaAsync(property, null, closedType);

        var matrix = await MatrixAsync(term);

        Assert.That(matrix.Types.Select(x => x.Id), Is.EqualTo(new[] { stable }));
        Assert.That(matrix.Rows.Single().Cells, Is.Empty);
        Assert.That(matrix.Rows.Single().UntypedCount, Is.EqualTo(0));
    }

    [Test]
    public async Task ARemovedProperty_IsNoRow()
    {
        var term = Term();
        var live = await PropertyAsync($"{term} Levende");
        var gone = await PropertyAsync($"{term} Slettet");
        await AreaAsync(gone, null, null);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await (await db.Properties.SingleAsync(x => x.Id == gone)).Delete(db);
        }

        var matrix = await MatrixAsync(term);

        Assert.That(matrix.Rows.Select(x => x.PropertyId), Is.EqualTo(new[] { live }));
        Assert.That(matrix.Total, Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ columns, search, paging

    [Test]
    public async Task Types_AreOrderedByKindThenSortOrderThenName_WithTheirColour()
    {
        var outdoor = await TypeAsync("Gyllebeholder", PropertyLocationKind.Outdoor, 1);
        var roomB = await TypeAsync("Vaskerum", PropertyLocationKind.Room, 2);
        var roomA = await TypeAsync("Kontor", PropertyLocationKind.Room, 2);
        var stable2 = await TypeAsync("Slagtesvin", PropertyLocationKind.Stable, 5, "#5ba8ff");
        var stable1 = await TypeAsync("Farestald", PropertyLocationKind.Stable, 1, "#d04d4d");

        var types = (await MatrixAsync(Term())).Types;

        Assert.That(types.Select(x => x.Id), Is.EqualTo(new[] { stable1, stable2, roomA, roomB, outdoor }));
        Assert.That(types[0].Color, Is.EqualTo("#d04d4d"));
        Assert.That(types[0].Kind, Is.EqualTo(PropertyLocationKind.Stable));
    }

    [Test]
    public async Task Search_MatchesNameAddressChrAndCvr()
    {
        var term = Term();
        var byName = await PropertyAsync($"{term}navn");
        var byAddress = await PropertyAsync("Anden", address: $"Vej {term}");
        var byChr = await PropertyAsync("Tredje", chr: $"{term}1");
        var byCvr = await PropertyAsync("Fjerde", cvr: $"9{term}");
        await PropertyAsync("Ingen match");

        var matrix = await MatrixAsync($"  {term}  ");

        Assert.That(matrix.Rows.Select(x => x.PropertyId),
            Is.EquivalentTo(new[] { byName, byAddress, byChr, byCvr }));
        Assert.That(matrix.Total, Is.EqualTo(4));
        Assert.That(matrix.Rows.Single(x => x.PropertyId == byAddress).Address, Is.EqualTo($"Vej {term}"));
    }

    [Test]
    public async Task Paging_OrdersByName_AndTotalCountsEveryPage()
    {
        var term = Term();
        var c = await PropertyAsync($"{term} C");
        var a = await PropertyAsync($"{term} A");
        var b = await PropertyAsync($"{term} B");

        var first = await MatrixAsync(term, 0, 2);
        var second = await MatrixAsync(term, 1, 2);
        var clamped = await MatrixAsync(term, -3, 0);

        Assert.That(first.Rows.Select(x => x.PropertyId), Is.EqualTo(new[] { a, b }));
        Assert.That(second.Rows.Select(x => x.PropertyId), Is.EqualTo(new[] { c }));
        Assert.That(first.Total, Is.EqualTo(3));
        Assert.That(clamped.Rows.Select(x => x.PropertyId), Is.EqualTo(new[] { a }), "page 0, page size 1");
    }

    [Test]
    public async Task Removed_TypesAreNoColumn()
    {
        var type = await TypeAsync("Fjernet", PropertyLocationKind.Room, 1);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await (await db.AreaTypes.SingleAsync(x => x.Id == type)).Delete(db);
        }

        Assert.That((await MatrixAsync(Term())).Types, Is.Empty);
    }
}
