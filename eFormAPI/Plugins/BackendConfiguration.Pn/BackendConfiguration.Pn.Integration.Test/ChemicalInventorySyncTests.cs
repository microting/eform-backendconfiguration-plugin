/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using BackendConfiguration.Pn.Infrastructure.Models.Chemicals;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Sync semantics against real UpdatedAt stamps (PnBase writes DateTime.UtcNow),
/// so the service runs on the system clock. Deltas are made deterministic by
/// backdating every row an hour before taking the token - no waiting.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ChemicalInventorySyncTests : ChemicalTestBase
{
    private static readonly ChemicalPermissionFlagsModel Handler =
        ChemicalPermissionFlagsModel.None with { View = true, Register = true, Stock = true };

    private sealed record World(int PropertyId, int HiddenPropertyId, int WorkerId, ChemicalCaller Caller,
        int LocationId, int ArchivedLocationId, int PlacementId, int OtherPlacementId, int ClosedLongAgoId, SeededChemical Chemical);

    private async Task<World> ArrangeAsync()
    {
        var property = await CreatePropertyAsync();
        var hidden = await CreatePropertyAsync();
        var worker = await AddWorkerAsync(property.Id);
        await AddWorkerAsync(hidden.Id, worker);
        await GrantAsync(property.Id, worker, Handler);
        await GrantAsync(hidden.Id, worker, ChemicalPermissionFlagsModel.None with { Register = true });
        await EnableStockAsync(property.Id);
        var location = await CreateLocationAsync(property.Id, "Kemirum", 1);
        var archived = await CreateLocationAsync(property.Id, "Gammelt skab", 2);
        await archived.Delete(BackendConfigurationPnDbContext!);
        await CreateLocationAsync(hidden.Id, "Skjult", 1);
        var chemical = await ChemicalRegisterSeed.AddChemicalAsync(ChemicalsDbContext!, "Synced", "3-456");
        var caller = ChemicalCaller.App(TestUserId, worker);
        var sut = CreateInventoryService();
        var first = await sut.RegisterPlacementAsync(caller, new ChemicalRegisterPlacementCommand(location.Id, chemical.ChemicalId, null, "",
            new ChemicalStockAmountModel(null, null, 2m, ChemicalStockUnitEnum.L, null, null, null)));
        var second = await sut.RegisterPlacementAsync(caller, new ChemicalRegisterPlacementCommand(location.Id, chemical.ChemicalId, null, "", null));
        var longAgo = await CreatePlacementAsync(location.Id, chemical.ChemicalId, removedAt: DateTime.UtcNow.AddMonths(-13));
        return new World(property.Id, hidden.Id, worker, caller, location.Id, archived.Id,
            first.Placements.Single().Id, second.Placements.Single().Id, longAgo.Id, chemical);
    }

    private async Task BackdateEverythingAsync()
    {
        DateTime? hourAgo = DateTime.UtcNow.AddHours(-1);
        var db = BackendConfigurationPnDbContext!;
        await db.PropertyLocations.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.PropertyLocationModules.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.ChemicalPlaceDetails.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.ChemicalPlacements.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.ChemicalStockEntries.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.ChemicalWorkerPermissions.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await db.PropertyWorkers.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo));
        await ChemicalsDbContext!.Chemicals.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo.Value));
        await ChemicalsDbContext.Products.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, hourAgo.Value));
    }

    [Test]
    public async Task FullLoad_ReturnsEverythingVisible_AndNothingElse()
    {
        var w = await ArrangeAsync();

        var inventory = await CreateInventoryService().GetInventoryAsync(w.Caller, since: "");

        Assert.That(inventory.Full, Is.True);
        Assert.That(inventory.SyncToken, Does.StartWith("v2:"));
        Assert.That(inventory.Properties.Select(p => p.PropertyId), Is.EqualTo(new[] { w.PropertyId }));
        Assert.That(inventory.Properties.Single().StockEnabled, Is.True);
        Assert.That(inventory.Locations.Select(l => l.Id), Is.EquivalentTo(new[] { w.LocationId, w.ArchivedLocationId }));
        Assert.That(inventory.Locations.Single(l => l.Id == w.ArchivedLocationId).Archived, Is.True);
        Assert.That(inventory.Placements.Select(p => p.Id), Is.EquivalentTo(new[] { w.PlacementId, w.OtherPlacementId }));
        Assert.That(inventory.Placements.Single(p => p.Id == w.PlacementId).Balance, Is.EqualTo(2m));
        Assert.That(inventory.StockEntries.Select(e => e.PlacementId), Is.EqualTo(new[] { w.PlacementId }));
        Assert.That(inventory.RegisterEntries.Select(r => r.ChemicalId), Is.EqualTo(new[] { w.Chemical.ChemicalId }));
    }

    [Test]
    public async Task Delta_AfterAStockEntry_ResendsThatPlacementWithAllItsEntries_Only()
    {
        var w = await ArrangeAsync();
        await BackdateEverythingAsync();
        var token = ChemicalSyncToken.Create(DateTime.UtcNow);
        await CreateInventoryService().AddStockEntryAsync(w.Caller, new ChemicalAddStockEntryCommand(w.PlacementId,
            ChemicalStockEntryKindEnum.Consumed, new ChemicalStockAmountModel(null, null, 0.5m, ChemicalStockUnitEnum.L, null, null, null)));

        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, token);

        Assert.That(delta.Full, Is.False);
        Assert.That(delta.Properties.Select(p => p.PropertyId), Is.EqualTo(new[] { w.PropertyId }), "properties are always complete");
        Assert.That(delta.Locations, Is.Empty);
        Assert.That(delta.Placements.Select(p => p.Id), Is.EqualTo(new[] { w.PlacementId }));
        Assert.That(delta.Placements.Single().Balance, Is.EqualTo(1.5m));
        Assert.That(delta.StockEntries.Select(e => e.Kind),
            Is.EqualTo(new[] { ChemicalStockEntryKindEnum.Received, ChemicalStockEntryKindEnum.Consumed }));
        Assert.That(delta.RegisterEntries.Select(r => r.ChemicalId), Is.EqualTo(new[] { w.Chemical.ChemicalId }));
    }

    [Test]
    public async Task Delta_NewlyGrantedProperty_IsSentInFull()
    {
        var w = await ArrangeAsync();
        await BackdateEverythingAsync();
        var token = ChemicalSyncToken.Create(DateTime.UtcNow);
        await GrantAsync(w.HiddenPropertyId, w.WorkerId, ChemicalPermissionFlagsModel.None with { View = true });

        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, token);

        Assert.That(delta.Properties.Select(p => p.PropertyId), Is.EquivalentTo(new[] { w.PropertyId, w.HiddenPropertyId }));
        Assert.That(delta.Locations.Select(l => l.PropertyId), Is.All.EqualTo(w.HiddenPropertyId));
        Assert.That(delta.Locations, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Delta_RevokedView_DropsThePropertyFromTheList()
    {
        var w = await ArrangeAsync();
        var token = (await CreateInventoryService().GetInventoryAsync(w.Caller, "")).SyncToken;
        await GrantAsync(w.PropertyId, w.WorkerId, ChemicalPermissionFlagsModel.None with { Register = true });

        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, token);

        Assert.That(delta.Properties, Is.Empty);
        Assert.That(delta.Placements, Is.Empty);
    }

    [Test]
    public async Task Delta_RegisterChange_ResendsTheHeldChemical()
    {
        var w = await ArrangeAsync();
        await BackdateEverythingAsync();
        var token = ChemicalSyncToken.Create(DateTime.UtcNow);
        await ChemicalsDbContext!.Chemicals.Where(c => c.Id == w.Chemical.ChemicalId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, 6).SetProperty(c => c.UpdatedAt, DateTime.UtcNow));

        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, token);

        Assert.That(delta.Placements, Is.Empty);
        Assert.That(delta.RegisterEntries.Single().StatusText, Is.EqualTo("Produkt afmeldt"));
    }

    [Test]
    public async Task Sync_GarbageToken_ReturnsFullLoad()
    {
        var w = await ArrangeAsync();

        var inventory = await CreateInventoryService().GetInventoryAsync(w.Caller, "not-a-token");

        Assert.That(inventory.Full, Is.True);
        Assert.That(inventory.Placements, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task PropertyInventory_ForAWebAdmin_ReturnsThatPropertyOnly()
    {
        var w = await ArrangeAsync();

        var inventory = await CreateInventoryService().GetPropertyInventoryAsync(ChemicalCaller.Web(TestUserId), w.PropertyId);

        Assert.That(inventory.Properties.Select(p => p.PropertyId), Is.EqualTo(new[] { w.PropertyId }));
        Assert.That(inventory.Placements, Has.Count.EqualTo(2));
        Assert.That(inventory.SyncToken, Is.Empty);
    }

    [Test]
    public async Task AllPropertiesInventory_ForAWorker_HoldsOnlyThePropertiesTheWorkerMayView()
    {
        var w = await ArrangeAsync();

        var inventory = await CreateInventoryService().GetAllPropertiesInventoryAsync(w.Caller);

        Assert.That(inventory.Properties.Select(p => p.PropertyId), Is.EqualTo(new[] { w.PropertyId }), "Register alone is not View");
        Assert.That(inventory.Locations.Select(l => l.PropertyId), Is.All.EqualTo(w.PropertyId));
        Assert.That(inventory.Placements.Select(p => p.Id), Is.EquivalentTo(new[] { w.PlacementId, w.OtherPlacementId }));
        Assert.That(inventory.Full, Is.True);
        Assert.That(inventory.SyncToken, Is.Empty);
    }

    [Test]
    public async Task AllPropertiesInventory_ForAWebAdmin_HoldsEveryProperty_EachPlacementWithItsProperty()
    {
        var w = await ArrangeAsync();
        var hiddenLocation = await CreateLocationAsync(w.HiddenPropertyId, "Skur", 2);
        var hiddenPlacement = await CreatePlacementAsync(hiddenLocation.Id, w.Chemical.ChemicalId);

        var inventory = await CreateInventoryService().GetAllPropertiesInventoryAsync(ChemicalCaller.Web(TestUserId));

        Assert.That(inventory.Properties.Select(p => p.PropertyId), Is.SupersetOf(new[] { w.PropertyId, w.HiddenPropertyId }));
        Assert.That(inventory.Placements.Select(p => p.Id), Is.SupersetOf(new[] { w.PlacementId, w.OtherPlacementId, hiddenPlacement.Id }));
        Assert.That(inventory.Placements.Single(p => p.Id == hiddenPlacement.Id).PropertyId, Is.EqualTo(w.HiddenPropertyId));
        Assert.That(inventory.Locations.Single(l => l.Id == hiddenLocation.Id).PropertyId, Is.EqualTo(w.HiddenPropertyId));
        Assert.That(inventory.SyncToken, Is.Empty);
    }

    [Test]
    public async Task AllPropertiesInventory_ForAWorkerWithoutView_IsEmpty()
    {
        var (_, _, caller) = await WorkerWith(ChemicalPermissionFlagsModel.None with { Register = true });

        var inventory = await CreateInventoryService().GetAllPropertiesInventoryAsync(caller);

        Assert.That(inventory.Properties, Is.Empty);
        Assert.That(inventory.Placements, Is.Empty);
    }

    [Test]
    public async Task AllPropertiesLocations_ForAWorker_HoldsTheLocationsOfTheVisiblePropertiesOnly_ArchivedIncluded()
    {
        var w = await ArrangeAsync();

        var model = await CreateInventoryService().GetAllPropertiesLocationsAsync(w.Caller);

        Assert.That(model.Properties.Select(p => p.PropertyId), Is.EqualTo(new[] { w.PropertyId }));
        Assert.That(model.Locations.Select(l => l.Id), Is.EquivalentTo(new[] { w.LocationId, w.ArchivedLocationId }));
        Assert.That(model.Locations.Single(l => l.Id == w.ArchivedLocationId).Archived, Is.True);
    }

    [Test]
    public async Task AllPropertiesLocations_ForAWebAdmin_HoldsEveryProperty_WithItsName()
    {
        var w = await ArrangeAsync();
        var hiddenLocation = await CreateLocationAsync(w.HiddenPropertyId, "Skur", 2);

        var model = await CreateInventoryService().GetAllPropertiesLocationsAsync(ChemicalCaller.Web(TestUserId));

        Assert.That(model.Properties.Select(p => p.PropertyId), Is.SupersetOf(new[] { w.PropertyId, w.HiddenPropertyId }));
        Assert.That(model.Properties.Single(p => p.PropertyId == w.HiddenPropertyId).Name, Does.StartWith("Property "));
        Assert.That(model.Locations.Single(l => l.Id == hiddenLocation.Id).PropertyId, Is.EqualTo(w.HiddenPropertyId));
    }

    // ---- R15: places are shared areas ----

    [Test]
    public async Task Sync_V1Token_FromBeforeR15_ReturnsFullLoad()
    {
        var w = await ArrangeAsync();
        var v1 = "v1:" + DateTime.UtcNow.AddMinutes(-1).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var inventory = await CreateInventoryService().GetInventoryAsync(w.Caller, v1);

        Assert.That(inventory.Full, Is.True, "location ids changed meaning in R15, so the app must reload");
        Assert.That(inventory.Locations.Select(l => l.Id), Is.EquivalentTo(new[] { w.LocationId, w.ArchivedLocationId }));
    }

    [Test]
    public async Task Delta_RenameOfAParentArea_ResendsEveryPlaceBelow_WithTheNewPath()
    {
        var w = await ArrangeAsync();
        var stable = new PropertyLocation
        {
            PropertyId = w.PropertyId, Kind = PropertyLocationKind.Stable, Name = "Stald 1", CreatedByUserId = TestUserId,
            UpdatedByUserId = TestUserId,
        };
        await stable.Create(BackendConfigurationPnDbContext!);
        var nested = await CreateLocationAsync(w.PropertyId, "Kemirum", 3, parentId: stable.Id);
        await BackdateEverythingAsync();
        var since = ChemicalSyncToken.Create(DateTime.UtcNow);

        stable.Name = "Stald A";
        await stable.Update(BackendConfigurationPnDbContext!);
        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, since);

        Assert.That(delta.Locations.Select(l => (l.Id, l.Name, l.Path)),
            Is.EqualTo(new[] { (nested.Id, "Kemirum", "Stald A › Kemirum") }));
    }

    [Test]
    public async Task Delta_ClosedArea_IsSentAsArchived_AndItsClosedPlacementStillSyncs()
    {
        var w = await ArrangeAsync();
        var shed = await CreateLocationAsync(w.PropertyId, "Skur", 3);
        var closedPlacement = await CreatePlacementAsync(shed.Id, w.Chemical.ChemicalId, removedAt: DateTime.UtcNow.AddDays(-2));
        await BackdateEverythingAsync();
        var since = ChemicalSyncToken.Create(DateTime.UtcNow);

        shed.ClosedAt = DateTime.UtcNow;
        await shed.Update(BackendConfigurationPnDbContext!);
        var delta = await CreateInventoryService().GetInventoryAsync(w.Caller, since);
        var full = await CreateInventoryService().GetInventoryAsync(w.Caller, "");

        Assert.That(delta.Locations.Select(l => (l.Id, l.Archived)), Is.EqualTo(new[] { (shed.Id, true) }));
        Assert.That(full.Placements.Select(p => p.Id), Does.Contain(closedPlacement.Id),
            "a closed placement is read by its area, not by the place");
    }
}
