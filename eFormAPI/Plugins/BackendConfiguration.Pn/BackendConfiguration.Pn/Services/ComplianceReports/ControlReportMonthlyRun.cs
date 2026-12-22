#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.FileArchive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <inheritdoc />
/// <remarks>
/// A report is claimed with one conditional UPDATE of <c>ClaimedAt</c> (as LockedTemplatePublisher claims a publish),
/// and the claim is refreshed after each property: a runner whose claim was taken over stops without moving
/// <c>NextRunOn</c>. Each file row's update is conditional too (inside the replace's transaction), so a second runner
/// that got as far commits nothing. One property at a time, each with its own timeout and failure.
/// </remarks>
internal sealed class ControlReportMonthlyRun(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlScopeReader scope,
    IControlReportRenderer renderer,
    IFileArchiver archiver,
    IArchiveReplacer replacer,
    ILogger<ControlReportMonthlyRun> logger) : IControlReportMonthlyRun
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string DefaultLanguageCode = "da";

    /// <summary>A claim older than this is taken over: its runner is presumed dead.</summary>
    internal static readonly TimeSpan ClaimTimeout = TimeSpan.FromHours(1);

    /// <summary>One property's read, render and archive; the converter's own soffice timeout sits inside it.</summary>
    internal static readonly TimeSpan PropertyTimeout = TimeSpan.FromMinutes(10);

    public async Task<int> RunDueAsync(DateTime utcNow, CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            return 0;
        }

        utcNow = Microseconds(utcNow);
        var copenhagenNow = ComplianceFutureTaskGuard.CopenhagenTimeOf(utcNow);
        var candidates = await dbContext.ControlReports.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.AutoUpdate && x.NextRunOn != null
                        && x.NextRunOn <= copenhagenNow.Date)
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, NextRunOn = x.NextRunOn!.Value })
            .ToListAsync(ct).ConfigureAwait(false);
        var clock = new ClaimClock(utcNow, Stopwatch.StartNew());

        var ran = 0;
        foreach (var candidate in candidates.Where(x => ControlReportPeriods.IsDue(x.NextRunOn, copenhagenNow)))
        {
            ct.ThrowIfCancellationRequested();
            if (await ClaimAsync(candidate.Id, candidate.NextRunOn, clock, ct).ConfigureAwait(false) is not { } claim)
            {
                continue; // another pod has it, or ran it a moment ago
            }

            ran++;
            await RunReportAsync(candidate.Id, claim, clock, utcNow, ct).ConfigureAwait(false);
        }

        return ran;
    }

    /// <summary>The claim's timestamps: the run's moment plus the time since, strictly rising, at the column's precision.</summary>
    private sealed class ClaimClock(DateTime start, Stopwatch elapsed)
    {
        private DateTime _last = DateTime.MinValue;

        public DateTime Next()
        {
            var next = Microseconds(start + elapsed.Elapsed);
            _last = next <= _last ? _last.AddTicks(TimeSpan.TicksPerMicrosecond) : next;
            return _last;
        }
    }

    /// <summary>ClaimedAt is a datetime(6): a value compared later for equality must be what the column stores.</summary>
    private static DateTime Microseconds(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);

    /// <summary>The run's claim on the report, mutable as it is refreshed.</summary>
    private sealed class Claim(DateTime value)
    {
        public DateTime Value { get; set; } = value;
    }

    /// <summary>One UPDATE: the claim, only while the report is still due as read and unclaimed (or its claim is stale).</summary>
    private async Task<Claim?> ClaimAsync(int id, DateTime nextRunOn, ClaimClock clock, CancellationToken ct)
    {
        var now = clock.Next();
        var staleBefore = now - ClaimTimeout;
        var claimed = await dbContext.ControlReports
            .Where(x => x.Id == id && x.WorkflowState != Removed && x.AutoUpdate && x.NextRunOn == nextRunOn
                        && (x.ClaimedAt == null || x.ClaimedAt < staleBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimedAt, now), ct)
            .ConfigureAwait(false);
        return claimed == 1 ? new Claim(now) : null;
    }

    /// <summary>
    /// The report, only while this run's claim <paramref name="held"/> is still on it and it is not deleted ("Slet"
    /// mid-run fails the next refresh, and the run stops).
    /// </summary>
    private IQueryable<ControlReport> Owned(int id, DateTime held) =>
        dbContext.ControlReports.Where(x => x.Id == id && x.ClaimedAt == held && x.WorkflowState != Removed);

    /// <summary>Refreshes the claim; false when another runner took it over or the report was deleted.</summary>
    private async Task<bool> RefreshAsync(int id, Claim claim, ClaimClock clock)
    {
        var now = clock.Next();
        var held = claim.Value;
        var refreshed = await Owned(id, held)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimedAt, now))
            .ConfigureAwait(false);
        if (refreshed == 1)
        {
            claim.Value = now;
        }

        return refreshed == 1;
    }

    private enum Outcome { Done, Failed, Stopped }

    private async Task RunReportAsync(int id, Claim claim, ClaimClock clock, DateTime utcNow, CancellationToken ct)
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        var released = false;
        try
        {
            var report = await dbContext.ControlReports.AsNoTracking().SingleAsync(x => x.Id == id, ct)
                .ConfigureAwait(false);
            var today = ComplianceFutureTaskGuard.TodayInCopenhagen(utcNow);
            var cut = ControlReportPeriods.CutOff(today);
            var language = await LanguageAsync(report.LanguageId).ConfigureAwait(false);
            // Ruling R-7: the Word writer's own localized texts follow the saved language.
            var reportCulture = CultureOf(language.LanguageCode);
            CultureInfo.CurrentCulture = reportCulture;
            CultureInfo.CurrentUICulture = reportCulture;

            // Ruling R-10: the scope is read without throwing; a property no longer live is simply out of scope.
            var live = await scope.LivePropertiesAsync(report.ControlSetId, ct).ConfigureAwait(false);
            var chosen = Ids(report.PropertyIdsJson)?.ToHashSet();
            var inScope = chosen == null ? live.ToList() : live.Where(chosen.Contains).ToList();
            var inScopeSet = inScope.ToHashSet();
            var rows = await dbContext.ControlReportFiles.AsNoTracking()
                .Where(x => x.ControlReportId == id && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false);
            var rowsOf = rows.ToLookup(x => x.PropertyId);
            var leaving = rows.Where(x => x.ClosedAt == null && !inScopeSet.Contains(x.PropertyId))
                .Select(x => x.PropertyId).Distinct().Order().ToList();
            var spec = SpecOf(report, inScope);
            var noControls = await HasNoControlsAsync(spec, ct).ConfigureAwait(false);

            var allDone = true;
            foreach (var propertyId in inScope.Concat(leaving))
            {
                var outcome = await PropertyAsync(report, spec, propertyId, inScopeSet.Contains(propertyId),
                    noControls, rowsOf[propertyId].ToList(), cut, language, utcNow, ct)
                    .ConfigureAwait(false);
                if (outcome == Outcome.Stopped)
                {
                    await StopAsync(id, claim).ConfigureAwait(false);
                    released = true;
                    return;
                }

                allDone &= outcome == Outcome.Done;
                if (!await RefreshAsync(id, claim, clock).ConfigureAwait(false))
                {
                    logger.LogWarning(
                        "Control report {ReportId}: the claim was taken over or the report was deleted; this run stops",
                        id);
                    released = true; // not ours any more
                    return;
                }
            }

            var held = claim.Value;
            DateTime? nextRunOn = allDone ? ControlReportPeriods.NextRunOn(today) : report.NextRunOn;
            await Owned(id, held)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.ClaimedAt, (DateTime?)null)
                    // Auto-update turned off meanwhile keeps its NextRunOn as it was (off no longer clears it).
                    .SetProperty(x => x.NextRunOn, x => x.AutoUpdate ? nextRunOn : x.NextRunOn),
                    CancellationToken.None)
                .ConfigureAwait(false);
            released = true;
            if (!allDone)
            {
                logger.LogWarning("Control report {ReportId}: some properties failed; the next tick retries them", id);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Control report {ReportId}: the monthly update failed", id);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
            if (!released)
            {
                await ReleaseAsync(id, claim).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// One property, under its own timeout. In scope: its row for the cut-off's year is skipped when already at the
    /// cut-off, reopened when closed, replaced in place when open, made with the archiver when missing; an open row of
    /// an earlier year is finished first. Out of scope: its open rows are closed, nothing is rendered.
    /// </summary>
    private async Task<Outcome> PropertyAsync(ControlReport report, ControlReportSpecModel spec, int propertyId,
        bool isInScope, bool noControls, List<ControlReportFile> rows, DateTime cut, Language language, DateTime utcNow,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PropertyTimeout);
        try
        {
            if (!isInScope)
            {
                // Review Focus 3: closed, never rendered with no controls, never deleted.
                var ids = rows.Select(x => x.Id).ToList();
                await dbContext.ControlReportFiles.Where(x => ids.Contains(x.Id) && x.ClosedAt == null)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.ClosedAt, utcNow)
                        .SetProperty(x => x.UpdatedAt, utcNow), timeout.Token)
                    .ConfigureAwait(false);
                return Outcome.Done;
            }

            if (noControls)
            {
                // Final review I1: nothing left after the saved area and the unticked templates. An empty report never
                // replaces the auditor's year file: no render, and the row is untouched (file, count and cut-off), so
                // the list never shows a date the PDF does not cover. Done for this run: the report's next run moves
                // on as usual; an hourly retry for another property only logs this again.
                logger.LogWarning(
                    "Control report {ReportId}: no controls are left in the report's area and ticked templates; the archive file of property {PropertyId} is left unchanged",
                    report.Id, propertyId);
                return Outcome.Done;
            }

            // An open file of an earlier year (a January run that never happened): it gets its whole year and closes.
            foreach (var old in rows.Where(x => x.Year < cut.Year && x.ClosedAt == null).OrderBy(x => x.Year))
            {
                await ReplaceAsync(report, spec, old, new DateTime(old.Year, 12, 31), language, utcNow, timeout.Token,
                    reopen: false).ConfigureAwait(false);
            }

            var row = rows.SingleOrDefault(x => x.Year == cut.Year);
            if (row == null)
            {
                await ArchiveAsync(report, spec, propertyId, cut, language, utcNow, timeout.Token)
                    .ConfigureAwait(false);
            }
            else if (row.LastCutOff != cut)
            {
                // A closed row is the property back in the same year (ruling R-10): the same file goes on, reopened in
                // the replace's own transaction, so a failed render or a lost race leaves it closed as it was.
                await ReplaceAsync(report, spec, row, cut, language, utcNow, timeout.Token, reopen: row.ClosedAt != null)
                    .ConfigureAwait(false);
            }

            // else Review Focus 2: already at this cut-off (a retry after another property failed).
            return Outcome.Done;
        }
        catch (Exception e) when (e is ArchiveFileUnavailableException or ArchiveFolderUnavailableException)
        {
            logger.LogWarning(
                "Control report {ReportId}: the archive file or folder of property {PropertyId} is gone; auto-update stops",
                report.Id, propertyId);
            return Outcome.Stopped;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Control report {ReportId}: property {PropertyId} failed", report.Id, propertyId);
            return Outcome.Failed;
        }
    }

    /// <summary>
    /// Whether nothing is left of the set after the saved area and the unticked templates: the rule by which the
    /// interactive render and the save refuse with ControlReportNoControls (ControlReportRenderer.ResolvePropertiesAsync).
    /// </summary>
    private async Task<bool> HasNoControlsAsync(ControlReportSpecModel spec, CancellationToken ct)
    {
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

        return templateIds.Count == 0;
    }

    /// <summary>
    /// The file brought up to <paramref name="cut"/> in place: the same File, its row counted once. With
    /// <paramref name="reopen"/>, a closed row is taken too, and left open unless the cut-off ends the year.
    /// </summary>
    private async Task ReplaceAsync(ControlReport report, ControlReportSpecModel spec, ControlReportFile row,
        DateTime cut, Language language, DateTime utcNow, CancellationToken ct, bool reopen)
    {
        var rendered = await RenderYearToAsync(spec, row.PropertyId, cut, language, ct).ConfigureAwait(false);
        var closedAt = ClosedAtFor(cut, utcNow);
        await using var pdf = new MemoryStream(rendered.Pdf);
        await replacer.ReplaceAsync(row.FileId, pdf, "pdf", cut, report.CreatedByUserId,
            inTransaction: async () => await dbContext.ControlReportFiles
                .Where(x => x.Id == row.Id && x.LastCutOff != cut && (x.ClosedAt == null || reopen))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.UpdateCount, x => x.UpdateCount + 1)
                    .SetProperty(x => x.LastCutOff, cut)
                    .SetProperty(x => x.ClosedAt, closedAt)
                    .SetProperty(x => x.UpdatedAt, utcNow), ct)
                .ConfigureAwait(false) == 1,
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A new archive file for the cut-off's year (correction 3: the new year's file at the February run; also a
    /// property added to the set, or one a failed save never reached). Ruling R-6: the folder need only be live
    /// (no folderAllowed rule; access was checked at save time).
    /// </summary>
    private async Task ArchiveAsync(ControlReport report, ControlReportSpecModel spec, int propertyId, DateTime cut,
        Language language, DateTime utcNow, CancellationToken ct)
    {
        var year = cut.Year;
        var rendered = await RenderYearToAsync(spec, propertyId, cut, language, ct).ConfigureAwait(false);
        await using var pdf = new MemoryStream(rendered.Pdf);
        await archiver.ArchiveAsync(pdf, rendered.ArchiveName, "pdf", [propertyId], [], report.ArchiveFolderId, cut,
            DocumentDateState.Approved, report.CreatedByUserId,
            inTransaction: async fileId =>
            {
                await new ControlReportFile
                {
                    ControlReportId = report.Id, PropertyId = propertyId, Year = year, FileId = fileId,
                    UpdateCount = 0, LastCutOff = cut, ClosedAt = ClosedAtFor(cut, utcNow),
                    CreatedByUserId = report.CreatedByUserId, UpdatedByUserId = report.CreatedByUserId
                }.Create(dbContext).ConfigureAwait(false);
                if (report.PeriodKind == ControlReportPeriodKind.CalendarYear)
                {
                    // A calendar-year report rolls on with its new year's file.
                    await dbContext.ControlReports.Where(x => x.Id == report.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.PeriodYear, year), ct).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
    }

    /// <summary>1 January of the cut-off's year to the cut-off.</summary>
    private Task<RenderedControlReport> RenderYearToAsync(ControlReportSpecModel spec, int propertyId, DateTime cut,
        Language language, CancellationToken ct) =>
        renderer.RenderPropertyAsync(spec, propertyId, new DateTime(cut.Year, 1, 1), cut, language, ct);

    /// <summary>A file brought up to 31 December is closed: its year is over.</summary>
    private static DateTime? ClosedAtFor(DateTime cut, DateTime utcNow) =>
        cut is { Month: 12, Day: 31 } ? utcNow : null;

    /// <summary>Stops the report: auto-update off and no next run, as the list then shows it stopped.</summary>
    private async Task StopAsync(int id, Claim claim)
    {
        var held = claim.Value;
        await Owned(id, held)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.AutoUpdate, false)
                .SetProperty(x => x.NextRunOn, (DateTime?)null)
                .SetProperty(x => x.ClaimedAt, (DateTime?)null))
            .ConfigureAwait(false);
    }

    /// <summary>Frees the claim after a failure or a stop request, so the next tick can retry at once. Never throws.</summary>
    private async Task ReleaseAsync(int id, Claim claim)
    {
        try
        {
            var held = claim.Value;
            await Owned(id, held)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimedAt, (DateTime?)null))
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Control report {ReportId}: releasing the claim failed; it expires on its own", id);
        }
    }

    /// <summary>The saved language (SDK Languages), Danish when it is missing.</summary>
    private async Task<Language> LanguageAsync(int languageId)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Languages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == languageId).ConfigureAwait(false)
               ?? await sdk.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode == DefaultLanguageCode)
                   .ConfigureAwait(false);
    }

    private static CultureInfo CultureOf(string? languageCode)
    {
        try
        {
            return CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(languageCode) ? DefaultLanguageCode : languageCode);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo(DefaultLanguageCode);
        }
    }

    private static List<int>? Ids(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<List<int>>(json);

    /// <summary>The saved report's choices as the renderer takes them.</summary>
    private static ControlReportSpecModel SpecOf(ControlReport report, List<int> propertyIds) => new()
    {
        SetId = report.ControlSetId,
        PropertyIds = propertyIds,
        ControlFolderId = report.ControlFolderId,
        ExcludedTemplateIds = Ids(report.ExcludedTemplateIdsJson) ?? [],
        PeriodKind = report.PeriodKind,
        PeriodYear = report.PeriodYear,
        PeriodFrom = report.PeriodFrom,
        PeriodTo = report.PeriodTo,
        DateFormat = report.DateFormat,
        TableLayout = report.TableLayout,
        Orientation = report.Orientation,
        Content = report.Content
    };
}
