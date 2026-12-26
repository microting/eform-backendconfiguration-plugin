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

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ComplianceTemplates;
using Infrastructure.Models.Chemicals;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using SharedAreas;

/// <summary>
/// Kemi's own place writes (R15 spec §3). A place is a shared area; every write runs in one
/// <see cref="SharedAreaWriter"/> unit with the area write, under Halebid's property lock where Halebid is set up.
/// Description, order and photo are Kemi's own. Kemi creates, renames and archives places only Kemi uses; on a
/// shared place it may only untick ("Fjern fra Kemi").
/// </summary>
public partial class ChemicalInventoryService
{
    private const int MaxLocationNameLength = 250;
    private const int AreaSortStep = 1024;

    public async Task<ChemicalLocationModel> CreateLocationAsync(ChemicalCaller caller, ChemicalCreateLocationCommand command)
    {
        await permissions.RequireAsync(caller, command.PropertyId, ChemicalPermission.ManageLocations).ConfigureAwait(false);
        var name = RequireText(command.Name, "location name", MaxLocationNameLength, required: true);
        var description = RequireText(command.Description, "description", MaxNoteLength, required: false);
        await RequireLivePropertyAsync(command.PropertyId).ConfigureAwait(false);

        var areaId = await InAreaWriteAsync(command.PropertyId, async () =>
        {
            // Same name, same area (P6 Decided 10): an open top-level area of that name gets Kemi.
            var sibling = await SharedAreaStore.FindSiblingAsync(dbContext, command.PropertyId, null, name, null)
                .ConfigureAwait(false);
            int id;
            if (sibling is not null)
            {
                await RequireNameFreeAsync(sibling, name).ConfigureAwait(false);
                id = sibling.Id;
            }
            else
            {
                var last = await SharedAreaStore.LiveAndOpen(dbContext, command.PropertyId)
                    .Where(a => a.ParentId == null && a.Kind != PropertyLocationKind.PropertyRoot)
                    .MaxAsync(a => (int?)a.SortOrder).ConfigureAwait(false);
                // A Kemi-made area is a room with no type (P6 spec §2, area types "uden type").
                var area = new PropertyLocation
                {
                    PropertyId = command.PropertyId, Kind = PropertyLocationKind.Room, Name = name,
                    SortOrder = (last ?? 0) + AreaSortStep, CreatedByUserId = caller.UserId, UpdatedByUserId = caller.UserId,
                };
                await area.Create(dbContext).ConfigureAwait(false);
                id = area.Id;
            }

            await SharedAreaStore.AddModuleAsync(dbContext, id, LocationModule.Chemicals).ConfigureAwait(false);
            var detail = await ChemicalPlaces.AddAsync(dbContext, id, caller.UserId).ConfigureAwait(false);
            detail.Description = description;
            if (command.SortOrder is > 0)
            {
                detail.SortOrder = command.SortOrder.Value;
            }

            detail.UpdatedByUserId = caller.UserId;
            await detail.Update(dbContext).ConfigureAwait(false);
            return id;
        }).ConfigureAwait(false);
        return await LocationModelAsync(areaId).ConfigureAwait(false);
    }

