#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceStatus;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceLogbooks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>Status's logbook packs (L5). The controller's filters answer 404 while the module or the logbook switch is off.</summary>
public interface ILogbookStatusReader
{
    /// <summary>
    /// One row per live Logbook that is placed on a live property or has a submitted entry in the period, by name.
    /// 400 for an invalid period.
    /// </summary>
    Task<OperationDataResult<List<LogbookStatusRowModel>>> ListAsync(DateTime from, DateTime to,
        CancellationToken ct = default);

    /// <summary>
    /// The logbook's submitted entries of the period, newest first, on one property or on all. 404 unless the
    /// template is a live Logbook; 400 for an invalid period.
    /// </summary>
    Task<OperationDataResult<List<LogbookStatusEntryModel>>> EntriesAsync(int templateId, DateTime from, DateTime to,
        int? propertyId, CancellationToken ct = default);
}

/// <inheritdoc />
/// <remarks>
/// A deviation is a follow-up hit of the entry, as on the control Status; "open" is the Adhoc task's state now. The
/// answers are read in Danish (the language of every Status label) through the report projector, one read per form.
/// </remarks>
internal sealed class LogbookStatusReader(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlScopeReader scope) : ILogbookStatusReader
{
    public async Task<OperationDataResult<List<LogbookStatusRowModel>>> ListAsync(DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        LogbookEntryReads.RequireValidPeriod(from, to);
        var templates = await LogbookEntryReads.LiveLogbooks(dbContext)
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = templates.Select(x => x.Id).ToList();
        var placed = (await LogbookEntryReads.LivePlacements(dbContext)
                .Where(x => ids.Contains(x.ControlTemplateId))
                .GroupBy(x => x.ControlTemplateId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => x.Count);
        var entries = await LogbookEntryReads.Submitted(dbContext, from, to)
            .Where(x => ids.Contains(x.ControlTemplateId))
            .Select(x => new { x.Id, x.ControlTemplateId })
            .ToListAsync(ct).ConfigureAwait(false);
        var entriesOf = entries.ToLookup(x => x.ControlTemplateId, x => x.Id);
        templates = templates.Where(x => placed.ContainsKey(x.Id) || entriesOf.Contains(x.Id)).ToList();
        if (templates.Count == 0)
        {
            return new OperationDataResult<List<LogbookStatusRowModel>>(true, []);
        }

        var deviations = await LogbookEntryReads.DeviationsAsync(dbContext, entries.Select(x => x.Id).ToList(), ct)
            .ConfigureAwait(false);
        var openTaskIds = await scope.OpenTaskIdsAsync(LogbookEntryReads.FollowUpTaskIds(deviations.SelectMany(x => x)), ct)
            .ConfigureAwait(false);
        var names = await LogbookNames.DanishAsync(coreHelper, templates.Select(x => x.CheckListId).ToList(), ct)
            .ConfigureAwait(false);

        var rows = templates.Select(x =>
            {
                var own = entriesOf[x.Id].ToList();
                return new LogbookStatusRowModel
                {
                    TemplateId = x.Id,
                    Name = names.GetValueOrDefault(x.CheckListId, string.Empty),
                    PropertyCount = placed.GetValueOrDefault(x.Id),
                    EntryCount = own.Count,
                    DeviationCount = own.Count(e => deviations[e].Any()),
                    OpenFollowUps = LogbookEntryReads.FollowUpTaskIds(own.SelectMany(e => deviations[e])).Count(openTaskIds.Contains)
                };
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.TemplateId)
            .ToList();
        return new OperationDataResult<List<LogbookStatusRowModel>>(true, rows);
    }

    public async Task<OperationDataResult<List<LogbookStatusEntryModel>>> EntriesAsync(int templateId, DateTime from,
        DateTime to, int? propertyId, CancellationToken ct = default)
    {
        LogbookEntryReads.RequireValidPeriod(from, to);
        var checkListId = await LogbookEntryReads.LiveLogbooks(dbContext).Where(x => x.Id == templateId)
            .Select(x => (int?)x.CheckListId).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? throw ComplianceRequestException.NotFound(LogbookErrors.LogbookNotFound);
        var entries = await LogbookEntryReads.Submitted(dbContext, from, to)
            .Where(x => x.ControlTemplateId == templateId && (propertyId == null || x.PropertyId == propertyId))
            .OrderByDescending(x => x.SubmittedAt).ThenByDescending(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return new OperationDataResult<List<LogbookStatusEntryModel>>(true, []);
        }

        var propertyIds = entries.Select(x => x.PropertyId).Distinct().ToList();
        var propertyNames = await dbContext.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? string.Empty, ct).ConfigureAwait(false);
        var deviations = await LogbookEntryReads.DeviationsAsync(dbContext, entries.Select(x => x.Id).ToList(), ct)
            .ConfigureAwait(false);
        var openTaskIds = await scope.OpenTaskIdsAsync(LogbookEntryReads.FollowUpTaskIds(deviations.SelectMany(x => x)), ct)
            .ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var caseIds = entries.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
        var language = await LogbookEntryReads.StatusLanguageAsync(sdk, ct).ConfigureAwait(false);
        var projection = await LogbookEntryReads.AnswersAsync(core, sdk, language, checkListId, caseIds)
            .ConfigureAwait(false);
        var initials = await LogbookEntryReads.InitialsAsync(sdk,
            entries.Select(x => x.SdkSiteId).Distinct().ToList(), ct).ConfigureAwait(false);
        var comments = await LogbookEntryReads.CommentsAsync(sdk, caseIds, ct).ConfigureAwait(false);
        var freePhotos = await LogbookFreePhotos.ImagesAsync(sdk, caseIds, ct).ConfigureAwait(false);

        var models = entries.Select(entry =>
        {
            var hits = deviations[entry.Id].ToList();
            var deviating = hits.Select(x => x.FieldId).ToHashSet();
            var taskIds = LogbookEntryReads.FollowUpTaskIds(hits);
            var open = taskIds.Where(openTaskIds.Contains).ToList();
            var cells = projection.CellsByCaseId.GetValueOrDefault(entry.MicrotingSdkCaseId);
            return new LogbookStatusEntryModel
            {
                EntryId = entry.Id,
                SubmittedAt = LogbookEntryReads.SubmittedLocal(entry),
                PropertyId = entry.PropertyId,
                PropertyName = propertyNames.GetValueOrDefault(entry.PropertyId, string.Empty),
                WorkerInitials = initials.GetValueOrDefault(entry.SdkSiteId),
                FollowUpTaskIds = taskIds,
                OpenFollowUpTaskIds = open,
                Status = open.Count > 0 ? LogbookEntryStatus.FollowUpOpen : LogbookEntryStatus.Registered,
                Comment = comments.GetValueOrDefault(entry.MicrotingSdkCaseId) is { Length: > 0 } c ? c : null,
                Answers = projection.Schema.Columns
                    .Select(column => (column, text: LogbookEntryReads.Text(column.FieldType,
                        cells?.GetValueOrDefault(column.Key))))
                    .Where(x => x.text != null)
                    .Select(x => new LogbookEntryAnswerModel
                    {
                        FieldId = x.column.FieldId, Label = x.column.Label ?? string.Empty, Value = x.text!,
                        Deviation = deviating.Contains(x.column.FieldId)
                    })
                    .ToList(),
                Photos = freePhotos.GetValueOrDefault(entry.MicrotingSdkCaseId, [])
                    .Select(x => new LogbookEntryPhotoModel
                    {
                        UploadedDataId = x.UploadedDataId, FileName = x.FileName,
                        ThumbnailFileName = x.ThumbnailFileName
                    })
                    .ToList()
            };
        }).ToList();
        return new OperationDataResult<List<LogbookStatusEntryModel>>(true, models);
    }
}
