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
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Reference data: properties, areas, workers, tags.</summary>
public partial class BackendConfigurationAdhocService
{
    // --- Reference data: properties / areas / workers / tags ---

    public async Task<List<AdhocPropertyModel>> ListProperties(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        var query = dbContext.Properties
            .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed);

        if (access.LeaderScopePropertyIds != null)
        {
            var reachable = access.LeaderPropertyIds.Union(access.EmployeePropertyIds).ToList();
            query = query.Where(p => reachable.Contains(p.Id));
        }

        return await query
            .OrderBy(p => p.Name)
            .Select(p => new AdhocPropertyModel { Id = p.Id, Name = p.Name })
            .ToListAsync();
    }

    public async Task<List<AdhocAreaModel>> ListAreas(AdhocActor actor, int propertyId)
    {
        await RequirePropertyRoleAsync(actor, propertyId);

        return await dbContext.AdhocAreas
            .Where(a => a.PropertyId == propertyId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(a => a.Name)
            .Select(a => new AdhocAreaModel { Id = a.Id, PropertyId = a.PropertyId, Name = a.Name })
            .ToListAsync();
    }

    public async Task<List<AdhocWorkerModel>> ListWorkers(AdhocActor actor, int propertyId)
    {
        await RequirePropertyRoleAsync(actor, propertyId);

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

    public async Task<List<AdhocTagModel>> ListTags(AdhocActor actor)
    {
        var (workerId, isAdmin) = TagCaller(actor);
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

    public async Task<AdhocTagModel> CreateTag(AdhocActor actor, string name)
    {
        var (workerId, isAdmin) = TagCaller(actor);
        RequireRealIdentityOrAdmin(workerId, isAdmin, "create");
        var trimmedName = RequireNonEmptyTagName(name);

        var tag = new AdhocTag { Name = trimmedName, OwnerWorkerId = isAdmin ? null : workerId };
        await tag.Create(dbContext);

        return new AdhocTagModel { Id = tag.Id, Name = tag.Name, IsUserTag = !isAdmin };
    }

    public async Task<AdhocTagModel> RenameTag(AdhocActor actor, int tagId, string name)
    {
        var (workerId, isAdmin) = TagCaller(actor);
        RequireRealIdentityOrAdmin(workerId, isAdmin, "rename");
        var trimmedName = RequireNonEmptyTagName(name);

        var tag = await LoadManageableTagOrThrowAsync(workerId, tagId, isAdmin, "rename");

        tag.Name = trimmedName;
        await tag.Update(dbContext);

        return new AdhocTagModel { Id = tag.Id, Name = tag.Name, IsUserTag = tag.OwnerWorkerId != null };
    }

    public async Task DeleteTag(AdhocActor actor, int tagId)
    {
        var (workerId, isAdmin) = TagCaller(actor);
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

    public async Task<List<AdhocAreaModel>> CreateAreas(AdhocActor actor, int propertyId, List<string> names)
    {
        await RequirePropertyRoleAsync(actor, propertyId);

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

        return await ListAreas(actor, propertyId);
    }

    public async Task<AdhocAreaModel> RenameArea(AdhocActor actor, int areaId, string name)
    {
        var trimmedName = RequireNonEmptyAreaName(name);
        var area = await LoadAreaOrThrowAsync(areaId);
        await RequirePropertyRoleForAreaOrThrowNotFoundAsync(actor, area);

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

    public async Task DeleteArea(AdhocActor actor, int areaId)
    {
        var area = await LoadAreaOrThrowAsync(areaId);
        await RequirePropertyRoleForAreaOrThrowNotFoundAsync(actor, area);

        // Soft-delete only (spec decision 2): tasks keep their AreaId so
        // history is preserved; ListAreas already filters != Removed, so
        // pickers self-clean. No join rows exist for areas (unlike tags).
        await area.Delete(dbContext);
    }

    /// <summary>Areas and workers of a property need at least the Employee role on it.</summary>
    private async Task RequirePropertyRoleAsync(AdhocActor actor, int propertyId)
    {
        var access = await accessResolver.ResolveAsync(actor);
        if (access.RoleOn(propertyId) < AdhocRole.Employee)
        {
            throw new AdhocTaskUnauthorizedException(
                $"{actor.Kind} {actor.PrimarySiteId?.ToString() ?? actor.UserId?.ToString() ?? "-"} has no role on property {propertyId}.");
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
    private async Task RequirePropertyRoleForAreaOrThrowNotFoundAsync(AdhocActor actor, AdhocArea area)
    {
        try
        {
            await RequirePropertyRoleAsync(actor, area.PropertyId);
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
    /// The tag rules before the M6 label rules (Task 5): web callers curate global tags and manage every tag; app
    /// callers own personal tags on their primary site.
    /// </summary>
    private static (int WorkerId, bool FullAccess) TagCaller(AdhocActor actor) =>
        (actor.PrimarySiteId ?? 0, actor.Channel == AdhocChannel.Web);

    /// <summary>Identity 0 owns nothing: a caller without a site may not own a personal tag.</summary>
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