    public async Task<ChemicalLocationModel> UpdateLocationAsync(ChemicalCaller caller, ChemicalUpdateLocationCommand command)
    {
        var propertyId = await RequireManageableAsync(caller, command.LocationId).ConfigureAwait(false);
        var name = RequireText(command.Name, "location name", MaxLocationNameLength, required: true);
        var description = RequireText(command.Description, "description", MaxNoteLength, required: false);

        await InAreaWriteAsync(propertyId, async () =>
        {
            var place = await LoadActivePlaceAsync(command.LocationId).ConfigureAwait(false);
            // No check runs when the name is unchanged, so a nested place that shares its name can still be edited.
            if (place.Area.Name != name)
            {
                await RequireKemiOnlyAsync(place.Area.Id).ConfigureAwait(false);
                if (await SharedAreaStore.FindSiblingAsync(dbContext, propertyId, place.Area.ParentId, name, place.Area.Id)
                        .ConfigureAwait(false) is { } sibling)
                {
                    await RequireNameFreeAsync(sibling, name, isRename: true).ConfigureAwait(false);
                }

                place.Area.Name = name;
                place.Area.UpdatedByUserId = caller.UserId;
                await place.Area.Update(dbContext).ConfigureAwait(false);
            }

            place.Detail.Description = description;
            if (command.SortOrder is > 0)
            {
                place.Detail.SortOrder = command.SortOrder.Value;
            }

            place.Detail.UpdatedByUserId = caller.UserId;
            await place.Detail.Update(dbContext).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return await LocationModelAsync(command.LocationId).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the place from Kemi. The area itself goes only when no other module uses it and no live area is below
    /// it; otherwise it stays for the module or child that keeps it ("Fjern fra Kemi" on a shared place).
    /// </summary>
    public async Task<ChemicalLocationModel> ArchiveLocationAsync(ChemicalCaller caller, int locationId)
    {
        var propertyId = await RequireManageableAsync(caller, locationId).ConfigureAwait(false);
        await InAreaWriteAsync(propertyId, async () =>
        {
            var place = await LoadActivePlaceAsync(locationId).ConfigureAwait(false);
            if (await new ChemicalAreaGuard(dbContext).InUseAsync([locationId]).ConfigureAwait(false))
            {
                throw new ChemicalPreconditionException("A location with open placements cannot be archived.");
            }

            var modules = await dbContext.PropertyLocationModules
                .Where(m => m.PropertyLocationId == locationId && m.WorkflowState != Removed)
                .ToListAsync().ConfigureAwait(false);
            foreach (var row in modules.Where(m => m.Module == LocationModule.Chemicals))
            {
                await row.Delete(dbContext).ConfigureAwait(false);
            }

            await ChemicalPlaces.RemoveAsync(dbContext, locationId, caller.UserId).ConfigureAwait(false);

            var keptByModule = modules.Any(m => m.Module != LocationModule.Chemicals);
            var keptByChild = await dbContext.PropertyLocations
                .AnyAsync(a => a.ParentId == locationId && a.WorkflowState != Removed).ConfigureAwait(false);
            if (!keptByModule && !keptByChild)
            {
                place.Area.UpdatedByUserId = caller.UserId;
                await place.Area.Delete(dbContext).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        return await LocationModelAsync(locationId).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ChemicalLocationModel>> ReorderLocationsAsync(
        ChemicalCaller caller, int propertyId, IReadOnlyList<int> orderedLocationIds)
    {
        // One transaction: a failure mid-loop must not leave a partial order. The
        // places are loaded inside it so a retry starts from current rows. Only Kemi's
        // own order (ChemicalPlaceDetails.SortOrder) is written, never the area's.
        await InTransactionAsync(async () =>
        {
            // Written before anything is read, like LockOpenPlacementAsync: a concurrent
            // reorder of the same property waits here for the other to commit, and the
            // rows read afterwards are current (rows already in place are skipped below,
            // so a stale snapshot would leave duplicate sort orders). On Galera the
            // written rows conflict at certification and the loser is retried. A refused
            // caller rolls the write back. It bumps Version, not UpdatedAt: a timestamp
            // taken before the wait could move a skipped row's UpdatedAt backwards and
            // hide it from a delta sync.
            // Every details row of the property's areas: MySQL refuses an UPDATE whose filter reads the same table.
            var areaIds = dbContext.PropertyLocations.Where(a => a.PropertyId == propertyId).Select(a => a.Id);
            await dbContext.ChemicalPlaceDetails
                .Where(d => areaIds.Contains(d.PropertyLocationId) && d.WorkflowState != Removed)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Version, d => d.Version + 1)).ConfigureAwait(false);
            await permissions.RequireAsync(caller, propertyId, ChemicalPermission.ManageLocations).ConfigureAwait(false);
            var places = await ChemicalPlaces.Live(dbContext, propertyId).ToListAsync().ConfigureAwait(false);
            if (orderedLocationIds.Count != places.Count
                || !orderedLocationIds.ToHashSet().SetEquals(places.Select(p => p.Area.Id)))
            {
                throw new ArgumentException("The order must list every active location of the property exactly once.");
            }

            // Rows are updated in id order, not the client's order (a stable write order).
            var position = orderedLocationIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index + 1);
            foreach (var place in places.OrderBy(p => p.Area.Id))
            {
                if (place.Detail.SortOrder == position[place.Area.Id])
                {
                    continue;
                }

                place.Detail.SortOrder = position[place.Area.Id];
                place.Detail.UpdatedByUserId = caller.UserId;
                await place.Detail.Update(dbContext).ConfigureAwait(false);
            }

            return true;
        }).ConfigureAwait(false);
        return (await ChemicalPlaces.LoadAsync(dbContext, [propertyId]).ConfigureAwait(false))
            .Where(l => !l.Archived).ToList();
    }

    public Task RequireCanManageLocationAsync(ChemicalCaller caller, int locationId) =>
        RequireManageableAsync(caller, locationId);

    public async Task<ChemicalLocationModel> SaveLocationPhotoAsync(
        ChemicalCaller caller, int locationId, byte[] content, string contentType)
    {
        var propertyId = await RequireManageableAsync(caller, locationId).ConfigureAwait(false);
        RequirePhoto(content, contentType);

        // A new name per upload: clients cache by photo_file_name. The id is the area id.
        var fileName = $"chemical-location-{locationId}-{Guid.NewGuid():N}.{PhotoExtensions[contentType]}";
        await using (var stream = new MemoryStream(content))
        {
            await fileStorage.PutAsync(fileName, stream).ConfigureAwait(false);
        }

        await InAreaWriteAsync(propertyId, async () =>
        {
            var place = await LoadActivePlaceAsync(locationId).ConfigureAwait(false);
            place.Detail.PhotoFileName = fileName;
            place.Detail.UpdatedByUserId = caller.UserId;
            await place.Detail.Update(dbContext).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return await LocationModelAsync(locationId).ConfigureAwait(false);
    }

    public async Task<(byte[] Content, string ContentType)> GetLocationPhotoAsync(ChemicalCaller caller, int locationId)
    {
        // Deliberate exception to "archived ids return NOT_FOUND" (controller
        // ruling A-1): a place that left Kemi keeps its photo readable, because
        // the history of removed placements still shows where they stood. So the
        // details row is read removed or not, and the property straight from the
        // area. Every write still requires a live place.
        var place = await (from detail in dbContext.ChemicalPlaceDetails.AsNoTracking()
                           join area in dbContext.PropertyLocations.AsNoTracking() on detail.PropertyLocationId equals area.Id
                           where detail.PropertyLocationId == locationId
                           select new { area.PropertyId, detail.PhotoFileName })
                       .FirstOrDefaultAsync().ConfigureAwait(false)
                   ?? throw new ChemicalNotFoundException($"Location {locationId} not found.");
        await permissions.RequireAsync(caller, place.PropertyId, ChemicalPermission.View).ConfigureAwait(false);
        if (string.IsNullOrEmpty(place.PhotoFileName))
        {
            throw new ChemicalNotFoundException($"Location {locationId} has no photo.");
        }

        await using var stream = await fileStorage.GetAsync(place.PhotoFileName).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).ConfigureAwait(false);
        var extension = Path.GetExtension(place.PhotoFileName).TrimStart('.');
        var contentType = PhotoExtensions.First(p => p.Value.Equals(extension, StringComparison.OrdinalIgnoreCase)).Key;
        return (buffer.ToArray(), contentType);
    }

    /// <summary>The property of a live place the caller may manage (ManageLocations on its property).</summary>
    private async Task<int> RequireManageableAsync(ChemicalCaller caller, int locationId)
    {
        var propertyId = await ChemicalPlaces.Live(dbContext).Where(p => p.Area.Id == locationId)
                             .Select(p => (int?)p.Area.PropertyId).FirstOrDefaultAsync().ConfigureAwait(false)
                         ?? throw new ChemicalNotFoundException($"Location {locationId} not found or archived.");
        await permissions.RequireAsync(caller, propertyId, ChemicalPermission.ManageLocations).ConfigureAwait(false);
        return propertyId;
    }

    private async Task RequireLivePropertyAsync(int propertyId)
    {
        if (!await dbContext.Properties.AnyAsync(p => p.Id == propertyId && p.WorkflowState != Removed).ConfigureAwait(false))
        {
            throw new ChemicalNotFoundException($"Property {propertyId} not found.");
        }
    }

    /// <summary>
    /// A sibling with the name: a closed one keeps its name (R3), one Kemi already uses is the name taken. An open
    /// one that Kemi does not use yet is free (create links it); for a rename (<paramref name="isRename"/>) any open
    /// sibling takes the name, as in "Områder".
    /// </summary>
    private async Task RequireNameFreeAsync(PropertyLocation sibling, string name, bool isRename = false)
    {
        if (sibling.ClosedAt is not null)
        {
            throw new ChemicalAreaClosedException(
                "Navnet bruges af et afsluttet område. Det kan genåbnes under Compliance (ny) › Områder.");
        }

        if (isRename || await dbContext.PropertyLocationModules
                .AnyAsync(m => m.PropertyLocationId == sibling.Id && m.Module == LocationModule.Chemicals
                               && m.WorkflowState != Removed).ConfigureAwait(false))
        {
            throw new ChemicalConflictException($"The property already has a location named \"{name}\".");
        }
    }

    /// <summary>A place that another module also uses is renamed or deleted only in "Områder" (P6 Decided 9).</summary>
    private async Task RequireKemiOnlyAsync(int areaId)
    {
        var others = await dbContext.PropertyLocationModules
            .Where(m => m.PropertyLocationId == areaId && m.WorkflowState != Removed && m.Module != LocationModule.Chemicals)
            .OrderBy(m => m.Module).Select(m => m.Module)
            .ToListAsync().ConfigureAwait(false);
        if (others.Count > 0)
        {
            throw new ChemicalPreconditionException(
                $"Området bruges også i {string.Join(", ", others.Select(ChemicalPlaces.ModuleName))}. " +
                "Omdøb eller slet det under Compliance (ny) › Områder.");
        }
    }

    /// <summary>As <see cref="InAreaWriteAsync{T}"/>, for a write that answers nothing.</summary>
    private Task InAreaWriteAsync(int propertyId, Func<Task> work) =>
        InAreaWriteAsync(propertyId, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        });

    /// <summary>
    /// <see cref="SharedAreaWriter.RunAsync{T}"/> with its refusals as Kemi's: a write that may or may not have landed
    /// asks for a refresh, and a Halebid setup removed meanwhile is the location not found.
    /// </summary>
    private async Task<T> InAreaWriteAsync<T>(int propertyId, Func<Task<T>> work)
    {
        try
        {
            return await areaWriter.RunAsync(propertyId, work).ConfigureAwait(false);
        }
        catch (ComplianceRequestException e) when (e.StatusCode == StatusCodes.Status409Conflict)
        {
            throw new ChemicalPreconditionException("The location changed meanwhile. Refresh and try again.");
        }
        catch (ComplianceRequestException e) when (e.StatusCode == StatusCodes.Status404NotFound)
        {
            throw new ChemicalNotFoundException("The location was not found.");
        }
    }
}
