#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <inheritdoc />
internal sealed class ControlReportRenderer(
    IControlReportReader reader,
    IControlScopeReader scope,
    IControlReportPdfConverter converter,
    IBackendConfigurationLocalizationService localization,
    ITailBitePhotoStorage photoStorage,
    IEFormCoreService coreHelper,
    BackendConfigurationPnDbContext dbContext,
    ILogger<ControlReportRenderer> logger) : IControlReportRenderer
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Clock seam, as the Status service's: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private DateTime Today() => ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());

    public async Task<IReadOnlyList<int>> ResolvePropertiesAsync(ControlReportSpecModel spec, CancellationToken ct)
    {
        var setLive = await dbContext.ControlSets.AsNoTracking()
            .AnyAsync(x => x.Id == spec.SetId && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        if (!setLive)
        {
            throw ComplianceRequestException.NotFound(ControlReportErrors.SetNotFound);
        }

        var live = await scope.LivePropertiesAsync(spec.SetId, ct).ConfigureAwait(false);
        var chosen = spec.PropertyIds?.ToHashSet();
        var properties = chosen == null ? live : live.Where(chosen.Contains).ToList();
        // A property outside the set, and a set (or a choice) with no property at all, are refused alike.
        if ((chosen != null && !chosen.IsSubsetOf(live)) || properties.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.PropertyNotInSet);
        }

        // Set-level: the set's templates, less the unticked ones, in the chosen folder or below it.
        var excluded = spec.ExcludedTemplateIds.ToHashSet();
        var templateIds = (await dbContext.ControlSetTemplates.AsNoTracking()
                .Where(x => x.ControlSetId == spec.SetId && x.WorkflowState != Removed)
                .Select(x => x.ControlTemplateId).Distinct().ToListAsync(ct).ConfigureAwait(false))
            .Where(x => !excluded.Contains(x)).ToList();
        if (spec.ControlFolderId is { } folderId && templateIds.Count > 0)
        {
            var folders = await scope.FoldersAsync(templateIds, ct).ConfigureAwait(false);
            templateIds = templateIds.Where(x => folders.IsAtOrBelow(x, folderId)).ToList();
        }

        if (templateIds.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.NoControls);
        }

        ControlReportPeriods.Resolve(spec.PeriodKind, spec.PeriodYear, spec.PeriodFrom, spec.PeriodTo, Today());
        return properties;
    }

    public async Task<ControlReportData> ReadDataAsync(ControlReportSpecModel spec, int propertyId, DateTime from,
        DateTime to, Language language, CancellationToken ct)
    {
        var today = Today();
        var reportScope = new ControlReportScope(spec.SetId, spec.PropertyIds, spec.ControlFolderId,
            spec.ExcludedTemplateIds.ToHashSet());
        // A round not yet due never appears: the rounds are read up to today at the latest.
        var readTo = to < today ? to : today;
        return await reader.ReadAsync(reportScope, propertyId, language, from, readTo, today, ct)
            .ConfigureAwait(false);
    }

    public async Task<RenderedControlReport> RenderPropertyAsync(ControlReportSpecModel spec, int propertyId,
        DateTime from, DateTime to, Language language, CancellationToken ct)
    {
        var data = await ReadDataAsync(spec, propertyId, from, to, language, ct).ConfigureAwait(false);
        var document = ComplianceExportDocumentBuilder.BuildControlReport(data,
            new ControlReportLayout(spec.DateFormat, spec.TableLayout, spec.Orientation, spec.Content));

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var writer = new ComplianceExportWordWriter(localization, logger, photoStorage);
        byte[] pdf;
        await using (var docx = await writer.WriteAsync(document, core).ConfigureAwait(false))
        {
            pdf = await ConvertAsync(docx, propertyId, ct).ConfigureAwait(false);
        }

        var periodText = ControlReportFileNames.PeriodText(spec.PeriodKind, from, to);
        return new RenderedControlReport(propertyId,
            ControlReportFileNames.PdfName(data.SetName, data.PropertyName, data.Chr, periodText),
            ControlReportFileNames.ArchiveName(data.SetName, data.PropertyName, data.Chr, from.Year),
            pdf);
    }

    /// <summary>The PDF, or <see cref="ControlReportRenderException"/> when the converter gives none or times out.</summary>
    private async Task<byte[]> ConvertAsync(Stream docx, int propertyId, CancellationToken ct)
    {
        byte[]? pdf;
        try
        {
            pdf = await converter.ConvertAsync(docx, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException
                                  || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ControlReportRenderException(propertyId, e);
        }

        return pdf ?? throw new ControlReportRenderException(propertyId);
    }
}
