#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationComplianceReportService;
using ComplianceStatus;
using ComplianceTemplates;
using Infrastructure.Helpers;
using Infrastructure.Models.ComplianceReport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Core = eFormCore.Core;

/// <summary>
/// The reads Status and the logbook report share (L5): the period's submitted entries, their logbook hits and their
/// answers. An entry counts on the Copenhagen day it was submitted; an Open entry is never shown.
/// </summary>
internal static class LogbookEntryReads
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>A period may not start before this day, as on the control Status.</summary>
    internal static void RequireValidPeriod(DateTime from, DateTime to)
    {
        // The last day has a day after it (Submitted reads up to its midnight).
        if (from.Date > to.Date || from.Date < ComplianceStatusService.EarliestFrom || to.Date >= DateTime.MaxValue.Date)
        {
            throw ComplianceRequestException.BadRequest(ComplianceStatusErrors.InvalidPeriod);
        }
    }

    /// <summary>Live, submitted entries on live properties, whenever submitted.</summary>
    internal static IQueryable<LogbookEntry> LiveSubmitted(BackendConfigurationPnDbContext db) =>
        db.LogbookEntries.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.State == LogbookEntryState.Submitted
                        && db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed));

    /// <summary>
    /// <see cref="LiveSubmitted"/> entries submitted from the first day to the last (both included) on the Copenhagen
    /// calendar.
    /// </summary>
    internal static IQueryable<LogbookEntry> Submitted(BackendConfigurationPnDbContext db, DateTime from, DateTime to)
    {
        var start = ComplianceFutureTaskGuard.UtcFromCopenhagen(from.Date);
        var end = ComplianceFutureTaskGuard.UtcFromCopenhagen(to.Date.AddDays(1));
        return LiveSubmitted(db).Where(x => x.SubmittedAt >= start && x.SubmittedAt < end);
    }

    /// <summary>The Adhoc follow-up tasks the hits made, each once.</summary>
    internal static List<int> FollowUpTaskIds(IEnumerable<ControlRuleHit> hits) =>
        hits.Where(x => x.AdhocTaskId != null).Select(x => x.AdhocTaskId!.Value).Distinct().ToList();

    /// <summary>Live Logbook templates.</summary>
    internal static IQueryable<ControlTemplate> LiveLogbooks(BackendConfigurationPnDbContext db) =>
        db.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Type == ControlTemplateType.Logbook && x.CheckListId > 0);

    /// <summary>Live placements on live properties.</summary>
    internal static IQueryable<LogbookPlacement> LivePlacements(BackendConfigurationPnDbContext db) =>
        db.LogbookPlacements.AsNoTracking()
            .Where(x => x.WorkflowState != Removed &&
                        db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed));

    /// <summary>The live follow-up hits (deviations) of the entries, by entry, oldest first.</summary>
    internal static async Task<ILookup<int, ControlRuleHit>> DeviationsAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> entryIds, CancellationToken ct) =>
        entryIds.Count == 0
            ? Array.Empty<ControlRuleHit>().ToLookup(x => 0)
            : (await db.ControlRuleHits.AsNoTracking()
                .Where(x => x.LogbookEntryId != null && entryIds.Contains(x.LogbookEntryId.Value)
                            && x.WorkflowState != Removed && x.Action == FieldRuleAction.CreateFollowUp)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.LogbookEntryId!.Value);

    /// <summary>The initials of each site's name.</summary>
    internal static async Task<Dictionary<int, string?>> InitialsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> siteIds, CancellationToken ct) =>
        siteIds.Count == 0
            ? []
            : (await sdk.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Name }).ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => ControlNaming.Initials(x.Name));

    /// <summary>Each case's comment (the case envelope's, as the app wrote it).</summary>
    internal static async Task<Dictionary<int, string?>> CommentsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> caseIds, CancellationToken ct) =>
        caseIds.Count == 0
            ? []
            : (await sdk.Cases.AsNoTracking().Where(x => caseIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Custom }).ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => GrpcServices.EventsGrpcService.ReadEventComment(x.Custom));

    /// <summary>The form's answerable fields and the cases' answers and images in <paramref name="language"/>.</summary>
    internal static Task<ComplianceReportEformProjector.TemplateProjection> AnswersAsync(Core core,
        MicrotingDbContext sdk, Language language, int checkListId, List<int> caseIds) =>
        new ComplianceReportEformProjector(core, sdk, language, NullLogger.Instance).ProjectAsync(checkListId, caseIds);

    /// <summary>Danish, else the first live language: the language Status reads labels in.</summary>
    internal static async Task<Language> StatusLanguageAsync(MicrotingDbContext sdk, CancellationToken ct) =>
        await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").FirstOrDefaultAsync(ct)
            .ConfigureAwait(false)
        ?? await sdk.Languages.AsNoTracking().Where(x => x.WorkflowState != Removed).OrderBy(x => x.Id)
            .FirstAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// A projected cell as a person reads it: a ticked box is "✔" and an unticked one nothing, a date dd.MM.yyyy and
    /// a number with a decimal comma. Anything else is the projector's text.
    /// </summary>
    internal static string? Text(string? fieldType, string? cell)
    {
        if (string.IsNullOrWhiteSpace(cell))
        {
            return null;
        }

        return fieldType switch
        {
            Constants.FieldTypes.CheckBox => cell == ComplianceReportEformProjector.CheckBoxChecked
                ? ComplianceExportCell.CheckMarkGlyph
                : cell == ComplianceReportEformProjector.CheckBoxUnchecked ? null : cell,
            Constants.FieldTypes.Date when DateTime.TryParseExact(cell, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            Constants.FieldTypes.Number or Constants.FieldTypes.NumberStepper => cell.Replace('.', ','),
            _ => cell
        };
    }

    /// <summary>The entry's submit time in Copenhagen (its creation time if it has none).</summary>
    internal static DateTime SubmittedLocal(LogbookEntry entry) =>
        ComplianceFutureTaskGuard.CopenhagenTimeOf(entry.SubmittedAt ?? entry.CreatedAt);
}
