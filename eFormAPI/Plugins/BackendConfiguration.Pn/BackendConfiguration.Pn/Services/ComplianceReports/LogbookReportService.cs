#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The logbook reports of "Rapporter" (L5): the form's logbooks and the render of "Logbog · navn", one PDF per
/// property (CHR) as the control reports. <see cref="ControlReportService"/> calls it only while the logbook switch is
/// on. Saving a logbook report to the Arkiv is not in v1.
/// </summary>
internal interface ILogbookReportService
{
    /// <summary>The live Logbooks that have a report property, by name, each with those properties by name.</summary>
    Task<List<ControlReportLogbookOptionModel>> OptionsAsync(CancellationToken ct);

    /// <summary>
    /// The PDF (one property) or the zip (several) of <see cref="ControlReportSpecModel.LogbookTemplateId"/>. The
    /// logbook is not a live Logbook → 404; a chosen property is not one of its report properties, or it has none →
    /// 400; more than <see cref="ControlReportService.MaxPropertiesPerRender"/> → 400; an invalid period → 400.
    /// </summary>
    Task<OperationDataResult<ComplianceExportFileModel>> RenderAsync(ControlReportSpecModel spec, Language language,
        DateTime today, CancellationToken ct);
}

/// <inheritdoc />
/// <remarks>
/// A logbook's report properties are the live properties it is placed on, and those with a submitted entry of it
/// (a removed placement keeps its entries in Status, so in the report too). The answers are read with the report
/// projector in the report's language; the period counts the Copenhagen submit day, as Status does.
/// </remarks>
internal sealed class LogbookReportService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlScopeReader scope,
    IControlReportPdfConverter converter,
    IBackendConfigurationLocalizationService localization,
    ITailBitePhotoStorage photoStorage,
    ILogger<LogbookReportService> logger) : ILogbookReportService
{
    private const string MimePdf = "application/pdf";
    private const string MimeZip = "application/zip";

    public async Task<List<ControlReportLogbookOptionModel>> OptionsAsync(CancellationToken ct)
    {
        var templates = await LogbookEntryReads.LiveLogbooks(dbContext)
            .Select(x => new { x.Id, x.CheckListId }).ToListAsync(ct).ConfigureAwait(false);
        if (templates.Count == 0)
        {
            return [];
        }

        var ids = templates.Select(x => x.Id).ToList();
        var pairs = await ReportPropertiesAsync(ids, ct).ConfigureAwait(false);
        var propertyIds = pairs.Select(x => x.PropertyId).Distinct().ToList();
        var properties = await PropertyOptionsAsync(propertyIds, ct).ConfigureAwait(false);
        var names = await LogbookNames.DanishAsync(coreHelper, templates.Select(x => x.CheckListId).ToList(), ct)
            .ConfigureAwait(false);
        var propertiesOf = pairs.ToLookup(x => x.TemplateId, x => x.PropertyId);
        return templates.Where(x => propertiesOf.Contains(x.Id))
            .Select(x => new ControlReportLogbookOptionModel
            {
                Id = x.Id,
                Name = names.GetValueOrDefault(x.CheckListId, ""),
                Properties = ByName(propertiesOf[x.Id].Select(p => properties[p])).ToList()
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id)
            .ToList();
    }

    public async Task<OperationDataResult<ComplianceExportFileModel>> RenderAsync(ControlReportSpecModel spec,
        Language language, DateTime today, CancellationToken ct)
    {
        var templateId = spec.LogbookTemplateId!.Value;
        var logbook = await LogbookEntryReads.LiveLogbooks(dbContext).Where(x => x.Id == templateId)
                          .Select(x => new { x.Id, x.CheckListId }).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                      ?? throw ComplianceRequestException.NotFound(LogbookErrors.LogbookNotFound);
        var reportProperties = (await ReportPropertiesAsync([templateId], ct).ConfigureAwait(false))
            .Select(x => x.PropertyId).ToList();
        var live = ByName((await PropertyOptionsAsync(reportProperties, ct).ConfigureAwait(false)).Values)
            .Select(x => x.Id).ToList();
        var chosen = spec.PropertyIds?.ToHashSet();
        var propertyIds = chosen == null ? live : live.Where(chosen.Contains).ToList();
        if ((chosen != null && !chosen.IsSubsetOf(live)) || propertyIds.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(LogbookReportErrors.PropertyNotInLogbook);
        }

        if (propertyIds.Count > ControlReportService.MaxPropertiesPerRender)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.TooManyProperties);
        }

        var (from, to) = ControlReportPeriods.Resolve(spec.PeriodKind, spec.PeriodYear, spec.PeriodFrom,
            spec.PeriodTo, today);
        if (to.Date >= DateTime.MaxValue.Date)
        {
            // The entry read goes up to the midnight after the last day.
            throw ComplianceRequestException.BadRequest(ControlReportErrors.InvalidPeriod);
        }

        var name = (await LogbookNames.DanishAsync(coreHelper, [logbook.CheckListId], ct).ConfigureAwait(false))
            .GetValueOrDefault(logbook.CheckListId, "");
        var layout = new ControlReportLayout(spec.DateFormat, spec.TableLayout, spec.Orientation, spec.Content);
        var periodText = ControlReportFileNames.PeriodText(spec.PeriodKind, from, to);

        // Every PDF is made before anything is answered, as for the control reports.
        var reports = new List<(string FileName, byte[] Pdf)>();
        foreach (var propertyId in propertyIds)
        {
            var data = await ReadAsync(templateId, logbook.CheckListId, name, propertyId, language, from, to, ct)
                .ConfigureAwait(false);
            var pdf = await PdfAsync(ComplianceExportDocumentBuilder.BuildLogbookReport(data, layout), ct)
                .ConfigureAwait(false);
            reports.Add((ControlReportFileNames.PdfName(name, data.PropertyName, data.Chr, periodText,
                LogbookReportTexts.Report), pdf));
        }

        if (reports.Count == 1)
        {
            return Ok(new MemoryStream(reports[0].Pdf), reports[0].FileName, MimePdf);
        }

        return Ok(await ControlReportService.ZipAsync(reports, ct).ConfigureAwait(false),
            ControlReportFileNames.ZipName(name, periodText, LogbookReportTexts.Reports), MimeZip);
    }

    /// <summary>One property's report data: its submitted entries of the period, oldest first.</summary>
    internal async Task<LogbookReportData> ReadAsync(int templateId, int checkListId, string logbookName,
        int propertyId, Language language, DateTime from, DateTime to, CancellationToken ct)
    {
        var property = await dbContext.Properties.AsNoTracking().Where(x => x.Id == propertyId)
            .Select(x => new { x.Name, x.CHR, x.Address }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var entries = await LogbookEntryReads.Submitted(dbContext, from, to)
            .Where(x => x.ControlTemplateId == templateId && x.PropertyId == propertyId)
            .OrderBy(x => x.SubmittedAt).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var deviations = await LogbookEntryReads.DeviationsAsync(dbContext, entries.Select(x => x.Id).ToList(), ct)
            .ConfigureAwait(false);
        var taskIds = LogbookEntryReads.FollowUpTaskIds(deviations.SelectMany(x => x));
        var openTaskIds = await scope.OpenTaskIdsAsync(taskIds, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var caseIds = entries.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
        var projection = await LogbookEntryReads.AnswersAsync(core, sdk, language, checkListId, caseIds)
            .ConfigureAwait(false);
        var initials = await LogbookEntryReads.InitialsAsync(sdk, entries.Select(x => x.SdkSiteId).Distinct().ToList(),
            ct).ConfigureAwait(false);
        var comments = await LogbookEntryReads.CommentsAsync(sdk, caseIds, ct).ConfigureAwait(false);
        var freePhotos = await LogbookFreePhotos.ImagesAsync(sdk, caseIds, ct).ConfigureAwait(false);
        var columns = projection.Schema.Columns;
        var labels = columns.ToDictionary(x => x.FieldId, x => x.Label ?? "");
        // A deviation on a field the form no longer has keeps its label.
        foreach (var (fieldId, text) in await scope.FieldLabelsAsync(sdk,
                     deviations.SelectMany(x => x).Select(x => x.FieldId).Where(x => !labels.ContainsKey(x))
                         .Distinct().ToList(), language.Id, ct).ConfigureAwait(false))
        {
            labels[fieldId] = text;
        }

        var reportEntries = new List<LogbookReportEntry>();
        var reportDeviations = new List<ControlReportDeviation>();
        var notes = new List<ControlReportNote>();
        var imageNo = 0;
        foreach (var entry in entries)
        {
            var when = LogbookEntryReads.SubmittedLocal(entry);
            var hits = deviations[entry.Id].ToList();
            reportDeviations.AddRange(hits.Select(hit => new ControlReportDeviation(when, logbookName,
                labels.GetValueOrDefault(hit.FieldId, ""), hit.Text, hit.AdhocTaskId,
                hit.AdhocTaskId is { } task && openTaskIds.Contains(task))));
            int? noteNo = null;
            if (comments.GetValueOrDefault(entry.MicrotingSdkCaseId) is { Length: > 0 } comment)
            {
                noteNo = notes.Count + 1;
                notes.Add(new ControlReportNote(noteNo.Value, when, logbookName, comment, null));
            }

            // The field photos, then the free photos (LB-G5).
            var images = (projection.ImagesByCaseId.GetValueOrDefault(entry.MicrotingSdkCaseId) ?? [])
                .Concat(freePhotos.GetValueOrDefault(entry.MicrotingSdkCaseId, [])).ToList();
            var cells = projection.CellsByCaseId.GetValueOrDefault(entry.MicrotingSdkCaseId);
            reportEntries.Add(new LogbookReportEntry(entry.Id, when, initials.GetValueOrDefault(entry.SdkSiteId),
                columns.Select(c => (c.FieldId, Text: LogbookEntryReads.Text(c.FieldType, cells?.GetValueOrDefault(c.Key))))
                    .Where(x => x.Text != null).ToDictionary(x => x.FieldId, x => x.Text!),
                hits.Select(x => x.FieldId).ToHashSet(),
                hits.Where(x => x.AdhocTaskId != null).GroupBy(x => x.FieldId)
                    .ToDictionary(g => g.Key, g => g.First().AdhocTaskId!.Value),
                noteNo, images.Count > 0 ? ++imageNo : null, images));
        }

        var keyFigures = new LogbookReportKeyFigures(entries.Count, entries.Count(x => deviations[x.Id].Any()),
            taskIds.Count(openTaskIds.Contains));
        return new LogbookReportData(logbookName, property?.Name ?? "", property?.CHR, property?.Address, from, to,
            keyFigures, columns.Select(x => new ControlReportRowKey(x.FieldId, x.Label ?? "")).ToList(),
            reportEntries, reportDeviations, notes);
    }

    /// <summary>(template, property), distinct, for every live placement on a live property and every submitted entry on one.</summary>
    private async Task<List<(int TemplateId, int PropertyId)>> ReportPropertiesAsync(IReadOnlyCollection<int> templateIds,
        CancellationToken ct)
    {
        var placed = await LogbookEntryReads.LivePlacements(dbContext)
            .Where(x => templateIds.Contains(x.ControlTemplateId))
            .Select(x => new { x.ControlTemplateId, x.PropertyId })
            .ToListAsync(ct).ConfigureAwait(false);
        var entered = await LogbookEntryReads.LiveSubmitted(dbContext)
            .Where(x => templateIds.Contains(x.ControlTemplateId))
            .Select(x => new { x.ControlTemplateId, x.PropertyId })
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return placed.Concat(entered).Select(x => (x.ControlTemplateId, x.PropertyId)).Distinct().ToList();
    }

    private async Task<Dictionary<int, ControlReportPropertyOptionModel>> PropertyOptionsAsync(
        IReadOnlyCollection<int> propertyIds, CancellationToken ct) =>
        await dbContext.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new ControlReportPropertyOptionModel
            {
                Id = x.Id, Name = x.Name, Chr = string.IsNullOrWhiteSpace(x.CHR) ? null : x.CHR
            }, ct).ConfigureAwait(false);

    private static IEnumerable<ControlReportPropertyOptionModel> ByName(
        IEnumerable<ControlReportPropertyOptionModel> properties) =>
        properties.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id);

    private async Task<byte[]> PdfAsync(ComplianceExportDocument document, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var writer = new ComplianceExportWordWriter(localization, logger, photoStorage);
        await using var docx = await writer.WriteAsync(document, core).ConfigureAwait(false);
        byte[]? pdf;
        try
        {
            pdf = await converter.ConvertAsync(docx, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException
                                  || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.RenderFailed);
        }

        return pdf ?? throw ComplianceRequestException.BadRequest(ControlReportErrors.RenderFailed);
    }

    private static OperationDataResult<ComplianceExportFileModel> Ok(Stream content, string fileName,
        string mimeType) =>
        new(true, new ComplianceExportFileModel { Content = content, FileName = fileName, MimeType = mimeType });
}

/// <summary>The logbook report's refusals (L5).</summary>
internal static class LogbookReportErrors
{
    public const string PropertyNotInLogbook = "ControlReportPropertyNotInLogbook";
}
