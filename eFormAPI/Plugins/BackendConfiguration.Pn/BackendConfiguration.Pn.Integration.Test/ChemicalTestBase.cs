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
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using LocationModule = Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule;
using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Data helpers for the chemical inventory tests. Rows accumulate within a
/// fixture (see TestBaseSetup.ResetDatabasePerTest), so every helper creates
/// fresh, uniquely named rows and tests assert on the ids they created.
/// </summary>
public abstract class ChemicalTestBase : TestBaseSetup
{
    protected const int TestUserId = 1;

    protected readonly FakeAdhocPhotoStorage PhotoStorage = new();
    protected readonly FakeChemicalNameDirectory Names = new();
    protected IChemicalBaseClient ChemicalBase = Substitute.For<IChemicalBaseClient>();

    /// <summary>Real permission service and register reader over the fixture databases.</summary>
    protected ChemicalInventoryService CreateInventoryService(TimeProvider? time = null) =>
        CreateInventoryService(BackendConfigurationPnDbContext!, time);

    /// <summary>The same service over another context, e.g. one with its own connection (see NewContext).</summary>
    protected ChemicalInventoryService CreateInventoryService(BackendConfigurationPnDbContext db, TimeProvider? time) => new(
        db,
        new ChemicalPermissionService(db),
        new ChemicalRegisterReader(ChemicalsDbContext!),
        Names,
        PhotoStorage,
        ChemicalBase,
        time ?? TimeProvider.System,
        new SharedAreaWriter(db, new TailBitePropertyLock(db)));

    protected async Task<Property> CreatePropertyAsync()
    {
        var property = new Property
        {
            Name = $"Property {Guid.NewGuid():N}", CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
        };
        await property.Create(BackendConfigurationPnDbContext!);
        return property;
    }

    /// <summary>Assigns a worker (SDK site id) to the property and returns the id.</summary>
    protected async Task<int> AddWorkerAsync(int propertyId, int? workerId = null)
    {
        var id = workerId ?? Random.Shared.Next(100_000, 999_999);
        await new PropertyWorker
        {
            PropertyId = propertyId, WorkerId = id, CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
        }.Create(BackendConfigurationPnDbContext!);
        return id;
    }

    protected async Task RemoveWorkerAsync(int propertyId, int workerId)
    {
        var rows = BackendConfigurationPnDbContext!.PropertyWorkers
            .Where(x => x.PropertyId == propertyId && x.WorkerId == workerId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToList();
        foreach (var row in rows)
        {
            await row.Delete(BackendConfigurationPnDbContext);
        }
    }

    protected async Task GrantAsync(int propertyId, int workerId, ChemicalPermissionFlagsModel flags)
    {
        var row = BackendConfigurationPnDbContext!.ChemicalWorkerPermissions
            .SingleOrDefault(x => x.PropertyId == propertyId && x.WorkerId == workerId);
        if (row == null)
        {
            row = new ChemicalWorkerPermission
            {
                PropertyId = propertyId, WorkerId = workerId, CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
            };
            ChemicalPermissionService.Apply(row, flags);
            await row.Create(BackendConfigurationPnDbContext);
            return;
        }

        ChemicalPermissionService.Apply(row, flags);
        await row.Update(BackendConfigurationPnDbContext);
    }

    /// <summary>A fresh property with one assigned worker holding <paramref name="flags"/>, and that worker as app caller.</summary>
    protected async Task<(int PropertyId, int WorkerId, ChemicalCaller Caller)> WorkerWith(ChemicalPermissionFlagsModel flags)
    {
        var property = await CreatePropertyAsync();
        var worker = await AddWorkerAsync(property.Id);
        await GrantAsync(property.Id, worker, flags);
        return (property.Id, worker, ChemicalCaller.App(TestUserId, worker));
    }

    protected async Task EnableStockAsync(int propertyId, bool enabled = true)
    {
        var row = BackendConfigurationPnDbContext!.ChemicalPropertySettings.SingleOrDefault(x => x.PropertyId == propertyId);
        if (row == null)
        {
            await new ChemicalPropertySettings
            {
                PropertyId = propertyId, StockEnabled = enabled, DigestRecipients = string.Empty,
                CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
            }.Create(BackendConfigurationPnDbContext);
            return;
        }

        row.StockEnabled = enabled;
        await row.Update(BackendConfigurationPnDbContext);
    }

    /// <summary>
    /// A Kemi place (R15): a top-level area (a room, as Kemi's own create makes it) on the property, with its Kemi row
    /// and its details row at <paramref name="sortOrder"/>. Returns the area; its id is the location id. With
    /// <paramref name="parentId"/>, the area sits below that one; <paramref name="otherModules"/> are ticked too.
    /// </summary>
    protected async Task<PropertyLocation> CreateLocationAsync(int propertyId, string? name = null, int sortOrder = 1,
        int? parentId = null, params LocationModule[] otherModules)
    {
        var db = BackendConfigurationPnDbContext!;
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = PropertyLocationKind.Room,
            Name = name ?? $"Location {Guid.NewGuid():N}", SortOrder = sortOrder,
            CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
        };
        await area.Create(db);
        foreach (var module in otherModules.Prepend(LocationModule.Chemicals))
        {
            await SharedAreaStore.AddModuleAsync(db, area.Id, module);
        }

        var detail = await ChemicalPlaces.AddAsync(db, area.Id, TestUserId);
        detail.Description = string.Empty;
        detail.SortOrder = sortOrder;
        await detail.Update(db);
        return area;
    }

