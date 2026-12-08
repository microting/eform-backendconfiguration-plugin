/*
The MIT License (MIT)

Copyright (c) 2007 - 2022 Microting A/S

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

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Reference data: properties, areas, workers, tags.</summary>
public partial class BackendConfigurationAdhocService
{
    // --- Reference data: properties / areas / workers / tags ---

    public async Task<List<AdhocPropertyModel>> ListProperties(int workerId, bool isAdmin = false)
    {
        var query = dbContext.Properties
            .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed);

        if (!isAdmin)
        {
            var accessiblePropertyIds = (await propertyAccess.GetAccessiblePropertyIdsAsync(workerId)).ToHashSet();
            query = query.Where(p => accessiblePropertyIds.Contains(p.Id));
        }

        return await query
            .OrderBy(p => p.Name)
            .Select(p => new AdhocPropertyModel { Id = p.Id, Name = p.Name })
            .ToListAsync();
    }

    public async Task<List<AdhocAreaModel>> ListAreas(int workerId, int propertyId, bool isAdmin = false)
    {
        await RequirePropertyAccessAsync(workerId, propertyId, isAdmin);

        return await dbContext.AdhocAreas
            .Where(a => a.PropertyId == propertyId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(a => a.Name)
            .Select(a => new AdhocAreaModel { Id = a.Id, PropertyId = a.PropertyId, Name = a.Name })
            .ToListAsync();
    }

    public async Task<List<AdhocWorkerModel>> ListWorkers(int workerId, int propertyId, bool isAdmin = false)
    {
        await RequirePropertyAccessAsync(workerId, propertyId, isAdmin);

        var siteIds = await dbContext.PropertyWorkers
            .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(pw => pw.WorkerId)
            .Distinct()
            .ToListAsync();
        if (siteIds.Count == 0)
        {
            return [];
        }

        // Second, narrower query: every property each of those workers has
        // access to (across ALL properties, not just propertyId), so
        // AdhocWorkerModel.PropertyIds reflects the worker's full access set.
        var otherAssignments = await dbContext.PropertyWorkers
            .Where(pw => siteIds.Contains(pw.WorkerId) && pw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(pw => new { pw.WorkerId, pw.PropertyId })
            .ToListAsync();
        var propertyIdsByWorker = otherAssignments
            .GroupBy(pw => pw.WorkerId)
            .ToDictionary(g => g.Key, g => g.Select(pw => pw.PropertyId).Distinct().ToList());

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        // #1184: the "resigned" flag lives on the SDK Worker, not on PropertyWorker
        // (resigning never removes that row), so drop resigned workers here too —
        // the adhoc pickers must not list them any more than the calendar ones do.
        var resignedSiteIds = await sdkDbContext.SiteWorkers
            .Where(sw => sw.SiteId != null && siteIds.Contains(sw.SiteId.Value) && sw.Worker.Resigned)
            .Select(sw => sw.SiteId!.Value)
            .ToListAsync();
        siteIds = siteIds.Except(resignedSiteIds).ToList();
        if (siteIds.Count == 0)
        {
            return [];
        }

        var siteNames = await sdkDbContext.Sites
            .Where(s => siteIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Name })
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        return siteIds
            .Select(siteId => new AdhocWorkerModel
            {
                WorkerId = siteId,
                DisplayName = siteNames.GetValueOrDefault(siteId, ""),
                PropertyIds = propertyIdsByWorker.GetValueOrDefault(siteId, []),
            })
            .OrderBy(w => w.DisplayName)
            .ToList();
    }

    public async Task<List<AdhocTagModel>> ListTags(int workerId, bool isAdmin = false)
    {
        var query = dbContext.AdhocTags
            .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);

        if (!isAdmin)
        {
            query = query.Where(t => t.OwnerWorkerId == null || t.OwnerWorkerId == workerId);
        }

        return await query
            .OrderBy(t => t.Name)
            .Select(t => new AdhocTagModel { Id = t.Id, Name = t.Name, IsUserTag = t.OwnerWorkerId != null })
            .ToListAsync();
    }

    public async Task<AdhocTagModel> CreateTag(int workerId, string name, bool isAdmin = false)
    {
        RequireRealIdentityOrAdmin(workerId, isAdmin, "create");
        var trimmedName = RequireNonEmptyTagName(name);

        var tag = new AdhocTag { Name = trimmedName, OwnerWorkerId = isAdmin ? null : workerId };
        await tag.Create(dbContext);

        return new AdhocTagModel { Id = tag.Id, Name = tag.Name, IsUserTag = !isAdmin };
    }

    public async Task<AdhocTagModel> RenameTag(int workerId, int tagId, string name, bool isAdmin = false)
    {
        RequireRealIdentityOrAdmin(workerId, isAdmin, "rename");
        var trimmedName = RequireNonEmptyTagName(name);

        var tag = await LoadManageableTagOrThrowAsync(workerId, tagId, isAdmin, "rename");

        tag.Name = trimmedName;
        await tag.Update(dbContext);

        return new AdhocTagModel { Id = tag.Id, Name = tag.Name, IsUserTag = tag.OwnerWorkerId != null };
    }

    public async Task DeleteTag(int workerId, int tagId, bool isAdmin = false)
    {
        RequireRealIdentityOrAdmin(workerId, isAdmin, "delete");
        var tag = await LoadManageableTagOrThrowAsync(workerId, tagId, isAdmin, "delete");

        var joins = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTagId == tagId && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var join in joins)
        {
            await join.Delete(dbContext);
        }

        await tag.Delete(dbContext);
    }

    public async Task<List<AdhocAreaModel>> CreateAreas(int workerId, int propertyId, List<string> names, bool isAdmin = false)
    {
        await RequirePropertyAccessAsync(workerId, propertyId, isAdmin);

        var propertyExists = await dbContext.Properties
            .AnyAsync(p => p.Id == propertyId && p.WorkflowState != Constants.WorkflowStates.Removed);
        if (!propertyExists)
        {
            throw new ArgumentException($"Property {propertyId} was not found.", nameof(propertyId));
        }

        var activeNames = await dbContext.AdhocAreas
            .Where(a => a.PropertyId == propertyId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(a => a.Name)
            .ToListAsync();
        // Case-insensitive skip set seeded with the property's active names;
        // Add() returning false covers both in-batch and against-active
        // duplicates (spec: silent skip, idempotent re-submit).
        var seen = new HashSet<string>(activeNames, StringComparer.OrdinalIgnoreCase);

        foreach (var raw in names ?? [])
        {
            var trimmed = raw?.Trim() ?? "";
            if (trimmed.Length == 0 || !seen.Add(trimmed))
            {
                continue;
            }

            var area = new AdhocArea { PropertyId = propertyId, Name = trimmed };
            await area.Create(dbContext);
        }

        return await ListAreas(workerId, propertyId, isAdmin);
    }

    public async Task<AdhocAreaModel> RenameArea(int workerId, int areaId, string name, bool isAdmin = false)
    {
        var trimmedName = RequireNonEmptyAreaName(name);
        var area = await LoadAreaOrThrowAsync(areaId);
        await RequirePropertyAccessForAreaOrThrowNotFoundAsync(workerId, area, isAdmin);

        var duplicate = await dbContext.AdhocAreas
            .AnyAsync(a => a.Id != areaId
                           && a.PropertyId == area.PropertyId
                           && a.WorkflowState != Constants.WorkflowStates.Removed
                           && a.Name.ToLower() == trimmedName.ToLower());
        if (duplicate)
        {
            throw new ArgumentException(
                $"An area named '{trimmedName}' already exists on this property.", nameof(name));
        }

        area.Name = trimmedName;
        await area.Update(dbContext);

        return new AdhocAreaModel { Id = area.Id, PropertyId = area.PropertyId, Name = area.Name };
    }

    public async Task DeleteArea(int workerId, int areaId, bool isAdmin = false)
    {
        var area = await LoadAreaOrThrowAsync(areaId);
        await RequirePropertyAccessForAreaOrThrowNotFoundAsync(workerId, area, isAdmin);

        // Soft-delete only (spec decision 2): tasks keep their AreaId so
        // history is preserved; ListAreas already filters != Removed, so
        // pickers self-clean. No join rows exist for areas (unlike tags).
        await area.Delete(dbContext);
    }

    private async Task RequirePropertyAccessAsync(int workerId, int propertyId, bool isAdmin)
    {
        if (isAdmin)
        {
            return;
        }

        if (!await propertyAccess.HasAccessAsync(workerId, propertyId))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} has no access to property {propertyId}.");
        }
    }

    /// <summary>
    /// Enumeration hardening for the id-only area mutations (RenameArea/
    /// DeleteArea): a caller who fails the property-access check for an area
    /// they already loaded must see the same "not found" error as a caller
    /// who named a nonexistent area id - otherwise AdhocTaskUnauthorizedException
    /// vs AdhocAreaNotFoundException lets an attacker distinguish "exists but
    /// denied" from "doesn't exist" and enumerate area ids across properties.
    /// CreateAreas is unaffected - the caller already names the propertyId
    /// explicitly, so there is nothing to enumerate.
    /// </summary>
    private async Task RequirePropertyAccessForAreaOrThrowNotFoundAsync(int workerId, AdhocArea area, bool isAdmin)
    {
        try
        {
            await RequirePropertyAccessAsync(workerId, area.PropertyId, isAdmin);
        }
        catch (AdhocTaskUnauthorizedException)
        {
            throw new AdhocAreaNotFoundException(area.Id);
        }
    }

    private static string RequireNonEmptyTagName(string name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Tag name must not be empty.", nameof(name));
        }

        return trimmed;
    }

    private static string RequireNonEmptyAreaName(string name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Area name must not be empty.", nameof(name));
        }

        return trimmed;
    }

    private async Task<AdhocArea> LoadAreaOrThrowAsync(int areaId)
    {
        var area = await dbContext.AdhocAreas
            .FirstOrDefaultAsync(a => a.Id == areaId && a.WorkflowState != Constants.WorkflowStates.Removed);
        if (area == null)
        {
            throw new AdhocAreaNotFoundException(areaId);
        }

        return area;
    }

    /// <summary>
    /// Tag mutations require a real identity: worker id 0 is the REST
    /// dashboard's synthetic caller (AdhocController.DashboardWorkerId) and
    /// owns nothing, so it may not create/rename/delete tags on its own.
    ///
    /// What this guarantees is about gRPC: a mobile caller always resolves to
    /// a real, positive SDK site id (AdhocGrpcService rejects an unresolvable
    /// one with Unauthenticated) and passes isAdmin: false, so it never
    /// reaches this throw and never gains the admin tag semantics below.
    ///
    /// The web path deliberately bypasses this since 2026-08-24:
    /// AdhocController passes DashboardHasFullAccess = true at every call
    /// site, so every authenticated web user takes the isAdmin branch — web
    /// CreateTag writes global tags (OwnerWorkerId = null) and web
    /// rename/delete may act on another worker's phone-created tag. That is
    /// the accepted consequence of the "web is unrestricted" decision, not a
    /// bug in the controller. Keep the guard: it is what still holds the gRPC
    /// path narrow.
    /// </summary>
    private static void RequireRealIdentityOrAdmin(int workerId, bool isAdmin, string action)
    {
        if (workerId == 0 && !isAdmin)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not {action} tags: dashboard callers must be admins.");
        }
    }

    private async Task<AdhocTag> LoadManageableTagOrThrowAsync(int workerId, int tagId, bool isAdmin, string action)
    {
        var tag = await dbContext.AdhocTags
            .FirstOrDefaultAsync(t => t.Id == tagId && t.WorkflowState != Constants.WorkflowStates.Removed);
        if (tag == null)
        {
            throw new AdhocTagNotFoundException(tagId);
        }

        // A full-access caller manages every tag — the global ones
        // (OwnerWorkerId == null), which no worker owns and which would
        // otherwise be unmanageable by anyone, and equally another worker's
        // personal, phone-created tag. Since 2026-08-24 that is every web
        // caller, not just admins: an accepted consequence of the "web is
        // unrestricted" decision. Without the flag a caller manages only
        // tags they own themselves — which is what holds the gRPC path
        // narrow.
        if (!isAdmin && tag.OwnerWorkerId != workerId)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not {action} tag {tagId}: not the owner.");
        }

        return tag;
    }
}
