#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchiveAccess;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceLogbooks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <inheritdoc />
/// <remarks>
/// The only writer of <c>LogbookPlacements</c>. A placement is never deleted: removing one soft-deletes the row and
/// placing it again revives it, so the unique (template, property) key holds over all rows. Removing a placement
/// that has entries is allowed: the entries stay in Status, and the app no longer lists the logbook there.
/// </remarks>
public sealed class LogbookPlacementService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper) : ILogbookPlacementService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<OperationDataResult<List<LogbookListItemModel>>> ListAsync(CancellationToken ct = default)
    {
        var templates = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Type == ControlTemplateType.Logbook && x.CheckListId > 0)
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (templates.Count == 0)
        {
            return new OperationDataResult<List<LogbookListItemModel>>(true, []);
        }

        var ids = templates.Select(x => x.Id).ToList();
        var placed = (await LivePlacements()
                .Where(x => ids.Contains(x.ControlTemplateId))
                .GroupBy(x => x.ControlTemplateId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => x.Count);
        var entries = (await SubmittedEntries()
                .Where(x => ids.Contains(x.ControlTemplateId))
                .GroupBy(x => x.ControlTemplateId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => x.Count);
        var names = await LogbookNames.DanishAsync(coreHelper, templates.Select(x => x.CheckListId).ToList(), ct)
            .ConfigureAwait(false);

        var items = templates.Select(x => new LogbookListItemModel
            {
                TemplateId = x.Id,
                Name = names.GetValueOrDefault(x.CheckListId, string.Empty),
                PropertyCount = placed.GetValueOrDefault(x.Id),
                EntryCount = entries.GetValueOrDefault(x.Id)
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.TemplateId)
            .ToList();
        return new OperationDataResult<List<LogbookListItemModel>>(true, items);
    }

    public async Task<OperationDataResult<List<LogbookPlacementModel>>> GetPlacementsAsync(int templateId,
        CancellationToken ct = default)
    {
        await RequireLiveLogbookAsync(templateId, ct).ConfigureAwait(false);
        return new OperationDataResult<List<LogbookPlacementModel>>(true,
            await PlacementsAsync(templateId, ct).ConfigureAwait(false));
    }

    public async Task<OperationDataResult<List<LogbookPlacementModel>>> SetPlacementsAsync(int templateId,
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default)
    {
        await RequireLiveLogbookAsync(templateId, ct).ConfigureAwait(false);
        var wanted = propertyIds.ToHashSet();
        await ArchiveTransaction.RunAsync(dbContext, async () =>
        {
            // Checked inside the transaction, before any write: an unknown or removed property refuses the whole call.
            var live = await dbContext.Properties.AsNoTracking()
                .CountAsync(x => wanted.Contains(x.Id) && x.WorkflowState != Removed, ct).ConfigureAwait(false);
            if (live != wanted.Count)
            {
                throw ComplianceRequestException.BadRequest(LogbookErrors.PropertyUnknown);
            }

            var rows = await dbContext.LogbookPlacements
                .Where(x => x.ControlTemplateId == templateId)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var propertyId in wanted)
            {
                var row = rows.FirstOrDefault(x => x.PropertyId == propertyId);
                if (row == null)
                {
                    await new LogbookPlacement { ControlTemplateId = templateId, PropertyId = propertyId }
                        .Create(dbContext).ConfigureAwait(false);
                }
                else if (row.WorkflowState == Removed)
                {
                    row.WorkflowState = Constants.WorkflowStates.Created;
                    await row.Update(dbContext).ConfigureAwait(false);
                }
            }

            foreach (var row in rows.Where(x => !wanted.Contains(x.PropertyId) && x.WorkflowState != Removed))
            {
                await row.Delete(dbContext).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        return new OperationDataResult<List<LogbookPlacementModel>>(true,
            await PlacementsAsync(templateId, ct).ConfigureAwait(false));
    }

    /// <summary>Every live property, by name, with the logbook's placement and submitted entries there.</summary>
    private async Task<List<LogbookPlacementModel>> PlacementsAsync(int templateId, CancellationToken ct)
    {
        var properties = await dbContext.Properties.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        var placed = (await LivePlacements()
                .Where(x => x.ControlTemplateId == templateId)
                .Select(x => x.PropertyId)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var entries = (await SubmittedEntries()
                .Where(x => x.ControlTemplateId == templateId)
                .GroupBy(x => x.PropertyId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => x.Count);
        return properties.Select(x => new LogbookPlacementModel
            {
                PropertyId = x.Id,
                PropertyName = x.Name ?? string.Empty,
                Placed = placed.Contains(x.Id),
                EntryCount = entries.GetValueOrDefault(x.Id)
            })
            .OrderBy(x => x.PropertyName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.PropertyId)
            .ToList();
    }

    /// <summary>Live placements on live properties.</summary>
    private IQueryable<LogbookPlacement> LivePlacements() =>
        dbContext.LogbookPlacements.AsNoTracking()
            .Where(x => x.WorkflowState != Removed &&
                        dbContext.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed));

    private IQueryable<LogbookEntry> SubmittedEntries() =>
        dbContext.LogbookEntries.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.State == LogbookEntryState.Submitted);

    /// <summary>
    /// A live template of type Logbook, else 404: a plain control never gets a placement (and with it a type lock
    /// or a refused delete).
    /// </summary>
    private async Task RequireLiveLogbookAsync(int templateId, CancellationToken ct)
    {
        if (!await dbContext.ControlTemplates.AsNoTracking()
                .AnyAsync(x => x.Id == templateId && x.WorkflowState != Removed &&
                               x.Type == ControlTemplateType.Logbook, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(LogbookErrors.LogbookNotFound);
        }
    }
}
