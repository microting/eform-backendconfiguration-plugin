#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceOwnPoints;

/// <inheritdoc cref="IComplianceOwnPointsService" />
/// <remarks>
/// The own-points link is a <see cref="ControlTaskLink"/> with <c>Part = OwnPoints</c> on the MAIN template's id, so
/// the main and own links of one control share (property, template, place, generation) and differ in part. It writes
/// the own template's form (<see cref="ControlTaskLink.WrittenCheckListId"/>). Its rhythm, group, start date and
/// state are the main link's, read when the task is made. Own points are for administrators only (decision 10): the
/// controller carries the admin role.
/// </remarks>
internal sealed class ComplianceOwnPointsService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IComplianceFormWriter formWriter,
    ControlTaskCreator taskCreator,
    IBackendConfigurationTaskListService taskListService) : IComplianceOwnPointsService, IOwnPointsTemplateHook
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string DanishCode = "da";
    private const string Suffix = ControlNames.OwnPointsSuffix;
    private const int DayType = 1;
    private const int WeekType = 2;
    private const int MonthType = 3;

    // ------------------------------------------------------------------ the route

    public async Task<OperationDataResult<int>> CreateAsync(int linkId, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var main = await dbContext.ControlTaskLinks.AsNoTracking()
                       .FirstOrDefaultAsync(x => x.Id == linkId && x.WorkflowState != Removed, ct).ConfigureAwait(false)
                   ?? throw ComplianceRequestException.NotFound(ComplianceOwnPointsErrors.LinkNotFound);
        if (main.Part != ControlTaskPart.Main)
        {
            throw ComplianceRequestException.BadRequest(ComplianceOwnPointsErrors.NotMainControl);
        }

        if (await ExistingFormAsync(main.PropertyId, main.ControlTemplateId, main.LocationKey, ct).ConfigureAwait(false)
            is { } existing)
        {
            // An earlier create claimed the key but failed writing the form: write it now, or the editor never opens.
            var claimed = await dbContext.ControlTemplates
                .FirstOrDefaultAsync(x => x.Id == existing.ControlTemplateId, ct).ConfigureAwait(false);
            if (claimed is { CheckListId: 0 })
            {
                await WriteFormAsync(claimed, main.ControlTemplateId, ct).ConfigureAwait(false);
            }

            return new OperationDataResult<int>(true, existing.ControlTemplateId);
        }

        if (main.State == ControlState.Closed)
        {
            throw ComplianceRequestException.Conflict(ComplianceOwnPointsErrors.ControlClosed);
        }

        // The hidden template first (CheckListId 0 keeps it out of every list), then the form row as the claim on
        // the key, so a second click or tab finds the winner's template.
        var mainTemplate = await dbContext.ControlTemplates.AsNoTracking()
            .FirstAsync(x => x.Id == main.ControlTemplateId, ct).ConfigureAwait(false);
        var template = new ControlTemplate
        {
            CheckListId = 0, Type = ControlTemplateType.ScheduledControl, ControlFolderId = null,
            SourceTemplateId = mainTemplate.Id
        };
        await template.Create(dbContext).ConfigureAwait(false);
        try
        {
            await new ControlOwnPointForm
            {
                ControlTemplateId = template.Id, ForControlTemplateId = main.ControlTemplateId,
                PropertyId = main.PropertyId, LocationKey = main.LocationKey
            }.Create(dbContext).ConfigureAwait(false);
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException
                                          { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            dbContext.ChangeTracker.Clear();
            var loser = await dbContext.ControlTemplates.FirstAsync(x => x.Id == template.Id, ct)
                .ConfigureAwait(false);
            await loser.Delete(dbContext).ConfigureAwait(false);
            var winner = await ExistingFormAsync(main.PropertyId, main.ControlTemplateId, main.LocationKey, ct)
                .ConfigureAwait(false);
            return new OperationDataResult<int>(true, winner!.ControlTemplateId);
        }

        await WriteFormAsync(template, mainTemplate.Id, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, template.Id);
    }

    /// <summary>The own template's hidden form, named "&lt;main template&gt; – egne punkter" in every active language.</summary>
    private async Task WriteFormAsync(ControlTemplate template, int mainTemplateId, CancellationToken ct)
    {
        var mainCheckListId = await dbContext.ControlTemplates.AsNoTracking().Where(x => x.Id == mainTemplateId)
            .Select(x => x.CheckListId).FirstAsync(ct).ConfigureAwait(false);
        await using var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var names = await MainNamesAsync(sdk, mainCheckListId, ct).ConfigureAwait(false);
        var texts = ControlNames.Build(names.Names, null, Suffix)
            .Select(x => new ComplianceTextModel { LanguageId = x.LanguageId, Name = x.Name }).ToList();
        template.CheckListId = await formWriter.CreateFormAsync(sdk, new ComplianceFormSpec(texts), false, ct)
            .ConfigureAwait(false);
        await template.Update(dbContext).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ the template service's hook

    public async Task ValidateFieldsAsync(int templateId, IReadOnlyList<ComplianceFieldModel> fields,
        CancellationToken ct)
    {
        var form = await FormOfAsync(templateId, ct).ConfigureAwait(false);
        if (form == null)
        {
            return;
        }

        var main = await MainLinkAsync(form, ct).ConfigureAwait(false);
        if (main == null)
        {
            return;
        }

        var limit = Days(main.WrittenRepeatType, main.WrittenRepeatEvery);
        if (fields.Any(x => FieldDays(x.FrequencyUnit, x.FrequencyEvery) is { } days && days < limit))
        {
            throw ComplianceRequestException.BadRequest(ComplianceOwnPointsErrors.FieldTooFrequent);
        }
    }

    public async Task<string?> TemplateSavedAsync(int templateId, int fieldCount, CancellationToken ct)
    {
        var form = await FormOfAsync(templateId, ct).ConfigureAwait(false);
        if (form == null || fieldCount == 0)
        {
            return null;
        }

        var main = await MainLinkAsync(form, ct).ConfigureAwait(false);
        if (main == null || main.State == ControlState.Closed)
        {
            return null;
        }

        var own = await dbContext.ControlTaskLinks
            .Where(x => x.PropertyId == main.PropertyId && x.ControlTemplateId == main.ControlTemplateId &&
                        x.LocationKey == main.LocationKey && x.Part == ControlTaskPart.OwnPoints &&
                        x.Generation == main.Generation && x.WorkflowState != Removed)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (own is { AreaRulePlanningId: > 0 })
        {
            return null;
        }

        if (own != null)
        {
            // An earlier save could not make the task: this link never had one. It is removed for good, not
            // soft-deleted: the unique key ignores WorkflowState, so a removed row would block the new link.
            dbContext.Entry(own).State = EntityState.Detached;
            var deleted = await dbContext.ControlTaskLinks
                .Where(x => x.Id == own.Id && x.AreaRulePlanningId == 0 && x.ItemPlanningId == 0)
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (deleted == 0)
            {
                // The check above was stale (a run may have given the link its task): act on its current state.
                var current = await dbContext.ControlTaskLinks.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == own.Id && x.WorkflowState != Removed, ct).ConfigureAwait(false);
                if (current is { AreaRulePlanningId: > 0 })
                {
                    return null;
                }

                if (current != null)
                {
                    return current.PendingChange ?? "Opgaven kunne ikke oprettes";
                }
            }
        }

        return await MakeTaskAsync(main, templateId, ct).ConfigureAwait(false);
    }

    public async Task<bool> OwnTaskIsLiveAsync(int templateId, CancellationToken ct)
    {
        var form = await FormOfAsync(templateId, ct).ConfigureAwait(false);
        return form != null && await dbContext.ControlTaskLinks.AsNoTracking()
            .AnyAsync(x => x.PropertyId == form.PropertyId && x.ControlTemplateId == form.ForControlTemplateId &&
                           x.LocationKey == form.LocationKey && x.Part == ControlTaskPart.OwnPoints &&
                           x.WorkflowState != Removed && x.State != ControlState.Closed, ct).ConfigureAwait(false);
    }

    /// <summary>The own-points link of a main link (same place and generation); null when there is none.</summary>
    internal static Task<ControlTaskLink?> OwnLinkOfAsync(BackendConfigurationPnDbContext db, ControlTaskLink main,
        CancellationToken ct) =>
        db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == main.PropertyId && x.ControlTemplateId == main.ControlTemplateId &&
                        x.LocationKey == main.LocationKey && x.Part == ControlTaskPart.OwnPoints &&
                        x.Generation == main.Generation && x.WorkflowState != Removed)
            .FirstOrDefaultAsync(ct);

    // ------------------------------------------------------------------ the task

    private async Task<string?> MakeTaskAsync(ControlTaskLink main, int ownTemplateId, CancellationToken ct)
    {
        var ownCheckListId = await dbContext.ControlTemplates.AsNoTracking().Where(x => x.Id == ownTemplateId)
            .Select(x => x.CheckListId).FirstAsync(ct).ConfigureAwait(false);
        var mainTemplate = await dbContext.ControlTemplates.AsNoTracking()
            .FirstAsync(x => x.Id == main.ControlTemplateId, ct).ConfigureAwait(false);
        var rollout = await dbContext.ControlRollouts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == main.ControlRolloutId, ct).ConfigureAwait(false);
        if (rollout == null)
        {
            return ComplianceOwnPointsErrors.LinkNotFound;
        }

        var place = main.PropertyLocationId is { } placeId
            ? await dbContext.PropertyLocations.AsNoTracking().Where(x => x.Id == placeId)
                .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        await using var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var (templateNames, danishId) = await MainNamesAsync(sdk, mainTemplate.CheckListId, ct).ConfigureAwait(false);
        var names = ControlNames.Build(templateNames, place, Suffix);
        var danish = names.FirstOrDefault(x => x.LanguageId == danishId)?.Name ?? names.FirstOrDefault()?.Name ?? string.Empty;

        // The main control's own start date and times: its task, when it has one, else the rollout's.
        var mainTask = main.AreaRulePlanningId > 0
            ? await dbContext.AreaRulePlannings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == main.AreaRulePlanningId, ct)
                .ConfigureAwait(false)
            : null;
        var startDate = mainTask?.StartDate is { } start ? start.Date : rollout.DefaultStartDate;
        var copy = new ControlRollout
        {
            Id = rollout.Id, ControlSetId = rollout.ControlSetId, Name = rollout.Name, DefaultStartDate = startDate,
            DefaultWorkerTagId = rollout.DefaultWorkerTagId, StartHour = rollout.StartHour, Duration = rollout.Duration
        };
        var desired = new DesiredControl(main.PropertyId, main.ControlTemplateId, main.PropertyLocationId,
            main.LocationKey, ControlTaskPart.OwnPoints, ownCheckListId, names, danish,
            new ControlRhythm(main.WrittenRepeatType, main.WrittenRepeatEvery), null, main.WrittenWorkerTagId);

        var (link, _) = await taskCreator.CreateAsync(copy, desired, main.LastRunId ?? 0, main.Generation, ct)
            .ConfigureAwait(false);
        if (link.AreaRulePlanningId == 0)
        {
            return link.PendingChange ?? "Opgaven kunne ikke oprettes";
        }

        // A running or paused main control: the own points follow.
        if (main.State is ControlState.Running or ControlState.Paused)
        {
            if (main.State == ControlState.Running)
            {
                var started = await taskListService.SetStatus(new TaskListBatchStatusModel
                {
                    TaskIds = [link.AreaRulePlanningId], Active = true
                }).ConfigureAwait(false);
                if (!started.Success)
                {
                    link.PendingChange = Truncate(started.Message);
                    await link.Update(dbContext).ConfigureAwait(false);
                    return link.PendingChange;
                }
            }

            link.State = main.State;
            await link.Update(dbContext).ConfigureAwait(false);
        }

        return null;
    }

    // ------------------------------------------------------------------ helpers

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceOwnPointsErrors.ModuleOff);
        }
    }

    private Task<ControlOwnPointForm?> ExistingFormAsync(int propertyId, int forTemplateId, int locationKey,
        CancellationToken ct) =>
        dbContext.ControlOwnPointForms.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PropertyId == propertyId && x.ForControlTemplateId == forTemplateId &&
                                      x.LocationKey == locationKey && x.WorkflowState != Removed, ct);

    private Task<ControlOwnPointForm?> FormOfAsync(int ownTemplateId, CancellationToken ct) =>
        dbContext.ControlOwnPointForms.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ControlTemplateId == ownTemplateId && x.WorkflowState != Removed, ct);

    /// <summary>The control's newest main link on the form's property and place.</summary>
    private Task<ControlTaskLink?> MainLinkAsync(ControlOwnPointForm form, CancellationToken ct) =>
        dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == form.PropertyId && x.ControlTemplateId == form.ForControlTemplateId &&
                        x.LocationKey == form.LocationKey && x.Part == ControlTaskPart.Main &&
                        x.WorkflowState != Removed)
            .OrderByDescending(x => x.Generation).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>The main template's name in every active language (Danish where a language has none).</summary>
    private static async Task<(IReadOnlyList<(int LanguageId, string Name)> Names, int DanishId)> MainNamesAsync(
        MicrotingDbContext sdk, int checkListId, CancellationToken ct)
    {
        var languages = await sdk.Languages.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.LanguageCode }).ToListAsync(ct).ConfigureAwait(false);
        var danishId = languages.FirstOrDefault(x => x.LanguageCode == DanishCode)?.Id
                       ?? await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == DanishCode).Select(x => x.Id)
                           .FirstAsync(ct).ConfigureAwait(false);
        var texts = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => x.CheckListId == checkListId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id).Select(x => new { x.LanguageId, x.Text }).ToListAsync(ct).ConfigureAwait(false))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .GroupBy(x => x.LanguageId).ToDictionary(g => g.Key, g => g.First().Text!);
        var danish = texts.GetValueOrDefault(danishId) ?? texts.Values.FirstOrDefault() ?? string.Empty;
        var names = languages.Select(x => x.Id).Append(danishId).Distinct()
            .Select(id => (id, texts.GetValueOrDefault(id) ?? danish)).ToList();
        return (names, danishId);
    }

    /// <summary>Days between two rounds of a rhythm; a month is 30 days and a year 365.</summary>
    private static int Days(int repeatType, int repeatEvery)
    {
        var every = Math.Max(1, repeatEvery);
        return repeatType switch
        {
            DayType => every,
            WeekType => 7 * every,
            MonthType => 30 * every,
            _ => 365 * every
        };
    }

    /// <summary>Days between two shows of a field; null for "Altid" and "Aldrig", which set no limit.</summary>
    internal static int? FieldDays(FieldFrequencyUnit? unit, int? every)
    {
        var n = Math.Max(1, every ?? 1);
        return unit switch
        {
            FieldFrequencyUnit.Day => n,
            FieldFrequencyUnit.Week => 7 * n,
            // 12 months is a year (365); every other N counts 30 days a month.
            FieldFrequencyUnit.Month => n == 12 ? 365 : 30 * n,
            _ => null
        };
    }

    private static string Truncate(string? text)
    {
        var value = string.IsNullOrWhiteSpace(text) ? "Opgaven kunne ikke startes" : text;
        return value.Length > 1000 ? value[..1000] : value;
    }
}
