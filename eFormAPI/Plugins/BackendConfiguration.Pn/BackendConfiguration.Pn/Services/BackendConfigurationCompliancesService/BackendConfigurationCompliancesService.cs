/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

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


using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.TimePlanningBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;

using BackendConfigurationLocalizationService;
using Infrastructure.Models.Compliances.Index;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Delegates.CaseUpdate;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public class BackendConfigurationCompliancesService : IBackendConfigurationCompliancesService
{

    private readonly IEFormCoreService _coreHelper;
    private readonly IBackendConfigurationLocalizationService _localizationService;
    private readonly IUserService _userService;
    private readonly BackendConfigurationPnDbContext _backendConfigurationPnDbContext;
    private readonly ItemsPlanningPnDbContext _itemsPlanningPnDbContext;
    private readonly TimePlanningPnDbContext _timePlanningPnDbContext;
    private readonly IPastOccurrenceCatchUpService? _pastOccurrenceCatchUpService;
    private readonly IRoundFieldsService? _roundFieldsService;

    public BackendConfigurationCompliancesService(
        ItemsPlanningPnDbContext itemsPlanningPnDbContext,
        BackendConfigurationPnDbContext backendConfigurationPnDbContext,
        IUserService userService,
        IBackendConfigurationLocalizationService localizationService,
        IEFormCoreService coreHelper,
        TimePlanningPnDbContext timePlanningPnDbContext,
        // Optional so fixtures that build this class directly need not supply it; DI always does.
        IPastOccurrenceCatchUpService? pastOccurrenceCatchUpService = null,
        // Null when no field has a frequency: every round gets the whole form, as today.
        IRoundFieldsService? roundFieldsService = null
    )
    {
        _itemsPlanningPnDbContext = itemsPlanningPnDbContext;
        _backendConfigurationPnDbContext = backendConfigurationPnDbContext;
        _userService = userService;
        _localizationService = localizationService;
        _coreHelper = coreHelper;
        _timePlanningPnDbContext = timePlanningPnDbContext;
        _pastOccurrenceCatchUpService = pastOccurrenceCatchUpService;
        _roundFieldsService = roundFieldsService;
    }

    /// <summary>
    /// #1300 clock seam: the instant "today in Copenhagen" is derived from. Instance-level
    /// on purpose (not a static) so a test can pin it around Copenhagen midnight without
    /// leaking into fixtures that run in parallel.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// The occurrence's date as the compliance pages show it — the SAME resolution
    /// <c>BackendConfigurationComplianceReportService.BuildCandidateSet</c> uses for an
    /// OPEN occurrence's <c>taskDate</c> (a completed log is placed on its done date, #1370;
    /// the #1300 guard only ever judges open ones): a live "this"-scope <c>CalendarOccurrenceException</c> of the
    /// planning's lowest-Id live AreaRulePlanning, keyed on the Deadline date, moves it to
    /// its <c>NewDate</c>; otherwise it is <c>Deadline.Date</c>. Resolving it here keeps the
    /// server's #1300 guard in step with what Detaljer/Rapport gate on (a moved occurrence
    /// is judged by the date the user sees, not by its original slot).
    /// </summary>
    private async Task<DateTime> ResolveEffectiveTaskDateAsync(
        Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Compliance compliance)
    {
        var deadlineDate = compliance.Deadline.Date;
        // The round's exception is keyed on its original date.
        var roundDate = (compliance.OriginalDate ?? compliance.Deadline).Date;
        var arpId = await _backendConfigurationPnDbContext.AreaRulePlannings
            .AsNoTracking()
            .Where(x => x.ItemPlanningId == compliance.PlanningId
                        && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (arpId == null)
        {
            return deadlineDate;
        }

        var nextDay = roundDate.AddDays(1);
        var newDate = await _backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .AsNoTracking()
            .Where(x => x.AreaRulePlanningId == arpId.Value
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.OriginalDate >= roundDate
                        && x.OriginalDate < nextDay)
            .OrderBy(x => x.Id)
            .Select(x => x.NewDate)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        return newDate?.Date ?? deadlineDate;
    }

    /// <summary>#1300: is this (not completed) occurrence dated after today in Copenhagen?</summary>
    private async Task<bool> IsFutureTaskAsync(
        Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Compliance compliance)
    {
        var taskDate = await ResolveEffectiveTaskDateAsync(compliance).ConfigureAwait(false);
        return ComplianceFutureTaskGuard.IsFutureTask(taskDate, UtcNow());
    }

    public async Task<OperationDataResult<Paged<CompliancesModel>>> Index(CompliancesRequestModel request)
    {
        try
        {
            await CatchUpPastOccurrencesAsync([request.PropertyId]);
            var language = await _userService.GetCurrentUserLanguage().ConfigureAwait(false);
            var result = new Paged<CompliancesModel>
            {
                Entities = []
            };

            var core = await _coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();

            // #1325 — missed occurrences of a task with "Overskredet opgave vises ikke i app"
            // are not open work; ComplianceStatus reads this list too.
            var complianceList = HiddenOverdueRule.ExcludeHiddenOverdue(
                    _backendConfigurationPnDbContext.Compliances, _backendConfigurationPnDbContext, UtcNow())
                .Where(x => x.PropertyId == request.PropertyId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (request.Days > 0)
            {
                complianceList = complianceList.Where(x => x.Deadline <= DateTime.Now.AddDays(request.Days));
            }

            var theList = await complianceList.AsNoTracking()
                .OrderBy(x => x.Deadline)
                .ToListAsync().ConfigureAwait(false);

            // #1382 — calendar tasks store the occurrence date as Deadline; legacy rows the period end.
            var planningIds = theList.Select(x => x.PlanningId).Distinct().ToList();
            var calendarPlanningIds = await ComplianceDisplayDeadline
                .LoadCalendarPlanningIdsAsync(_backendConfigurationPnDbContext, planningIds)
                .ConfigureAwait(false);

            // #1413 — the names are resolved for the whole list at once. Neither translation
            // table is unique on (owner, language), and duplicate live rows exist, so a per-row
            // SingleOrDefault threw "Sequence contains more than one element". The lowest-Id
            // live translation wins.
            var planningNames = (await _itemsPlanningPnDbContext.PlanningNameTranslation
                    .AsNoTracking()
                    .Where(x => planningIds.Contains(x.PlanningId)
                                && x.LanguageId == language.Id
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new { x.Id, x.PlanningId, x.Name })
                    .ToListAsync().ConfigureAwait(false))
                .GroupBy(x => x.PlanningId)
                .ToDictionary(g => g.Key, g => g.MinBy(x => x.Id)!.Name);

            var areaIds = theList.Select(x => x.AreaId).Distinct().ToList();
            var areaNames = (await _backendConfigurationPnDbContext.AreaTranslations
                    .AsNoTracking()
                    .Where(x => areaIds.Contains(x.AreaId)
                                && x.LanguageId == language.Id
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new { x.Id, x.AreaId, x.Name })
                    .ToListAsync().ConfigureAwait(false))
                .GroupBy(x => x.AreaId)
                .ToDictionary(g => g.Key, g => g.MinBy(x => x.Id)!.Name);

            var siteIdsByPlanning = (await _itemsPlanningPnDbContext.PlanningSites
                    .AsNoTracking()
                    .Where(x => planningIds.Contains(x.PlanningId)
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new { x.PlanningId, x.SiteId })
                    .ToListAsync().ConfigureAwait(false))
                .GroupBy(x => x.PlanningId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.SiteId).ToHashSet());

            var siteIds = siteIdsByPlanning.Values.SelectMany(x => x).Distinct().ToList();
            var sites = await sdkDbContext.Sites
                .AsNoTracking()
                .Where(x => siteIds.Contains(x.Id))
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.Name })
                .ToListAsync().ConfigureAwait(false);

            foreach (var compliance in theList)
            {
                if (!planningNames.TryGetValue(compliance.PlanningId, out var itemName)
                    || !areaNames.TryGetValue(compliance.AreaId, out var controlArea))
                {
                    continue;
                }

                var planningSiteIds = siteIdsByPlanning.GetValueOrDefault(compliance.PlanningId);
                var responsible = planningSiteIds == null
                    ? new List<KeyValuePair<int, string>>()
                    : sites.Where(site => planningSiteIds.Contains(site.Id))
                        .Select(site => new KeyValuePair<int, string>(site.Id, site.Name))
                        .ToList();

                result.Entities.Add(new CompliancesModel
                {
                    CaseId = compliance.MicrotingSdkCaseId,
                    CreatedAt = compliance.CreatedAt,
                    Deadline = ComplianceDisplayDeadline.For(
                        compliance.Deadline, calendarPlanningIds.Contains(compliance.PlanningId)),
                    ComplianceDeadline = compliance.Deadline,
                    ComplianceTypeId = null,
                    ControlArea = controlArea,
                    EformId = compliance.MicrotingSdkeFormId,
                    Id = compliance.Id,
                    ItemName = itemName,
                    PlanningId = compliance.PlanningId,
                    Responsible = responsible
                });
            }

            return new OperationDataResult<Paged<CompliancesModel>>(true, result);
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationDataResult<Paged<CompliancesModel>>(false,
                _localizationService.GetString("ErrorWhileObtainingTasks"));
        }
    }

    public async Task<OperationDataResult<int>> ComplianceStatus(int propertyId)
    {
        await CatchUpPastOccurrencesAsync([propertyId]);
        var compliance = await Index(new CompliancesRequestModel
        {
            PropertyId = propertyId
        }).ConfigureAwait(false);

        if (!compliance.Success)
        {
            return new OperationDataResult<int>(false, compliance.Message);
        }

        return new OperationDataResult<int>(true, compliance.Model.Entities.Count == 0 ? 0 : 1);
    }

    public async Task<OperationDataResult<ReplyElement>> Read(int id)
    {
        try
        {
            var core = await _coreHelper.GetCore().ConfigureAwait(false);
            // var sdkDbContext = core.DbContextHelper.GetDbContext();
            // var caseDto = await sdkDbContext.Cases.SingleOrDefaultAsync(x => x.Id == id);
            // if (caseDto == null)
            // {
            // return new OperationDataResult<ReplyElement>(false, _localizationService.GetString("CaseNotFound"));
            // }
            var language = await _userService.GetCurrentUserLanguage().ConfigureAwait(false);
            var theCase = await core.CaseRead(id, language).ConfigureAwait(false);
            // theCase.Id = id;

            return !theCase.Equals(null)
                ? new OperationDataResult<ReplyElement>(true, theCase)
                : new OperationDataResult<ReplyElement>(false);
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationDataResult<ReplyElement>(false, ex.Message);
        }
    }

    public async Task<OperationResult> Update(ReplyRequest model, string source = null)
    {
        var checkListValueList = new List<string>();
        var fieldValueList = new List<string>();
        var core = await _coreHelper.GetCore().ConfigureAwait(false);
        var language = await _userService.GetCurrentUserLanguage().ConfigureAwait(false);
        var currentUser = await _userService.GetCurrentUserAsync().ConfigureAwait(false);
        try
        {
            model.ElementList.ForEach(element =>
            {
                checkListValueList.AddRange(CaseUpdateHelper.GetCheckList(element));
                fieldValueList.AddRange(CaseUpdateHelper.GetFieldList(element));
            });
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationResult(false, $"{_localizationService.GetString("CaseCouldNotBeUpdated")} Exception: {ex.Message}");
        }

        try
        {
            // #1157 pre-flight validation. This method used to soft-delete the
            // Compliance and complete the SDK case BEFORE it had finished validating,
            // with no transaction and no compensation, so every late rejection below
            // left an unrecoverable partial write: the occurrence vanished from the
            // calendar and the compliance list while nothing was ever completed, and a
            // retry could not repair it. Everything the completion needs is therefore
            // resolved and checked FIRST. The first irreversible write is the
            // compliance.Delete() below the "pre-flight complete" line; nothing above it
            // mutates. No write moved relative to another write: the order
            // (compliance.Delete, core.CaseUpdate, foundCase.Update, the items-planning
            // promotion, the property recompute, the retraction) is unchanged. A READ did
            // cross a write, though: the PlanningCaseSite lookup now runs here in the
            // pre-flight, before core.CaseUpdate and before the CaseUpdateDelegate
            // invocation loop, where it used to run after both - and that same tracked
            // entity is mutated and saved further down. Inert today: no
            // CaseUpdateDelegate subscriber is registered anywhere in the workspace (the
            // only registrations are commented out, e.g.
            // ItemsPlanning.Pn/EformItemsPlanningPlugin.cs:113), and core.CaseUpdate
            // writes only SDK tables. A future subscriber must not write PlanningCaseSites
            // through a different DbContext - this method's tracked snapshot would then be
            // saved back over the delegate's changes, a silent lost update.
            //
            // #1157 option 3, defence in depth: the WorkflowState filter on the
            // Compliance lookup. Without it a retry after an earlier partial failure
            // re-found the already-soft-deleted row, re-ran the whole cascade against it
            // and reported success over an occurrence that no longer exists. With it the
            // retry fails fast and distinguishably instead.
            var compliance = await _backendConfigurationPnDbContext.Compliances
                .SingleOrDefaultAsync(x => x.Id == model.ExtraId
                                           && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (compliance == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: no live Compliance {model.ExtraId} (never existed, or already soft-deleted by an earlier completion) - nothing was mutated");
                return new OperationResult(false, $"{_localizationService.GetString("CaseCouldNotBeUpdated")}");
            }

            // #1300: a compliance page (the legacy /compliances table and the task tracker
            // reach this endpoint through the compliance case page) may not complete a task
            // dated after today. Only an explicit compliance-page source adds this check.
            if (ComplianceFutureTaskGuard.IsCompliancePageSource(source)
                && await IsFutureTaskAsync(compliance).ConfigureAwait(false))
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: compliance {compliance.Id} (deadline {compliance.Deadline:yyyy-MM-dd}) is a future task and cannot be completed from a compliance page - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("FutureTaskCannotBeCompleted"));
            }

            var sdkDbContext = core.DbContextHelper.GetDbContext();

            // Existence check only. The tracked instance that actually gets mutated is
            // re-read further down, AFTER core.CaseUpdate/CaseUpdateFieldValues have
            // written to the row, so the completion still operates on post-update state
            // exactly as it did before this hoist.
            var sdkCaseExists = await sdkDbContext.Cases
                .AsNoTracking()
                .AnyAsync(x => x.Id == model.Id)
                .ConfigureAwait(false);
            if (!sdkCaseExists)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: no SDK Case {model.Id} (complianceId: {compliance.Id}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }

            // Resolve the occurrence by its SDK case id — the only per-occurrence
            // key. The previous CreatedAt.Date == Compliance.StartDate.Date
            // heuristic assumed a planning deploys at most one occurrence per day;
            // back-filled past series break that (every back-filled
            // PlanningCaseSite.CreatedAt and Compliance.StartDate collapse to the
            // day the backfill ran), so it kept returning the same sibling row and
            // only the first completed occurrence ever reached Status 100.
            // Matches the mobile path (EventsGrpcService.cs:1703-1707) and the
            // scheduler path (eFormCompletedHandler.cs:62-63).
            // model.Id is the SDK case id the existence check above just confirmed, and
            // is by construction the id the re-read foundCase carries, so this is the
            // same selector it used to run with foundCase.Id.
            var planningCaseSite = await _itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x => x.MicrotingSdkCaseId == model.Id).ConfigureAwait(false);
            if (planningCaseSite == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: no PlanningCaseSite found for MicrotingSdkCaseId {model.Id} (complianceId: {compliance.Id}, planningId: {compliance.PlanningId}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }
            // #1218: cross-check that the occurrence reached via the SDK case id really
            // belongs to the planning the quoted Compliance is on. The SDK case comes from
            // model.Id and `compliance` from model.ExtraId — both client-supplied, and
            // nothing else pairs them, so without this a request quoting one property's
            // compliance id together with another property's case id promotes the
            // unrelated property's occurrence.
            // Deliberately AFTER the lookup, not folded back into its predicate:
            // MicrotingSdkCaseId must stay the SOLE selector (#1158 — adding
            // PlanningId back into the Where would re-introduce a second selector and
            // report a genuine mismatch as the indistinguishable "no occurrence found"
            // instead of as a mismatch).
            if (planningCaseSite.PlanningId != compliance.PlanningId)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: PlanningCaseSite {planningCaseSite.Id} (planningId: {planningCaseSite.PlanningId}) resolved from MicrotingSdkCaseId {model.Id} does not belong to compliance {compliance.Id} (planningId: {compliance.PlanningId}) - rejecting mismatched case/compliance pair, nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseDoesNotBelongToCompliance"));
            }

            // #1157: the completing worker's SDK Site is resolved HERE, in the pre-flight,
            // not beside its first use inside the mutation block. model.SiteId is
            // client-supplied and nothing above validates it, so an unknown - or
            // soft-deleted - site was discovered only at the `site.Name` dereference
            // below, i.e. AFTER compliance.Delete, core.CaseUpdate and foundCase.Update
            // had all committed; the NullReferenceException was then swallowed by the
            // outer catch into a generic CaseCouldNotBeUpdated. That was the last routine
            // failure mode still leaving the partial write #1157 is about.
            var site = await sdkDbContext.Sites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.Id == model.SiteId).ConfigureAwait(false);
            if (site == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Update: no live SDK Site {model.SiteId} (complianceId: {compliance.Id}, caseId: {model.Id}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("SiteNotFound"));
            }

            // ---- pre-flight complete; everything below this line mutates ----

            await compliance.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);

            await core.CaseUpdate(model.Id, fieldValueList, checkListValueList).ConfigureAwait(false);
            await core.CaseUpdateFieldValues(model.Id, language).ConfigureAwait(false);

            var foundCase = await sdkDbContext.Cases
                .Where(x => x.Id == model.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);

            // Only reachable if the case was hard-deleted between the pre-flight check
            // and this re-read. Kept as a guard so the promotion below cannot dereference
            // null; it is the one exit that can still leave the partial write #1157 is
            // about, and it is a race, not a routine outcome.
            if (foundCase != null)
            {
                // Preserve the caller-supplied time-of-day so calendar
                // event.start (Deadline day + CalendarConfiguration.StartHour)
                // survives the round-trip. Existing consumers (task-tracker,
                // compliance-list) keep submitting their previous values —
                // task-tracker uses `task.deadlineTask.toISOString()` and
                // Compliance.Deadline is stored as midnight UTC, so their
                // observable behaviour is unchanged. SpecifyKind re-tags
                // without shifting (model.DoneAt arrives as Unspecified-kind
                // from the JSON binder).
                var newDoneAt = DateTime.SpecifyKind(model.DoneAt, DateTimeKind.Utc);
                foundCase.DoneAtUserModifiable = newDoneAt;
                foundCase.DoneAt = newDoneAt;

                // if (site != null)
                // {
                //     foundCase.SiteId = site.Id;
                // }
                // else
                // {
                //     await core.SiteCreate($"{currentUser.FirstName} {currentUser.LastName}", currentUser.FirstName, currentUser.LastName,
                //         null, "da");
                //     site = await sdkDbContext.Sites
                //         .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                //         .FirstOrDefaultAsync(x => x.Name == $"{currentUser.FirstName} {currentUser.LastName}");
                //     foundCase.SiteId = site.Id;
                // }

                foundCase.SiteId = model.SiteId;
                foundCase.Status = 100;
                foundCase.WorkflowState = Constants.WorkflowStates.Created;
                await foundCase.Update(sdkDbContext).ConfigureAwait(false);

                if (CaseUpdateDelegates.CaseUpdateDelegate != null)
                {
                    var invocationList = CaseUpdateDelegates.CaseUpdateDelegate
                        .GetInvocationList();
                    foreach (var func in invocationList)
                    {
                        func.DynamicInvoke(model.Id);
                    }
                }
                // if (compliance.PlanningCaseSiteId != 0)
                // {
                //     var planningCaseSite = await _itemsPlanningPnDbContext.PlanningCaseSites
                //         .SingleOrDefaultAsync(x => x.Id == compliance.PlanningCaseSiteId).ConfigureAwait(false);
                //     if (planningCaseSite != null)
                //     {
                //         planningCaseSite.Status = 100;
                //         planningCaseSite = await SetFieldValue(planningCaseSite, foundCase.Id, language).ConfigureAwait(false);
                //
                //         planningCaseSite.MicrotingSdkCaseDoneAt = newDoneAt;
                //         planningCaseSite.MicrotingSdkCaseId = foundCase.Id;
                //         planningCaseSite.DoneByUserId = (int)foundCase.SiteId;
                //         planningCaseSite.DoneByUserName = $"{currentUser.FirstName} {currentUser.LastName}";
                //         await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                //
                //         var planningCase = await _itemsPlanningPnDbContext.PlanningCases
                //             .SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId).ConfigureAwait(false);
                //         if (planningCase.Status != 100)
                //         {
                //             planningCase.Status = 100;
                //             planningCase.MicrotingSdkCaseDoneAt = newDoneAt;
                //             planningCase.MicrotingSdkCaseId = foundCase.Id;
                //             planningCase.DoneByUserId = (int)foundCase.SiteId;
                //             planningCase.DoneByUserName = planningCaseSite.DoneByUserName;
                //             planningCase.WorkflowState = Constants.WorkflowStates.Processed;
                //
                //             planningCase = await SetFieldValue(planningCase, foundCase.Id, language).ConfigureAwait(false);
                //             await planningCase.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                //         }
                //
                //         planningCaseSite.PlanningCaseId = planningCase.Id;
                //         await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                //     }
                // }
                // else
                // {
                planningCaseSite.Status = 100;
                planningCaseSite = await SetFieldValue(planningCaseSite, foundCase.Id, language).ConfigureAwait(false);

                planningCaseSite.MicrotingSdkCaseId = foundCase.Id;
                planningCaseSite.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                planningCaseSite.DoneByUserId = (int)foundCase.SiteId;
                planningCaseSite.DoneByUserName = site.Name;
                await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);

                var planningCase = await _itemsPlanningPnDbContext.PlanningCases
                    .SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId).ConfigureAwait(false);
                if (planningCase.Status != 100)
                {
                    planningCase.Status = 100;
                    planningCase.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                    planningCase.MicrotingSdkCaseId = foundCase.Id;
                    planningCase.DoneByUserId = (int)foundCase.SiteId;
                    planningCase.DoneByUserName = planningCaseSite.DoneByUserName;
                    planningCase.WorkflowState = Constants.WorkflowStates.Processed;

                    planningCase = await SetFieldValue(planningCase, foundCase.Id, language).ConfigureAwait(false);
                    await planningCase.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                }
                planningCaseSite.PlanningCaseId = planningCase.Id;
                await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                // }
            }
            else
            {
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }

            var property = await _backendConfigurationPnDbContext.Properties.SingleAsync(x => x.Id == compliance.PropertyId).ConfigureAwait(false);

            if (HiddenOverdueRule.ExcludeNeverOverdue(_backendConfigurationPnDbContext.Compliances.AsNoTracking(), _backendConfigurationPnDbContext, DateTime.UtcNow).Any(x =>
                    x.Deadline < DateTime.UtcNow && x.PropertyId == property.Id &&
                    x.WorkflowState != Constants.WorkflowStates.Removed))
            {
                property.ComplianceStatus = 2;
                property.ComplianceStatusThirty = 2;
                await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
            }
            else
            {
                if (!_backendConfigurationPnDbContext.Compliances.AsNoTracking().Any(x =>
                        x.Deadline < DateTime.UtcNow.AddDays(30) && x.PropertyId == property.Id &&
                        x.WorkflowState != Constants.WorkflowStates.Removed))
                {
                    property.ComplianceStatusThirty = 0;
                    await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
                }

                if (!HiddenOverdueRule.ExcludeNeverOverdue(_backendConfigurationPnDbContext.Compliances.AsNoTracking(), _backendConfigurationPnDbContext, DateTime.UtcNow).Any(x =>
                        x.Deadline < DateTime.UtcNow && x.PropertyId == property.Id &&
                        x.WorkflowState != Constants.WorkflowStates.Removed))
                {
                    property.ComplianceStatus = 0;
                    await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
                }
            }
            
            try
            {
                if (foundCase.MicrotingUid != null)
                {
                    await core.CaseDelete((int)foundCase.MicrotingUid).ConfigureAwait(false);
                }
                else
                {
                    var checkListSite = await sdkDbContext.CheckListSites
                        .AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Id == model.Id)
                        .ConfigureAwait(false);
                    if (checkListSite != null)
                    {
                        await core.CaseDelete(checkListSite.MicrotingUid).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.LogException(ex.Message);
                Log.LogException(ex.StackTrace);
            }

            return new OperationResult(true, _localizationService.GetString("CaseHasBeenUpdated"));
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationResult(false, _localizationService.GetString("CaseCouldNotBeUpdated") + $" Exception: {ex.Message}");
        }
    }

    // Calendar-specific variant of Update: identical behaviour except the
    // device retraction (core.CaseDelete) is resolved synchronously but
    // executed fire-and-forget, since it is an external platform call that
    // can block for minutes in dev. Retraction was already best-effort in
    // Update (failures are swallowed), so this changes latency, not
    // guarantees.
    public async Task<OperationResult> UpdateFromCalendar(ReplyRequest model, string source = null)
    {
        var checkListValueList = new List<string>();
        var fieldValueList = new List<string>();
        var core = await _coreHelper.GetCore().ConfigureAwait(false);
        var language = await _userService.GetCurrentUserLanguage().ConfigureAwait(false);
        var currentUser = await _userService.GetCurrentUserAsync().ConfigureAwait(false);
        try
        {
            model.ElementList.ForEach(element =>
            {
                checkListValueList.AddRange(CaseUpdateHelper.GetCheckList(element));
                fieldValueList.AddRange(CaseUpdateHelper.GetFieldList(element));
            });
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationResult(false, $"{_localizationService.GetString("CaseCouldNotBeUpdated")} Exception: {ex.Message}");
        }

        try
        {
            // #1157 pre-flight validation. This method used to soft-delete the
            // Compliance and complete the SDK case BEFORE it had finished validating,
            // with no transaction and no compensation, so every late rejection below
            // left an unrecoverable partial write: the occurrence vanished from the
            // calendar and the compliance list while nothing was ever completed, and a
            // retry could not repair it. Everything the completion needs is therefore
            // resolved and checked FIRST. The first irreversible write is the
            // compliance.Delete() below the "pre-flight complete" line; nothing above it
            // mutates. No write moved relative to another write: the order
            // (compliance.Delete, core.CaseUpdate, foundCase.Update, the items-planning
            // promotion, the property recompute, the retraction) is unchanged. A READ did
            // cross a write, though: the PlanningCaseSite lookup now runs here in the
            // pre-flight, before core.CaseUpdate and before the CaseUpdateDelegate
            // invocation loop, where it used to run after both - and that same tracked
            // entity is mutated and saved further down. Inert today: no
            // CaseUpdateDelegate subscriber is registered anywhere in the workspace (the
            // only registrations are commented out, e.g.
            // ItemsPlanning.Pn/EformItemsPlanningPlugin.cs:113), and core.CaseUpdate
            // writes only SDK tables. A future subscriber must not write PlanningCaseSites
            // through a different DbContext - this method's tracked snapshot would then be
            // saved back over the delegate's changes, a silent lost update.
            //
            // #1157 option 3, defence in depth: the WorkflowState filter on the
            // Compliance lookup. Without it a retry after an earlier partial failure
            // re-found the already-soft-deleted row, re-ran the whole cascade against it
            // and reported success over an occurrence that no longer exists. With it the
            // retry fails fast and distinguishably instead.
            var compliance = await _backendConfigurationPnDbContext.Compliances
                .SingleOrDefaultAsync(x => x.Id == model.ExtraId
                                           && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (compliance == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: no live Compliance {model.ExtraId} (never existed, or already soft-deleted by an earlier completion) - nothing was mutated");
                return new OperationResult(false, $"{_localizationService.GetString("CaseCouldNotBeUpdated")}");
            }

            // #1300: Detaljer shares this endpoint with the calendar, which completes
            // future occurrences EARLY on purpose. So the future-date block runs only when
            // the caller says it is a compliance page; without the flag this method behaves
            // exactly as before. The flag only ever adds this check.
            if (ComplianceFutureTaskGuard.IsCompliancePageSource(source)
                && await IsFutureTaskAsync(compliance).ConfigureAwait(false))
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: compliance {compliance.Id} (deadline {compliance.Deadline:yyyy-MM-dd}) is a future task and cannot be completed from a compliance page - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("FutureTaskCannotBeCompleted"));
            }

            var sdkDbContext = core.DbContextHelper.GetDbContext();

            // Existence check only. The tracked instance that actually gets mutated is
            // re-read further down, AFTER core.CaseUpdate/CaseUpdateFieldValues have
            // written to the row, so the completion still operates on post-update state
            // exactly as it did before this hoist.
            var sdkCaseExists = await sdkDbContext.Cases
                .AsNoTracking()
                .AnyAsync(x => x.Id == model.Id)
                .ConfigureAwait(false);
            if (!sdkCaseExists)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: no SDK Case {model.Id} (complianceId: {compliance.Id}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }

            // Resolve the occurrence by its SDK case id — the only per-occurrence
            // key. The previous CreatedAt.Date == Compliance.StartDate.Date
            // heuristic assumed a planning deploys at most one occurrence per day;
            // back-filled past series break that (every back-filled
            // PlanningCaseSite.CreatedAt and Compliance.StartDate collapse to the
            // day the backfill ran), so it kept returning the same sibling row and
            // only the first completed occurrence ever reached Status 100.
            // Matches the mobile path (EventsGrpcService.cs:1703-1707) and the
            // scheduler path (eFormCompletedHandler.cs:62-63).
            // model.Id is the SDK case id the existence check above just confirmed, and
            // is by construction the id the re-read foundCase carries, so this is the
            // same selector it used to run with foundCase.Id.
            var planningCaseSite = await _itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x => x.MicrotingSdkCaseId == model.Id).ConfigureAwait(false);
            if (planningCaseSite == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: no PlanningCaseSite found for MicrotingSdkCaseId {model.Id} (complianceId: {compliance.Id}, planningId: {compliance.PlanningId}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }
            // #1218: cross-check that the occurrence reached via the SDK case id really
            // belongs to the planning the quoted Compliance is on. The SDK case comes from
            // model.Id and `compliance` from model.ExtraId — both client-supplied, and
            // nothing else pairs them, so without this a request quoting one property's
            // compliance id together with another property's case id promotes the
            // unrelated property's occurrence.
            // Deliberately AFTER the lookup, not folded back into its predicate:
            // MicrotingSdkCaseId must stay the SOLE selector (#1158 — adding
            // PlanningId back into the Where would re-introduce a second selector and
            // report a genuine mismatch as the indistinguishable "no occurrence found"
            // instead of as a mismatch).
            if (planningCaseSite.PlanningId != compliance.PlanningId)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: PlanningCaseSite {planningCaseSite.Id} (planningId: {planningCaseSite.PlanningId}) resolved from MicrotingSdkCaseId {model.Id} does not belong to compliance {compliance.Id} (planningId: {compliance.PlanningId}) - rejecting mismatched case/compliance pair, nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("CaseDoesNotBelongToCompliance"));
            }

            // #1157: the completing worker's SDK Site is resolved HERE, in the pre-flight,
            // not beside its first use inside the mutation block. model.SiteId is
            // client-supplied and nothing above validates it, so an unknown - or
            // soft-deleted - site was discovered only at the `site.Name` dereference
            // below, i.e. AFTER compliance.Delete, core.CaseUpdate and foundCase.Update
            // had all committed; the NullReferenceException was then swallowed by the
            // outer catch into a generic CaseCouldNotBeUpdated. That was the last routine
            // failure mode still leaving the partial write #1157 is about.
            var site = await sdkDbContext.Sites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync(x => x.Id == model.SiteId).ConfigureAwait(false);
            if (site == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.UpdateFromCalendar: no live SDK Site {model.SiteId} (complianceId: {compliance.Id}, caseId: {model.Id}) - nothing was mutated");
                return new OperationResult(false, _localizationService.GetString("SiteNotFound"));
            }

            // ---- pre-flight complete; everything below this line mutates ----

            await compliance.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);

            await core.CaseUpdate(model.Id, fieldValueList, checkListValueList).ConfigureAwait(false);
            await core.CaseUpdateFieldValues(model.Id, language).ConfigureAwait(false);

            var foundCase = await sdkDbContext.Cases
                .Where(x => x.Id == model.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);

            // Only reachable if the case was hard-deleted between the pre-flight check
            // and this re-read. Kept as a guard so the promotion below cannot dereference
            // null; it is the one exit that can still leave the partial write #1157 is
            // about, and it is a race, not a routine outcome.
            if (foundCase != null)
            {
                // Preserve the caller-supplied time-of-day so calendar
                // event.start (Deadline day + CalendarConfiguration.StartHour)
                // survives the round-trip. Existing consumers (task-tracker,
                // compliance-list) keep submitting their previous values —
                // task-tracker uses `task.deadlineTask.toISOString()` and
                // Compliance.Deadline is stored as midnight UTC, so their
                // observable behaviour is unchanged. SpecifyKind re-tags
                // without shifting (model.DoneAt arrives as Unspecified-kind
                // from the JSON binder).
                var newDoneAt = DateTime.SpecifyKind(model.DoneAt, DateTimeKind.Utc);
                foundCase.DoneAtUserModifiable = newDoneAt;
                foundCase.DoneAt = newDoneAt;

                foundCase.SiteId = model.SiteId;
                foundCase.Status = 100;
                foundCase.WorkflowState = Constants.WorkflowStates.Created;
                await foundCase.Update(sdkDbContext).ConfigureAwait(false);

                if (CaseUpdateDelegates.CaseUpdateDelegate != null)
                {
                    var invocationList = CaseUpdateDelegates.CaseUpdateDelegate
                        .GetInvocationList();
                    foreach (var func in invocationList)
                    {
                        func.DynamicInvoke(model.Id);
                    }
                }
                planningCaseSite.Status = 100;
                planningCaseSite = await SetFieldValue(planningCaseSite, foundCase.Id, language).ConfigureAwait(false);

                planningCaseSite.MicrotingSdkCaseId = foundCase.Id;
                planningCaseSite.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                planningCaseSite.DoneByUserId = (int)foundCase.SiteId;
                planningCaseSite.DoneByUserName = site.Name;
                await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);

                var planningCase = await _itemsPlanningPnDbContext.PlanningCases
                    .SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId).ConfigureAwait(false);
                if (planningCase.Status != 100)
                {
                    planningCase.Status = 100;
                    planningCase.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                    planningCase.MicrotingSdkCaseId = foundCase.Id;
                    planningCase.DoneByUserId = (int)foundCase.SiteId;
                    planningCase.DoneByUserName = planningCaseSite.DoneByUserName;
                    planningCase.WorkflowState = Constants.WorkflowStates.Processed;

                    planningCase = await SetFieldValue(planningCase, foundCase.Id, language).ConfigureAwait(false);
                    await planningCase.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                }
                planningCaseSite.PlanningCaseId = planningCase.Id;
                await planningCaseSite.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
            }
            else
            {
                return new OperationResult(false, _localizationService.GetString("CaseNotFound"));
            }

            var property = await _backendConfigurationPnDbContext.Properties.SingleAsync(x => x.Id == compliance.PropertyId).ConfigureAwait(false);

            if (HiddenOverdueRule.ExcludeNeverOverdue(_backendConfigurationPnDbContext.Compliances.AsNoTracking(), _backendConfigurationPnDbContext, DateTime.UtcNow).Any(x =>
                    x.Deadline < DateTime.UtcNow && x.PropertyId == property.Id &&
                    x.WorkflowState != Constants.WorkflowStates.Removed))
            {
                property.ComplianceStatus = 2;
                property.ComplianceStatusThirty = 2;
                await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
            }
            else
            {
                if (!_backendConfigurationPnDbContext.Compliances.AsNoTracking().Any(x =>
                        x.Deadline < DateTime.UtcNow.AddDays(30) && x.PropertyId == property.Id &&
                        x.WorkflowState != Constants.WorkflowStates.Removed))
                {
                    property.ComplianceStatusThirty = 0;
                    await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
                }

                if (!HiddenOverdueRule.ExcludeNeverOverdue(_backendConfigurationPnDbContext.Compliances.AsNoTracking(), _backendConfigurationPnDbContext, DateTime.UtcNow).Any(x =>
                        x.Deadline < DateTime.UtcNow && x.PropertyId == property.Id &&
                        x.WorkflowState != Constants.WorkflowStates.Removed))
                {
                    property.ComplianceStatus = 0;
                    await property.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
                }
            }

            // Resolve the uid to retract BEFORE returning; the actual CaseDelete is an
            // external platform call that can block for minutes (dev) — run it
            // fire-and-forget. Retraction is best-effort today as well (the shared
            // Update swallows its failures), so guarantees are unchanged.
            int? microtingUidToRetract = foundCase.MicrotingUid;
            if (microtingUidToRetract == null)
            {
                var checkListSite = await sdkDbContext.CheckListSites
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == model.Id)
                    .ConfigureAwait(false);
                microtingUidToRetract = checkListSite?.MicrotingUid;
            }
            if (microtingUidToRetract != null)
            {
                var uidToRetract = (int)microtingUidToRetract;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var retractionCore = await _coreHelper.GetCore().ConfigureAwait(false);
                        await retractionCore.CaseDelete(uidToRetract).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.LogException(ex.Message);
                        Log.LogException(ex.StackTrace);
                    }
                });
            }

            return new OperationResult(true, _localizationService.GetString("CaseHasBeenUpdated"));
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationResult(false, _localizationService.GetString("CaseCouldNotBeUpdated") + $" Exception: {ex.Message}");
        }
    }

    /// <summary>
    /// <c>DELETE api/backend-configuration-pn/compliances/delete/{id}</c> — shared by the
    /// compliance report (Rapport/Detaljer), the standalone <c>/compliances</c> table and
    /// task-tracker.
    ///
    /// <para><b>Not-done occurrence</b> (no SDK case, or a case that is not
    /// <c>Status == 100</c>): soft-deletes the Compliance row, exactly as before #1290 —
    /// except that a row which is ALREADY removed is now reported as a failure
    /// (<c>ComplianceLogAlreadyDeleted</c>) instead of a success that wrote nothing, and
    /// (#1300) a row whose effective task date is after today's Copenhagen date is refused
    /// with <c>FutureTaskCannotBeDeleted</c>.</para>
    ///
    /// <para><b>Completed occurrence</b> (#1290 — "Slet log" on a completed log used to be a
    /// silent no-op: completion had already soft-deleted the Compliance, so
    /// <c>compliance.Delete</c> found no change to save and success was still returned).
    /// Deleting a completed log is irreversible and removes it everywhere:</para>
    /// <list type="number">
    ///   <item><description>the SDK case (answers and photos) is set Removed —
    ///     <c>core.CaseDeleteResult</c> locally, plus a best-effort, fire-and-forget
    ///     <c>core.CaseDelete</c> on the platform when the case was still live;</description></item>
    ///   <item><description>the matching live <c>PlanningCaseSite</c> is soft-deleted and its
    ///     <c>PlanningCase</c> is retracted only when no live sibling remains (mirrors
    ///     <c>CalendarAssignmentReconciliationService.RetractSiteForOccurrenceAsync</c>);</description></item>
    ///   <item><description>an <c>IsDeleted</c> <c>CalendarOccurrenceException</c> is
    ///     upserted for (the planning's lowest-Id live AreaRulePlanning, Deadline date) — this
    ///     is THE marker that hides the log from Rapport, Detaljer and Oversigt (see
    ///     <c>BackendConfigurationComplianceReportService.BuildCandidateSet</c>) and from the
    ///     calendar.</description></item>
    /// </list>
    ///
    /// <para><b>Why the exception row is the marker, and neither of the two obvious
    /// candidates:</b></para>
    /// <list type="bullet">
    ///   <item><description>NOT the SDK case's WorkflowState: every web/calendar/gRPC
    ///     completion ends with <c>core.CaseDelete</c> on the COMPLETED case itself (device
    ///     retraction), which sets it Removed. "SDK case Removed" therefore describes most
    ///     legitimately completed logs, and filtering on it would hide them.</description></item>
    ///   <item><description>NOT the PlanningCaseSite's WorkflowState: deleting a property
    ///     (<c>BackendConfigurationPropertiesService.Delete</c>) and unassigning an area from a
    ///     property (<c>BackendConfigurationPropertyAreasServiceHelper</c>) soft-delete every
    ///     PlanningCaseSite of the planning, completed ones included, while the Compliance
    ///     rows — and so the completed history in the reports — stay.</description></item>
    /// </list>
    /// <para>The exception row is keyed per occurrence (unique (AreaRulePlanningId,
    /// OriginalDate); Compliances are unique on (PlanningId, Deadline)), is already the
    /// calendar's own "this occurrence was deleted" mechanism, and none of those paths write
    /// it. Consequence: a completed log whose planning has NO live AreaRulePlanning cannot
    /// be marked — the report's exception lookup only consults live ARPs — so it is refused
    /// with <c>ComplianceLogCannotBeDeleted</c> rather than half-deleted.</para>
    ///
    /// <para>The marker is durable: every series-level exception purge in
    /// <c>BackendConfigurationCalendarService</c> (UpdateTask "all" / thisAndFollowing,
    /// MoveTask, ResizeTask, DeleteTask thisAndFollowing, DeleteEntireSeries) skips
    /// <c>IsDeleted</c> exceptions that sit on a completed Compliance's date — see
    /// <c>ExcludeDeletedCompletedLogMarkers</c> — so an edit of the series never
    /// resurrects a deleted log.</para>
    ///
    /// <para>"Already deleted" (<c>ComplianceLogAlreadyDeleted</c>) for a completed log means
    /// the live exception row for its occurrence is already <c>IsDeleted</c>.</para>
    /// </summary>
    public async Task<OperationResult> Delete(int id)
    {
        try
        {
            var compliance = await _backendConfigurationPnDbContext.Compliances
                .FirstOrDefaultAsync(x => x.Id == id).ConfigureAwait(false);
            if (compliance == null)
            {
                return new OperationResult(false, _localizationService.GetString("ComplianceNotFound"));
            }

            Case sdkCase = null;
            eFormCore.Core core = null;
            if (compliance.MicrotingSdkCaseId > 0)
            {
                core = await _coreHelper.GetCore().ConfigureAwait(false);
                await using var sdkDbContext = core.DbContextHelper.GetDbContext();
                sdkCase = await sdkDbContext.Cases
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == compliance.MicrotingSdkCaseId).ConfigureAwait(false);
                if (sdkCase is not { Status: 100 }
                    && compliance.WorkflowState == Constants.WorkflowStates.Removed)
                {
                    // #1371 — completed by another assigned worker: the report lists the
                    // log by that worker's case, so deleting the log deletes that case.
                    var completedSiblings = await CompletedSiblingCases.FindAsync(
                        _itemsPlanningPnDbContext, sdkDbContext, [compliance.MicrotingSdkCaseId]).ConfigureAwait(false);
                    sdkCase = completedSiblings.GetValueOrDefault(compliance.MicrotingSdkCaseId, sdkCase);
                }
            }

            // The SAME done-ness the compliance report uses (IsDone in BuildCandidateSet).
            var completed = sdkCase is { Status: 100 };

            if (!completed)
            {
                // Status quo for a not-done occurrence, minus the false success.
                if (compliance.WorkflowState == Constants.WorkflowStates.Removed)
                {
                    return new OperationResult(false,
                        _localizationService.GetString("ComplianceLogAlreadyDeleted"));
                }

                // #1300: a task dated after today (Copenhagen date) that is not completed
                // cannot be deleted. Completed future rows (e.g. completed early from the
                // calendar) fall through to the completed branch below and stay deletable.
                if (await IsFutureTaskAsync(compliance).ConfigureAwait(false))
                {
                    return new OperationResult(false,
                        _localizationService.GetString("FutureTaskCannotBeDeleted"));
                }

                await compliance.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);
                // The withdrawn round's fields join the next open round.
                await RecalculateOpenRoundsOfPlanningAsync(compliance.PlanningId).ConfigureAwait(false);
                return new OperationResult(true, _localizationService.GetString("TaskDeletedSuccessful"));
            }

            // ---- completed occurrence ----

            // Pinned exactly as BuildCandidateSet pins row.Arp: the LOWEST-Id live ARP of
            // the planning. An exception keyed to any other ARP (or to a removed one) would
            // be ignored by the report and the log would come back.
            var arp = await _backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.ItemPlanningId == compliance.PlanningId
                            && x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (arp == null)
            {
                Log.LogException(
                    $"[ERROR] BackendConfigurationCompliancesService.Delete: completed compliance {compliance.Id} (planningId: {compliance.PlanningId}) has no live AreaRulePlanning to carry the deleted-occurrence marker - nothing was mutated");
                return new OperationResult(false,
                    _localizationService.GetString("ComplianceLogCannotBeDeleted"));
            }

            // The round's original date (field frequency); for other tasks its Deadline.
            var occurrenceDate = DateTime.SpecifyKind((compliance.OriginalDate ?? compliance.Deadline).Date,
                DateTimeKind.Utc);
            var nextDay = occurrenceDate.AddDays(1);
            // ANY WorkflowState: the unique index (AreaRulePlanningId, OriginalDate) covers
            // soft-removed rows too, so a removed row must be revived, never duplicated.
            var exception = await _backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .Where(x => x.AreaRulePlanningId == arp.Id
                            && x.OriginalDate >= occurrenceDate
                            && x.OriginalDate < nextDay)
                .OrderBy(x => x.WorkflowState == Constants.WorkflowStates.Removed ? 1 : 0)
                .ThenBy(x => x.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);

            if (exception is { IsDeleted: true }
                && exception.WorkflowState != Constants.WorkflowStates.Removed)
            {
                return new OperationResult(false,
                    _localizationService.GetString("ComplianceLogAlreadyDeleted"));
            }

            // ---- pre-flight complete; everything below this line mutates ----

            if (compliance.WorkflowState != Constants.WorkflowStates.Removed)
            {
                await compliance.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);
            }

            // 1. The SDK case (answers + photos). Resolved before the local delete so the
            //    platform retraction still knows which device case to pull.
            var caseWasLive = sdkCase.WorkflowState != Constants.WorkflowStates.Removed;
            var microtingUidToRetract = caseWasLive ? sdkCase.MicrotingUid : null;
            if (caseWasLive)
            {
                await core.CaseDeleteResult(sdkCase.Id).ConfigureAwait(false);
            }

            // 2. The items-planning bookkeeping — mirrors RetractSiteForOccurrenceAsync.
            var planningCaseSites = await _itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.MicrotingSdkCaseId == sdkCase.Id
                            && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync().ConfigureAwait(false);
            foreach (var planningCaseSite in planningCaseSites)
            {
                var planningCase = await _itemsPlanningPnDbContext.PlanningCases
                    .Where(x => x.Id == planningCaseSite.PlanningCaseId
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync().ConfigureAwait(false);

                await planningCaseSite.Delete(_itemsPlanningPnDbContext).ConfigureAwait(false);

                if (planningCase != null)
                {
                    // A shared PlanningCase with other live sites must survive.
                    var remainingLiveSites = await _itemsPlanningPnDbContext.PlanningCaseSites
                        .CountAsync(x => x.PlanningCaseId == planningCase.Id
                                         && x.WorkflowState != Constants.WorkflowStates.Removed)
                        .ConfigureAwait(false);
                    if (remainingLiveSites == 0)
                    {
                        planningCase.WorkflowState = Constants.WorkflowStates.Retracted;
                        await planningCase.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                    }
                }
            }

            // 3. The marker. Upsert on the unique (AreaRulePlanningId, OriginalDate).
            var userId = _userService.UserId;
            if (exception == null)
            {
                exception = new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.CalendarOccurrenceException
                {
                    AreaRulePlanningId = arp.Id,
                    OriginalDate = occurrenceDate,
                    IsDeleted = true,
                    CreatedByUserId = userId,
                    UpdatedByUserId = userId
                };
                await exception.Create(_backendConfigurationPnDbContext).ConfigureAwait(false);
            }
            else
            {
                exception.IsDeleted = true;
                exception.WorkflowState = Constants.WorkflowStates.Created;
                exception.UpdatedByUserId = userId;
                await exception.Update(_backendConfigurationPnDbContext).ConfigureAwait(false);
            }

            // 4. Best-effort platform retraction, fire-and-forget: CaseDelete is an external
            //    call that can block for minutes, and the local state above is already final.
            if (microtingUidToRetract != null)
            {
                var uidToRetract = (int)microtingUidToRetract;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var retractionCore = await _coreHelper.GetCore().ConfigureAwait(false);
                        await retractionCore.CaseDelete(uidToRetract).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.LogException(ex.Message);
                        Log.LogException(ex.StackTrace);
                    }
                });
            }

            // The deleted round's fields join the next open round.
            await _roundFieldsService.RecalculateOpenRoundsSafely(_backendConfigurationPnDbContext, arp,
                e => Log.LogException(
                    $"BackendConfigurationCompliancesService.Delete: could not work out the open rounds' fields again for task {arp.Id}: {e.Message}"))
                .ConfigureAwait(false);

            return new OperationResult(true, _localizationService.GetString("TaskDeletedSuccessful"));
        }
        catch (Exception ex)
        {
            Log.LogException(ex.Message);
            Log.LogException(ex.StackTrace);
            return new OperationResult(false, _localizationService.GetString("ComplianceLogCannotBeDeleted"));
        }
    }

    /// <summary>
    /// The open rounds' fields worked out again for the planning's task (the lowest-Id live one, as the report
    /// pins it). Never stops the delete: an error is logged.
    /// </summary>
    private async Task RecalculateOpenRoundsOfPlanningAsync(int planningId)
    {
        if (_roundFieldsService == null) return;
        try
        {
            var arp = await _backendConfigurationPnDbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => x.ItemPlanningId == planningId && x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (arp == null) return;
            await _roundFieldsService.RecalculateOpenRoundsSafely(_backendConfigurationPnDbContext, arp,
                    e => Log.LogException(
                        $"BackendConfigurationCompliancesService.Delete: could not work out the open rounds' fields again for task {arp.Id}: {e.Message}"))
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogException(
                $"BackendConfigurationCompliancesService.Delete: could not find the task of planning {planningId} to work out its open rounds' fields again: {e.Message}");
        }
    }

    public async Task<OperationDataResult<CompliancesStatsModel>> Stats()
    {
        await CatchUpPastOccurrencesAsync(null);
        var envTag = await _itemsPlanningPnDbContext.PlanningTags.Where(x => x.Name == "Miljøtilsyn").FirstAsync();
        // #1325 — hidden missed occurrences count nowhere, the past-due buckets included.
        var complianceList = HiddenOverdueRule.ExcludeHiddenOverdue(
            _backendConfigurationPnDbContext.Compliances, _backendConfigurationPnDbContext, UtcNow());
        var oneWeekInTheFutureCount = await complianceList.CountAsync(x => x.Deadline >= DateTime.UtcNow && x.Deadline <= DateTime.UtcNow.AddDays(7));
        var todayCount = await complianceList.CountAsync(x => x.Deadline.Date <= DateTime.UtcNow.Date && x.WorkflowState != Constants.WorkflowStates.Removed);

        var numberOfPlannedEnvironmentInspectionTagTasks = await _backendConfigurationPnDbContext.AreaRulePlannings.Join(_backendConfigurationPnDbContext.AreaRulePlanningTags,
            planning => planning.Id,
            planningTag => planningTag.AreaRulePlanningId,
            (planning, planningTag) => new { Planning = planning, PlanningTag = planningTag })
            .Where(x => x.Planning.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.Planning.Status)
            .Where(x => x.PlanningTag.ItemPlanningTagId == envTag.Id)
            .CountAsync();

        var numberOfPlannedEnvironmentInspectionTagPlanningsLast30Days = complianceList
            .Where(x => x.Deadline >= DateTime.UtcNow && x.Deadline >= DateTime.UtcNow.AddDays(-30)).ToList()
            .Where(x =>
            {
                var planningTags = _itemsPlanningPnDbContext.PlanningsTags
                    .Where(y => y.PlanningId == x.PlanningId && y.PlanningTagId == envTag.Id)
                    .ToList();
                return planningTags.Any();
            })
            .Count();

        var todayComplianceCountEnvironmentInspectionTag = await complianceList.Where(x => x.Deadline.Date <= DateTime.UtcNow.Date && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync();
        var todayCountEnvironmentInspectionTag = todayComplianceCountEnvironmentInspectionTag.Where(x =>
        {
            var planningTags = _itemsPlanningPnDbContext.PlanningsTags
                .Where(y => y.PlanningId == x.PlanningId && y.PlanningTagId == envTag.Id)
                .ToList();
            return planningTags.Any();
        }).Count();
        var oldestEnvironmentInspectionTagPlannedTask = todayComplianceCountEnvironmentInspectionTag
            .Where(x =>
            {
                var planningTags = _itemsPlanningPnDbContext.PlanningsTags
                    .Where(y => y.PlanningId == x.PlanningId && y.PlanningTagId == envTag.Id)
                    .ToList();
                return planningTags.Any();
            })
            .OrderBy(x => x.Deadline)
            .FirstOrDefault()?.Deadline;
        var oneWeekCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow && x.Deadline >= DateTime.UtcNow.AddDays(-7));
        var twoWeeksCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow.AddDays(-7) && x.Deadline >= DateTime.UtcNow.AddDays(-14));
        var oneMonthCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow.AddDays(-14) && x.Deadline >= DateTime.UtcNow.AddDays(-30));
        var twoMonthsCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow.AddDays(-30) && x.Deadline >= DateTime.UtcNow.AddDays(-60));
        var threeMonthsCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow.AddDays(-60) && x.Deadline >= DateTime.UtcNow.AddDays(-90));
        var sixMonthsCount = await complianceList.CountAsync(x => x.Deadline <= DateTime.UtcNow.AddDays(-90) && x.Deadline >= DateTime.UtcNow.AddDays(-180));
        var moreThanSixMonthsCount = await complianceList.CountAsync(x => x.Deadline < DateTime.UtcNow.AddDays(-180));

        // Ad hoc tasks: Adhoc tasks that are New, In progress or Done, plus the legacy leading WorkorderCases until the
        // tenant is migrated (AdhocLegacyMigrated). The oldest is the earliest open task of either source.
        var adhocTasks = _backendConfigurationPnDbContext.AdhocTasks
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);
        var numberOfWorkorderTasks = await adhocTasks.CountAsync(x =>
            x.Status == AdhocTaskStatus.New || x.Status == AdhocTaskStatus.InProgress || x.Status == AdhocTaskStatus.Done);
        DateTime? oldestAdHocTask = await adhocTasks
            .Where(x => x.Status == AdhocTaskStatus.New || x.Status == AdhocTaskStatus.InProgress)
            .MinAsync(x => (DateTime?)x.CreatedAt);

        if (!await AdhocSettings.IsLegacyMigratedAsync(_backendConfigurationPnDbContext))
        {
            var legacy = AdhocLegacyTasks.Leading(_backendConfigurationPnDbContext);
            numberOfWorkorderTasks += await legacy.CountAsync(x => x.CaseStatusesEnum != CaseStatusesEnum.NewTask);
            var oldestLegacy = await legacy
                .Where(x => x.CaseStatusesEnum != CaseStatusesEnum.Completed && x.CaseStatusesEnum != CaseStatusesEnum.NewTask)
                .MinAsync(x => (DateTime?)x.CreatedAt);
            if (oldestLegacy != null && (oldestAdHocTask == null || oldestLegacy < oldestAdHocTask))
            {
                oldestAdHocTask = oldestLegacy;
            }
        }

        var numberOfActiveAreaRulePlannings = _backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Status)
            .Distinct()
            .ToList()
            .Count;

        var numberOfCompletedEnvironmentInspectionTagPlanningsLast30Days = _itemsPlanningPnDbContext.PlanningCases
            .Where(x => x.Status == 100)
            .Where(x => x.MicrotingSdkCaseDoneAt >= DateTime.UtcNow.AddDays(-30))
            .ToList()
            .Where(x =>
            {
                var planningTags = _itemsPlanningPnDbContext.PlanningsTags
                    .Where(y => y.PlanningId == x.PlanningId && y.PlanningTagId == envTag.Id)
                    .ToList();
                return planningTags.Any();
            })
            .Count();

        var numberOfWorkersWithTimeRegistrationEnabled = await _timePlanningPnDbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Distinct().CountAsync();

        var numberOfFullDayPlanRegistrationsLastWeek = await _timePlanningPnDbContext.PlanRegistrations
            .Where(x => x.Start1StartedAt != null && x.Stop1StoppedAt != null)
            .Where(x => x.Date >= DateTime.UtcNow.AddDays(-7))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .CountAsync();

        var totalCount = complianceList.Count();

        var statsModel = new CompliancesStatsModel
        {
            OneWeekInTheFutureCount = oneWeekInTheFutureCount,
            TodayCount = todayCount,
            TotalCount = totalCount,
            OneWeekCount = oneWeekCount,
            TwoWeeksCount = twoWeeksCount,
            OneMonthCount = oneMonthCount,
            TwoMonthsCount = twoMonthsCount,
            ThreeMonthsCount = threeMonthsCount,
            SixMonthsCount = sixMonthsCount,
            MoreThanSixMonthsCount = moreThanSixMonthsCount,
            TodayCountEnvironmentInspectionTag = todayCountEnvironmentInspectionTag,
            DateOfOldestEnvironmentInspectionTagPlannedTask = oldestEnvironmentInspectionTagPlannedTask,
            NumberOfAdHocTasks = numberOfWorkorderTasks,
            DateOfOldestAdHocTask = oldestAdHocTask,
            NumberOfPlannedEnvironmentInspectionTagTasks = numberOfPlannedEnvironmentInspectionTagTasks,
            NumberOfPlannedTasks = numberOfActiveAreaRulePlannings,
            NumberOfCompletedEnvironmentInspectionTagPlanningsLast30Days = numberOfCompletedEnvironmentInspectionTagPlanningsLast30Days,
            NumberOfPlannedEnvironmentInspectionTagPlanningsLast30Days = numberOfPlannedEnvironmentInspectionTagPlanningsLast30Days,
            NumberOfWorkersWithTimeRegistrationEnabled = numberOfWorkersWithTimeRegistrationEnabled,
            NumberOfFullDayTimeRegistrationsLastWeek = numberOfFullDayPlanRegistrationsLastWeek
        };

        return new OperationDataResult<CompliancesStatsModel>(true, statsModel);
    }

    private async Task<PlanningCaseSite> SetFieldValue(PlanningCaseSite planningCaseSite, int caseId, Language language)
    {
        var planning = _itemsPlanningPnDbContext.Plannings
            .SingleOrDefault(x => x.Id == planningCaseSite.PlanningId);
        var caseIds = new List<int>
        {
            planningCaseSite.MicrotingSdkCaseId
        };

        var core = await _coreHelper.GetCore().ConfigureAwait(false);
        var fieldValues = await core.Advanced_FieldValueReadList(caseIds, language).ConfigureAwait(false);

        if (planning == null)
        {
            return planningCaseSite;
        }
        if (planning.NumberOfImagesEnabled)
        {
            planningCaseSite.NumberOfImages = fieldValues
                .Where(fieldValue => fieldValue.FieldType == Constants.FieldTypes.Picture)
                .Count(fieldValue => fieldValue.UploadedData != null);
        }

        return planningCaseSite;
    }

    private async Task<PlanningCase> SetFieldValue(PlanningCase planningCase, int caseId, Language language)
    {
        var core = await _coreHelper.GetCore().ConfigureAwait(false);
        var planning = await _itemsPlanningPnDbContext.Plannings
            .SingleOrDefaultAsync(x => x.Id == planningCase.PlanningId).ConfigureAwait(false);
        var caseIds = new List<int> { planningCase.MicrotingSdkCaseId };
        var fieldValues = await core.Advanced_FieldValueReadList(caseIds, language).ConfigureAwait(false);

        if (planning == null)
        {
            return planningCase;
        }
        if (planning.NumberOfImagesEnabled)
        {
            planningCase.NumberOfImages = fieldValues
                .Where(fieldValue => fieldValue.FieldType == Constants.FieldTypes.Picture)
                .Count(fieldValue => fieldValue.UploadedData != null);
        }

        return planningCase;
    }

    private async Task CatchUpPastOccurrencesAsync(IReadOnlyCollection<int>? propertyIds)
    {
        try
        {
            if (_pastOccurrenceCatchUpService == null) return;
            await _pastOccurrenceCatchUpService.CatchUpAsync(propertyIds, bypassThrottle: false, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Never fail a list read because the catch-up failed; the list shows what exists.
            Log.LogException($"Past-occurrence catch-up failed: {e.Message}");
        }
    }
}