#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.FileArchive;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <inheritdoc />
internal sealed class SavedControlReportService(
    BackendConfigurationPnDbContext dbContext,
    IControlReportRenderer renderer,
    IFileArchiver archiver,
    IArchiveAccessService archiveAccess,
    IUserService userService,
    IControlScopeReader? controlScope = null) : ISavedControlReportService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int NameMaxLength = 250;

    /// <summary>Clock seam, as the Status service's: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private DateTime Today() => ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());

    public async Task<OperationDataResult<List<SavedControlReportModel>>> ListAsync(CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        return new OperationDataResult<List<SavedControlReportModel>>(true,
            await ModelsAsync(dbContext.ControlReports.Where(x => x.WorkflowState != Removed), ct)
                .ConfigureAwait(false));
    }

    public async Task<OperationDataResult<SavedControlReportModel>> SaveAsync(SaveControlReportModel model,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var name = model.Name?.Trim() ?? "";
        if (name.Length is 0 or > NameMaxLength)
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.NameInvalid);
        }

        // Ruling R-9: no cap on the count here.
        var propertyIds = await renderer.ResolvePropertiesAsync(model, ct).ConfigureAwait(false);

        var folderId = model.ArchiveFolderId;
        var writable = await RequireWritableFolderAsync(folderId).ConfigureAwait(false);

        var today = Today();
        if (model.AutoUpdate && !ControlReportPeriods.MayAutoUpdate(model.PeriodKind, model.PeriodYear, today))
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.AutoUpdateNotAllowed);
        }

        var (from, to) = ControlReportPeriods.Resolve(model.PeriodKind, model.PeriodYear, model.PeriodFrom,
            model.PeriodTo, today);
        var end = to < today ? to : today;
        // A save on the last day of a month still leaves that month for the next run to update.
        var cutOff = ControlReportPeriods.CutOff(today);
        var lastCutOff = end < cutOff ? end : cutOff;
        var language = await userService.GetCurrentUserLanguage().ConfigureAwait(false);
        var userId = userService.UserId;

        var report = NewReport(model, name, propertyIds, from, to, today, language.Id, userId);
        await report.Create(dbContext).ConfigureAwait(false);

        // One property at a time. A failure keeps what was archived before it: an archive file is never withdrawn
        // silently, and the list shows what exists.
        foreach (var propertyId in propertyIds)
        {
            try
            {
                var rendered = await renderer.RenderPropertyAsync(model, propertyId, from, end, language, ct)
                    .ConfigureAwait(false);
                await using var pdf = new MemoryStream(rendered.Pdf);
                await archiver.ArchiveAsync(pdf, rendered.ArchiveName, "pdf", [propertyId], [], folderId, end,
                    DocumentDateState.Approved, userId,
                    inTransaction: fileId => new ControlReportFile
                    {
                        ControlReportId = report.Id, PropertyId = propertyId, Year = from.Year, FileId = fileId,
                        UpdateCount = 0, LastCutOff = lastCutOff, CreatedByUserId = userId,
                        UpdatedByUserId = userId
                    }.Create(dbContext),
                    folderAllowed: writable).ConfigureAwait(false);
            }
            catch (ControlReportRenderException)
            {
                throw ComplianceRequestException.BadRequest(ControlReportErrors.RenderFailed);
            }
            catch (ArchiveFolderUnavailableException)
            {
                throw ComplianceRequestException.BadRequest(ControlReportErrors.FolderNotFound);
            }
        }

        var saved = await ModelsAsync(dbContext.ControlReports.Where(x => x.Id == report.Id), ct)
            .ConfigureAwait(false);
        return new OperationDataResult<SavedControlReportModel>(true, saved.Single());
    }

    /// <summary>
    /// The folder must be live and readable for the caller, as the archive upload checks it
    /// (BackendConfigurationFilesService.Create); a disabled account can write nowhere. Returns the rule, for the
    /// archiver's re-check under its lock.
    /// </summary>
    private async Task<Func<ArchiveFolderSnapshot, bool>> RequireWritableFolderAsync(int folderId)
    {
        ArchiveAccessContext? caller;
        try
        {
            caller = await archiveAccess.GetEnabledContextAsync().ConfigureAwait(false);
        }
        catch (ArchiveAccountDisabledException)
        {
            caller = null;
        }

        if (caller == null
            || !ArchiveAccessRules.IsWritableFolder(caller,
                await ArchiveFolderSnapshot.LoadAsync(dbContext).ConfigureAwait(false), folderId))
        {
            throw ComplianceRequestException.BadRequest(ControlReportErrors.FolderNotFound);
        }

        return folders => ArchiveAccessRules.IsWritableFolder(caller, folders, folderId);
    }

    /// <summary>The report's row: the spec's choices, the period kind's own fields only, and the saving user and language.</summary>
    private static ControlReport NewReport(SaveControlReportModel model, string name, IReadOnlyList<int> propertyIds,
        DateTime from, DateTime to, DateTime today, int languageId, int userId)
    {
        var isFree = model.PeriodKind == ControlReportPeriodKind.Free;
        return new ControlReport
        {
            ControlSetId = model.SetId,
            Name = name,
            ArchiveFolderId = model.ArchiveFolderId,
            PropertyIdsJson = model.PropertyIds == null ? null : JsonSerializer.Serialize(propertyIds),
            ExcludedTemplateIdsJson = model.ExcludedTemplateIds.Count == 0
                ? null
                : JsonSerializer.Serialize(model.ExcludedTemplateIds.Distinct().Order().ToList()),
            ControlFolderId = model.ControlFolderId,
            PeriodKind = model.PeriodKind,
            PeriodYear = model.PeriodKind == ControlReportPeriodKind.CalendarYear ? model.PeriodYear : null,
            PeriodFrom = isFree ? from : null,
            PeriodTo = isFree ? to : null,
            DateFormat = model.DateFormat,
            TableLayout = model.TableLayout,
            Orientation = model.Orientation,
            Content = model.Content,
            AutoUpdate = model.AutoUpdate,
            NextRunOn = model.AutoUpdate ? ControlReportPeriods.NextRunOn(today) : null,
            LanguageId = languageId,
            CreatedByUserId = userId,
            UpdatedByUserId = userId
        };
    }

    public async Task<OperationResult> SetAutoUpdateAsync(int id, bool on, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var report = await LiveReportAsync(id, ct).ConfigureAwait(false);
        var today = Today();
        if (on && TurnOnRefusal(report, await StatesAsync([report], ct).ConfigureAwait(false), today) is { } refusal)
        {
            throw ComplianceRequestException.Conflict(refusal);
        }

        report.AutoUpdate = on;
        if (on)
        {
            // Final review M2: off kept NextRunOn, so off and on again keeps a pending run (one failed on the 1st) due.
            var next = ControlReportPeriods.NextRunOn(today);
            report.NextRunOn = report.NextRunOn is { } earlier && earlier < next ? earlier : next;
        }

        report.UpdatedByUserId = userService.UserId;
        await report.Update(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var report = await LiveReportAsync(id, ct).ConfigureAwait(false);
        report.UpdatedByUserId = userService.UserId;
        await report.Delete(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// Why turning auto-update on would be refused (409), or null when it is accepted: the report stopped (a deleted
    /// open file or a missing folder), or a period that no longer grows. <see cref="SetAutoUpdateAsync"/> and the list's
    /// <see cref="SavedControlReportModel.MayAutoUpdate"/> both read this one rule.
    /// </summary>
    private static string? TurnOnRefusal(ControlReport report, ReportStates states, DateTime today)
    {
        if (states.BrokenReportIds.Contains(report.Id))
        {
            return ControlReportErrors.Stopped;
        }

        return ControlReportPeriods.MayAutoUpdate(report.PeriodKind, report.PeriodYear, today)
            ? null
            : ControlReportErrors.AutoUpdateNotAllowed;
    }

    private async Task<ControlReport> LiveReportAsync(int id, CancellationToken ct) =>
        await dbContext.ControlReports.FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ControlReportErrors.ReportNotFound);

    /// <summary>
    /// The live file rows of some reports, the archive files among them that were deleted, and the reports that cannot
    /// update any more (derived, no column).
    /// </summary>
    private sealed record ReportStates(List<ControlReportFile> Files, HashSet<int> DeletedFileIds,
        HashSet<int> BrokenReportIds);

    private async Task<ReportStates> StatesAsync(
        IReadOnlyCollection<ControlReport> reports, CancellationToken ct)
    {
        var reportIds = reports.Select(x => x.Id).ToList();
        var files = await dbContext.ControlReportFiles.AsNoTracking()
            .Where(x => reportIds.Contains(x.ControlReportId) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        var fileIds = files.Select(x => x.FileId).Distinct().ToList();
        var liveFileIds = (await dbContext.Files.AsNoTracking()
                .Where(f => fileIds.Contains(f.Id) && f.WorkflowState != Removed
                            && f.UploadedData != null && f.UploadedData.WorkflowState != Removed)
                .Select(f => f.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var deleted = fileIds.Where(x => !liveFileIds.Contains(x)).ToHashSet();
        var folders = await ArchiveFolderSnapshot.LoadAsync(dbContext).ConfigureAwait(false);
        // An open file that was deleted, or a folder that is gone: the monthly update can no longer write.
        var broken = reports
            .Where(r => folders.Find(r.ArchiveFolderId) == null
                        || files.Any(f => f.ControlReportId == r.Id && f.ClosedAt == null && deleted.Contains(f.FileId)))
            .Select(r => r.Id)
            .ToHashSet();
        return new ReportStates(files, deleted, broken);
    }

    private async Task<List<SavedControlReportModel>> ModelsAsync(IQueryable<ControlReport> query,
        CancellationToken ct)
    {
        var reports = await query.AsNoTracking().OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var states = await StatesAsync(reports, ct).ConfigureAwait(false);

        var setIds = reports.Select(x => x.ControlSetId).Distinct().ToList();
        var setNames = await NamesAsync(dbContext.ControlSets.Where(x => setIds.Contains(x.Id))
            .Select(x => new IdName(x.Id, x.Name)), ct).ConfigureAwait(false);
        var folderIds = reports.Select(x => x.ArchiveFolderId).Distinct().ToList();
        var folderNames = await NamesAsync(dbContext.ArchiveFolders.Where(x => folderIds.Contains(x.Id))
            .Select(x => new IdName(x.Id, x.Name)), ct).ConfigureAwait(false);
        var propertyIds = states.Files.Select(x => x.PropertyId).Distinct().ToList();
        var properties = await dbContext.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (Name: x.Name ?? "", Chr: string.IsNullOrWhiteSpace(x.CHR) ? null : x.CHR),
                ct).ConfigureAwait(false);

        var inScope = await InScopeAsync(reports, ct).ConfigureAwait(false);
        var today = Today();
        return reports.Select(r => ToModel(r, states, setNames, folderNames, properties, inScope, today)).ToList();
    }

    /// <summary>
    /// Each report's in-scope properties as the monthly run reads them (the set's live properties, less the unchosen),
    /// or null without a scope reader.
    /// </summary>
    private async Task<Dictionary<int, IReadOnlyList<int>>?> InScopeAsync(IReadOnlyCollection<ControlReport> reports,
        CancellationToken ct)
    {
        if (controlScope == null)
        {
            return null;
        }

        var liveOfSet = new Dictionary<int, IReadOnlyList<int>>();
        foreach (var setId in reports.Select(x => x.ControlSetId).Distinct())
        {
            liveOfSet[setId] = await controlScope.LivePropertiesAsync(setId, ct).ConfigureAwait(false);
        }

        return reports.ToDictionary(r => r.Id, r =>
        {
            var live = liveOfSet[r.ControlSetId];
            var chosen = string.IsNullOrWhiteSpace(r.PropertyIdsJson)
                ? null
                : JsonSerializer.Deserialize<List<int>>(r.PropertyIdsJson)!.ToHashSet();
            return chosen == null ? live : live.Where(chosen.Contains).ToList();
        });
    }

    private sealed record IdName(int Id, string? Name);

    private static Task<Dictionary<int, string>> NamesAsync(IQueryable<IdName> rows, CancellationToken ct) =>
        rows.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name ?? "", ct);

    private static SavedControlReportModel ToModel(ControlReport report, ReportStates states,
        Dictionary<int, string> setNames, Dictionary<int, string> folderNames,
        Dictionary<int, (string Name, string? Chr)> properties, Dictionary<int, IReadOnlyList<int>>? inScope,
        DateTime today)
    {
        var stopped = !report.AutoUpdate && states.BrokenReportIds.Contains(report.Id);
        var files = states.Files.Where(f => f.ControlReportId == report.Id).ToList();
        // Final review I2: a save cut short (or a property not reached yet) leaves fewer files than properties.
        var expected = inScope?[report.Id];
        var archived = expected?.Count(p => files.Any(f => f.PropertyId == p));
        return new SavedControlReportModel
        {
            Id = report.Id,
            Name = report.Name,
            SetName = setNames.GetValueOrDefault(report.ControlSetId, ""),
            ArchiveFolderId = report.ArchiveFolderId,
            ArchiveFolderName = folderNames.GetValueOrDefault(report.ArchiveFolderId, ""),
            PeriodText = PeriodText(report),
            AutoUpdate = report.AutoUpdate,
            MayAutoUpdate = TurnOnRefusal(report, states, today) == null,
            // Off keeps NextRunOn for a later on (final review M2); the list shows none while off.
            NextRunOn = report.AutoUpdate ? report.NextRunOn : null,
            Stopped = stopped,
            StoppedText = stopped ? ControlReportTexts.Stopped : null,
            ExpectedFiles = expected?.Count ?? 0,
            ArchivedFiles = archived ?? 0,
            Files = files
                .Select(f => ToFileModel(f, properties.GetValueOrDefault(f.PropertyId, ("", null)),
                    states.DeletedFileIds.Contains(f.FileId)))
                .OrderBy(f => f.PropertyName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(f => f.Year)
                .ToList()
        };
    }

    private static SavedControlReportFileModel ToFileModel(ControlReportFile file, (string Name, string? Chr) property,
        bool deleted) => new()
    {
        PropertyName = property.Name, Chr = property.Chr, Year = file.Year, FileId = file.FileId,
        UpdateCount = file.UpdateCount, LastCutOff = file.LastCutOff, Closed = file.ClosedAt != null,
        Deleted = deleted
    };

    private static string PeriodText(ControlReport report) => report.PeriodKind switch
    {
        ControlReportPeriodKind.YearToDate => ControlReportTexts.YearToDate,
        ControlReportPeriodKind.CalendarYear when report.PeriodYear is { } year => ControlReportTexts.CalendarYear(year),
        ControlReportPeriodKind.Free when report.PeriodFrom is { } from && report.PeriodTo is { } to =>
            $"{ControlReportDates.Full(from)} – {ControlReportDates.Full(to)}",
        _ => ""
    };

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}