    /// <summary>
    /// Every Kemi details row on the property's areas, removed ones included, in Kemi's order: what the old
    /// ChemicalLocations rows were (Id is the area id).
    /// </summary>
    protected List<(int Id, string Name, string Description, string PhotoFileName, int SortOrder)> StoredPlaces(int propertyId) =>
        (from d in BackendConfigurationPnDbContext!.ChemicalPlaceDetails.AsNoTracking()
         join a in BackendConfigurationPnDbContext.PropertyLocations.AsNoTracking() on d.PropertyLocationId equals a.Id
         where a.PropertyId == propertyId
         orderby d.SortOrder, a.Id
         select new { a.Id, a.Name, d.Description, d.PhotoFileName, d.SortOrder })
        .AsEnumerable()
        .Select(x => (x.Id, x.Name, x.Description ?? "", x.PhotoFileName ?? "", x.SortOrder))
        .ToList();

    /// <summary>Sets the Kemi photo file name on the area's details row.</summary>
    protected async Task SetPhotoFileNameAsync(int areaId, string fileName)
    {
        var detail = await BackendConfigurationPnDbContext!.ChemicalPlaceDetails.SingleAsync(d => d.PropertyLocationId == areaId);
        detail.PhotoFileName = fileName;
        await detail.Update(BackendConfigurationPnDbContext);
    }

    protected async Task<ChemicalPlacement> CreatePlacementAsync(
        int locationId, int chemicalId, DateTime? removedAt = null, DateTime? registeredAt = null)
    {
        var placement = new ChemicalPlacement
        {
            PropertyLocationId = locationId, ChemicalId = chemicalId, PlacementNote = string.Empty,
            RegisteredByUserId = TestUserId, RegisteredAt = registeredAt ?? DateTime.UtcNow.AddDays(-30),
            RemovedAt = removedAt, RemovedByUserId = removedAt.HasValue ? TestUserId : null,
            RemovalReason = removedAt.HasValue ? ChemicalRemovalReasonEnum.Used : null,
            CreatedByUserId = TestUserId, UpdatedByUserId = TestUserId,
        };
        await placement.Create(BackendConfigurationPnDbContext!);
        return placement;
    }

    // ---- concurrency helpers: a second writer on its own connection ----

    /// <summary>A plugin context on its own connection to the fixture database (dispose it).</summary>
    protected BackendConfigurationPnDbContext NewContext()
    {
        var connectionString = BackendConfigurationPnDbContext!.Database.GetConnectionString()!;
        return new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(connectionString, new MariaDbServerVersion(ServerVersion.AutoDetect(connectionString))).Options);
    }

    /// <summary>
    /// The writer's connection has been inside one statement for at least 200 ms: it is
    /// blocked behind the held transaction. PROCESSLIST is read live; INNODB_TRX is a
    /// cached view that missed some waits on CI.
    /// </summary>
    protected static async Task<bool> IsBlockedInAStatementAsync(BackendConfigurationPnDbContext observer, long connectionId) =>
        (await observer.Database.SqlQuery<long>(
                $"SELECT COUNT(*) AS `Value` FROM information_schema.PROCESSLIST WHERE ID = {connectionId} AND COMMAND = 'Query' AND TIME_MS >= 200")
            .ToListAsync()).Single() > 0;
}
