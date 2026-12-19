using Sentry;

namespace BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfigurationLocalizationService;
using BackendConfigurationTaskWizardService;
using Infrastructure.Helpers;
using CalendarAssignmentReconciliation;
using CalendarChangeNotification;
using CalendarOccurrenceRetraction;
using CalendarPastSeriesBackfill;
using WorkerTagMembership;
using TaskTranslation;
using EventDeployService;
using Infrastructure.Models.Calendar;
using Infrastructure.Models.TaskWizard;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

public partial class BackendConfigurationCalendarService(
    IBackendConfigurationLocalizationService localizationService,
    IUserService userService,
    BackendConfigurationPnDbContext backendConfigurationPnDbContext,
    IEFormCoreService coreHelper,
    IEventDeployService eventDeployService,
    ItemsPlanningPnDbContext itemsPlanningPnDbContext,
    IBackendConfigurationTaskWizardService taskWizardService,
    ICalendarAssignmentReconciliationService reconciliationService,
    ICalendarChangeNotifier changeNotifier,
    ILogger<BackendConfigurationCalendarService> logger,
    // #1122 §3/§2 — the two halves of "the anchor left its recurrence period":
    // wipe the open occurrences of the OLD grid, then materialise the past range
    // of the NEW one. Both are deliberately non-request-shaped services so the
    // batch/background callers of #1122 §4 can reuse them without this class.
    ICalendarOccurrenceRetractionService occurrenceRetractionService,
    ICalendarPastSeriesBackfillService pastSeriesBackfillService,
    // The single owner of the live worker-tag ("team") membership rule, shared with
    // CalendarAssignmentResolver and BackendConfigurationWorkerTagsService. REQUIRED on
    // purpose: an optional one would make the assignee filter's tag expansion opt-in, so
    // a fixture that simply forgot the argument would get a green test asserting nothing.
    // The compiler catches the omission instead.
    IWorkerTagMembershipService workerTagMembershipService,
    // Optional so fixtures that build this class directly need not supply it; DI always does.
    // Null (fixtures only) leaves frequencies out: every round gets the whole form.
    IRoundFieldsService roundFieldsService = null)
    : IBackendConfigurationCalendarService
{
    /// <summary>
    /// #1300 clock seam. Every "now" this service acts on is read through it - week and
    /// task-tracker rendering, upcoming occurrences, the update-task retraction gate, the
    /// move-into-the-past guard and the compliance-page future-task block - so a test that
    /// pins it does not depend on the real date or time of day. Instance-level on purpose
    /// so a test can pin "now" without affecting fixtures that run in parallel.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public async Task<OperationDataResult<List<CalendarTaskResponseModel>>> GetTasksForWeek(
        CalendarTaskRequestModel requestModel)
    {
        try
        {
            var weekStart = DateTime.Parse(requestModel.WeekStart, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var weekEnd = DateTime.Parse(requestModel.WeekEnd, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

            // gRPC mobile-worker path passes the worker's Site.LanguageId so the
            // worker sees Title/Description in their own language; web/REST passes
            // null and keeps the current-user language (#unchanged).
            var userLanguageId = requestModel.LanguageId ?? (await userService.GetCurrentUserLanguage()).Id;
            var dateTimeNow = UtcNow();
            var result = new List<CalendarTaskResponseModel>();

            // #1212 — worker-tag ("team") awareness for the assignee filter.
            //
            // The effective set of worker tags this request filters on, resolved
            // ONCE per request. It must never be resolved inside
            // ShouldIncludeTask: that predicate runs per task per week, so a
            // membership lookup in there would be a query per event.
            //
            // It is the union of:
            //   * the tags the caller asked for explicitly (requestModel.WorkerTagIds), and
            //   * every tag the caller's requested SiteIds are members of.
            //
            // The second half is the actual bug fix. An event assigned to a team
            // rather than to named individuals has no PlanningSites row for the
            // team's members, so task.AssigneeIds never contains them and
            // filtering by a member used to hide the event entirely.
            //
            // Membership is read from the SDK SiteTags join — the same live
            // source CalendarAssignmentResolver.ResolveEffectiveSiteIdsAsync
            // uses when deciding who an occurrence deploys to. Consequence,
            // deliberately accepted: the filter follows membership changes over
            // time (a worker added to a team today starts matching that team's
            // historical events), exactly as deployment already does.
            //
            // This is the inverse direction of the resolver's lookup (site -> tags
            // instead of tag -> sites) and is bounded by the filter's own site
            // list, which is what makes it one query rather than one per event.
            //
            // Membership is the STRICT rule, by product decision, and it is NOT spelled
            // out here: IWorkerTagMembershipService owns it, and the teams dropdown this
            // filter is populated from (BackendConfigurationWorkerTagsService) plus the
            // deploy resolver use the very same predicate. When this block and the
            // dropdown each carried their own copy they agreed clause for clause; the
            // point of sharing one predicate is that they cannot be edited apart later.
            // The copy that DID differ was the deploy resolver's — it lacked the
            // Site.WorkflowState clause — and adopting the shared rule closed that.
            //
            // Note this reverses the original #1212 reasoning, which left resigned
            // workers in on the grounds that the explicit-assignee half of the same
            // OR never dropped them. The product owner overrode that: team
            // membership ends when the member resigns, so a resigned worker no
            // longer resolves to their old team here.
            //
            // There is deliberately NO `coreHelper != null` guard on the expansion below.
            // It used to have one. Before the membership rule was extracted, this block
            // reached the SDK through an OPTIONAL core and, when a fixture had not
            // supplied one, skipped tag expansion entirely — degrading to the pre-#1212
            // explicit-assignee match rather than throwing. That guard was removed on
            // purpose, and this paragraph is the inverse of the one that justified it:
            // an optional dependency made tag expansion opt-in per fixture, so a fixture
            // that omitted the core got a GREEN test that asserted nothing about team
            // matching. A loud failure is preferred over silent degradation.
            //
            // Six fixtures still construct `new WorkerTagMembershipService(null)`
            // (CalendarRepeatPersistenceTests, CalendarUpdateTaskScopeTests,
            // CalendarOccurrenceExceptionTests, CalendarRecurrenceRulePersistenceFixTests,
            // CalendarResizeTests, CalendarYearlyMoveTests). They are safe for exactly one
            // reason: none of them populates requestModel.SiteIds, so the call below is
            // never reached. Add SiteIds to a request in any of those fixtures and it will
            // throw on the null core — that is the intended signal, not a regression to be
            // worked around by restoring a guard here; give the fixture a real core
            // instead.
            //
            // Unrelated: the `if (coreHelper != null)` guard further down this file (the
            // site-name lookup) is untouched and still guards a different concern.
            //
            // Property scope (#1256): the site -> tags expansion only counts the
            // requested sites that are linked to THIS property (the week view is
            // single-property), so a worker matches a team event here exactly when the
            // team would deploy that event to them — the same rule as the resolver and
            // as the TeamAssigneeIds each model carries below.
            var effectiveWorkerTagIds = new HashSet<int>(requestModel.WorkerTagIds ?? new List<int>());
            if (requestModel.SiteIds is { Count: > 0 })
            {
                effectiveWorkerTagIds.UnionWith(
                    await workerTagMembershipService
                        .GetTagIdsForSitesOnPropertyAsync(requestModel.SiteIds, requestModel.PropertyId)
                        .ConfigureAwait(false));
            }

            // Get the default board for this property (first created board)
            var defaultBoard = await backendConfigurationPnDbContext.CalendarBoards
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.PropertyId == requestModel.PropertyId)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync();
            var defaultBoardId = defaultBoard?.Id;

            // 1. Query AreaRulePlannings (future/active and inactive tasks).
            // Inactive (Status=false) plannings are included so the calendar can
            // render them dimmed; the frontend keys the dim style off Status.
            var areaRulePlannings = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.PropertyId == requestModel.PropertyId)
                .Include(x => x.AreaRule)
                    .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRulePlanningTags)
                .Include(x => x.AreaRulePlanningFiles)
                    .ThenInclude(f => f.GoogleOAuthToken)
                .ToListAsync();

            // Rows of tasks with frequencies are matched to their round by original date. For every other row
            // the round date is OriginalDate ?? Deadline, so its Deadline.
            var weekRounds = await LoadWeekRoundsAsync(areaRulePlannings);

            // Pre-load compliance dates to avoid duplicates between occurrence expansion and compliances.
            //
            // Two modes, gated on requestModel.ActionableOnly:
            //
            // * ActionableOnly == false (default; angular admin REST calendar +
            //   CalendarGrpcService): emit ALL non-removed compliances in the week, including
            //   missed deadlines and already-completed ones. Bit-identical to pre-c2637800.
            //
            // * ActionableOnly == true (mobile worker via EventsGrpcService): emit only
            //   compliances whose backing SDK Case still exists, is not soft-deleted, and is
            //   not yet completed (Status != 100). Non-actionable compliance rows must NOT be
            //   emitted to the worker because the corresponding write handlers ("complete",
            //   "comment", etc.) have nothing to bind to and will fail.
            List<Compliance> compliancesInWeek;
            // #1371 — own (not-done) case id → the case a sibling worker completed for the
            // same occurrence. Filled by whichever branch below loads the week's cases, and
            // applied again where the compliance loop reloads them.
            var weekCompletedSiblings = new Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case>();
            // Bug A fix side-dict — see ActionableOnly branch below for rationale.
            // Empty for non-ActionableOnly callers (angular admin REST + CalendarGrpcService);
            // the recurrence-emit lookup below tolerates that as a no-op.
            Dictionary<(int PlanningId, DateTime Date), (int ComplianceId, int SdkCaseId, bool TaskIsExpired)> nonActionableByPlanningDate
                = new();
            // The set of compliances whose (PlanningId, Deadline) tuples should
            // suppress recurrence-expansion emit for that date. Default branch
            // populates this with compliancesInWeek (which already includes
            // removed-but-completed rows, see line 100-104). The ActionableOnly
            // branch builds the union of compliancesInWeek + removed-completed
            // separately so the mobile worker doesn't see a phantom uncompleted
            // task for a date they just completed (the canonical compliance
            // Update + gRPC mobile complete both soft-delete Compliance after
            // setting Status=100, so without this suppression the
            // recurrence-expansion loop happily re-emits the date).
            List<Compliance> compliancesForDedup;
            // #1373 — completed logs dated in ANOTHER week but done in this one. Filled by
            // the default branch only; the mobile worker never sees completed rows.
            var completedElsewhereDoneInWeek = new List<Compliance>();
            if (!requestModel.ActionableOnly)
            {
                // Load both:
                //   * non-removed compliances (the live week view).
                //   * removed-but-COMPLETED compliances. The canonical compliance
                //     Update path (CompliancesService.Update + mobile gRPC) soft-
                //     deletes the Compliance row after setting the backing SDK
                //     Case to Status=100. Without including these here, the
                //     recurrence-expansion loop below would emit a fresh
                //     uncompleted task for the same date (because its dedup set
                //     is built from `compliancesInWeek`), and the user would
                //     see the just-completed event "snap back" to uncompleted.
                //
                //     The Where below still excludes removed compliances that
                //     never deployed (SdkCaseId == 0 — retracted-without-case
                //     shape) so genuinely missed/retracted rotations stay
                //     hidden. The post-load filter further narrows
                //     removed rows to those whose SDK case is Status=100.
                var loadedCompliances = await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.PropertyId == requestModel.PropertyId)
                    .Where(x => x.Deadline >= weekStart && x.Deadline <= weekEnd)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                                || x.MicrotingSdkCaseId > 0)
                    .ToListAsync();

                var loadedCaseIds = loadedCompliances
                    .Select(c => c.MicrotingSdkCaseId)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();
                var loadedCases = new Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case>();
                if (loadedCaseIds.Count > 0)
                {
                    var sdkCoreForPrefilter = await coreHelper.GetCore().ConfigureAwait(false);
                    await using var sdkDbContextForPrefilter = sdkCoreForPrefilter.DbContextHelper.GetDbContext();
                    loadedCases = await sdkDbContextForPrefilter.Cases
                        .Where(c => loadedCaseIds.Contains(c.Id))
                        .ToDictionaryAsync(c => c.Id);
                    weekCompletedSiblings = await FindCompletedSiblingsAsync(
                        sdkDbContextForPrefilter, loadedCompliances, loadedCases);
                    ApplyCompletedSiblings(loadedCases, weekCompletedSiblings);
                }

                compliancesInWeek = loadedCompliances
                    .Where(c => c.WorkflowState != Constants.WorkflowStates.Removed
                            || (loadedCases.TryGetValue(c.MicrotingSdkCaseId, out var sdk) && sdk.Status == 100))
                    .ToList();
                // Default branch already includes removed-completed rows in
                // compliancesInWeek (filter above), so the dedup set is identical.
                compliancesForDedup = compliancesInWeek;

                // #1373 option B — a completed log is rendered on the day it was DONE
                // (CompletedLogPlacement), so a log whose deadline lies in another week but
                // which was done in this one belongs here too. It renders only; it never
                // joins the dedup set, which stays keyed by Deadline: the occurrence it
                // completed is suppressed in ITS week, wherever the log is shown.
                //
                // Led from the BC side (the property's rows with a case and a deadline near
                // the week, CompletedLogPlacement.DeadlineReach), then checked in the SDK by
                // primary key. Same `coreHelper != null` guard as the site-name lookup below:
                // the fixtures that construct this service without a core never seed a case.
                if (coreHelper != null)
                {
                    var outsideWeek = backendConfigurationPnDbContext.Compliances
                        .Where(x => x.PropertyId == requestModel.PropertyId)
                        .Where(x => x.MicrotingSdkCaseId > 0)
                        .Where(x => !(x.Deadline >= weekStart && x.Deadline <= weekEnd));
                    var (reachFrom, reachTo) = CompletedLogPlacement.DeadlineReach(weekStart, weekEnd);
                    var nearby = await outsideWeek
                        .Where(x => x.Deadline >= reachFrom && x.Deadline < reachTo)
                        .Select(x => new { x.Id, x.MicrotingSdkCaseId })
                        .ToListAsync();
                    // Tasks repeating less often than the default reach covers get their
                    // own, wider one — only over their own plannings.
                    var (longPlanningIds, longReachDays) = await CompletedLogPlacement
                        .LoadLongIntervalPlanningsAsync(itemsPlanningPnDbContext)
                        .ConfigureAwait(false);
                    if (longPlanningIds.Count > 0)
                    {
                        var (longFrom, longTo) = CompletedLogPlacement.DeadlineReach(weekStart, weekEnd, longReachDays);
                        var seen = nearby.Select(x => x.Id).ToHashSet();
                        nearby.AddRange((await outsideWeek
                                .Where(x => longPlanningIds.Contains(x.PlanningId))
                                .Where(x => x.Deadline >= longFrom && x.Deadline < longTo)
                                .Select(x => new { x.Id, x.MicrotingSdkCaseId })
                                .ToListAsync())
                            .Where(x => !seen.Contains(x.Id)));
                    }
                    if (nearby.Count > 0)
                    {
                        var sdkCoreForDone = await coreHelper.GetCore().ConfigureAwait(false);
                        await using var sdkDbContextForDone = sdkCoreForDone.DbContextHelper.GetDbContext();
                        var doneCaseIds = await CompletedLogPlacement
                            .FilterCaseIdsDoneBetweenAsync(sdkDbContextForDone,
                                nearby.Select(x => x.MicrotingSdkCaseId).ToList(), weekStart, weekEnd)
                            .ConfigureAwait(false);
                        var doneComplianceIds = nearby
                            .Where(x => doneCaseIds.Contains(x.MicrotingSdkCaseId))
                            .Select(x => x.Id)
                            .ToList();
                        if (doneComplianceIds.Count > 0)
                        {
                            completedElsewhereDoneInWeek = await backendConfigurationPnDbContext.Compliances
                                .Where(x => doneComplianceIds.Contains(x.Id))
                                .ToListAsync();
                        }
                    }
                }
            }
            else
            {
                // Mobile-worker branch — actionable subset only.
                // Treat WorkflowState NULL as "not removed" here (pre-existing project rule
                // applied across this service); the default branch above keeps its original
                // strict `!= Removed` semantics so non-mobile callers remain bit-identical.
                //
                // Include removed-but-deployed rows in the load so the post-load
                // pass can pull out the removed-COMPLETED subset (Status=100 on
                // backing SDK case) for recurrence-dedup. Without this, the
                // recurrence-emit loop would happily re-emit a date the user
                // just completed — the canonical complete path
                // (CompliancesGrpcService.UpdateComplianceCase / web modal
                // Save) soft-deletes the Compliance row after setting
                // Status=100, leaving no live row in the actionable subset
                // to seed the dedup set with.
                var compliancesInWeekAll = await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                                || x.WorkflowState == null
                                || x.MicrotingSdkCaseId > 0)
                    .Where(x => x.PropertyId == requestModel.PropertyId)
                    .Where(x => x.Deadline >= weekStart && x.Deadline <= weekEnd)
                    .ToListAsync();

                // Batch-load the SDK Cases backing those compliances so we can decide
                // actionability without an N+1 round-trip per compliance row.
                var complianceSdkCaseIds = compliancesInWeekAll
                    .Select(c => c.MicrotingSdkCaseId)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();
                var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
                await using var sdkDbContextForCalendar = sdkCore.DbContextHelper.GetDbContext();
                var sdkCasesById = await sdkDbContextForCalendar.Cases
                    .Where(c => complianceSdkCaseIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id);
                weekCompletedSiblings = await FindCompletedSiblingsAsync(
                    sdkDbContextForCalendar, compliancesInWeekAll, sdkCasesById);
                ApplyCompletedSiblings(sdkCasesById, weekCompletedSiblings);

                bool IsComplianceActionable(Compliance compliance)
                {
                    // 1. Compliance row itself must not be soft-deleted (NULL == not removed).
                    if (compliance.WorkflowState == Constants.WorkflowStates.Removed)
                        return false;

                    // 2. Backing SDK Case must exist and not be soft-deleted (NULL == not removed).
                    if (compliance.MicrotingSdkCaseId <= 0)
                        return false;
                    if (!sdkCasesById.TryGetValue(compliance.MicrotingSdkCaseId, out var sdkCase) || sdkCase == null)
                        return false;
                    if (sdkCase.WorkflowState == Constants.WorkflowStates.Removed)
                        return false;

                    // 3. SDK Case must not be already completed.
                    //    Status == 100 is the canonical "done" code (see e.g.
                    //    BackendConfigurationCompliancesService.cs:258, BackendConfigurationCaseService.cs:73,
                    //    BackendConfigurationReportService.cs:84).
                    if (sdkCase.Status == 100)
                        return false;

                    return true;
                }

                // The actionable subset is what we actually emit AND what governs the
                // recurrence-dedup gate below. If a planning's only in-week compliance is
                // non-actionable (missed deadline or already completed), the recurrence path
                // SHOULD still fire so the worker doesn't lose visibility on a NEXT live
                // rotation in the same week.
                compliancesInWeek = compliancesInWeekAll
                    .Where(IsComplianceActionable)
                    .ToList();

                // Bug A fix (compliance 9810 / case 17701 retracted-rotation parity):
                // when a compliance is filtered out by IsComplianceActionable (retracted SDK
                // case, soft-deleted, or status==100), the recurrence-emit loop below STILL
                // fires for that planning's occurrence date because the compliance dedup set
                // (built from the filtered actionable subset) no longer contains it. Without
                // intervention the model emitted by that loop has ComplianceId=null /
                // SdkCaseId=null, the device caches compliance_id=0 in Drift, and any
                // subsequent CompleteOpgave / SetComment / SetFieldValue / UploadPhoto write
                // arrives with compliance_id=0 — which then either fails to resolve (legacy
                // payloads) or routes through the fallback fuzzy lookup that historically
                // excluded retracted cases (Bug B).
                //
                // Fix: keep the actionable-only filter behavior intact (the row stays
                // expired / non-actionable in the UI; IsFromCompliance stays false on the
                // recurrence path) but populate ComplianceId + SdkCaseId from the stripped
                // compliance so any device-side write round-trips through the PK lookup
                // branch instead of the fuzzy fallback. See investigator notes for commit
                // 47f20657 — root cause: ListOpgaver→Drift only ever sees the
                // recurrence-emit model when actionability stripping removed the compliance.
                // Compute the removed-COMPLETED subset (WorkflowState=Removed +
                // backing case Status=100) up-front so we can both:
                //  (a) use it to expand the recurrence-dedup set below
                //      (`compliancesForDedup`), suppressing phantom uncompleted
                //      re-emission for dates the worker just completed.
                //  (b) EXCLUDE it from `nonActionableByPlanningDate` (the Bug A
                //      device-write routing slot). A removed-completed row
                //      points at a closed Status=100 SDK Case; if it shared a
                //      (PlanningId, Deadline.Date) with a separately-retracted
                //      row, GroupBy's first-wins ordering could non-
                //      deterministically route a device write to the closed
                //      case instead of the live retracted one. Keep
                //      nonActionableByPlanningDate focused on the original
                //      Bug A scope (retracted SDK case / soft-deleted /
                //      Status==100 inline-rotation) by stripping removed-
                //      completed before the GroupBy.
                var removedCompletedInWeek = compliancesInWeekAll
                    .Where(c => c.WorkflowState == Constants.WorkflowStates.Removed
                            && c.MicrotingSdkCaseId > 0
                            && sdkCasesById.TryGetValue(c.MicrotingSdkCaseId, out var removedSdkCase)
                            && removedSdkCase.Status == 100)
                    .ToList();
                var removedCompletedIds = new HashSet<int>(removedCompletedInWeek.Select(c => c.Id));
                // ID-based HashSet membership (vs `List.Contains` on the Compliance
                // object) keeps the GroupBy filter below O(n) — addresses
                // Copilot's L256 perf note on PR 847.
                var compliancesInWeekIds = new HashSet<int>(compliancesInWeek.Select(c => c.Id));

                nonActionableByPlanningDate = compliancesInWeekAll
                    .Where(c => !compliancesInWeekIds.Contains(c.Id) && !removedCompletedIds.Contains(c.Id))
                    .GroupBy(c => (c.PlanningId, weekRounds.RoundDateOf(c)))
                    // GroupBy + first-wins guards against the (unlikely) case of multiple
                    // non-actionable compliance rows sharing a (planning, day) tuple.
                    .ToDictionary(g => g.Key, g =>
                    {
                        var first = g.First();
                        var sc = first.MicrotingSdkCaseId > 0 ? sdkCasesById.GetValueOrDefault(first.MicrotingSdkCaseId) : null;
                        var expired = ComputeTaskIsExpired(sc, first.Deadline, dateTimeNow);
                        return (ComplianceId: first.Id, SdkCaseId: first.MicrotingSdkCaseId, TaskIsExpired: expired);
                    });

                // Recurrence-dedup union: the actionable subset (compliancesInWeek)
                // PLUS the removed-COMPLETED subset. The latter doesn't render to
                // mobile workers (IsComplianceActionable strips them), but their
                // (PlanningId, Deadline) tuples must still suppress recurrence-
                // expansion emit for that date — otherwise the worker sees a
                // phantom uncompleted task right after completing it.
                compliancesForDedup = compliancesInWeek.Concat(removedCompletedInWeek).ToList();
            }

            // Build sets for dedup: by exact date and by planningId. compliancesForDedup
            // is the actionable subset for non-ActionableOnly callers (already includes
            // removed-completed rows per the broadened query at line 100-104), and for
            // ActionableOnly callers is actionable ∪ removed-completed so the recurrence-
            // emit loop doesn't double-fire a date the worker just completed.
            //
            // Defect E in #935 — only ACTIONABLE Compliance rows should suppress the
            // recurrence-emit. A poisoned Compliance row (MicrotingSdkCaseId == 0 with
            // a non-Removed WorkflowState — the legacy shape produced by the
            // pre-defect-B code path) is NOT emitted by the Compliance loop downstream
            // (which gates on a valid backing SDK case), so without this filter such
            // a row would skip the recurrence-emit AND get no Compliance-loop emit
            // either — producing zero tiles for that (planning, date). For
            // non-Removed rows we require a real SDK case linkage; removed-completed
            // rows (which carry a valid SdkCaseId > 0 by construction in
            // removedCompletedInWeek above) pass through unchanged so the worker
            // doesn't see a phantom uncompleted task right after completing it.
            // Filter is necessary in the non-ActionableOnly branch (where compliancesInWeek
            // includes MicrotingSdkCaseId == 0 rows) and a no-op in the ActionableOnly
            // branch — placement at the union point is intentional for single-source-of-truth
            // semantics.
            var dedupCompliances = compliancesForDedup
                .Where(c => c.WorkflowState == Constants.WorkflowStates.Removed
                            || c.MicrotingSdkCaseId > 0)
                .ToList();
            // A round with a row shown in another week is not shown in this one.
            var roundsShownElsewhere = weekRounds.ShownOutside(weekStart, weekEnd).ToList();
            var complianceDateSet = new HashSet<string>(
                dedupCompliances
                    .Select(c => (c.PlanningId, RoundDate: weekRounds.RoundDateOf(c)))
                    .Concat(roundsShownElsewhere)
                    .Select(c => $"{c.PlanningId}:{c.RoundDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"));

            // #1375 — the same rows bucketed by Monday-aligned week. A single-weekday
            // weekly rule has one occurrence per week, so a compliance row of that
            // planning anywhere in the week already IS this week's occurrence, even
            // when its deadline sits on another weekday than the rule's (a converted
            // legacy cadence, or a deploy made before the rule's weekday changed).
            // Without this the week rendered twice: the compliance on its deadline and
            // the rule on its weekday. Only single-weekday weekly rules can match: they
            // are the one kind CompletedPeriodKey gives a "W:" key.
            var complianceWeekSet = new HashSet<string>(
                dedupCompliances
                    .Select(c => (c.PlanningId, RoundDate: weekRounds.RoundDateOf(c)))
                    .Concat(roundsShownElsewhere)
                    .Select(c => $"{c.PlanningId}:{CompletedPeriodKey(Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Week, null, c.RoundDate)}"));


            // Batch-load plannings to avoid N+1 queries.
            // Soft-deleted plannings are INCLUDED so the calendar can still
            // show inactive (Status=false) tasks dimmed — the cascade in
            // TaskWizardService.UpdateTask soft-deletes the underlying Planning
            // when Status flips OFF, but we still want the AreaRulePlanning
            // to surface in the response so the frontend can render it dimmed.
            var planningIds = areaRulePlannings.Select(x => x.ItemPlanningId).Distinct().ToList();
            var planningsDict = await itemsPlanningPnDbContext.Plannings
                .Where(x => planningIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id);

            // --- Period-level completed suppression (#960) ---
            // A completed occurrence (backing SDK Case Status==100) freezes its
            // WHOLE recurrence period. When a rule is re-anchored (e.g. the
            // weekday changes under a "thisAndFollowing"/"all" edit) the emit
            // loop would otherwise sprout a phantom not-completed sibling in a
            // period that is already completed. We suppress those here.
            //
            // Crucially this looks BEYOND the rendered week: a re-anchored
            // sibling can land in a different week of the SAME month/year than
            // the completed occurrence, so we scan completed compliances across
            // the year(s) the rendered week touches and bucket them by period
            // (CompletedPeriodKey decides month/ISO-week/year granularity and
            // returns null for multi-day-weekly/daily — those are covered
            // exactly by the per-(planning,date) complianceDateSet instead).
            var completedPeriodSet = new HashSet<string>();
            {
                // Full calendar year(s) the rendered week touches, widened by a
                // week on each side so a weekly period whose ISO week straddles a
                // Dec/Jan boundary is still fully covered regardless of how the
                // caller aligns its 7-day window (month/year periods are already
                // within the year span).
                var periodWindowStart = new DateTime(weekStart.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-7);
                var periodWindowEnd = new DateTime(weekEnd.Year, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddDays(7);
                // NOTE: deliberately NO WorkflowState filter — the canonical
                // completion path sets the backing Case to Status=100 AND
                // soft-deletes the Compliance row (see removedCompletedInWeek
                // above). Excluding Removed rows would miss the most common
                // completed shape and let a phantom sibling slip through.
                var periodCompliances = await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.PropertyId == requestModel.PropertyId)
                    .Where(x => x.MicrotingSdkCaseId > 0)
                    .Where(x => planningIds.Contains(x.PlanningId))
                    .Where(x => x.Deadline >= periodWindowStart && x.Deadline <= periodWindowEnd)
                    .Select(x => new { x.Id, x.PlanningId, x.Deadline, x.OriginalDate, x.MicrotingSdkCaseId, x.WorkflowState })
                    .ToListAsync();
                var periodCaseIds = periodCompliances.Select(x => x.MicrotingSdkCaseId).Distinct().ToList();
                if (periodCaseIds.Count > 0)
                {
                    var sdkCoreForPeriods = await coreHelper.GetCore().ConfigureAwait(false);
                    await using var sdkDbContextForPeriods = sdkCoreForPeriods.DbContextHelper.GetDbContext();
                    var completedCaseIds = (await sdkDbContextForPeriods.Cases
                        .Where(c => periodCaseIds.Contains(c.Id) && c.Status == 100)
                        .Select(c => c.Id)
                        .ToListAsync()).ToHashSet();
                    // #1371 — a period another assigned worker completed is completed too.
                    completedCaseIds.UnionWith((await CompletedSiblingCases.FindAsync(
                            itemsPlanningPnDbContext, sdkDbContextForPeriods,
                            periodCompliances.Where(x => x.WorkflowState == Constants.WorkflowStates.Removed
                                                         && !completedCaseIds.Contains(x.MicrotingSdkCaseId))
                                .Select(x => x.MicrotingSdkCaseId)))
                        .Keys);

                    // Per-planning RepeatType + weekday CSV drive the period
                    // granularity; use the same planning the emit loop uses.
                    var repeatInfoByPlanningId = areaRulePlannings
                        .Where(a => planningsDict.ContainsKey(a.ItemPlanningId))
                        .GroupBy(a => a.ItemPlanningId)
                        .ToDictionary(
                            g => g.Key,
                            g => (RepeatType: planningsDict[g.Key].RepeatType,
                                  Csv: g.First().RepeatWeekdaysCsv));

                    foreach (var c in periodCompliances)
                    {
                        if (!completedCaseIds.Contains(c.MicrotingSdkCaseId)) continue;
                        if (!repeatInfoByPlanningId.TryGetValue(c.PlanningId, out var info)) continue;
                        var key = CompletedPeriodKey(info.RepeatType, info.Csv,
                            weekRounds.RoundDateOf(c.Id, c.OriginalDate, c.Deadline));
                        if (key != null) completedPeriodSet.Add($"{c.PlanningId}:{key}");
                    }
                }
            }

            // Batch-load calendar configurations
            var arpIds = areaRulePlannings.Select(x => x.Id).ToList();
            var calConfigsDict = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToDictionaryAsync(x => x.AreaRulePlanningId);

            // Batch-load raw worker-tag links per ARP so each response model can
            // round-trip its assigned tags (edit modal would otherwise clear them).
            var workerTagIdsByArpId = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(x => x.TagId).ToList());

            // #1236 — the live members behind each worker tag, so every model can carry
            // its TeamAssigneeIds. Resolved for the whole response in ONE batched call
            // per half, never per task: the loops below run once per occurrence per
            // week, so a lookup in there would be a query per rendered event. Same shape
            // as BackendConfigurationTaskTrackerHelper.Index and
            // BackendConfigurationComplianceReportService.ResolveWorkerSiteIdsByArpId.
            // The membership rule itself belongs to IWorkerTagMembershipService and is
            // deliberately not restated here.
            //
            // The week view reloads on every property selection and every week
            // navigation (see calendar-container.component.ts), so the tags are handed
            // over as a SET rather than one at a time: the batched lookup keeps per-tag
            // attribution and still costs one round trip, where a per-tag loop would
            // cost one per distinct worker tag in the response.
            //
            // Nothing is queried at all when no ARP in the response carries a worker
            // tag, which is what keeps the fixtures that construct the membership
            // service over a null core working (see the effectiveWorkerTagIds note
            // above for the list) — the batched call short-circuits an empty input
            // exactly as the flat one did.
            //
            // Property scope (#1256): a team is expanded only to its live members that
            // are linked to the event's OWN property — exactly the set the deploy
            // resolver (CalendarAssignmentResolver) sends the event to — so the tile's
            // assignees never name a worker on another property who will never get the
            // case. Cached per (property, tag); every ARP here is on the requested
            // property, so in practice that is one property.
            var memberSiteIdsByPropertyAndTag = new Dictionary<(int PropertyId, int TagId), HashSet<int>>();

            // Called once per half of the response (recurrence, then compliance), and
            // asks only for the (property, tag) pairs the earlier half did not already
            // resolve. Two batched calls at most, regardless of how many tags are in play.
            async Task CacheTeamMembersAsync(IEnumerable<(int PropertyId, int TagId)> pairs)
            {
                var missing = pairs
                    .Distinct()
                    .Where(pair => !memberSiteIdsByPropertyAndTag.ContainsKey(pair))
                    .ToList();
                if (missing.Count == 0) return;

                foreach (var entry in await workerTagMembershipService
                             .GetLiveMemberSiteIdsByPropertyAndTagAsync(missing).ConfigureAwait(false))
                {
                    memberSiteIdsByPropertyAndTag[entry.Key] = entry.Value;
                }
            }

            // The team assignment of one ARP: the cached members of its tags on its
            // property, in tag order, de-duplicated. Order WITHIN one tag is the
            // membership set's own enumeration order and is not specified. Sites that
            // are ALSO explicit assignees stay in — the two fields are separate halves
            // the client unions, not a partition.
            List<int> TeamAssigneesOf(int propertyId, List<int> tagIds)
            {
                var siteIds = new List<int>();
                var seenSiteIds = new HashSet<int>();
                foreach (var tagId in tagIds)
                {
                    if (!memberSiteIdsByPropertyAndTag.TryGetValue((propertyId, tagId), out var memberSiteIds)) continue;
                    foreach (var siteId in memberSiteIds)
                    {
                        if (seenSiteIds.Add(siteId))
                        {
                            siteIds.Add(siteId);
                        }
                    }
                }

                return siteIds;
            }

            var propertyIdByArpId = areaRulePlannings.ToDictionary(x => x.Id, x => x.PropertyId);
            await CacheTeamMembersAsync(workerTagIdsByArpId
                .Where(x => propertyIdByArpId.ContainsKey(x.Key))
                .SelectMany(x => x.Value.Select(tagId => (propertyIdByArpId[x.Key], tagId))));

            // Batch-load occurrence exceptions for this week
            var exceptionsInWeek = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x =>
                    (x.OriginalDate >= weekStart && x.OriginalDate <= weekEnd) ||
                    (x.NewDate.HasValue && x.NewDate.Value >= weekStart && x.NewDate.Value <= weekEnd))
                .Include(x => x.ExceptionSites)
                .ToListAsync();

            // Last-wins on duplicate OriginalDate per ARP — same rationale as the
            // compliance-path build below: no DB uniqueness, so a plain
            // ToDictionary could throw. The top-up loop at lines 717-725 already
            // assumes last-wins via indexer assignment.
            var exceptionsByArp = exceptionsInWeek
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionary(
                    g => g.Key,
                    g => g.GroupBy(x => x.OriginalDate.Date)
                        .ToDictionary(inner => inner.Key, inner => inner.Last()));

            var movedInExceptions = exceptionsInWeek
                .Where(x => x.NewDate.HasValue
                    && !x.IsDeleted
                    && (x.OriginalDate < weekStart || x.OriginalDate > weekEnd)
                    && x.NewDate.Value >= weekStart && x.NewDate.Value <= weekEnd)
                .ToList();

            // Batch-load tags for all ARPs
            var allArpTags = await backendConfigurationPnDbContext.AreaRulePlanningTags
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            var tagItemIds = allArpTags.Select(x => x.ItemPlanningTagId).Distinct().ToList();
            var planningTagNames = await itemsPlanningPnDbContext.PlanningTags
                .Where(x => tagItemIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name);

            Dictionary<int, string> siteNamesById;
            if (coreHelper != null)
            {
                var sdkCoreForSiteNames = await coreHelper.GetCore().ConfigureAwait(false);
                await using var sdkDbContextForSiteNames = sdkCoreForSiteNames.DbContextHelper.GetDbContext();
                siteNamesById = await sdkDbContextForSiteNames.Sites
                    .ToDictionaryAsync(s => (int)s.Id, s => s.Name ?? string.Empty);
            }
            else
            {
                siteNamesById = new Dictionary<int, string>();
            }

            foreach (var arp in areaRulePlannings)
            {
                if (!planningsDict.TryGetValue(arp.ItemPlanningId, out var planning))
                    continue;

                // Compute all occurrence dates within the requested week.
                // Pass arp.RepeatWeekdaysCsv so multi-day weekly rules
                // (e.g. "1,3,5") expand to multiple occurrences per week.
                var occurrences = GetOccurrencesInWeek(planning, weekStart, weekEnd, arp.RepeatWeekdaysCsv,
                    arp.RepeatOrdinalWeek, arp.DayOfWeek);

                // Filter by repeat end mode. Extracted to ApplyRepeatEndBound
                // (#1122) so this render path and the past-series backfill apply
                // the SAME bound — EnumerateOccurrences does not self-apply
                // RepeatUntil/after-N, so every caller has to, and two hand-rolled
                // copies would drift.
                ApplyRepeatEndBound(planning, arp, occurrences, weekEnd);

                // Even when the rule generates no occurrences for this week,
                // we still need to consider per-occurrence exceptions whose
                // OriginalDate falls inside the requested window — they
                // render via the orphan-anchor pass below.
                var hasInWeekExceptions = exceptionsByArp.TryGetValue(arp.Id, out var inWeekArpExceptions)
                    && inWeekArpExceptions.Values.Any(x =>
                        !x.IsDeleted
                        && x.OriginalDate >= weekStart && x.OriginalDate <= weekEnd
                        && (!x.NewDate.HasValue || x.NewDate.Value.Date == x.OriginalDate.Date));

                if (occurrences.Count == 0 && !hasInWeekExceptions)
                    continue;

                calConfigsDict.TryGetValue(arp.Id, out var calConfig);
                var isAllDay = ComputeIsAllDay(arp, calConfig);

                var title = ResolveTaskTitle(arp.AreaRule?.AreaRuleTranslations, userLanguageId, null);

                // Per-language title+description for edit-mode prefill, plus the
                // caller-language description (same selection as the title above).
                var translations = arp.AreaRule?.AreaRuleTranslations?
                    .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(t => new CommonTranslationsModel { Id = t.Id, LanguageId = t.LanguageId, Name = t.Name, Description = t.Description })
                    .ToList() ?? [];
                var description = translations.FirstOrDefault(t => t.LanguageId == userLanguageId)?.Description
                    ?? translations.FirstOrDefault()?.Description ?? planning.Description;

                var tags = allArpTags
                    .Where(x => x.AreaRulePlanningId == arp.Id)
                    .Select(x => planningTagNames.TryGetValue(x.ItemPlanningTagId, out var name) ? name : null)
                    .Where(x => x != null)
                    .OrderBy(n => n, TagNameComparer.Danish)
                    .ToList();

                var assigneeIds = arp.PlanningSites?
                    .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(ps => (int)ps.SiteId)
                    .ToList() ?? [];

                foreach (var occurrenceDate in occurrences)
                {
                    // Suppress recurrence-emit ONLY for the specific date(s) that
                    // already have a compliance row (rendered by the compliance
                    // loop below) — keyed per (planning, date). The previous gate
                    // keyed per planningId, so completing ONE occurrence of a
                    // multi-day series (e.g. Mon-Fri) created a compliance row
                    // and then suppressed EVERY sibling occurrence, making the
                    // other (uncompleted) days disappear from the week.
                    if (complianceDateSet.Contains($"{arp.ItemPlanningId}:{occurrenceDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"))
                        continue;

                    // Completed occurrences freeze their whole recurrence period:
                    // skip a re-anchored rule occurrence whose period already
                    // contains a completed occurrence (rendered by the compliance
                    // loop on its real date). Kills the "all"/"thisAndFollowing"
                    // phantom sibling and hardens completed-immutability (#960).
                    var completedPeriodKey = CompletedPeriodKey(planning.RepeatType, arp.RepeatWeekdaysCsv, occurrenceDate);
                    if (completedPeriodKey != null
                        && completedPeriodSet.Contains($"{arp.ItemPlanningId}:{completedPeriodKey}"))
                        continue;

                    // #1375 — a single-weekday weekly rule whose week already holds a
                    // compliance row of the planning, on any weekday, renders once: the
                    // compliance loop owns that week.
                    if (completedPeriodKey != null
                        && complianceWeekSet.Contains($"{arp.ItemPlanningId}:{completedPeriodKey}"))
                        continue;

                    CalendarOccurrenceException exception = null;
                    if (exceptionsByArp.TryGetValue(arp.Id, out var arpExceptions))
                    {
                        arpExceptions.TryGetValue(occurrenceDate.Date, out exception);
                    }

                    if (exception is { IsDeleted: true })
                        continue;

                    var effectiveDate = exception?.NewDate?.Date ?? occurrenceDate;
                    var effectiveStartHour = exception?.StartHour ?? (isAllDay ? 0 : calConfig?.StartHour ?? 9.0);
                    var effectiveDuration = exception?.Duration ?? (isAllDay ? 0 : calConfig?.Duration ?? 1.0);
                    var effectiveAssignees = exception?.ExceptionSites is { Count: > 0 }
                        ? exception.ExceptionSites
                            .Where(s => s.WorkflowState != Constants.WorkflowStates.Removed)
                            .Select(s => s.SiteId)
                            .ToList()
                        : assigneeIds;

                    var model = new CalendarTaskResponseModel
                    {
                        Id = arp.Id,
                        Title = title,
                        StartHour = effectiveStartHour,
                        Duration = effectiveDuration,
                        TaskDate = effectiveDate.ToString("yyyy-MM-dd"),
                        Tags = tags,
                        AssigneeIds = effectiveAssignees,
                        WorkerNames = effectiveAssignees
                            .Select(id => siteNamesById.GetValueOrDefault(id, string.Empty))
                            .ToList(),
                        BoardId = calConfig?.BoardId ?? defaultBoardId,
                        Color = calConfig?.Color,
                        RepeatType = arp.RepeatType ?? 0,
                        RepeatEvery = arp.RepeatEvery ?? 1,
                        RepeatEndMode = arp.RepeatEndMode,
                        RepeatOccurrences = arp.RepeatOccurrences,
                        RepeatUntilDate = NormalizeRepeatUntilDate(arp.RepeatUntilDate),
                        DayOfWeek = arp.DayOfWeek,
                        DayOfMonth = arp.DayOfMonth,
                        RepeatOrdinalWeek = arp.RepeatOrdinalWeek,
                        RepeatWeekdaysCsv = arp.RepeatWeekdaysCsv,
                        Completed = false,
                        Status = arp.Status,
                        ComplianceEnabled = arp.ComplianceEnabled,
                        PropertyId = arp.PropertyId,
                        IsFromCompliance = false,
                        NextExecutionTime = planning.NextExecutionTime,
                        PlanningId = planning.Id,
                        IsAllDay = isAllDay,
                        ExceptionId = exception?.Id,
                        EformId = arp.AreaRule?.EformId,
                        ItemPlanningTagId = arp.ItemPlanningTagId,
                        DescriptionHtml = description,
                        Translations = translations,
                        Attachments = MapAttachments(arp),
                        WorkerTagIds = workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()),
                        // #1236 — the team half of the assignment, beside AssigneeIds
                        // and never merged into it. Read from the per-tag cache built
                        // above, so this costs no query per occurrence.
                        TeamAssigneeIds = TeamAssigneesOf(arp.PropertyId,
                            workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()))
                    };

                    // Per-occurrence field overrides from a "this"-scope edit (#885).
                    ApplyOccurrenceFieldOverrides(model, exception);

                    // Bug A fix: if a non-actionable compliance was stripped for this
                    // (planningId, occurrenceDate), propagate its ComplianceId + SdkCaseId
                    // so any device-side write routes through the PK lookup. Leave
                    // IsFromCompliance=false (we are on the recurrence path and there is
                    // no actionable compliance to materialise as a calendar row).
                    if (nonActionableByPlanningDate.TryGetValue(
                            (arp.ItemPlanningId, occurrenceDate.Date), out var stripped))
                    {
                        model.ComplianceId = stripped.ComplianceId;
                        model.SdkCaseId = stripped.SdkCaseId;
                        model.TaskIsExpired = stripped.TaskIsExpired;
                    }
                    else
                    {
                        model.TaskIsExpired = effectiveDate < dateTimeNow.Date;
                    }

                    if (ShouldIncludeTask(model, requestModel, effectiveWorkerTagIds))
                    {
                        result.Add(model);
                    }
                }

                // Render any in-week exceptions whose OriginalDate is NOT
                // covered by the recurrence rule (e.g. past anchors created
                // when a 'thisAndFollowing' move shifted planning.StartDate
                // forward). Without this, those past occurrences would
                // silently disappear from the calendar view.
                if (exceptionsByArp.TryGetValue(arp.Id, out var allArpExceptions))
                {
                    var renderedDates = new HashSet<DateTime>(occurrences.Select(o => o.Date));
                    foreach (var orphan in allArpExceptions.Values)
                    {
                        if (orphan.IsDeleted) continue;
                        if (renderedDates.Contains(orphan.OriginalDate.Date)) continue;
                        if (orphan.OriginalDate < weekStart || orphan.OriginalDate > weekEnd) continue;
                        // Skip exceptions whose NewDate moves them to a
                        // different date — those are handled by the
                        // movedInExceptions pass at the destination week.
                        if (orphan.NewDate.HasValue && orphan.NewDate.Value.Date != orphan.OriginalDate.Date) continue;
                        // A compliance row already renders this date with its real
                        // completion state and case binding. Emitting an orphan
                        // anchor on top would stack a second, hard-coded
                        // uncompleted/unopenable tile over it — the completed task
                        // "resurrecting" as not-done (#930) and the duplicate
                        // sibling tiles (#928). Let the compliance loop own it.
                        if (complianceDateSet.Contains(
                                $"{planning.Id}:{orphan.OriginalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"))
                            continue;

                        // Completed-period backstop (#960 R2): never render an
                        // orphan anchor inside a period that already holds a
                        // completed occurrence — the compliance loop owns it.
                        var orphanPeriodKey = CompletedPeriodKey(planning.RepeatType, arp.RepeatWeekdaysCsv, orphan.OriginalDate);
                        if (orphanPeriodKey != null
                            && completedPeriodSet.Contains($"{arp.ItemPlanningId}:{orphanPeriodKey}"))
                            continue;

                        var orphanStartHour = orphan.StartHour ?? (isAllDay ? 0 : calConfig?.StartHour ?? 9.0);
                        var orphanDuration = orphan.Duration ?? (isAllDay ? 0 : calConfig?.Duration ?? 1.0);
                        var orphanAssignees = orphan.ExceptionSites is { Count: > 0 }
                            ? orphan.ExceptionSites
                                .Where(s => s.WorkflowState != Constants.WorkflowStates.Removed)
                                .Select(s => s.SiteId)
                                .ToList()
                            : assigneeIds;

                        var orphanModel = new CalendarTaskResponseModel
                        {
                            Id = arp.Id,
                            Title = title,
                            StartHour = orphanStartHour,
                            Duration = orphanDuration,
                            TaskDate = orphan.OriginalDate.ToString("yyyy-MM-dd"),
                            Tags = tags,
                            AssigneeIds = orphanAssignees,
                            WorkerNames = orphanAssignees
                                .Select(id => siteNamesById.GetValueOrDefault(id, string.Empty))
                                .ToList(),
                            BoardId = calConfig?.BoardId ?? defaultBoardId,
                            Color = calConfig?.Color,
                            RepeatType = arp.RepeatType ?? 0,
                            RepeatEvery = arp.RepeatEvery ?? 1,
                            RepeatEndMode = arp.RepeatEndMode,
                            RepeatOccurrences = arp.RepeatOccurrences,
                            RepeatUntilDate = NormalizeRepeatUntilDate(arp.RepeatUntilDate),
                            DayOfWeek = arp.DayOfWeek,
                            DayOfMonth = arp.DayOfMonth,
                            RepeatOrdinalWeek = arp.RepeatOrdinalWeek,
                            RepeatWeekdaysCsv = arp.RepeatWeekdaysCsv,
                            Completed = false,
                            Status = arp.Status,
                            ComplianceEnabled = arp.ComplianceEnabled,
                            PropertyId = arp.PropertyId,
                            IsFromCompliance = false,
                            NextExecutionTime = planning.NextExecutionTime,
                            PlanningId = planning.Id,
                            IsAllDay = isAllDay,
                            ExceptionId = orphan.Id,
                            EformId = arp.AreaRule?.EformId,
                            ItemPlanningTagId = arp.ItemPlanningTagId,
                            DescriptionHtml = description,
                            Translations = translations,
                            Attachments = MapAttachments(arp),
                            WorkerTagIds = workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()),
                            TeamAssigneeIds = TeamAssigneesOf(arp.PropertyId,
                                workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()))
                        };

                        ApplyOccurrenceFieldOverrides(orphanModel, orphan);

                        orphanModel.TaskIsExpired = orphan.OriginalDate.Date < dateTimeNow.Date;

                        if (ShouldIncludeTask(orphanModel, requestModel, effectiveWorkerTagIds))
                        {
                            result.Add(orphanModel);
                        }
                    }
                }
            }

            // #1373 — an occurrence moved ("this" scope) and then COMPLETED keeps its
            // Compliance on the ORIGINAL date, and the compliance loop shows the log on its
            // done date. Re-emitting the move here would add an open tile beside it, so a
            // moved-in occurrence whose (planning, original date) compliance is completed is
            // skipped.
            var completedMovedInKeys = await CompletedOccurrenceKeysAsync(
                movedInExceptions
                    .Select(x => areaRulePlannings.FirstOrDefault(a => a.Id == x.AreaRulePlanningId) is { } a
                        ? (a.ItemPlanningId, x.OriginalDate.Date)
                        : ((int, DateTime)?)null)
                    .Where(x => x.HasValue)
                    .Select(x => x!.Value)
                    .ToList());

            // Add occurrences that were moved INTO this week from outside
            foreach (var movedIn in movedInExceptions)
            {
                var arp = areaRulePlannings.FirstOrDefault(a => a.Id == movedIn.AreaRulePlanningId);
                if (arp == null) continue;
                if (!planningsDict.TryGetValue(arp.ItemPlanningId, out var movedPlanning)) continue;
                if (completedMovedInKeys.Contains((arp.ItemPlanningId, movedIn.OriginalDate.Date))) continue;
                // A moved round with a row is shown once, as that row (only rows of tasks with frequencies
                // are keyed by an original date outside the week).
                if (complianceDateSet.Contains(
                        $"{arp.ItemPlanningId}:{movedIn.OriginalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"))
                    continue;

                calConfigsDict.TryGetValue(arp.Id, out var movedCalConfig);
                var isAllDay = ComputeIsAllDay(arp, movedCalConfig);

                var title = ResolveTaskTitle(arp.AreaRule?.AreaRuleTranslations, userLanguageId, null);

                var translations = arp.AreaRule?.AreaRuleTranslations?
                    .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(t => new CommonTranslationsModel { Id = t.Id, LanguageId = t.LanguageId, Name = t.Name, Description = t.Description })
                    .ToList() ?? [];
                var description = translations.FirstOrDefault(t => t.LanguageId == userLanguageId)?.Description
                    ?? translations.FirstOrDefault()?.Description ?? movedPlanning.Description;

                var movedTags = allArpTags
                    .Where(x => x.AreaRulePlanningId == arp.Id)
                    .Select(x => planningTagNames.TryGetValue(x.ItemPlanningTagId, out var name) ? name : null)
                    .Where(x => x != null)
                    .OrderBy(n => n, TagNameComparer.Danish)
                    .ToList();

                var movedAssignees = movedIn.ExceptionSites is { Count: > 0 }
                    ? movedIn.ExceptionSites
                        .Where(s => s.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(s => s.SiteId)
                        .ToList()
                    : arp.PlanningSites?
                        .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(ps => (int)ps.SiteId)
                        .ToList() ?? [];

                var movedModel = new CalendarTaskResponseModel
                {
                    Id = arp.Id,
                    Title = title,
                    StartHour = movedIn.StartHour ?? (isAllDay ? 0 : movedCalConfig?.StartHour ?? 9.0),
                    Duration = movedIn.Duration ?? (isAllDay ? 0 : movedCalConfig?.Duration ?? 1.0),
                    TaskDate = movedIn.NewDate!.Value.ToString("yyyy-MM-dd"),
                    Tags = movedTags,
                    AssigneeIds = movedAssignees,
                    WorkerNames = movedAssignees
                        .Select(id => siteNamesById.GetValueOrDefault(id, string.Empty))
                        .ToList(),
                    BoardId = movedCalConfig?.BoardId ?? defaultBoardId,
                    Color = movedCalConfig?.Color,
                    RepeatType = arp.RepeatType ?? 0,
                    RepeatEvery = arp.RepeatEvery ?? 1,
                    RepeatEndMode = arp.RepeatEndMode,
                    RepeatOccurrences = arp.RepeatOccurrences,
                    RepeatUntilDate = NormalizeRepeatUntilDate(arp.RepeatUntilDate),
                    DayOfWeek = arp.DayOfWeek,
                    DayOfMonth = arp.DayOfMonth,
                    RepeatOrdinalWeek = arp.RepeatOrdinalWeek,
                    RepeatWeekdaysCsv = arp.RepeatWeekdaysCsv,
                    Completed = false,
                    Status = arp.Status,
                    ComplianceEnabled = arp.ComplianceEnabled,
                    PropertyId = arp.PropertyId,
                    IsFromCompliance = false,
                    NextExecutionTime = movedPlanning.NextExecutionTime,
                    PlanningId = movedPlanning.Id,
                    IsAllDay = isAllDay,
                    ExceptionId = movedIn.Id,
                    EformId = arp.AreaRule?.EformId,
                    ItemPlanningTagId = arp.ItemPlanningTagId,
                    DescriptionHtml = description,
                    Translations = translations,
                    Attachments = MapAttachments(arp),
                    WorkerTagIds = workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()),
                    TeamAssigneeIds = TeamAssigneesOf(arp.PropertyId,
                        workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()))
                };

                ApplyOccurrenceFieldOverrides(movedModel, movedIn);

                movedModel.TaskIsExpired = movedIn.NewDate!.Value.Date < dateTimeNow.Date;

                if (ShouldIncludeTask(movedModel, requestModel, effectiveWorkerTagIds))
                {
                    result.Add(movedModel);
                }
            }

            // 2. Query Compliances (past/historical tasks) — reuse pre-loaded data
            var compliances = compliancesInWeek.Concat(completedElsewhereDoneInWeek).ToList();

            // Batch-load AreaRulePlannings for compliances
            var compliancePlanningIds = compliances.Select(x => x.PlanningId).Distinct().ToList();
            var complianceArps = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => compliancePlanningIds.Contains(x.ItemPlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.AreaRule)
                    .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRulePlanningFiles)
                    .ThenInclude(f => f.GoogleOAuthToken)
                .ToListAsync();
            // Lowest-Id live ARP per planning, the report service's pin: nothing makes
            // (ItemPlanningId, non-removed) unique, and ToDictionary would fail the week.
            var complianceArpDict = complianceArps
                .GroupBy(x => x.ItemPlanningId)
                .ToDictionary(g => g.Key, g => g.OrderBy(a => a.Id).First());

            // Batch-load calendar configs for compliance ARPs
            var complianceArpIds = complianceArps.Select(x => x.Id).ToList();
            var complianceCalConfigs = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToDictionaryAsync(x => x.AreaRulePlanningId);

            // Raw worker-tag links per compliance ARP (same round-trip rationale
            // as the recurrence path above).
            var complianceWorkerTagIdsByArpId = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(x => x.TagId).ToList());

            // Top up the #1236 member cache with any (property, tag) pair the recurrence
            // half did not already resolve. Still once per DISTINCT pair across the whole
            // response.
            var compliancePropertyIdByArpId = complianceArps.ToDictionary(x => x.Id, x => x.PropertyId);
            await CacheTeamMembersAsync(complianceWorkerTagIdsByArpId
                .Where(x => compliancePropertyIdByArpId.ContainsKey(x.Key))
                .SelectMany(x => x.Value.Select(tagId => (compliancePropertyIdByArpId[x.Key], tagId))));

            // Top up exceptionsByArp with any exceptions for compliance ARPs not
            // already covered. arpIds now contains all non-Removed plannings
            // (Status filter dropped at line 288); this top-up therefore only
            // fires for compliance rows whose ARP has WorkflowState=Removed —
            // a narrow edge case kept for safety.
            var complianceOnlyArpIds = complianceArpIds.Except(arpIds).ToList();
            if (complianceOnlyArpIds.Count > 0)
            {
                var extraExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => complianceOnlyArpIds.Contains(x.AreaRulePlanningId))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x =>
                        (x.OriginalDate >= weekStart && x.OriginalDate <= weekEnd) ||
                        (x.NewDate.HasValue && x.NewDate.Value >= weekStart && x.NewDate.Value <= weekEnd))
                    .Include(x => x.ExceptionSites)
                    .ToListAsync();
                foreach (var ex in extraExceptions)
                {
                    if (!exceptionsByArp.TryGetValue(ex.AreaRulePlanningId, out var perArpDict))
                    {
                        perArpDict = new Dictionary<DateTime, CalendarOccurrenceException>();
                        exceptionsByArp[ex.AreaRulePlanningId] = perArpDict;
                    }
                    perArpDict[ex.OriginalDate.Date] = ex;
                }
            }

            // #1373 — the logs dated in another week carry their occurrence exception (an
            // IsDeleted marker in particular) on THAT week's date, which the in-week load
            // above did not read.
            if (completedElsewhereDoneInWeek.Count > 0)
            {
                var elsewhereArpIds = completedElsewhereDoneInWeek
                    .Select(c => complianceArpDict.GetValueOrDefault(c.PlanningId)?.Id)
                    .Where(id => id.HasValue)
                    .Select(id => id!.Value)
                    .Distinct()
                    .ToList();
                var elsewhereDates = completedElsewhereDoneInWeek
                    .Select(c => c.Deadline.Date)
                    .Distinct()
                    .ToList();
                var elsewhereExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => elsewhereArpIds.Contains(x.AreaRulePlanningId))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => elsewhereDates.Contains(x.OriginalDate.Date))
                    .Include(x => x.ExceptionSites)
                    .ToListAsync();
                foreach (var ex in elsewhereExceptions)
                {
                    if (!exceptionsByArp.TryGetValue(ex.AreaRulePlanningId, out var perArpDict))
                    {
                        perArpDict = new Dictionary<DateTime, CalendarOccurrenceException>();
                        exceptionsByArp[ex.AreaRulePlanningId] = perArpDict;
                    }
                    perArpDict.TryAdd(ex.OriginalDate.Date, ex);
                }
            }

            // Batch-load tags for compliance ARPs
            var complianceArpTags = await backendConfigurationPnDbContext.AreaRulePlanningTags
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            var complianceTagItemIds = complianceArpTags.Select(x => x.ItemPlanningTagId).Distinct().ToList();
            var compliancePlanningTagNames = await itemsPlanningPnDbContext.PlanningTags
                .Where(x => complianceTagItemIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name);

            // Batch-load compliance plannings so we can read description from Planning.
            // Soft-deleted plannings are INCLUDED — see comment on planningsDict
            // above (line ~300) for the same rationale.
            var compliancePlanningsDict = await itemsPlanningPnDbContext.Plannings
                .Where(x => compliancePlanningIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id);

            // Batch-load the SDK Cases backing these compliance rows so the
            // response can report Completed = (case.Status == 100) per
            // occurrence. Without this lookup the calendar UI's drag/resize
            // gate on task.completed would never fire and completed
            // compliance occurrences would remain visually editable until
            // rejected by the backend guards in MoveTask/ResizeTask.
            var weekComplianceCaseIds = compliances
                .Select(c => c.MicrotingSdkCaseId)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            var weekComplianceCasesById = new Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case>();
            if (weekComplianceCaseIds.Count > 0)
            {
                var sdkCoreForCompletion = await coreHelper.GetCore().ConfigureAwait(false);
                var sdkDbContextForCompletion = sdkCoreForCompletion.DbContextHelper.GetDbContext();
                weekComplianceCasesById = await sdkDbContextForCompletion.Cases
                    .Where(c => weekComplianceCaseIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id);
            }
            ApplyCompletedSiblings(weekComplianceCasesById, weekCompletedSiblings);

            foreach (var compliance in compliances)
            {
                complianceArpDict.TryGetValue(compliance.PlanningId, out var arp);
                if (arp == null) continue;
                CalendarConfiguration calConfig = null;
                complianceCalConfigs.TryGetValue(arp.Id, out calConfig);

                var title = ResolveTaskTitle(arp?.AreaRule?.AreaRuleTranslations, userLanguageId, compliance.ItemName);

                // Per-language title+description so the edit modal can prefill a
                // compliance-backed (past) task's multi-language fields.
                var complianceTranslations = arp?.AreaRule?.AreaRuleTranslations?
                    .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(t => new CommonTranslationsModel { Id = t.Id, LanguageId = t.LanguageId, Name = t.Name, Description = t.Description })
                    .ToList() ?? [];

                var tags = arp != null
                    ? complianceArpTags
                        .Where(x => x.AreaRulePlanningId == arp.Id)
                        .Select(x => compliancePlanningTagNames.TryGetValue(x.ItemPlanningTagId, out var name) ? name : null)
                        .Where(x => x != null)
                        .OrderBy(n => n, TagNameComparer.Danish)
                        .ToList()
                    : [];

                var compIsAllDay = ComputeIsAllDay(arp, calConfig);

                var complianceCompleted = compliance.MicrotingSdkCaseId > 0
                    && weekComplianceCasesById.TryGetValue(compliance.MicrotingSdkCaseId, out var weekSdkCase)
                    && weekSdkCase.Status == 100;

                // Apply any "this"-scope move/resize exception that overrides this past
                // compliance occurrence's date / start-hour. Without this consultation, a
                // user-applied move via MoveTask scope='this' would write an exception that
                // the compliance loop never reads, and the event would snap back to
                // compliance.Deadline on the next fetch. Mirrors the recurrence-expansion
                // loop's exception handling above (around line 313).
                CalendarOccurrenceException complianceException = null;
                if (arp != null
                    && exceptionsByArp.TryGetValue(arp.Id, out var complianceArpExceptions))
                {
                    complianceArpExceptions.TryGetValue(weekRounds.RoundDateOf(compliance), out complianceException);
                }

                // Soft-deleted occurrence: hide it.
                if (complianceException?.IsDeleted == true) continue;

                var compSdkCase = compliance.MicrotingSdkCaseId > 0
                    ? weekComplianceCasesById.GetValueOrDefault(compliance.MicrotingSdkCaseId)
                    : null;

                DateTime effectiveTaskDate;
                if (complianceCompleted
                    && CompletedLogPlacement.DoneDate(compSdkCase?.DoneAtUserModifiable, compSdkCase?.DoneAt)
                        is { } doneDate)
                {
                    // #1373 option B: a completed log is shown on the day it was done — in
                    // this week or not at all (the week holding the done date renders it).
                    if (doneDate < weekStart.Date || doneDate > weekEnd.Date) continue;
                    effectiveTaskDate = doneDate;
                }
                else
                {
                    // Moved out of the current week: hide it here (the destination week's
                    // movedInExceptions pass at line ~387 renders it).
                    if (complianceException?.NewDate is { } movedDate
                        && (movedDate < weekStart || movedDate > weekEnd))
                    {
                        continue;
                    }

                    effectiveTaskDate = complianceException?.NewDate?.Date ?? compliance.Deadline.Date;
                }

                var effectiveStartHour = complianceException?.StartHour ?? calConfig?.StartHour ?? 9.0;
                var effectiveDuration = complianceException?.Duration ?? calConfig?.Duration ?? 1.0;
                var compTaskIsExpired = ComputeTaskIsExpired(compSdkCase, effectiveTaskDate, dateTimeNow);

                var model = new CalendarTaskResponseModel
                {
                    Id = arp?.Id ?? 0,
                    Title = title,
                    StartHour = compIsAllDay ? 0 : effectiveStartHour,
                    Duration = compIsAllDay ? 0 : effectiveDuration,
                    TaskDate = effectiveTaskDate.ToString("yyyy-MM-dd"),
                    Tags = tags,
                    AssigneeIds = arp?.PlanningSites?
                        .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(ps => (int)ps.SiteId)
                        .ToList() ?? [],
                    WorkerNames = arp?.PlanningSites?
                        .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(ps => siteNamesById.GetValueOrDefault((int)ps.SiteId, string.Empty))
                        .ToList() ?? [],
                    BoardId = calConfig?.BoardId ?? defaultBoardId,
                    Color = calConfig?.Color,
                    RepeatType = arp?.RepeatType ?? 0,
                    RepeatEvery = arp?.RepeatEvery ?? 1,
                    RepeatEndMode = arp?.RepeatEndMode,
                    RepeatOccurrences = arp?.RepeatOccurrences,
                    RepeatUntilDate = NormalizeRepeatUntilDate(arp?.RepeatUntilDate),
                    DayOfWeek = arp?.DayOfWeek,
                    DayOfMonth = arp?.DayOfMonth,
                    RepeatOrdinalWeek = arp?.RepeatOrdinalWeek,
                    RepeatWeekdaysCsv = arp?.RepeatWeekdaysCsv,
                    Completed = complianceCompleted,
                    // Completion metadata for the task card — compSdkCase and
                    // siteNamesById are already batch-loaded above, so this
                    // adds no DB round-trips.
                    DoneByName = complianceCompleted && compSdkCase?.SiteId != null
                        ? siteNamesById.GetValueOrDefault(compSdkCase.SiteId.Value)
                        : null,
                    DoneAt = complianceCompleted
                        ? compSdkCase?.DoneAtUserModifiable ?? compSdkCase?.DoneAt
                        : null,
                    TaskIsExpired = compTaskIsExpired,
                    // Orphan compliance rows (no live ARP) render as dimmed
                    // inactive — visually distinct from a healthy active row.
                    Status = arp?.Status ?? false,
                    ComplianceEnabled = arp?.ComplianceEnabled ?? false,
                    PropertyId = compliance.PropertyId,
                    ComplianceId = compliance.Id,
                    IsFromCompliance = true,
                    Deadline = compliance.Deadline,
                    PlanningId = compliance.PlanningId,
                    IsAllDay = compIsAllDay,
                    EformId = arp?.AreaRule?.EformId,
                    // #1371 — the completed sibling's case when another worker completed it.
                    SdkCaseId = compSdkCase?.Id ?? compliance.MicrotingSdkCaseId,
                    ItemPlanningTagId = arp?.ItemPlanningTagId,
                    DescriptionHtml = compliancePlanningsDict.TryGetValue(compliance.PlanningId, out var cp)
                        ? cp.Description
                        : null,
                    Translations = complianceTranslations,
                    Attachments = MapAttachments(arp),
                    ExceptionId = complianceException?.Id,
                    WorkerTagIds = arp != null
                        ? complianceWorkerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>())
                        : new List<int>(),
                    // #1236. An orphan compliance row has no live ARP and therefore no
                    // worker tags, so it gets the empty list — same as its AssigneeIds.
                    TeamAssigneeIds = arp != null
                        ? TeamAssigneesOf(arp.PropertyId,
                            complianceWorkerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>()))
                        : new List<int>(),
                };

                ApplyOccurrenceFieldOverrides(model, complianceException);

                if (ShouldIncludeTask(model, requestModel, effectiveWorkerTagIds))
                {
                    result.Add(model);
                }
            }

            return new OperationDataResult<List<CalendarTaskResponseModel>>(true, result);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.GetTasksForWeek: {Message}", e.Message);
            return new OperationDataResult<List<CalendarTaskResponseModel>>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    public async Task<OperationDataResult<List<CalendarTaskResponseModel>>> Index(
        CalendarTaskIndexRequestModel requestModel)
    {
        try
        {
            var filters = requestModel.Filters;
            var userLanguageId = (await userService.GetCurrentUserLanguage()).Id;

            var query = backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.AreaRule)
                    .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRulePlanningTags)
                .AsNoTracking()
                .AsQueryable();

            if (filters.PropertyIds.Any())
                query = query.Where(x => filters.PropertyIds.Contains(x.PropertyId));
            if (filters.Status != null)
                query = query.Where(x => x.Status == filters.Status.Value);
            if (filters.ComplianceEnabled != null)
                query = query.Where(x => x.ComplianceEnabled == filters.ComplianceEnabled.Value);
            if (filters.EformIds.Any())
                query = query.Where(x => x.AreaRule.EformId.HasValue && filters.EformIds.Contains(x.AreaRule.EformId.Value));
            if (filters.AssignToIds.Any())
            {
                // #1233 — the same assignee semantics ShouldIncludeTask applies on the
                // week view: an event assigned to a worker tag ("team") instead of to
                // named individuals has no PlanningSites row for the team's members, so
                // the explicit-assignee match alone hid it from the people in it.
                //
                // Resolved ONCE, before the predicate: this is composed into an EF query,
                // so the tag set has to be a plain list of ids the provider can push down
                // as an IN (...). IWorkerTagMembershipService owns the membership rule —
                // it is not restated here, and must not be.
                //
                // The site match below is unchanged and the tag match is OR'd beside it,
                // so this can only widen the result. With no live membership the list is
                // empty, the tag half can never match, and the result is what it was.
                //
                // Property scope (#1256): this list spans properties, and a team only
                // reaches its members linked to the EVENT'S property. So the tag half is
                // resolved per property — the teams each requested worker is in WHILE
                // linked to that property — and matched against each event's own
                // property, rather than as one flat tag list that would let a worker on
                // property A match a team event on property B they are never deployed.
                var teamTagIdsByPropertyId = await workerTagMembershipService
                    .GetTagIdsForSitesByPropertyAsync(filters.AssignToIds)
                    .ConfigureAwait(false);
                var teamMatchedArpIds = await WorkerTagAssignmentQueries
                    .ArpIdsAssignedToTeamsOnPropertiesAsync(
                        backendConfigurationPnDbContext, teamTagIdsByPropertyId)
                    .ConfigureAwait(false);

                query = query.Where(x => x.PlanningSites
                        .Where(z => z.WorkflowState != Constants.WorkflowStates.Removed)
                        .Any(y => filters.AssignToIds.Contains(y.SiteId))
                    || teamMatchedArpIds.Contains(x.Id));
            }
            if (filters.TagIds.Any())
            {
                foreach (var tagId in filters.TagIds)
                {
                    query = query.Where(x =>
                        x.AreaRulePlanningTags
                            .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                            .Any(y => y.ItemPlanningTagId == tagId)
                        || (x.ItemPlanningTagId.HasValue && x.ItemPlanningTagId.Value == tagId));
                }
            }
            if (filters.BoardIds.Any())
            {
                var boardArpIds = await backendConfigurationPnDbContext.CalendarConfigurations
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.BoardId.HasValue && filters.BoardIds.Contains(x.BoardId.Value))
                    .Select(x => x.AreaRulePlanningId)
                    .Distinct()
                    .ToListAsync();
                query = query.Where(x => boardArpIds.Contains(x.Id));
            }

            var areaRulePlannings = await query.ToListAsync();

            // #1376 — an ACTIVE row needs a live items-planning Planning to be a task:
            // without one it cannot be opened (UpdateTask answers TaskNotFound) and
            // never deploys. Legacy area rules leave such rows behind (ItemPlanningId
            // 0, or pointing at a removed or missing Planning), and they showed up as
            // "Aktiv" tasks with no eForm. Inactive rows stay listed: deactivation
            // keeps or clears the Planning, so a missing one is normal there.
            var activePlanningIds = areaRulePlannings
                .Where(x => x.Status && x.ItemPlanningId > 0)
                .Select(x => x.ItemPlanningId)
                .Distinct().ToList();
            var livePlanningIds = (await itemsPlanningPnDbContext.Plannings
                    .Where(x => activePlanningIds.Contains(x.Id))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => x.Id)
                    .ToListAsync())
                .ToHashSet();
            areaRulePlannings = areaRulePlannings
                .Where(x => !x.Status || livePlanningIds.Contains(x.ItemPlanningId))
                .ToList();

            var arpIds = areaRulePlannings.Select(x => x.Id).ToList();

            var calConfigsList = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .ToListAsync();
            var calConfigsDict = calConfigsList
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionary(g => g.Key, g => g.First());

            // Raw worker-tag links per ARP so the list/edit round-trips assigned tags.
            var workerTagIdsByArpId = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(x => x.TagId).ToList());

            // #1236 — live members per distinct worker tag, resolved BEFORE the
            // projection below because that projection is a synchronous Select. One
            // batched round trip for every tag in the result, and none at all when
            // nothing is team-assigned.
            //
            // Property scope (#1256): each event's team is expanded against the event's
            // OWN property (this list spans properties), so the pairs are
            // (arp.PropertyId, tagId) — still one batched call for the whole result.
            var propertyIdByArpId = areaRulePlannings.ToDictionary(x => x.Id, x => x.PropertyId);
            var memberSiteIdsByPropertyAndTag = await workerTagMembershipService
                .GetLiveMemberSiteIdsByPropertyAndTagAsync(workerTagIdsByArpId
                    .Where(x => propertyIdByArpId.ContainsKey(x.Key))
                    .SelectMany(x => x.Value.Select(tagId => (propertyIdByArpId[x.Key], tagId)))
                    .Distinct()
                    .ToList())
                .ConfigureAwait(false);

            var planningTagIds = areaRulePlannings
                .SelectMany(x => x.AreaRulePlanningTags
                    .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(y => y.ItemPlanningTagId))
                .Concat(areaRulePlannings.Where(x => x.ItemPlanningTagId.HasValue).Select(x => x.ItemPlanningTagId.Value))
                .Distinct().ToList();
            var planningTagNames = await itemsPlanningPnDbContext.PlanningTags
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => planningTagIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name);

            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdkDbContext = core.DbContextHelper.GetDbContext();
            var siteIds = areaRulePlannings
                .SelectMany(x => x.PlanningSites
                    .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(y => (int)y.SiteId))
                .Distinct().ToList();
            var siteNamesById = await sdkDbContext.Sites
                .Where(s => siteIds.Contains((int)s.Id))
                .ToDictionaryAsync(s => (int)s.Id, s => s.Name ?? string.Empty);

            // #1385 — team names for the "Assigned to" column, so a team-only task does
            // not read as unassigned.
            var workerTagIds = workerTagIdsByArpId.Values.SelectMany(x => x).Distinct().ToList();
            var workerTagNamesById = workerTagIds.Count == 0
                ? new Dictionary<int, string>()
                : await sdkDbContext.Tags
                    .AsNoTracking()
                    .Where(t => workerTagIds.Contains(t.Id) && t.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToDictionaryAsync(t => t.Id, t => t.Name ?? string.Empty);

            // #1302 / #1140 — upcoming occurrences per recurring series. TaskDate
            // below is the SERIES START, so opening the edit modal on it made
            // every series that started in the past read-only. The dates come
            // from the calendar's own iterators (GetUpcomingOccurrenceDates);
            // this block only batch-loads what they need: the items-planning
            // Planning rows (unfiltered by WorkflowState, like GetTasksForWeek —
            // an inactive task's Planning is soft-deleted) and the occurrence
            // exceptions that take a rule date off the calendar.
            var upcomingFrom = UtcNow().Date.AddDays(-1);
            var recurringArps = areaRulePlannings.Where(x => x.RepeatType is > 0).ToList();
            var recurringPlanningIds = recurringArps.Select(x => x.ItemPlanningId).Distinct().ToList();
            var recurringPlanningsById = recurringPlanningIds.Count == 0
                ? new Dictionary<int, Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning>()
                : await itemsPlanningPnDbContext.Plannings
                    .AsNoTracking()
                    .Where(x => recurringPlanningIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id);
            var recurringArpIds = recurringArps.Select(x => x.Id).ToList();
            var suppressedDatesByArpId = recurringArpIds.Count == 0
                ? new Dictionary<int, HashSet<DateTime>>()
                : (await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                        .AsNoTracking()
                        .Where(x => recurringArpIds.Contains(x.AreaRulePlanningId))
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(x => x.OriginalDate >= upcomingFrom)
                        .Select(x => new { x.AreaRulePlanningId, x.OriginalDate, x.IsDeleted, x.NewDate })
                        .ToListAsync())
                    .Where(x => x.IsDeleted
                                || (x.NewDate.HasValue && x.NewDate.Value.Date != x.OriginalDate.Date))
                    .GroupBy(x => x.AreaRulePlanningId)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.OriginalDate.Date).ToHashSet());

            List<string>? UpcomingOccurrencesOf(AreaRulePlanning arp)
            {
                if (!(arp.RepeatType is > 0)
                    || !recurringPlanningsById.TryGetValue(arp.ItemPlanningId, out var planning))
                {
                    return null;
                }

                return GetUpcomingOccurrenceDates(planning, arp, upcomingFrom,
                        suppressedDatesByArpId.GetValueOrDefault(arp.Id, []),
                        UpcomingOccurrenceCount)
                    .Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .ToList();
            }

            var rows = areaRulePlannings.Select(arp =>
            {
                calConfigsDict.TryGetValue(arp.Id, out var calConfig);
                var translations = (arp.AreaRule?.AreaRuleTranslations ?? new List<AreaRuleTranslation>())
                    .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(t => new CommonTranslationsModel { Id = t.Id, LanguageId = t.LanguageId, Name = t.Name, Description = t.Description })
                    .ToList();
                var title = translations.FirstOrDefault(t => t.LanguageId == userLanguageId)?.Name
                    ?? translations.FirstOrDefault()?.Name ?? "";
                var description = translations.FirstOrDefault(t => t.LanguageId == userLanguageId)?.Description
                    ?? translations.FirstOrDefault()?.Description;
                var assigneeIds = (arp.PlanningSites ?? new List<PlanningSite>())
                    .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(ps => (int)ps.SiteId).ToList();
                var tags = (arp.AreaRulePlanningTags ?? new List<AreaRulePlanningTag>())
                    .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(t => planningTagNames.TryGetValue(t.ItemPlanningTagId, out var n) ? n : null)
                    .Where(n => n != null)
                    .OrderBy(n => n, TagNameComparer.Danish)
                    .ToList();

                // Same derivation GetTasksForWeek uses, so the list and the grid
                // agree: an unconfigured series is all-day only when it has no
                // real recurrence; otherwise it defaults to 09:00-10:00.
                var indexIsAllDay = ComputeIsAllDay(arp, calConfig);

                var arpWorkerTagIds = workerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>());
                var teamAssigneeIds = new List<int>();
                var seenTeamAssigneeIds = new HashSet<int>();
                foreach (var workerTagId in arpWorkerTagIds)
                {
                    if (!memberSiteIdsByPropertyAndTag.TryGetValue((arp.PropertyId, workerTagId), out var memberSiteIds)) continue;
                    foreach (var memberSiteId in memberSiteIds)
                    {
                        if (seenTeamAssigneeIds.Add(memberSiteId))
                        {
                            teamAssigneeIds.Add(memberSiteId);
                        }
                    }
                }

                return new CalendarTaskResponseModel
                {
                    Id = arp.Id,
                    Title = title,
                    IsAllDay = indexIsAllDay,
                    StartHour = indexIsAllDay ? 0 : calConfig?.StartHour ?? 9.0,
                    Duration = indexIsAllDay ? 0 : calConfig?.Duration ?? 1.0,
                    TaskDate = arp.StartDate?.ToString("yyyy-MM-dd") ?? "",
                    Tags = tags,
                    AssigneeIds = assigneeIds,
                    WorkerNames = assigneeIds.Select(id => siteNamesById.GetValueOrDefault(id, string.Empty)).ToList(),
                    BoardId = calConfig?.BoardId,
                    Color = calConfig?.Color,
                    RepeatType = arp.RepeatType ?? 0,
                    RepeatEvery = arp.RepeatEvery ?? 1,
                    RepeatEndMode = arp.RepeatEndMode,
                    RepeatOccurrences = arp.RepeatOccurrences,
                    RepeatUntilDate = NormalizeRepeatUntilDate(arp.RepeatUntilDate),
                    DayOfWeek = arp.DayOfWeek,
                    DayOfMonth = arp.DayOfMonth,
                    RepeatOrdinalWeek = arp.RepeatOrdinalWeek,
                    RepeatWeekdaysCsv = arp.RepeatWeekdaysCsv,
                    Status = arp.Status,
                    ComplianceEnabled = arp.ComplianceEnabled,
                    PropertyId = arp.PropertyId,
                    PlanningId = arp.ItemPlanningId,
                    EformId = arp.AreaRule?.EformId,
                    ItemPlanningTagId = arp.ItemPlanningTagId,
                    DescriptionHtml = description,
                    Translations = translations,
                    WorkerTagIds = arpWorkerTagIds,
                    WorkerTagNames = arpWorkerTagIds
                        .Select(id => workerTagNamesById.GetValueOrDefault(id, string.Empty))
                        .ToList(),
                    // #1236 — the team half of the assignment, beside AssigneeIds. This
                    // list feeds the complete modal's "assigned to this event" group;
                    // AssigneeIds alone still drives its pre-select.
                    TeamAssigneeIds = teamAssigneeIds,
                    UpcomingOccurrenceDates = UpcomingOccurrencesOf(arp),
                };
            }).ToList();

            if (!string.IsNullOrWhiteSpace(filters.NameFilter))
            {
                var needle = filters.NameFilter.Trim().ToLowerInvariant();
                rows = rows.Where(r => (r.Title ?? "").ToLowerInvariant().Contains(needle)
                                       || r.Id.ToString().Contains(needle)).ToList();
            }

            var sorted = QueryHelper.AddSortToQuery(rows.AsQueryable(), requestModel.Pagination).ToList();
            return new OperationDataResult<List<CalendarTaskResponseModel>>(true, sorted);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.Index: {Message}", e.Message);
            return new OperationDataResult<List<CalendarTaskResponseModel>>(false,
                localizationService.GetString("ErrorWhileObtainingTasks"));
        }
    }

    public async Task<OperationDataResult<int>> CreateTask(CalendarTaskCreateRequestModel createModel)
    {
        try
        {
            // Recover the user's intended local day before any .Date/.DayOfWeek
            // read (#966) — see NormalizeStartDateToLocalDay. The weekday this
            // derives (createModel.StartDate.DayOfWeek) is persisted as the
            // series anchor below, so a tz-shifted value would re-anchor the
            // recurrence to the wrong weekday.
            createModel.StartDate = NormalizeStartDateToLocalDay(createModel.StartDate);
            // Same recovery for the repeat-until DAY (#1293): the FE used to send
            // it as toISOString() (UTC+1 "10 Dec" → 2026-12-09T23:00Z). Persist
            // the intended calendar day at midnight.
            createModel.RepeatUntilDate = NormalizeRepeatUntilDate(createModel.RepeatUntilDate);

            // NOTE (#1122): there is deliberately NO "cannot create in the past"
            // guard here any more. Back-dating a series is a first-class action —
            // the task-list batch "change start date" feeds an arbitrary anchor
            // through this path so a past-dated series can be re-created and its
            // missed occurrences backfilled as overdue. Callers that still want a
            // future-only anchor must enforce that themselves.

            // Validate: at least one worker or team must be assigned. An event
            // with neither has no one to perform it (task-wizard would save it
            // NotActive), so reject it here with a clear error. A team-only
            // event is valid: hasWorkerTags is handed to task-wizard so it
            // keeps the chosen status (#1322).
            var hasExplicitSites = createModel.Sites is { Count: > 0 };
            var hasWorkerTags = createModel.WorkerTagIds is { Count: > 0 };
            if (!hasExplicitSites && !hasWorkerTags)
            {
                return new OperationDataResult<int>(false,
                    localizationService.GetString("AtLeastOneWorkerMustBeAssigned"));
            }

            // #1323 — validated before anything is created, so a bad source or an
            // over-quota selection never leaves a half-copied task behind.
            List<AreaRulePlanningFile> inheritedAttachments = [];
            if (createModel.CopyAttachmentsFromTaskId is > 0 and var sourceTaskId)
            {
                (inheritedAttachments, var attachmentError) = await TaskAttachmentCopyHelper.ResolveAsync(
                    backendConfigurationPnDbContext, sourceTaskId, createModel.AttachmentIds,
                    MaxAttachmentsPerPlanning);
                if (attachmentError != null)
                {
                    return new OperationDataResult<int>(false, localizationService.GetString(attachmentError));
                }
            }

            // Resolve FolderId: if not provided, find or create the "00. Logbøger" folder
            var resolvedFolderId = createModel.FolderId;
            if (resolvedFolderId is null or 0)
            {
                resolvedFolderId = await ResolveOrCreateLogbøgerFolderAsync(createModel.PropertyId);
            }

            // Build TaskWizardCreateModel from the calendar request
            var wizardModel = new TaskWizardCreateModel
            {
                PropertyId = createModel.PropertyId,
                FolderId = resolvedFolderId,
                ItemPlanningTagId = createModel.ItemPlanningTagId,
                TagIds = createModel.TagIds,
                Translates = createModel.Translates,
                EformId = createModel.EformId,
                StartDate = createModel.StartDate,
                RepeatType = (Infrastructure.Enums.RepeatType)createModel.RepeatType,
                RepeatEvery = createModel.RepeatEvery,
                Status = (Infrastructure.Enums.TaskWizardStatuses)createModel.Status,
                Sites = createModel.Sites,
                HasWorkerTags = hasWorkerTags,
                ComplianceEnabled = createModel.ComplianceEnabled
            };

            var result = await taskWizardService.CreateTask(wizardModel);
            if (!result.Success)
            {
                return new OperationDataResult<int>(false, result.Message);
            }

            // #1384 — the wizard filled the explicit sites' languages; the reconcile
            // below fills the teams'. Either one missing a translation is a notice.
            var translationsIncomplete = wizardModel.TranslationsIncomplete;

            // Find the AreaRulePlanning created by TaskWizard for this specific task
            var latestArp = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.PropertyId == createModel.PropertyId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.AreaRule)
                .Where(x => x.AreaRule.CreatedInGuide == true)
                .Where(x => x.AreaRule.EformId == createModel.EformId)
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();

            if (latestArp != null)
            {
                // Persist repeat-end and weekday-CSV fields. The CSV column is
                // always written (including null) so changing a multi-day
                // weekly back to a single-day rule clears the stale list. The
                // DayOfMonth column follows the same "always clear stale"
                // rule — switching from monthly back to weekly nukes the
                // previously-saved DOM, so a future switch-back-to-monthly
                // doesn't silently resurrect a stale value.
                var hasRepeatEndChange = createModel.RepeatEndMode.HasValue;
                latestArp.RepeatWeekdaysCsv = createModel.RepeatWeekdaysCsv;
                latestArp.DayOfMonth = createModel.DayOfMonth ?? 0;
                latestArp.RepeatOrdinalWeek = createModel.RepeatOrdinalWeek;
                // Capture the planned weekday so the monthlyByDay iterator (Nth
                // weekday of month) has the target weekday available, and so a
                // plain weekly rule reports the correct weekday in the edit
                // dialog instead of defaulting to Sunday (DayOfWeek=0) when the
                // FE sends a null weekday CSV (#929). An Nth-weekday rule takes
                // the weekday the dialog picked, not the clicked cell's (#1294).
                var weekdayWritten = ApplyRuleWeekday(latestArp, createModel.RepeatType,
                    createModel.StartDate, anchorMoved: false, storedDayOfWeek: null);
                if (hasRepeatEndChange)
                {
                    latestArp.RepeatEndMode = createModel.RepeatEndMode;
                    latestArp.RepeatOccurrences = createModel.RepeatOccurrences;
                    latestArp.RepeatUntilDate = createModel.RepeatUntilDate;
                }
                await latestArp.Update(backendConfigurationPnDbContext);

                // Persist description on the linked Planning row (not on ARP)
                var planning = await itemsPlanningPnDbContext.Plannings
                    .FirstOrDefaultAsync(x => x.Id == latestArp.ItemPlanningId
                        && x.WorkflowState != Constants.WorkflowStates.Removed);
                if (planning != null)
                {
                    planning.Description = createModel.DescriptionHtml ?? string.Empty;
                    planning.RepeatOrdinalWeek = createModel.RepeatOrdinalWeek;
                    // #1294 — the scheduler snaps with planning.DayOfWeek; keep it
                    // equal to the ARP's weekday (the single source of truth).
                    if (weekdayWritten)
                    {
                        planning.DayOfWeek = (DayOfWeek)latestArp.DayOfWeek;
                    }
                    SnapWeeklyNextExecutionToRule(planning, latestArp); // #1375
                    planning.UpdatedByUserId = userService.UserId;
                    await planning.Update(itemsPlanningPnDbContext);
                }

                var calConfig = new CalendarConfiguration
                {
                    AreaRulePlanningId = latestArp.Id,
                    StartHour = createModel.StartHour,
                    Duration = createModel.Duration,
                    BoardId = createModel.BoardId,
                    Color = createModel.Color,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId
                };
                await calConfig.Create(backendConfigurationPnDbContext);

                // Persist worker-tag links against the created event. The id is
                // latestArp.Id (TaskWizard's CreateTask does not surface the ARP
                // id directly — we correlate it via the latest matching ARP above).
                if (createModel.WorkerTagIds is { Count: > 0 })
                {
                    foreach (var tagId in createModel.WorkerTagIds.Distinct())
                    {
                        var link = new AreaRulePlanningWorkerTag
                        {
                            AreaRulePlanningId = latestArp.Id,
                            TagId = tagId,
                            CreatedByUserId = userService.UserId,
                            UpdatedByUserId = userService.UserId
                        };
                        await link.Create(backendConfigurationPnDbContext);
                    }
                }

                await TaskAttachmentCopyHelper.CopyAsync(
                    backendConfigurationPnDbContext, inheritedAttachments, latestArp.Id, userService.UserId);

                // Reconcile the new event so an already-deployed current week
                // picks up the effective recipient set (explicit PlanningSites ∪
                // live worker-tag members). Idempotent; no-op if removed/inactive.
                translationsIncomplete |= await reconciliationService.ReconcileEventAsync(latestArp.Id);
            }

            // latestArp may be null in the rare edge case where TaskWizard
            // succeeded but did not produce an ARP we can correlate to (e.g.
            // EformId resolution skew). Return success with id=0 — frontend
            // treats 0 as "no id, skip post-save uploads".
            return new OperationDataResult<int>(true,
                TaskTranslationNotice.Append(localizationService,
                    localizationService.GetString("CalendarTaskCreatedSuccessfully"), translationsIncomplete),
                latestArp?.Id ?? 0);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.CreateTask: {Message}", e.Message);
            return new OperationDataResult<int>(false,
                $"{localizationService.GetString("ErrorWhileCreatingCalendarTask")}: {e.Message}");
        }
    }

    // A browser at a non-zero UTC offset serialises a picked local-midnight
    // date via Date.toISOString() as an instant shifted by that offset — a
    // UTC+2 user picking "Fri 3 Jul" sends 2026-07-02T22:00:00.000Z. Reading
    // .Date/.DayOfWeek off that raw value yields the WRONG calendar day (Thu 2
    // Jul) and re-anchors a recurring series to the wrong weekday (#966).
    // OriginalDate is immune because the FE sends it at midnight UTC and the BE
    // parses it AssumeUniversal|AdjustToUniversal — StartDate carried a
    // wall-clock time and skipped that normalisation, the asymmetry that is the
    // bug. The server cannot know the browser offset, but a picked date always
    // means a midnight, so round to the NEAREST midnight (UTC) to recover the
    // intended local day. This is correct for every inhabited browser offset
    // (UTC−11 … UTC+14): their local midnight serialises within 12h of a UTC
    // midnight, so it rounds back to the intended day. Only the uninhabited
    // UTC−12 boundary (local midnight == exactly T12:00Z) would round forward a
    // day. A value already at midnight (a tz-stable instant, or the date-only
    // string the FE now sends) is unchanged. Applied once at each entry point so
    // every downstream .Date/.DayOfWeek read sees the corrected day.
    // internal (not private) so #1122 §4's change-start-date PREVIEW can compute
    // the same anchor UpdateTask will persist. The preview has to answer
    // "same recurrence period or not?" about the POST-save anchor, and that
    // anchor is this function's output — re-implementing the rounding in the
    // preview would put a second, drifting copy of the #966 fix in the codebase.
    internal static DateTime NormalizeStartDateToLocalDay(DateTime startDate)
    {
        var shifted = DateTime.SpecifyKind(startDate, DateTimeKind.Utc).AddHours(12);
        return new DateTime(shifted.Year, shifted.Month, shifted.Day, 0, 0, 0, DateTimeKind.Utc);
    }

    // #1293 — RepeatUntilDate is a calendar DAY ("til og med 10. december" =
    // the series appears for the last time ON 10 Dec), never an instant. Rows
    // written before #1293 hold the browser's local midnight serialised as UTC
    // (UTC+1 → 2026-12-09T23:00, UTC+2 → 22:00), so reading .Date off them
    // yields the day BEFORE the one the user picked. The same nearest-midnight
    // rounding as NormalizeStartDateToLocalDay recovers the intended day for
    // every inhabited offset, and is a no-op on a value already at midnight
    // (the date-only "yyyy-MM-dd" the FE sends now). Applied on write AND on
    // every read (end bound, backfill, response DTOs), so legacy rows are
    // corrected without a data migration. Returned as a Kind=Unspecified
    // midnight so it serialises as "yyyy-MM-ddT00:00:00" — a day, not an
    // instant the browser would shift by its offset.
    internal static DateTime? NormalizeRepeatUntilDate(DateTime? repeatUntilDate)
    {
        if (!repeatUntilDate.HasValue)
        {
            return null;
        }

        var day = NormalizeStartDateToLocalDay(repeatUntilDate.Value);
        return DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
    }

    public async Task<OperationResult> UpdateTask(CalendarTaskUpdateRequestModel updateModel)
    {
        try
        {
            // Recover the user's intended local day before any .Date/.DayOfWeek
            // read (#966). Covers all scopes (this/thisAndFollowing/all) and the
            // wizard StartDate handed off below.
            updateModel.StartDate = NormalizeStartDateToLocalDay(updateModel.StartDate);
            updateModel.RepeatUntilDate = NormalizeRepeatUntilDate(updateModel.RepeatUntilDate); // #1293

            // NOTE (#1122): no past-date guard here either — see CreateTask.
            // Re-anchoring an existing series backwards is exactly what the
            // task-list batch "change start date" does, and BuildUpdateModel's
            // synthetic "nearest future same-weekday" anchor only ever existed to
            // dodge the guard that used to sit on this line.

            // Validate: at least one worker or team must remain assigned.
            // Clearing both would leave no one to perform the task (same as the
            // Create path); reject rather than silently producing an inactive
            // task. A team-only task stays active (#1322).
            var hasExplicitSites = updateModel.Sites is { Count: > 0 };
            var hasWorkerTags = updateModel.WorkerTagIds is { Count: > 0 };
            if (!hasExplicitSites && !hasWorkerTags)
            {
                return new OperationResult(false,
                    localizationService.GetString("AtLeastOneWorkerMustBeAssigned"));
            }

            // #1135 — resolve a missing FolderId to the task's current folder
            // HERE, before any scope handler runs, not only inside the wizard.
            //
            // The wizard has its own "null means unchanged" rule (see
            // BackendConfigurationTaskWizardService.UpdateTask) and that is the
            // defence that matters for direct wizard callers. But it only runs
            // once UpdateTaskThisAndFollowing has already COMMITTED its
            // past-occurrence backfill anchors and, on a date change, the
            // series re-anchor — so any wizard-level refusal there lands
            // half-applied: series moved, task not updated. Deciding the folder
            // up front means every scope either proceeds with a usable value or
            // is refused before it has written anything.
            //
            // Scope "this" (UpdateTaskThisOccurrence) never reads FolderId at
            // all; it is included only so a task whose folder cannot be
            // resolved fails the same way on every scope.
            //
            // `0` counts as unset alongside `null`, matching CreateTask's
            // `resolvedFolderId is null or 0` above — this closes a pre-existing
            // asymmetry between the two paths rather than a new regression.
            // Both entity columns are non-nullable `int`, so 0 is the CLR
            // default a legacy row carries, and a live caller sends it:
            // BackendConfigurationTaskListService.BuildUpdateModel copies
            // `FolderId = arp.FolderId` (an `int`), and every task-list batch
            // action routes that model through here. Treating 0 as a real id
            // would overwrite AreaRule.FolderId — the only surviving folder on
            // exactly the legacy row the fallback below exists for — with 0,
            // after which the row is unhealable: both fallback candidates are
            // then 0 and every later edit is refused.
            if (updateModel.FolderId is null or 0)
            {
                // The AreaRule projection is an INNER JOIN, so a live ARP whose
                // AreaRule row is hard-deleted reports TaskNotFound here. That
                // is broken data only, and the wizard dereferences the same
                // navigation unconditionally further down, so such a row could
                // never have been updated anyway.
                var currentFolder = await backendConfigurationPnDbContext.AreaRulePlannings
                    .Where(x => x.Id == updateModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new { x.FolderId, AreaRuleFolderId = x.AreaRule.FolderId })
                    .FirstOrDefaultAsync();
                if (currentFolder == null)
                {
                    return new OperationResult(false, localizationService.GetString("TaskNotFound"));
                }

                // Same precedence as the wizard: the planning row's folder, and
                // the AreaRule's only when the planning row never got one.
                //
                // May resolve to 0, and that is NOT refused: a task that was
                // never filed under a folder is an ordinary shape (many
                // fixtures and real rows have none), and the contract this
                // implements is "null means unchanged", not "must have a
                // folder". The wizard turns a 0 into a skip of every folder
                // write rather than a write of 0 — see its own
                // `hasResolvedFolder`.
                updateModel.FolderId = currentFolder.FolderId > 0
                    ? currentFolder.FolderId
                    : currentFolder.AreaRuleFolderId;
            }

            // #1297 — defence in depth: every scope below writes updateModel.BoardId
            // verbatim (CalendarConfiguration.BoardId for "all"/"thisAndFollowing",
            // CalendarOccurrenceException.BoardId for "this"), so a stale or
            // crafted id of ANOTHER property's calendar would silently land here.
            // Checked before any scope handler writes anything.
            var boardRejection = await ValidateBoardBelongsToPropertyAsync(updateModel);
            if (boardRejection != null)
            {
                return boardRejection;
            }

            // Scope-aware edit (issue #885). "this"/"thisAndFollowing" must NOT
            // relocate the series anchor (which the task wizard's StartDate
            // write does); they record per-occurrence overrides on a
            // CalendarOccurrenceException instead, mirroring MoveTask/
            // ResizeTask/DeleteTask. Only "all" (the default) falls through to
            // the full-series wizard update below.
            var scope = updateModel.Scope ?? "all";

            // Scope only diverges for a recurring series. A one-off event has a
            // single occurrence, so "this"/"thisAndFollowing" are equivalent to
            // "all". The frontend defaults a non-recurring edit's scope to
            // "this" (and always sends originalDate); without this guard such an
            // edit would be stored as an occurrence exception instead of
            // updating the event itself.
            if (scope != "all")
            {
                var isRecurringSeries = await backendConfigurationPnDbContext.AreaRulePlannings
                    .Where(x => x.Id == updateModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .AnyAsync(x => x.RepeatType.HasValue && x.RepeatType.Value > 0);
                if (!isRecurringSeries)
                {
                    scope = "all";
                }
            }

            if (scope == "this" && !string.IsNullOrEmpty(updateModel.OriginalDate))
            {
                return await UpdateTaskThisOccurrence(updateModel);
            }
            if (scope == "thisAndFollowing" && !string.IsNullOrEmpty(updateModel.OriginalDate))
            {
                return await UpdateTaskThisAndFollowing(updateModel);
            }

            // scope == "all": full-series update via the wizard. Preserve the
            // series anchor when the edited occurrence's date was NOT changed
            // (a time/field-only edit) — otherwise the wizard would relocate
            // StartDate onto the clicked occurrence and drop earlier
            // occurrences, the same #885 symptom for the "all" case (E08 wants
            // every occurrence, past and future, to reflect the change). A
            // genuine date change, or a one-off (whose anchor == its own date),
            // still flows through to relocate as before.
            var wizardStartDate = updateModel.StartDate;
            // The series anchor as it stands BEFORE this edit. Read once, here,
            // because the wizard call below overwrites it and #1122 §3's
            // relocate-vs-retract gate needs the pre-edit value. (This read used
            // to sit inside the !dateChanged branch; hoisting it is behaviour-
            // preserving — same query, same single execution per request.)
            var previousStartDate = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == updateModel.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.StartDate)
                .FirstOrDefaultAsync();
            // Whether this "all" edit actually moves the occurrence date (and so
            // potentially re-patterns the rule). A pure time/field edit keeps the
            // anchor and must not relocate any past Compliance rows (#960).
            var dateChanged = true;
            // The occurrence the user actually had open, when there was one.
            // Needed by the #1122 §3 gate below, which must compare the date the
            // new anchor REPLACES — not the series anchor, see there.
            DateTime? originalOccurrenceDate = null;
            if (!string.IsNullOrEmpty(updateModel.OriginalDate))
            {
                var parsedOriginalDate = DateTime.Parse(updateModel.OriginalDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                originalOccurrenceDate = parsedOriginalDate;
                if (updateModel.StartDate.Date == parsedOriginalDate)
                {
                    dateChanged = false;
                    if (previousStartDate.HasValue)
                    {
                        wizardStartDate = previousStartDate.Value;
                    }
                }
            }

            // #1289 — an Nth-weekday-of-month rule whose anchor moves must take
            // its ordinal FROM THE NEW DATE, exactly like MoveTask (#926) and
            // the edit modal's reanchorMetaToDate (#960). The request's ordinal
            // cannot be trusted here: the task-list batch actions build this
            // model from the STORED rule (BuildUpdateModel copies
            // arp.RepeatOrdinalWeek verbatim), so "2nd Thursday" moved to Mon 7
            // Sept arrived as ordinal 2 and became "2nd Monday" while 7 Sept is
            // the 1st Monday. Re-deriving on the server also covers direct API
            // callers. Done BEFORE any write so the arp, the mirrored
            // planning.RepeatOrdinalWeek (read by the scheduler), the #1122
            // relocate/retract gate and the past-series backfill all see the
            // same corrected ordinal. Rules without an ordinal (plain
            // day-of-month, Week, Day, Year) keep it null.
            if (dateChanged && updateModel.RepeatOrdinalWeek.HasValue)
            {
                updateModel.RepeatOrdinalWeek = OrdinalWeekOf(updateModel.StartDate);
            }

            // Delegate to TaskWizard service for full task field updates
            var wizardModel = new TaskWizardCreateModel
            {
                Id = updateModel.Id,
                PropertyId = updateModel.PropertyId,
                FolderId = updateModel.FolderId,
                ItemPlanningTagId = updateModel.ItemPlanningTagId,
                TagIds = updateModel.TagIds,
                Translates = updateModel.Translates,
                EformId = updateModel.EformId,
                StartDate = wizardStartDate,
                RepeatType = (Infrastructure.Enums.RepeatType)updateModel.RepeatType,
                RepeatEvery = updateModel.RepeatEvery,
                Status = (Infrastructure.Enums.TaskWizardStatuses)updateModel.Status,
                Sites = updateModel.Sites,
                // The "all" scope persists updateModel.WorkerTagIds below, so the
                // requested teams are the task's teams once this save completes.
                HasWorkerTags = hasWorkerTags,
                ComplianceEnabled = updateModel.ComplianceEnabled
            };

            var wizardResult = await taskWizardService.UpdateTask(wizardModel);
            if (!wizardResult.Success)
            {
                return wizardResult;
            }

            // #1384 — as in CreateTask: the wizard's sites, then the reconcile's teams.
            var translationsIncomplete = wizardModel.TranslationsIncomplete;

            // Persist description on the linked Planning row (not on ARP),
            // plus the repeat-end + multi-day-weekday CSV fields on the ARP.
            // CSV is written unconditionally so switching from a custom
            // multi-day rule back to a single-day rule clears the stale list.
            var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                .FirstOrDefaultAsync(x => x.Id == updateModel.Id
                    && x.WorkflowState != Constants.WorkflowStates.Removed);

            // Worker-tag diff is a series-level change, applied only on the "all"
            // scope path (this/thisAndFollowing return earlier). Load the current
            // links before mutating so we can compute add/remove sets below.
            var existingWorkerTagIds = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                .Where(x => x.AreaRulePlanningId == updateModel.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.TagId)
                .ToListAsync();
            if (arp != null)
            {
                var previousDayOfWeek = arp.DayOfWeek;
                var previousOrdinal = arp.RepeatOrdinalWeek;
                // Write end-mode + recurrence fields unconditionally so
                // switching kinds clears stale state. Same rationale as
                // RepeatWeekdaysCsv above; DayOfMonth follows the same rule.
                arp.RepeatWeekdaysCsv = updateModel.RepeatWeekdaysCsv;
                arp.DayOfMonth = updateModel.DayOfMonth ?? 0;
                arp.RepeatOrdinalWeek = updateModel.RepeatOrdinalWeek;
                // Mirror the create handler: keep DayOfWeek in sync with the
                // start date so the monthlyByDay iterator reads the right
                // target weekday after edits that move the anchor date, and so
                // a plain weekly rule reports the correct weekday in the edit
                // dialog instead of defaulting to Sunday (#929). When the anchor
                // did NOT move, an Nth-weekday rule keeps the dialog's weekday
                // (#1294).
                // An unchanged date with no weekday in the request (the built-in
                // Month presets send none) keeps the stored weekday: a title-only
                // edit opened from an off-pattern tile must not flip the rule.
                var weekdayWritten = ApplyRuleWeekday(arp, updateModel.RepeatType, updateModel.StartDate,
                    anchorMoved: dateChanged, storedDayOfWeek: previousOrdinal.HasValue ? previousDayOfWeek : null);
                arp.RepeatEndMode = updateModel.RepeatEndMode;
                arp.RepeatOccurrences = updateModel.RepeatOccurrences;
                arp.RepeatUntilDate = updateModel.RepeatUntilDate;
                await arp.Update(backendConfigurationPnDbContext);

                var planning = await itemsPlanningPnDbContext.Plannings
                    .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId
                        && x.WorkflowState != Constants.WorkflowStates.Removed);
                if (planning != null)
                {
                    planning.Description = updateModel.DescriptionHtml ?? string.Empty;
                    planning.RepeatOrdinalWeek = updateModel.RepeatOrdinalWeek;
                    // #1294 — mirror the ARP weekday for the scheduler.
                    if (weekdayWritten)
                    {
                        planning.DayOfWeek = (DayOfWeek)arp.DayOfWeek;
                    }
                    // #1294 — a weekday/week-only change: the next scheduled deploy
                    // follows the new day too.
                    if (!dateChanged && NthWeekdayPatternChanged(previousOrdinal, previousDayOfWeek,
                            arp.RepeatOrdinalWeek, arp.DayOfWeek))
                    {
                        ResnapNextExecutionTimeToRule(planning, arp);
                    }
                    SnapWeeklyNextExecutionToRule(planning, arp); // #1375
                    planning.UpdatedByUserId = userService.UserId;
                    await planning.Update(itemsPlanningPnDbContext);

                    // #960 — "all" re-patterns non-completed occurrences. The rule
                    // re-anchor above handles future + never-deployed dates; already
                    // deployed-but-NOT-completed Compliance rows keep their old
                    // Deadline, so move each to the new-pattern date within its own
                    // recurrence period. COMPLETED rows (SDK Case Status==100) are
                    // frozen and never touched (R2 immutability).
                    if (dateChanged)
                    {
                        // #1122 §3 — relocate and retract are two mutually
                        // exclusive notions of "adjust the existing occurrences";
                        // exactly one of them may fire.
                        //
                        // RELOCATE (#960) moves each non-completed Compliance row
                        // to the new-pattern date WITHIN ITS OWN recurrence
                        // period. That is meaningful only while the period grid
                        // itself is unchanged — "same periods, new weekday / new
                        // day-of-month". Once the date crosses into a different
                        // period (a weekly task moved into another week, a monthly
                        // one into another month) every period boundary moves, so
                        // there is no "own period" left to relocate within.
                        //
                        // RETRACT then kills the open occurrences outright and the
                        // new pattern deploys fresh. A PAST anchor always retracts
                        // regardless of period, because the backfill below
                        // re-creates the entire [anchor, today) range from the new
                        // pattern and leftovers from the old one would collide
                        // with it on the very days it is about to fill. That past
                        // clause — not the period test — is what covers the issue's
                        // headline example: a yearly task moved 25.08.2026 ->
                        // 01.01.2026 stays inside ONE yearly period (2026), so only
                        // "the new anchor is in the past" makes it retract.
                        //
                        // CONSERVATIVE BY DEFAULT. Retract is the destructive
                        // branch — it CaseDeletes open cases off workers' devices —
                        // while relocate is the pre-#1122 behaviour and degrades to
                        // a no-op for any rule kind it cannot re-pattern. So the
                        // gate fires ONLY on positive evidence: either the period
                        // test answered a definite "different period", or the new
                        // anchor is provably in the past. "Don't know" (an
                        // unrepresentable period, or no date to compare against)
                        // keeps today's relocate behaviour.
                        //
                        // Completed occurrences survive both branches untouched
                        // (invariant R2) — relocate skips them, and the retraction
                        // service preserves them.
                        //
                        // newAnchor is the anchor THIS REQUEST establishes, read
                        // from the (already #966-normalised) request value — NOT
                        // from planning.StartDate. planning.StartDate is written by
                        // the task wizard, a collaborator this class does not own:
                        // if the wizard declines the write, or is substituted, that
                        // field still holds the PRE-edit anchor and the gate would
                        // compare the old anchor with itself and mis-read an
                        // ordinary forward edit as "moved into the past". The
                        // wizard writes exactly this value anyway
                        // (BackendConfigurationTaskWizardService.UpdateTask:821/1105),
                        // so in production the two agree by construction.
                        var newAnchor = wizardStartDate.Date;
                        var todayUtc = UtcNow().Date;
                        var anchorIsInThePast = newAnchor < todayUtc;

                        // The lower bound of the retraction, when it runs.
                        //
                        // Retraction is destructive and nothing re-creates what it
                        // removes below this line, so it must not reach into
                        // HISTORY. An unanswered overdue occurrence IS a record
                        // ("this was not done on time"); deleting it deletes the
                        // record. The backfill only ever re-materialises
                        // [newAnchor, today) and on a FUTURE anchor it self-gates
                        // off and re-materialises nothing at all — so unbounded, a
                        // weekly task with 30 unanswered overdue occurrences lost
                        // all 30 on any forward re-anchor, and a 2026-01-01 ->
                        // 2026-06-01 move silently destroyed January–May.
                        //
                        // min(newAnchor, today), not newAnchor alone, because the
                        // two branches need different halves of it:
                        //   * PAST anchor   -> newAnchor. Everything from there on
                        //     is about to be rebuilt by the backfill, and stale
                        //     rows from the old pattern would collide with it on
                        //     the very days it fills.
                        //   * FUTURE anchor -> today. The old pattern's still-open
                        //     occurrences between now and the new anchor sit on
                        //     dates the new pattern no longer generates and are
                        //     live on workers' devices; leaving them behind would
                        //     strand them as orphan tiles. They are not history —
                        //     nobody has done them yet.
                        // Below the bound, in BOTH branches, an occurrence is
                        // already past AND outside the new pattern: pure history,
                        // left alone.
                        var retractionFrom = anchorIsInThePast ? newAnchor : todayUtc;

                        // Compare against the date the new anchor REPLACES.
                        // For an edit-modal save that is the occurrence the user
                        // had open (OriginalDate); for a batch re-anchor, which
                        // sends no OriginalDate, it is the series' own previous
                        // anchor.
                        //
                        // Using the series anchor in the first case would undo
                        // #960 outright: the wizard re-anchors StartDate onto the
                        // EDITED occurrence, which is virtually never inside the
                        // old anchor's own period, so "move this weekly task from
                        // Tuesday to Thursday" would read as a period change and
                        // retract every open case instead of relocating it.
                        var replacedDate = originalOccurrenceDate ?? previousStartDate;
                        // == false, never !stillInSamePeriod: the gate is
                        // tri-state and null means "this rule kind has no single
                        // per-period anchor", which is NOT evidence of a period
                        // change. A missing replacedDate is likewise unknown.
                        var leftItsRecurrencePeriod = replacedDate.HasValue
                            && IsSameRecurrencePeriod(planning, arp,
                                replacedDate.Value, newAnchor) == false;

                        if (!leftItsRecurrencePeriod && !anchorIsInThePast)
                        {
                            await RelocateNonCompletedComplianceRowsToNewPattern(arp, planning);
                        }
                        else
                        {
                            await occurrenceRetractionService
                                .RetractNonCompletedOccurrencesAsync(arp, retractionFrom);

                            // The occurrence grid the new pattern owns just moved,
                            // so every per-occurrence override inside that range is
                            // keyed on an OriginalDate the new series no longer
                            // generates. The thisAndFollowing path purges from its
                            // own staleCutoff; this "all" path never had a purge at
                            // all, and a leftover exception would either hide a
                            // freshly deployed occurrence (IsDeleted) or shadow it
                            // with pre-edit values. Bounded by the same
                            // retractionFrom as the retraction above: an occurrence
                            // we deliberately preserve must keep its override too.
                            var staleExceptions = await backendConfigurationPnDbContext
                                .CalendarOccurrenceExceptions
                                .Where(x => x.AreaRulePlanningId == updateModel.Id)
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .Where(x => x.OriginalDate >= retractionFrom)
                                .ToListAsync();
                            // #1290: a deleted COMPLETED log's marker survives the purge.
                            foreach (var staleException in await ExcludeDeletedCompletedLogMarkers(
                                         updateModel.Id, staleExceptions))
                            {
                                await staleException.Delete(backendConfigurationPnDbContext);
                            }

                            // Self-gating: a no-op unless the new anchor really is
                            // in the past. Called AFTER the wizard has persisted
                            // the anchor, so it enumerates from what was actually
                            // written (including any normalisation the write path
                            // applied) rather than from the request model.
                            await pastSeriesBackfillService.BackfillPastSeriesAsync(arp);
                        }
                    }
                    else if (NthWeekdayPatternChanged(previousOrdinal, previousDayOfWeek,
                                 arp.RepeatOrdinalWeek, arp.DayOfWeek))
                    {
                        // #1294 — the dialog's weekday (or ordinal) changed the rule
                        // while the date stayed put. Same period grid, new day in
                        // each month: open occurrences follow exactly as on a date
                        // change's relocate branch, never left on the old weekday.
                        await RelocateNonCompletedComplianceRowsToNewPattern(arp, planning);
                    }
                }

                // Diff worker-tag links against the desired set. Adds create new
                // links; removes soft-delete the existing ones. Runs on the
                // series-level "all" path so the persisted set mirrors the wizard's
                // PlanningSites mutation above.
                var desiredWorkerTagIds = (updateModel.WorkerTagIds ?? []).Distinct().ToList();
                var tagsToAdd = desiredWorkerTagIds.Except(existingWorkerTagIds).ToList();
                var tagsToRemove = existingWorkerTagIds.Except(desiredWorkerTagIds).ToList();

                foreach (var tagId in tagsToAdd)
                {
                    var link = new AreaRulePlanningWorkerTag
                    {
                        AreaRulePlanningId = updateModel.Id,
                        TagId = tagId,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await link.Create(backendConfigurationPnDbContext);
                }

                foreach (var tagId in tagsToRemove)
                {
                    var link = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                        .Where(x => x.AreaRulePlanningId == updateModel.Id && x.TagId == tagId)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .FirstOrDefaultAsync();
                    if (link != null)
                    {
                        link.UpdatedByUserId = userService.UserId;
                        await link.Delete(backendConfigurationPnDbContext);
                    }
                }

                // Series-level reconcile: after the recipient set (PlanningSites +
                // worker-tag links) is mutated, pick up/retract cases for future
                // already-deployed occurrences. Idempotent; no-op if removed/inactive.
                // Only the "all" scope reaches here — this/thisAndFollowing return earlier.
                translationsIncomplete |= await reconciliationService.ReconcileEventAsync(updateModel.Id);

                if (dateChanged)
                {
                    // A new start date starts the field cycle over: all fields are due on it.
                    await RecalculateOpenRoundsSafelyAsync(arp);
                }
            }

            // Update or create CalendarConfiguration for calendar-specific fields
            var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.AreaRulePlanningId == updateModel.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (calConfig != null)
            {
                calConfig.StartHour = updateModel.StartHour;
                calConfig.Duration = updateModel.Duration;
                calConfig.BoardId = updateModel.BoardId;
                calConfig.Color = updateModel.Color;
                calConfig.UpdatedByUserId = userService.UserId;
                await calConfig.Update(backendConfigurationPnDbContext);
            }
            else
            {
                calConfig = new CalendarConfiguration
                {
                    AreaRulePlanningId = updateModel.Id,
                    StartHour = updateModel.StartHour,
                    Duration = updateModel.Duration,
                    BoardId = updateModel.BoardId,
                    Color = updateModel.Color,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId
                };
                await calConfig.Create(backendConfigurationPnDbContext);
            }

            return new OperationResult(true,
                TaskTranslationNotice.Append(localizationService,
                    localizationService.GetString("CalendarTaskUpdatedSuccessfully"), translationsIncomplete));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.UpdateTask: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileUpdatingCalendarTask")}: {e.Message}");
        }
    }

    // Edit scope="this" (#885): record a single-occurrence override on a
    // CalendarOccurrenceException without touching the series. Reuses an
    // existing exception for the date (e.g. from a prior move/resize) so a
    // date+field edit collapses into one row. Per-occurrence assignees use
    // ExceptionSites; eForm/tags/status/compliance/repeat stay series-level.
    private async Task<OperationResult> UpdateTaskThisOccurrence(CalendarTaskUpdateRequestModel updateModel)
    {
        var shownDate = DateTime.Parse(updateModel.OriginalDate, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
        var newDate = updateModel.StartDate.Date;
        var title = updateModel.Translates?.FirstOrDefault()?.Name;

        // The client sends the day the round is shown on; its exception is keyed on the round's original date.
        // A new day for a round of a task with frequencies is checked before anything is written.
        var rounds = await LoadRoundsAsync(updateModel.Id);
        var originalDate = await OriginalDateAsync(rounds, shownDate);
        if (rounds != null && newDate != shownDate)
        {
            var roundPlanning = await itemsPlanningPnDbContext.Plannings.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == rounds.Arp.ItemPlanningId);
            if (await IsDayOfAnotherRoundAsync(rounds, roundPlanning, originalDate, newDate))
            {
                return AnotherRoundIsOnThatDay();
            }
        }

        var exception = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .Where(x => x.AreaRulePlanningId == updateModel.Id)
            .Where(x => x.OriginalDate == originalDate)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();

        if (exception == null)
        {
            exception = new CalendarOccurrenceException
            {
                AreaRulePlanningId = updateModel.Id,
                OriginalDate = originalDate,
                IsDeleted = false,
                NewDate = newDate != originalDate ? newDate : null,
                StartHour = updateModel.StartHour,
                Duration = updateModel.Duration,
                Title = title,
                DescriptionHtml = updateModel.DescriptionHtml,
                BoardId = updateModel.BoardId,
                Color = updateModel.Color,
                CreatedByUserId = userService.UserId,
                UpdatedByUserId = userService.UserId
            };
            await exception.Create(backendConfigurationPnDbContext);
        }
        else
        {
            // Re-editing an occurrence that was previously deleted via
            // scope="this" must bring it back, otherwise the edit is stored
            // but GetTasksForWeek keeps skipping it (IsDeleted gate).
            exception.IsDeleted = false;
            exception.NewDate = newDate != originalDate ? newDate : null;
            exception.StartHour = updateModel.StartHour;
            exception.Duration = updateModel.Duration;
            exception.Title = title;
            exception.DescriptionHtml = updateModel.DescriptionHtml;
            exception.BoardId = updateModel.BoardId;
            exception.Color = updateModel.Color;
            exception.UpdatedByUserId = userService.UserId;
            await exception.Update(backendConfigurationPnDbContext);
        }

        if (rounds != null)
        {
            // One round, one row: the row is shown on the day the round is.
            await MoveRowOfRoundAsync(rounds, originalDate, newDate);
        }

        // Replace the per-occurrence assignee set with the edited Sites so
        // this occurrence reflects the change without mutating the series.
        var currentSites = await backendConfigurationPnDbContext.CalendarOccurrenceExceptionSites
            .Where(x => x.CalendarOccurrenceExceptionId == exception.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var s in currentSites)
        {
            await s.Delete(backendConfigurationPnDbContext);
        }
        foreach (var siteId in updateModel.Sites)
        {
            var exceptionSite = new CalendarOccurrenceExceptionSite
            {
                CalendarOccurrenceExceptionId = exception.Id,
                SiteId = siteId,
                CreatedByUserId = userService.UserId,
                UpdatedByUserId = userService.UserId
            };
            await exceptionSite.Create(backendConfigurationPnDbContext);
        }

        // Who to wake up. scope="this" does NOT go through
        // CalendarAssignmentReconciliationService, so without this hook a
        // per-occurrence reassignment is the one reassignment shape that never
        // reaches a phone. The symmetric difference only: a worker who keeps
        // the occurrence across a pure field edit has nothing to re-sync, and
        // waking every assignee on every edit is what the volume design of
        // CalendarChangeBatch exists to avoid.
        //
        // An EMPTY per-occurrence set means "inherit the series", not "nobody"
        // - that is how every reader of ExceptionSites in this file treats it
        // (see the effectiveAssignees fallbacks in GetTasksForWeek). Reading it
        // as "nobody" would break the commonest shape there is: the FIRST
        // per-occurrence reassignment, which creates the exception row right
        // here, would find no prior rows, call every kept assignee a gainer and
        // miss the loser entirely - the loser being the whole point. The same
        // fallback applies on the new side, because an edit may legitimately
        // arrive with no Sites at all (worker tags alone satisfy the
        // at-least-one-assignee gate above), which hands the occurrence back to
        // the series.
        var seriesSiteIds = await backendConfigurationPnDbContext.PlanningSites
            .Where(x => x.AreaRulePlanningsId == updateModel.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.SiteId)
            .ToListAsync();

        var reassignedSiteIds = currentSites.Count > 0
            ? currentSites.Select(x => x.SiteId).ToHashSet()
            : seriesSiteIds.ToHashSet();
        reassignedSiteIds.SymmetricExceptWith(
            updateModel.Sites is { Count: > 0 } ? updateModel.Sites : seriesSiteIds);

        var assignmentChanges = new CalendarChangeBatch();
        foreach (var siteId in reassignedSiteIds)
        {
            assignmentChanges.Add(siteId, updateModel.Id);
        }

        // The eForm is a SERIES-level property — there is no per-occurrence
        // column for it, and the completion path resolves the eForm from the
        // occurrence's own SDK case. A scope="this" edit that changes it would
        // otherwise be silently discarded (the exception row above carries no
        // eForm), so apply the change to the whole series — AreaRule + Planning
        // + the repair pass over every deployed, not-yet-completed occurrence.
        // The frontend confirms this widening with the user before saving.
        // Reuses the wizard so both scopes write the same rows the same way.
        //
        // Projected into an anonymous type, NOT straight onto the nullable
        // `EformId` column: a `FirstOrDefaultAsync` over `int?` returns null
        // both when the series row is GONE and when it merely carries no eForm,
        // and "gone" then satisfied `currentEformId != updateModel.EformId`.
        // ApplyEformChangeToSeries would answer TaskNotFound / Success:false —
        // AFTER the CalendarOccurrenceException and its ExceptionSites were
        // already written — so the user saw a hard error for a save that had
        // partly landed. A missing series has no series-level eForm to change:
        // log it and let the per-occurrence write above stand.
        var series = await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.Id == updateModel.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { CurrentEformId = x.AreaRule.EformId })
            .FirstOrDefaultAsync();

        OperationResult eformFailure = null;
        if (series == null)
        {
            logger.LogWarning(
                "UpdateTaskThisOccurrence: no live AreaRulePlanning {AreaRulePlanningId} (or its AreaRule) — the occurrence exception was written, but the eForm change cannot be applied at series level",
                updateModel.Id);
        }
        else if (updateModel.EformId > 0 && series.CurrentEformId != updateModel.EformId)
        {
            var result = await taskWizardService
                .ApplyEformChangeToSeries(updateModel.Id, updateModel.EformId);
            if (result is { Success: false })
            {
                eformFailure = result;
            }
        }

        // After every write above, never between them: this is the point at
        // which the reassignment is actually true, and the sender's token prune
        // calls PnBase.Delete, which saves everything pending on the context it
        // is handed (a context of its own here - see CalendarChangeNotifier -
        // but the ordering rule holds regardless).
        // Notified even when the series-level eForm widening failed: the
        // occurrence's own rows are already written and saved, so the
        // reassignment landed and the workers still need to know.
        changeNotifier.NotifyInBackground(assignmentChanges);

        return eformFailure ?? new OperationResult(true,
            localizationService.GetString("CalendarTaskUpdatedSuccessfully"));
    }

    // NO calendar-change push hook here, deliberately. This scope reassigns the
    // SERIES through the wizard (Sites goes into the TaskWizardCreateModel
    // below) but - unlike scope="all" - never calls
    // reconciliationService.ReconcileEventAsync, so no already-deployed
    // occurrence is deployed or retracted and nothing a worker's device can see
    // changes. Pushing here would wake phones for a change that is not there
    // yet. The real gap is that missing reconcile call; hook the push when that
    // is fixed, and it will then come for free through the reconciler like the
    // "all" scope does.
    //
    // Edit scope="thisAndFollowing" (#885): anchor every PAST occurrence with
    // the OLD field values, then apply the NEW values to the series WITHOUT
    // relocating its StartDate (the wizard is given the unchanged anchor), and
    // clear exceptions from originalDate forward so future occurrences render
    // from the updated series. Mirrors the MoveTask thisAndFollowing handler.
    private async Task<OperationResult> UpdateTaskThisAndFollowing(CalendarTaskUpdateRequestModel updateModel)
    {
        var shownDate = DateTime.Parse(updateModel.OriginalDate, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;

        var arp = await backendConfigurationPnDbContext.AreaRulePlannings
            .Include(x => x.AreaRule)
                .ThenInclude(x => x.AreaRuleTranslations)
            .FirstOrDefaultAsync(x => x.Id == updateModel.Id
                && x.WorkflowState != Constants.WorkflowStates.Removed);
        if (arp == null || arp.StartDate == null)
        {
            // No live series (or a malformed row without an anchor) — refuse
            // rather than fall back to the clicked date, which would relocate
            // the series and reintroduce the #885 bug.
            return new OperationResult(false,
                localizationService.GetString("ErrorWhileUpdatingCalendarTask"));
        }

        var planning = await itemsPlanningPnDbContext.Plannings
            .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId
                && x.WorkflowState != Constants.WorkflowStates.Removed);

        // The cut-off is the round's original date.
        var rounds = await RoundsOfAsync(arp);
        var originalDate = await OriginalDateAsync(rounds, shownDate);

        // Distinguish a pure field edit from a date move. When the new start
        // date equals the edited occurrence's date, the user only changed
        // fields (title/time/colour) — keep the series anchor where it is so we
        // don't drag the whole series onto the clicked occurrence (#885). When
        // the date actually changed, a "this and following" edit re-anchors the
        // series forward to the new date (exactly like a thisAndFollowing drag):
        // the rule from that date on follows the new weekday/ordinal, while past
        // occurrences stay pinned by the backfill anchors created below. Without
        // this re-anchor the iterator keeps generating from the old anchor and
        // the moved occurrence snaps to a stale weekday (#927).
        var newAnchor = DateTime.SpecifyKind(updateModel.StartDate, DateTimeKind.Utc).Date;
        // The date is the one the dialog showed: a moved round's, not its original one.
        var dateChanged = newAnchor != shownDate;
        // #1289 — same rule as the "all" branch: a moved Nth-weekday anchor
        // re-derives its ordinal from the new date on the server.
        if (dateChanged && updateModel.RepeatOrdinalWeek.HasValue)
        {
            updateModel.RepeatOrdinalWeek = OrdinalWeekOf(newAnchor);
        }
        // #1294 — the date stays but the dialog changes the Nth-weekday pattern
        // (weekday or week). The rule below is rewritten for the whole ARP, so
        // without a split every past month would render the new day next to its
        // old, still-open row — the double tile #1294 is about. Split like a date
        // change, but anchored on the NEW pattern date in the edited occurrence's
        // month (not on the clicked tile, which sits on the OLD weekday): the
        // anchor then satisfies its own rule, so the renderer, the relocation below
        // and the scheduler all put that month — and every later one — on the new
        // day. The past stays pinned by the anchors created below.
        var newRuleDayOfWeek = NthWeekdayRuleDayOfWeek(updateModel.RepeatWeekdaysCsv, updateModel.StartDate,
            anchorMoved: false, storedDayOfWeek: arp.RepeatOrdinalWeek.HasValue ? arp.DayOfWeek : null);
        var patternOnlyChange = !dateChanged && NthWeekdayPatternChanged(
            arp.RepeatOrdinalWeek, arp.DayOfWeek, updateModel.RepeatOrdinalWeek, newRuleDayOfWeek);
        if (patternOnlyChange)
        {
            newAnchor = await PatternAnchorForSplitAsync(arp.ItemPlanningId, originalDate,
                updateModel.RepeatOrdinalWeek!.Value, newRuleDayOfWeek);
        }

        // A round of a task with frequencies is refused, before anything is written, when another round's row is
        // on the day the series now starts. Its own row is found while its move still says where it is.
        Compliance roundRow = null;
        var roundRowRead = false;
        if (rounds != null && (dateChanged || patternOnlyChange))
        {
            if (newAnchor != originalDate
                && await IsDayOfAnotherRoundAsync(rounds, planning, originalDate, newAnchor, onlyRows: true))
            {
                return AnotherRoundIsOnThatDay();
            }

            (roundRowRead, roundRow) = await TryFindRowAsync(rounds, originalDate);
            if (roundRow != null && (roundRow.WorkflowState == Constants.WorkflowStates.Removed
                                     || await IsRoundCompletedAsync(arp, rounds, originalDate)))
            {
                roundRow = null;
            }
        }

        var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => x.AreaRulePlanningId == updateModel.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();

        // Capture OLD field values before mutating the series so past
        // occurrences keep showing what they showed before the edit.
        var oldTitle = arp.AreaRule?.AreaRuleTranslations?.FirstOrDefault()?.Name;
        var oldDescription = planning?.Description;
        var oldBoardId = calConfig?.BoardId;
        var oldColor = calConfig?.Color;
        var oldStartHour = calConfig?.StartHour ?? 9.0;
        var oldDuration = calConfig?.Duration ?? 1.0;

        if (planning != null)
        {
            var existingPastDates = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .Where(x => x.AreaRulePlanningId == updateModel.Id)
                .Where(x => x.OriginalDate < originalDate)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.OriginalDate)
                .ToListAsync();
            var existingSet = new HashSet<DateTime>(existingPastDates);

            // Dates that already deployed a case (incl. completed ones whose
            // Compliance row was soft-deleted after Status=100) are rendered by
            // GetTasksForWeek's compliance loop. Backfilling an orphan anchor for
            // them would resurrect a completed occurrence as not-done (#930), so
            // skip those dates and only anchor genuinely orphaned past dates.
            var compliancePastDates = new HashSet<DateTime>(
                await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.PlanningId == planning.Id)
                    .Where(x => (x.OriginalDate ?? x.Deadline) < originalDate)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                                || x.MicrotingSdkCaseId > 0)
                    .Select(x => (x.OriginalDate ?? x.Deadline).Date)
                    .ToListAsync());

            foreach (var occDate in EnumerateOccurrences(planning, planning.StartDate.Date, originalDate,
                         arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek))
            {
                if (existingSet.Contains(occDate)) continue;
                if (compliancePastDates.Contains(occDate)) continue;
                var anchor = new CalendarOccurrenceException
                {
                    AreaRulePlanningId = updateModel.Id,
                    OriginalDate = occDate,
                    IsDeleted = false,
                    NewDate = null,
                    StartHour = oldStartHour,
                    Duration = oldDuration,
                    Title = oldTitle,
                    DescriptionHtml = oldDescription,
                    BoardId = oldBoardId,
                    Color = oldColor,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId
                };
                await anchor.Create(backendConfigurationPnDbContext);
            }
        }

        if (dateChanged || patternOnlyChange)
        {
            if (rounds != null && planning != null)
            {
                SaveFieldCycle(arp, planning, originalDate, newAnchor);
            }

            arp.StartDate = newAnchor;
            arp.UpdatedByUserId = userService.UserId;
            await arp.Update(backendConfigurationPnDbContext);
            if (planning != null)
            {
                planning.StartDate = newAnchor;
                planning.UpdatedByUserId = userService.UserId;
                await planning.Update(itemsPlanningPnDbContext);
            }
        }

        // #1322 — this scope does not write worker-tag links (only "all" does),
        // so the teams the task keeps are the ones already persisted, not the
        // request's WorkerTagIds. A task left with a team and no explicit site
        // must stay active.
        var hasWorkerTags = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
            .AnyAsync(x => x.AreaRulePlanningId == updateModel.Id
                           && x.WorkflowState != Constants.WorkflowStates.Removed);

        // Apply NEW field values to the series. The wizard re-derives the
        // items-planning weekday/day-of-month from this StartDate, so it must
        // receive the (possibly re-anchored) series start to keep both
        // scheduler masters in agreement.
        var wizardModel = new TaskWizardCreateModel
        {
            Id = updateModel.Id,
            PropertyId = updateModel.PropertyId,
            FolderId = updateModel.FolderId,
            ItemPlanningTagId = updateModel.ItemPlanningTagId,
            TagIds = updateModel.TagIds,
            Translates = updateModel.Translates,
            EformId = updateModel.EformId,
            StartDate = arp.StartDate.Value,
            RepeatType = (Infrastructure.Enums.RepeatType)updateModel.RepeatType,
            RepeatEvery = updateModel.RepeatEvery,
            Status = (Infrastructure.Enums.TaskWizardStatuses)updateModel.Status,
            Sites = updateModel.Sites,
            HasWorkerTags = hasWorkerTags,
            ComplianceEnabled = updateModel.ComplianceEnabled
        };
        var wizardResult = await taskWizardService.UpdateTask(wizardModel);
        if (!wizardResult.Success)
        {
            return wizardResult;
        }

        var previousDayOfWeek = arp.DayOfWeek;
        var previousOrdinal = arp.RepeatOrdinalWeek;
        arp.RepeatWeekdaysCsv = updateModel.RepeatWeekdaysCsv;
        arp.DayOfMonth = updateModel.DayOfMonth ?? 0;
        arp.RepeatOrdinalWeek = updateModel.RepeatOrdinalWeek;
        var weekdayWritten = ApplyRuleWeekday(arp, updateModel.RepeatType, updateModel.StartDate,
            anchorMoved: dateChanged, storedDayOfWeek: previousOrdinal.HasValue ? previousDayOfWeek : null);
        arp.RepeatEndMode = updateModel.RepeatEndMode;
        arp.RepeatOccurrences = updateModel.RepeatOccurrences;
        arp.RepeatUntilDate = updateModel.RepeatUntilDate;
        await arp.Update(backendConfigurationPnDbContext);

        if (planning != null)
        {
            planning.Description = updateModel.DescriptionHtml ?? string.Empty;
            planning.RepeatOrdinalWeek = updateModel.RepeatOrdinalWeek;
            // #1294 — mirror the ARP weekday for the scheduler.
            if (weekdayWritten)
            {
                planning.DayOfWeek = (DayOfWeek)arp.DayOfWeek;
            }
            // #1294 — a weekday/week-only change: the next scheduled deploy follows
            // the new day too.
            if (patternOnlyChange)
            {
                ResnapNextExecutionTimeToRule(planning, arp);
            }
            SnapWeeklyNextExecutionToRule(planning, arp); // #1375
            planning.UpdatedByUserId = userService.UserId;
            await planning.Update(itemsPlanningPnDbContext);
        }

        if (calConfig != null)
        {
            calConfig.StartHour = updateModel.StartHour;
            calConfig.Duration = updateModel.Duration;
            calConfig.BoardId = updateModel.BoardId;
            calConfig.Color = updateModel.Color;
            calConfig.UpdatedByUserId = userService.UserId;
            await calConfig.Update(backendConfigurationPnDbContext);
        }
        else
        {
            calConfig = new CalendarConfiguration
            {
                AreaRulePlanningId = updateModel.Id,
                StartHour = updateModel.StartHour,
                Duration = updateModel.Duration,
                BoardId = updateModel.BoardId,
                Color = updateModel.Color,
                CreatedByUserId = userService.UserId,
                UpdatedByUserId = userService.UserId
            };
            await calConfig.Create(backendConfigurationPnDbContext);
        }

        // From the re-anchored series' start forward, the updated series is the
        // source of truth; drop any pre-edit overrides (including past anchors
        // just backfilled for dates the new series now regenerates) so they
        // don't shadow the new values. For a backward date move the new anchor
        // is earlier than originalDate, so the cutoff is the new anchor — else a
        // backfilled anchor at/after the new anchor double-renders the same day
        // with stale values (#927).
        var staleCutoff = (dateChanged || patternOnlyChange) && newAnchor < originalDate ? newAnchor : originalDate;
        var staleExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .Where(x => x.AreaRulePlanningId == updateModel.Id)
            .Where(x => x.OriginalDate >= staleCutoff)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        // #1290: a deleted COMPLETED log's marker survives the purge.
        foreach (var stale in await ExcludeDeletedCompletedLogMarkers(updateModel.Id, staleExceptions))
        {
            await stale.Delete(backendConfigurationPnDbContext);
        }

        // #1294 — a pattern-only change (the series was split above, at the new
        // pattern date of the edited occurrence's month): from that month on, open
        // occurrences follow the new day within their own month; earlier ones stay
        // where they are, like the rest of this scope's history. After the
        // stale-override purge, so an override the new series drops cannot block
        // the move.
        if (patternOnlyChange && planning != null)
        {
            await RelocateNonCompletedComplianceRowsToNewPattern(arp, planning,
                fromDate: newAnchor < originalDate ? newAnchor : originalDate);
        }

        // #966 (RC2) — mirror the MoveTask #954 fix for the edit-modal path: a
        // date move re-anchors the recurrence but leaves the moved-from
        // occurrence's deployed Compliance row at its old Deadline, so the
        // compliance loop keeps painting a tile on the old day while the
        // recurrence paints one on the new day — a duplicate "copy". The "all"
        // scope already relocates via RelocateNonCompletedComplianceRowsToNewPattern
        // (#960); only this thisAndFollowing path was missing it. Carry the
        // source occurrence's non-completed Compliance row to the new anchor so a
        // single tile remains (the dedup gate then suppresses the recurrence tile
        // on that day). Only when the date actually changed; completed rows
        // (backing SDK Case Status==100) are frozen (R2). A 3-day window +
        // in-memory .Date match avoids DateTime.Kind drift (mirrors MoveTask /
        // IsTaskOccurrenceCompleted). Keyed on arp.ItemPlanningId (not the
        // planning row, which the backfill above only needs for description), so
        // a deployed Compliance still relocates even if its Planning is missing
        // — matching MoveTask, which gates only on the move having happened.
        if (roundRowRead)
        {
            // The round's open row is on the new start date, which is its date in the new pattern.
            if (roundRow != null)
            {
                await ReanchorRowAsync(roundRow, newAnchor, newAnchor, keepTimeOfDay: false);
            }
        }
        else if (dateChanged)
        {
            var windowStart = originalDate.AddDays(-1);
            var windowEnd = originalDate.AddDays(2);
            var complianceAtOriginalDate = (await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.PlanningId == arp.ItemPlanningId)
                    .Where(x => x.Deadline >= windowStart && x.Deadline < windowEnd)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync())
                .Where(c => c.Deadline.Date == originalDate)
                .ToList();

            var caseIds = complianceAtOriginalDate
                .Select(c => c.MicrotingSdkCaseId)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            var completedCaseIds = new HashSet<int>();
            if (caseIds.Count > 0)
            {
                var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
                await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
                completedCaseIds = (await sdkDbContext.Cases
                    .Where(c => caseIds.Contains(c.Id) && c.Status == 100)
                    .Select(c => c.Id)
                    .ToListAsync()).ToHashSet();
            }

            foreach (var compliance in complianceAtOriginalDate
                         .Where(c => !(c.MicrotingSdkCaseId > 0
                                       && completedCaseIds.Contains(c.MicrotingSdkCaseId))))
            {
                compliance.Deadline = newAnchor.Date;
                compliance.UpdatedByUserId = userService.UserId;
                await compliance.Update(backendConfigurationPnDbContext);
            }
        }

        if (rounds != null && (dateChanged || patternOnlyChange))
        {
            await RecalculateOpenRoundsSafelyAsync(arp);
        }

        return new OperationResult(true,
            TaskTranslationNotice.Append(localizationService,
                localizationService.GetString("CalendarTaskUpdatedSuccessfully"), wizardModel.TranslationsIncomplete));
    }

    // #1297 — rejects an UpdateTask whose BoardId is a calendar of a DIFFERENT
    // property than the one the task is saved on (updateModel.PropertyId — the
    // wizard moves the task there), or a removed calendar.
    //
    // Deliberately narrow, so it can only ever refuse the mismatch it exists for:
    //  * Only when the edit CHANGES the board or the property. A plain
    //    round-trip (every task-list batch action sends BuildUpdateModel's
    //    stored BoardId back unchanged) must never start failing because of
    //    legacy data this guard did not create.
    //  * An id with NO CalendarBoards row is let through, as before: a null
    //    BoardId is legal and several callers pass placeholder ids; what this
    //    closes is a real board being filed under the wrong property.
    private async Task<OperationResult> ValidateBoardBelongsToPropertyAsync(
        CalendarTaskUpdateRequestModel updateModel)
    {
        if (!updateModel.BoardId.HasValue)
        {
            return null;
        }

        var current = await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.Id == updateModel.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.PropertyId })
            .FirstOrDefaultAsync();
        var currentBoardId = await backendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => x.AreaRulePlanningId == updateModel.Id)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.BoardId)
            .FirstOrDefaultAsync();
        var boardChanged = currentBoardId != updateModel.BoardId;
        var propertyChanged = current != null && current.PropertyId != updateModel.PropertyId;
        if (!boardChanged && !propertyChanged)
        {
            return null;
        }

        var board = await backendConfigurationPnDbContext.CalendarBoards
            .AsNoTracking()
            .Where(x => x.Id == updateModel.BoardId.Value)
            .Select(x => new { x.PropertyId, x.WorkflowState })
            .FirstOrDefaultAsync();
        if (board == null)
        {
            return null;
        }

        if (board.WorkflowState == Constants.WorkflowStates.Removed)
        {
            return new OperationResult(false, localizationService.GetString("SelectedBoardNotFound"));
        }

        return board.PropertyId != updateModel.PropertyId
            ? new OperationResult(false, localizationService.GetString("SelectedBoardDoesNotBelongToTaskProperty"))
            : null;
    }

    /// <summary>
    /// Of the given (planning, occurrence date) keys, those whose Compliance on that date is
    /// backed by a completed SDK case (<c>Status == 100</c>). Empty without a core (the
    /// fixtures that construct this service without one never seed a case).
    /// </summary>
    private async Task<HashSet<(int PlanningId, DateTime Date)>> CompletedOccurrenceKeysAsync(
        List<(int PlanningId, DateTime Date)> keys)
    {
        var completed = new HashSet<(int PlanningId, DateTime Date)>();
        if (keys.Count == 0 || coreHelper == null) return completed;

        var planningIds = keys.Select(k => k.PlanningId).Distinct().ToList();
        var dates = keys.Select(k => k.Date).Distinct().ToList();
        var wanted = keys.ToHashSet();
        var rows = (await backendConfigurationPnDbContext.Compliances
                .Where(x => planningIds.Contains(x.PlanningId))
                .Where(x => dates.Contains(x.Deadline.Date))
                .Where(x => x.MicrotingSdkCaseId > 0)
                .Select(x => new { x.PlanningId, x.Deadline, x.MicrotingSdkCaseId })
                .ToListAsync())
            .Where(x => wanted.Contains((x.PlanningId, x.Deadline.Date)))
            .ToList();
        if (rows.Count == 0) return completed;

        var caseIds = rows.Select(x => x.MicrotingSdkCaseId).Distinct().ToList();
        var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var completedCaseIds = (await sdkDbContext.Cases
            .Where(c => caseIds.Contains(c.Id) && c.Status == 100)
            .Select(c => c.Id)
            .ToListAsync()).ToHashSet();

        foreach (var row in rows.Where(x => completedCaseIds.Contains(x.MicrotingSdkCaseId)))
        {
            completed.Add((row.PlanningId, row.Deadline.Date));
        }
        return completed;
    }

    // Overlay a per-occurrence exception's field overrides (#885) onto a
    // rendered task. Null override fields inherit the series value, so this is
    // safe to call for move/resize/delete exceptions that carry no field edits.
    private static void ApplyOccurrenceFieldOverrides(CalendarTaskResponseModel model, CalendarOccurrenceException exception)
    {
        if (exception == null) return;
        if (!string.IsNullOrEmpty(exception.Title)) model.Title = exception.Title;
        if (exception.DescriptionHtml != null) model.DescriptionHtml = exception.DescriptionHtml;
        if (exception.BoardId.HasValue) model.BoardId = exception.BoardId;
        if (!string.IsNullOrEmpty(exception.Color)) model.Color = exception.Color;
    }

    public async Task<OperationResult> DeleteTask(CalendarTaskDeleteRequestModel deleteModel)
    {
        try
        {
            var scope = deleteModel.Scope ?? "all";

            if (scope == "this" && !string.IsNullOrEmpty(deleteModel.OriginalDate))
            {
                var originalDate = DateTime.Parse(deleteModel.OriginalDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                // The client sends the day shown; the round is its original date.
                var rounds = await LoadRoundsAsync(deleteModel.Id);
                originalDate = await OriginalDateAsync(rounds, originalDate);

                var exceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == deleteModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();

                // Match the occurrence's own exception by OriginalDate first. If the
                // occurrence was previously moved (scope=this), it now renders at its
                // NewDate and the delete payload sends that displayed date — so fall
                // back to matching by NewDate, flipping the SAME row's IsDeleted instead
                // of creating a duplicate exception that leaves the moved occurrence
                // visible (#915).
                var existing = exceptions.FirstOrDefault(x => x.OriginalDate.Date == originalDate)
                    ?? exceptions.FirstOrDefault(x => x.NewDate.HasValue && x.NewDate.Value.Date == originalDate);

                if (existing != null)
                {
                    existing.IsDeleted = true;
                    existing.UpdatedByUserId = userService.UserId;
                    await existing.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    var exception = new CalendarOccurrenceException
                    {
                        AreaRulePlanningId = deleteModel.Id,
                        OriginalDate = originalDate,
                        IsDeleted = true,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await exception.Create(backendConfigurationPnDbContext);
                }

                if (rounds != null)
                {
                    // The deleted round's fields join the next open round.
                    await RecalculateOpenRoundsSafelyAsync(rounds.Arp);
                }

                return new OperationResult(true,
                    localizationService.GetString("CalendarTaskDeletedSuccessfully"));
            }
            else if ((scope == "thisAndFollowing" || scope == "thisAndFollowingIncludingCompleted")
                     && !string.IsNullOrEmpty(deleteModel.OriginalDate))
            {
                // thisAndFollowingIncludingCompleted behaves identically to
                // thisAndFollowing EXCEPT it ALSO retracts completed occurrences
                // (backing SDK Case Status==100) on/after originalDate — full
                // removal, the way DeleteEntireSeries treats the whole series.
                var includeCompleted = scope == "thisAndFollowingIncludingCompleted";

                var originalDate = DateTime.Parse(deleteModel.OriginalDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;

                var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                    .Where(x => x.Id == deleteModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (arp == null)
                {
                    return new OperationResult(false,
                        localizationService.GetString("AreaRulePlanningNotFound"));
                }

                // The cut-off is the round's original date, so an earlier round moved past it stays.
                var rounds = await RoundsOfAsync(arp);
                originalDate = await OriginalDateAsync(rounds, originalDate);

                if (originalDate <= arp.StartDate)
                {
                    return await DeleteEntireSeries(deleteModel.Id);
                }

                arp.EndDate = originalDate.AddDays(-1);
                arp.UpdatedByUserId = userService.UserId;
                await arp.Update(backendConfigurationPnDbContext);

                var planning = await itemsPlanningPnDbContext.Plannings
                    .Where(x => x.Id == arp.ItemPlanningId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (planning != null)
                {
                    planning.RepeatUntil = originalDate.AddDays(-1);
                    planning.UpdatedByUserId = userService.UserId;
                    await planning.Update(itemsPlanningPnDbContext);
                }

                var staleExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == deleteModel.Id)
                    .Where(x => x.OriginalDate >= originalDate)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();

                // #1290: a deleted COMPLETED log's marker survives the purge.
                foreach (var stale in await ExcludeDeletedCompletedLogMarkers(deleteModel.Id, staleExceptions))
                {
                    await stale.Delete(backendConfigurationPnDbContext);
                }

                // Trimming RepeatUntil/EndDate stops FUTURE (never-deployed)
                // occurrences from being emitted by the recurrence loop, but the
                // compliance-render loop in GetTasksForWeek is NOT bounded by
                // RepeatUntil — it emits every live Compliance row regardless of
                // date. So already-DEPLOYED occurrences on/after originalDate keep
                // rendering ("not deleted"). Retract them the same way
                // DeleteEntireSeries / CalendarAssignmentReconciliation do:
                // delete the backing SDK case, retract the PlanningCase bookkeeping
                // and soft-delete the Compliance row. COMPLETED occurrences
                // (backing SDK Case Status==100) are frozen history — left intact.
                // Compliance.Deadline is stored as a non-Kind DateTime (deploy
                // writes it at midnight); strip Kind off originalDate so the
                // EF >= comparison is not offset by the parsed UTC kind.
                var originalDateMidnight = DateTime.SpecifyKind(originalDate.Date, DateTimeKind.Unspecified);
                var deployedToRetract = await backendConfigurationPnDbContext.Compliances
                    .Where(c => c.PlanningId == arp.ItemPlanningId
                                && (c.OriginalDate ?? c.Deadline) >= originalDateMidnight
                                && c.MicrotingSdkCaseId > 0
                                && c.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();

                // Only reach for the SDK core when there is actually something to
                // retract — a delete with no deployed occurrences must not require
                // coreHelper.GetCore() (it may be absent for never-deployed series).
                if (deployedToRetract.Count > 0)
                {
                var core = await coreHelper.GetCore();
                await using var sdkDbContext = core.DbContextHelper.GetDbContext();

                foreach (var compliance in deployedToRetract)
                {
                    var sdkCase = await sdkDbContext.Cases
                        .SingleOrDefaultAsync(x => x.Id == compliance.MicrotingSdkCaseId);

                    // Completed occurrences are immutable history — never retract
                    // under the default scope. The includeCompleted scope opts in
                    // to removing them too.
                    var isCompleted = sdkCase?.Status == 100;
                    if (!includeCompleted && isCompleted)
                    {
                        continue;
                    }

                    if (sdkCase?.MicrotingUid != null)
                    {
                        await core.CaseDelete((int)sdkCase.MicrotingUid);
                    }

                    // The compliance-render loop in GetTasksForWeek emits
                    // removed-but-COMPLETED Compliance rows (backing SDK Case
                    // Status==100) so a just-completed occurrence doesn't snap
                    // back to uncompleted. Soft-deleting the Compliance + the SDK
                    // case is therefore NOT enough to hide a completed occurrence
                    // we deliberately remove here — that render branch keys off
                    // Status==100, which CaseDelete does not change. Write an
                    // IsDeleted occurrence exception so the render loop's
                    // `complianceException?.IsDeleted == true → continue` gate
                    // suppresses it. Only for the includeCompleted scope and only
                    // for completed occurrences we retract.
                    if (includeCompleted && isCompleted)
                    {
                        var occurrenceDate = DateTime.SpecifyKind(
                            (compliance.OriginalDate ?? compliance.Deadline).Date, DateTimeKind.Utc);
                        // ANY WorkflowState: the purge above soft-deletes the
                        // other overrides from originalDate on, and the unique
                        // (AreaRulePlanningId, OriginalDate) index covers removed
                        // rows too — inserting beside one throws. Revive instead.
                        var existingException = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                            .Where(x => x.AreaRulePlanningId == deleteModel.Id)
                            .Where(x => x.OriginalDate == occurrenceDate)
                            .OrderBy(x => x.WorkflowState == Constants.WorkflowStates.Removed ? 1 : 0)
                            .FirstOrDefaultAsync();

                        if (existingException != null)
                        {
                            existingException.WorkflowState = Constants.WorkflowStates.Created;
                            existingException.IsDeleted = true;
                            existingException.UpdatedByUserId = userService.UserId;
                            await existingException.Update(backendConfigurationPnDbContext);
                        }
                        else
                        {
                            var deletedException = new CalendarOccurrenceException
                            {
                                AreaRulePlanningId = deleteModel.Id,
                                OriginalDate = occurrenceDate,
                                IsDeleted = true,
                                CreatedByUserId = userService.UserId,
                                UpdatedByUserId = userService.UserId
                            };
                            await deletedException.Create(backendConfigurationPnDbContext);
                        }
                    }

                    var planningCaseSites = await itemsPlanningPnDbContext.PlanningCaseSites
                        .Where(pcs => pcs.MicrotingSdkCaseId == compliance.MicrotingSdkCaseId
                                      && pcs.WorkflowState != Constants.WorkflowStates.Removed)
                        .ToListAsync();

                    foreach (var pcs in planningCaseSites)
                    {
                        var planningCase = await itemsPlanningPnDbContext.PlanningCases
                            .Where(x => x.Id == pcs.PlanningCaseId
                                        && x.WorkflowState != Constants.WorkflowStates.Removed)
                            .FirstOrDefaultAsync();

                        await pcs.Delete(itemsPlanningPnDbContext);

                        if (planningCase != null)
                        {
                            // Retract the owning PlanningCase only when no live
                            // PlanningCaseSite children remain (calendar deploy is
                            // 1:1 site→case, but a shared case with other live sites
                            // must survive) — mirrors RetractSiteForOccurrenceAsync.
                            var remainingLiveSites = await itemsPlanningPnDbContext.PlanningCaseSites
                                .CountAsync(x => x.PlanningCaseId == planningCase.Id
                                                 && x.WorkflowState != Constants.WorkflowStates.Removed);
                            if (remainingLiveSites == 0)
                            {
                                planningCase.WorkflowState = Constants.WorkflowStates.Retracted;
                                await planningCase.Update(itemsPlanningPnDbContext);
                            }
                        }
                    }

                    await compliance.Delete(backendConfigurationPnDbContext);
                }
                }

                if (rounds != null)
                {
                    // As after any delete, the open rounds are worked out again.
                    await RecalculateOpenRoundsSafelyAsync(arp);
                }

                return new OperationResult(true,
                    localizationService.GetString("CalendarTaskDeletedSuccessfully"));
            }
            else
            {
                return await DeleteEntireSeries(deleteModel.Id);
            }
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.DeleteTask: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileDeletingCalendarTask")}: {e.Message}");
        }
    }

    /// <summary>
    /// Removes a whole event series: the planning behind it (through the task
    /// wizard) plus the calendar-side rows that point at it.
    ///
    /// Ordering: the wizard delete runs FIRST, the calendar-side rows
    /// (CalendarConfiguration, CalendarOccurrenceExceptions,
    /// AreaRulePlanningWorkerTags) afterwards. Since #1376 the wizard itself also
    /// soft-deletes the series' CalendarConfiguration (and its tag links), but only
    /// as part of its last writes — after the device retraction, next to the
    /// AreaRule and AreaRulePlanning — so the CalendarConfiguration lookup below
    /// simply finds nothing left on the success path. On the failure path the order
    /// matters: if the wizard fails we return before touching any calendar-side row,
    /// and a wizard that failed before its last writes (a CaseDelete that throws,
    /// for instance) has left the CalendarConfiguration live, so the calendar still
    /// points at the series and the caller can simply retry it. With the calendar
    /// rows removed first, a wizard failure would instead leave the
    /// AreaRulePlanning alive but no longer reachable from the calendar (it is
    /// looked up through CalendarConfiguration).
    ///
    /// That guarantee covers the CALENDAR-side rows only. The wizard itself has
    /// no transaction — PnBase.Delete calls SaveChangesAsync per entity — so a
    /// wizard failure part-way through (for instance the
    /// sdkDbContext.CheckListSites.SingleAsync lookup throwing when a
    /// PlanningCaseSite's MicrotingCheckListSitId has no row) leaves whatever it
    /// had already soft-deleted soft-deleted. Several of its failure modes ARE
    /// genuinely no-op — among them a throw from its opening _coreHelper.GetCore()
    /// call, a throw from the AreaRulePlannings lookup that follows it, the
    /// TaskNotFound early return — all of which precede its first write. (Since
    /// #1376 a missing or removed Planning no longer throws: the wizard skips it.)
    ///
    /// Already-deleted series: an AreaRulePlanning can have been removed without
    /// its CalendarConfiguration — before #1376 the task-list batch delete
    /// (BackendConfigurationTaskListService.Delete) and DELETE /task-wizard/{id}
    /// both did exactly that, and the rows they left are still in the data — which
    /// leaves a live CalendarConfiguration pointing at a Removed AreaRulePlanning.
    /// Nothing else reaps those rows. So when the AreaRulePlanning is ALREADY gone we
    /// skip the wizard (it would only answer TaskNotFound) and go straight to
    /// removing the calendar-side rows: there is no planning left to orphan, and
    /// without this the stale row is undeletable — it would fail the same way on
    /// every retry, permanently blocking DeleteBoard.
    ///
    /// Such an orphan does NOT render as a phantom event: both GetTasksForWeek row
    /// producers join through live AreaRulePlannings (the recurrence path and the
    /// compliance path each filter WorkflowState != Removed), so it is joined out of
    /// the calendar. It does inflate GetBoardEventCount, which counts
    /// CalendarConfigurations with no live-ARP join, so the delete-confirmation
    /// dialog overstates the event count — pre-existing, unrelated to this branch,
    /// and deliberately not addressed here.
    ///
    /// The check is on the specific already-removed condition and is made BEFORE
    /// the wizard call, so it cannot mask a wizard failure: any wizard call we do
    /// make is still honoured, and a genuine failure still aborts with everything
    /// on the calendar side intact. If the planning is removed by someone else in
    /// the window between the check and the call, the wizard answers TaskNotFound,
    /// we abort, and the next attempt takes the already-gone branch.
    ///
    /// Reachability of that branch is narrower than the call sites suggest: the
    /// thisAndFollowing / thisAndFollowingIncludingCompleted scopes in DeleteTask do
    /// their own live-ARP lookup and return AreaRulePlanningNotFound before they can
    /// reach here, so only scope all/default and the DeleteBoard cascade can arrive
    /// with an already-removed planning.
    ///
    /// <paramref name="deferRetraction"/> picks the wizard variant:
    /// <c>false</c> uses <see cref="IBackendConfigurationTaskWizardService.DeleteTask"/>,
    /// which awaits one <c>core.CaseDelete</c> per deployed case inline;
    /// <c>true</c> uses <see cref="IBackendConfigurationTaskWizardService.DeleteTaskDeferredRetraction"/>,
    /// which performs the identical DB soft-deletes synchronously and then runs
    /// the <c>core.CaseDelete</c> calls fire-and-forget.
    /// </summary>
    /// <summary>
    /// #1290 — the exceptions a series-level purge must NOT soft-delete: the
    /// <c>IsDeleted</c> markers of deleted COMPLETED logs. Those are written by
    /// <c>BackendConfigurationCompliancesService.Delete</c> ("Slet log" in the
    /// compliance report) and by the <c>thisAndFollowingIncludingCompleted</c> series
    /// delete, and they are the ONLY thing hiding such a log from the calendar and
    /// from Rapport/Detaljer/Oversigt (<c>BuildCandidateSet</c>): completion already
    /// removed the Compliance row and the SDK case, so nothing else distinguishes a
    /// deleted completed log from a live one. Purging one would resurrect the log.
    ///
    /// <para>Kept = <c>IsDeleted</c> AND a completed Compliance (backing SDK case
    /// <c>Status == 100</c>) of the ARP's planning falls on its <c>OriginalDate</c>.
    /// Everything else — overrides, moves, anchors, and <c>IsDeleted</c> "only this"
    /// deletes of NOT-done occurrences — is returned and purged exactly as before.
    /// A kept row is live, so every insert that follows a purge (which looks up
    /// non-removed rows for the same date first) finds and reuses it rather than
    /// colliding with it on the unique (AreaRulePlanningId, OriginalDate) index;
    /// the past-anchor backfills skip completed-compliance dates altogether.</para>
    /// </summary>
    private async Task<List<CalendarOccurrenceException>> ExcludeDeletedCompletedLogMarkers(
        int arpId, List<CalendarOccurrenceException> exceptions)
    {
        var deletedMarkers = exceptions.Where(x => x.IsDeleted).ToList();
        if (deletedMarkers.Count == 0 || coreHelper == null)
        {
            return exceptions;
        }

        var planningId = await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.Id == arpId)
            .Select(x => (int?)x.ItemPlanningId)
            .FirstOrDefaultAsync();
        if (planningId == null)
        {
            return exceptions;
        }

        var markerDates = deletedMarkers.Select(x => x.OriginalDate.Date).ToHashSet();
        var from = markerDates.Min();
        var to = markerDates.Max().AddDays(1);
        // No WorkflowState filter: completion soft-deletes the Compliance row.
        var deployed = (await backendConfigurationPnDbContext.Compliances
                .Where(x => x.PlanningId == planningId.Value
                            && x.MicrotingSdkCaseId > 0
                            && (x.OriginalDate ?? x.Deadline) >= from && (x.OriginalDate ?? x.Deadline) < to)
                .Select(x => new { Deadline = x.OriginalDate ?? x.Deadline, x.MicrotingSdkCaseId })
                .ToListAsync())
            .Where(x => markerDates.Contains(x.Deadline.Date))
            .ToList();
        if (deployed.Count == 0)
        {
            return exceptions;
        }

        var caseIds = deployed.Select(x => x.MicrotingSdkCaseId).Distinct().ToList();
        var sdkCore = await coreHelper.GetCore();
        await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var completedCaseIds = (await sdkDbContext.Cases
                .Where(c => caseIds.Contains(c.Id) && c.Status == 100)
                .Select(c => c.Id)
                .ToListAsync())
            .ToHashSet();

        var completedDates = deployed
            .Where(x => completedCaseIds.Contains(x.MicrotingSdkCaseId))
            .Select(x => x.Deadline.Date)
            .ToHashSet();

        return exceptions
            .Where(x => !(x.IsDeleted && completedDates.Contains(x.OriginalDate.Date)))
            .ToList();
    }

    private async Task<OperationResult> DeleteEntireSeries(int arpId, bool deferRetraction = false)
    {
        var areaRulePlanningStillLive = await backendConfigurationPnDbContext.AreaRulePlannings
            .AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .AnyAsync(x => x.Id == arpId);

        if (areaRulePlanningStillLive)
        {
            var wizardResult = deferRetraction
                ? await taskWizardService.DeleteTaskDeferredRetraction(arpId)
                : await taskWizardService.DeleteTask(arpId);

            if (!wizardResult.Success)
            {
                return wizardResult;
            }
        }
        else
        {
            logger.LogInformation(
                "BackendConfigurationCalendarService.DeleteEntireSeries: AreaRulePlanning {ArpId} is already removed; skipping the task wizard and clearing the calendar-side rows that still point at it",
                arpId);
        }

        var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => x.AreaRulePlanningId == arpId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .FirstOrDefaultAsync();

        if (calConfig != null)
        {
            await calConfig.Delete(backendConfigurationPnDbContext);
        }

        var exceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .Where(x => x.AreaRulePlanningId == arpId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

        // #1290: a deleted COMPLETED log's marker survives, like every other purge.
        foreach (var ex in await ExcludeDeletedCompletedLogMarkers(arpId, exceptions))
        {
            await ex.Delete(backendConfigurationPnDbContext);
        }

        // Soft-delete the event's worker-tag links so they don't linger after the
        // series is gone. The wizard delete above already retracts every case
        // (core.CaseDelete, inline or deferred) and soft-deletes
        // Planning/PlanningSites/tag links/CalendarConfiguration/ARP/Compliances,
        // so reconciliation is not needed
        // here (and would early-return anyway once the event is removed/inactive).
        var workerTagLinks = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
            .Where(x => x.AreaRulePlanningId == arpId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

        foreach (var link in workerTagLinks)
        {
            link.UpdatedByUserId = userService.UserId;
            await link.Delete(backendConfigurationPnDbContext);
        }

        return new OperationResult(true,
            localizationService.GetString("CalendarTaskDeletedSuccessfully"));
    }

    // True iff the (planning, day) occurrence is backed by an SDK Case whose
    // Status == 100 (canonical "done" code; see e.g. line ~2500 in this file
    // and BackendConfigurationCompliancesService.cs). Non-compliance recurring
    // events have no backing case and always return false.
    //
    // Compliance.Deadline is a non-Kind DateTime; occurrenceDate arrives Kind=Utc
    // from the request parser. To avoid Kind-drift around UTC offsets / DST, we
    // pull a 3-day window around the target day and filter the exact match
    // in-memory by `Deadline.Date == occurrenceDate.Date`.
    private async Task<bool> IsTaskOccurrenceCompleted(int planningId, DateTime occurrenceDate)
    {
        var windowStart = occurrenceDate.Date.AddDays(-1);
        var windowEnd = occurrenceDate.Date.AddDays(2);
        var candidates = await backendConfigurationPnDbContext.Compliances
            .Where(c => c.PlanningId == planningId)
            .Where(c => c.Deadline >= windowStart && c.Deadline < windowEnd)
            .Where(c => c.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var compliance = candidates.FirstOrDefault(c => c.Deadline.Date == occurrenceDate.Date);
        if (compliance == null || compliance.MicrotingSdkCaseId <= 0) return false;

        var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var sdkCase = await sdkDbContext.Cases
            .Where(c => c.Id == compliance.MicrotingSdkCaseId)
            .FirstOrDefaultAsync();
        return sdkCase?.Status == 100;
    }

    // #960 — under an "all" date/pattern edit, deployed-but-NOT-completed
    // occurrences must adopt the new pattern too. The rule re-anchor handles
    // future + never-deployed dates, but already-deployed Compliance rows keep
    // their old Deadline, so move each non-completed one to the new-pattern
    // date within its OWN recurrence period. COMPLETED rows (backing SDK Case
    // Status==100 or DoneAt set) are frozen and never touched — the hard immutability
    // invariant (R2). Rows already on the new-pattern date are left as-is.
    // `fromDate` (optional) limits it to occurrences on or after that date.
    private async Task RelocateNonCompletedComplianceRowsToNewPattern(
        AreaRulePlanning arp,
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime? fromDate = null)
    {
        var query = backendConfigurationPnDbContext.Compliances
            .Where(c => c.PlanningId == arp.ItemPlanningId)
            .Where(c => c.MicrotingSdkCaseId > 0)
            .Where(c => c.WorkflowState != Constants.WorkflowStates.Removed);
        if (fromDate.HasValue)
        {
            var from = fromDate.Value.Date;
            query = query.Where(c => (c.OriginalDate ?? c.Deadline) >= from);
        }
        var rows = await query.ToListAsync();
        if (rows.Count == 0) return;

        // #1294 — guards, because this runs AFTER the rule and planning were saved, so
        // a throw here would leave the edit half-applied:
        //   * UNIQUE (PlanningId, Deadline) spans every WorkflowState — a target that
        //     is taken (or claimed earlier in this pass) is left in place;
        //   * a live override on the old date (the user's own re-dating) or on the
        //     target — keyed there (GetTasksForWeek keys overrides on the deadline, so
        //     it would hide or relocate the moved row) or another occurrence moved
        //     onto it (its NewDate) — left in place;
        //   * an occurrence another site already answered (a completed sibling case
        //     under the same PlanningCase) is history — left in place;
        //   * a later date for a cloud-deployed case (CloudCaseEndDateRule): its
        //     immutable cloud EndDate would expire it on the device first — left in place.
        var occupied = (await backendConfigurationPnDbContext.Compliances
                .AsNoTracking()
                .Where(c => c.PlanningId == arp.ItemPlanningId)
                .Select(c => c.Deadline)
                .ToListAsync())
            .Select(d => d.Date)
            .ToHashSet();
        var planningArpIds = await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.ItemPlanningId == arp.ItemPlanningId)
            .Select(x => x.Id)
            .ToListAsync();
        // OriginalDate AND NewDate: an occurrence moved ONTO a date occupies it too.
        var overrideDates = (await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .AsNoTracking()
                .Where(e => planningArpIds.Contains(e.AreaRulePlanningId))
                .Where(e => e.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(e => new { e.OriginalDate, e.NewDate })
                .ToListAsync())
            .SelectMany(e => e.NewDate.HasValue
                ? new[] { e.OriginalDate.Date, e.NewDate.Value.Date }
                : new[] { e.OriginalDate.Date })
            .ToHashSet();
        var planningCaseIds = rows.Where(c => c.PlanningCaseSiteId > 0).Select(c => c.PlanningCaseSiteId)
            .Distinct().ToList();
        var siblingCases = await itemsPlanningPnDbContext.PlanningCaseSites
            .AsNoTracking()
            .Where(x => planningCaseIds.Contains(x.PlanningCaseId) && x.MicrotingSdkCaseId > 0)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.WorkflowState != Constants.WorkflowStates.Retracted)
            .Select(x => new { x.PlanningCaseId, x.MicrotingSdkCaseId })
            .ToListAsync();

        var caseIds = rows.Select(c => c.MicrotingSdkCaseId)
            .Concat(siblingCases.Select(x => x.MicrotingSdkCaseId))
            .Distinct().ToList();
        var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var cases = await sdkDbContext.Cases
            .AsNoTracking()
            .Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Status, c.DoneAt, c.MicrotingUid, c.WorkflowState })
            .ToListAsync();
        // Answered = Status 100 OR DoneAt set (DoneAt can land before the status does).
        var completedCaseIds = cases.Where(c => c.Status == 100 || c.DoneAt.HasValue).Select(c => c.Id).ToHashSet();
        var liveCaseUids = cases
            .Where(c => c.WorkflowState != Constants.WorkflowStates.Removed
                        && c.WorkflowState != Constants.WorkflowStates.Retracted)
            .ToDictionary(c => c.Id, c => c.MicrotingUid);

        foreach (var row in rows)
        {
            // Completed occurrences are immutable — never relocate (R2).
            if (completedCaseIds.Contains(row.MicrotingSdkCaseId)) continue;
            // The row's round: its original date when it has one (field frequency), else its Deadline.
            var roundDate = row.OriginalDate ?? row.Deadline;
            var newDate = NewPatternDateForPeriodOf(planning, arp, roundDate);
            if (newDate == null) continue;                          // kind has no single per-period anchor
            var target = newDate.Value.Date;
            if (target == roundDate.Date) continue;                 // already aligned — no-op

            string leftInPlaceBecause = null;
            if (occupied.Contains(target))
            {
                leftInPlaceBecause = "another compliance of the planning already holds the target date";
            }
            else if (overrideDates.Contains(row.Deadline.Date) || overrideDates.Contains(roundDate.Date)
                     || overrideDates.Contains(target))
            {
                leftInPlaceBecause = "a live occurrence override sits on the old or the target date";
            }
            else if (siblingCases.Any(x => x.PlanningCaseId == row.PlanningCaseSiteId
                                           && x.MicrotingSdkCaseId != row.MicrotingSdkCaseId
                                           && completedCaseIds.Contains(x.MicrotingSdkCaseId)))
            {
                leftInPlaceBecause = "another site already completed this occurrence";
            }
            else if (CloudCaseEndDateRule.MoveWouldOutliveCloudCase(row.Deadline, target,
                         siblingCases.Where(x => x.PlanningCaseId == row.PlanningCaseSiteId)
                             .Select(x => x.MicrotingSdkCaseId)
                             .Append(row.MicrotingSdkCaseId)
                             .Distinct()
                             .Where(liveCaseUids.ContainsKey)
                             .Select(id => liveCaseUids[id])))
            {
                leftInPlaceBecause = "a cloud-deployed case would expire on the device before the later date";
            }
            if (leftInPlaceBecause != null)
            {
                logger.LogWarning(
                    "RelocateNonCompletedComplianceRowsToNewPattern: compliance {ComplianceId} (planning {PlanningId}) left on {Deadline:yyyy-MM-dd} instead of {Target:yyyy-MM-dd}: {Reason}",
                    row.Id, row.PlanningId, row.Deadline, target, leftInPlaceBecause);
                continue;
            }

            occupied.Add(target);
            // Keep the row's time of day (the repair's convention); deadlines are
            // normally midnight, so this is the date move it always was.
            row.Deadline = DateTime.SpecifyKind(target, row.Deadline.Kind).Add(row.Deadline.TimeOfDay);
            if (row.OriginalDate != null)
            {
                row.OriginalDate = DateTime.SpecifyKind(target, row.OriginalDate.Value.Kind);
            }
            row.UpdatedByUserId = userService.UserId;
            await row.Update(backendConfigurationPnDbContext);
        }
    }

    // The new-pattern occurrence date in the SAME recurrence period as
    // `oldDeadline`, using the rule's CURRENT (post-edit) pattern. Returns null
    // for kinds with no single per-period anchor (daily / multi-day weekly).
    // An Nth-weekday ordinal that spills past the month (5th weekday in a
    // four-weekday month) no longer returns null: since #1289 it maps to the
    // month's LAST occurrence, exactly as both enumerators and the scheduler
    // do — every month still maps to a date inside itself, so the partition
    // stays "one period per calendar month". Reuses NthWeekdayOfMonth so it
    // can never drift from the recurrence enumerators.
    internal static DateTime? NewPatternDateForPeriodOf(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning arp,
        DateTime oldDeadline)
    {
        switch ((int)planning.RepeatType)
        {
            case 2: // Week — only single-weekday rules have one occurrence per week.
            {
                if (ParseWeekdaysCsv(arp.RepeatWeekdaysCsv).Length > 1) return null;
                // DayOfWeek is stored .NET/JS-style (Sun=0..Sat=6).
                int targetDow = arp.DayOfWeek;
                // Monday-aligned week containing oldDeadline, projected onto targetDow.
                var monday = MondayOf(oldDeadline);
                return monday.AddDays((targetDow + 6) % 7);
            }
            case 3: // Month
            {
                // #1207 — ANCHOR-AWARE, and it must be. Since #1207 the two
                // enumerators emit the series' own StartDate as the START
                // MONTH's occurrence whenever that month's pattern date sorts
                // strictly earlier than the anchor (option (b) — see
                // MonthStartAnchorIsStartMonthOccurrence). A relocation that
                // mapped the start month to the pure pattern date would move a
                // deployed row onto a day the renderer does NOT paint, while
                // the renderer still emits the anchor — TWO tiles in one
                // calendar month, and CompletedPeriodKey buckets both as
                // "M:yyyy-MM", so completing either would silently suppress
                // the other. Reuses the SAME helper both enumerators call:
                // never a second implementation of the rule.
                //
                // planning.StartDate is the POST-edit anchor here — the "all"
                // path calls the task wizard (which writes StartDate and
                // DayOfMonth) before reloading the Planning and reaching the
                // relocation, so this reads the pattern the series will
                // actually render under.
                if (oldDeadline.Year == planning.StartDate.Year
                    && oldDeadline.Month == planning.StartDate.Month
                    && MonthStartAnchorIsStartMonthOccurrence(planning, planning.StartDate.Date,
                        arp.RepeatOrdinalWeek, arp.DayOfWeek))
                {
                    return planning.StartDate.Date;
                }
                if (arp.RepeatOrdinalWeek.HasValue)
                {
                    return NthWeekdayOfMonth(oldDeadline.Year, oldDeadline.Month,
                        arp.RepeatOrdinalWeek.Value, arp.DayOfWeek);
                }
                // Legacy day-of-month: mirror GetOccurrencesInWeek exactly —
                // planning.DayOfMonth is the single source of truth the renderer
                // uses (the wizard derives it, capped at 28 for Month), then
                // clamp to the candidate month's length. Reading planning (not
                // arp), plus the start-month anchor case above, keeps the
                // relocation aligned with where the rule actually renders, so
                // the two can never diverge (#952 hardening, #1207).
                var dom = Math.Min(planning.DayOfMonth ?? oldDeadline.Day, 28);
                var daysInMonth = DateTime.DaysInMonth(oldDeadline.Year, oldDeadline.Month);
                return new DateTime(oldDeadline.Year, oldDeadline.Month,
                    Math.Min(dom, daysInMonth), 0, 0, 0, DateTimeKind.Utc);
            }
            case 4: // Year — fixed month + day-of-month from the new pattern, same year.
            {
                // #1217 — ANCHOR-AWARE for the START YEAR, for exactly the
                // reason the Month arm above is. Since #1217 both enumerators
                // emit the series' own StartDate as the START YEAR's occurrence
                // whenever that year's pattern date sorts strictly earlier than
                // the anchor. Mapping the start year to the pure pattern date
                // would move a deployed row onto a day the renderer does NOT
                // paint, while the renderer still emits the anchor — TWO tiles
                // in one calendar year, and CompletedPeriodKey buckets both as
                // "Y:yyyy", so completing either would silently suppress the
                // other. Reuses the SAME helper both enumerators call.
                //
                // planning.StartDate is the POST-edit anchor here, exactly as
                // in the Month arm above.
                if (oldDeadline.Year == planning.StartDate.Year
                    && YearStartAnchorIsDroppedOccurrence(planning, planning.StartDate.Date))
                {
                    return planning.StartDate.Date;
                }
                // Same single-source-of-truth as the renderer's Year branch:
                // month + day-of-month come from planning, clamped to the month
                // length by the shared helper (no 28-cap for yearly, matching
                // GetOccurrencesInWeek — the helper only clamps to the month's
                // length, it never caps at 28).
                //
                // Via DayOfMonthPatternDate so the `dom < 1` defense cannot
                // drift: legacy rows carry DayOfMonth = 0, which the previous
                // inline `new DateTime(y, m, Math.Min(0, daysInMonth))` turned
                // into new DateTime(y, m, 0) — ArgumentOutOfRangeException.
                // Null is the RIGHT verdict here rather than a fallback day:
                // a 0 day-of-month has no representable per-period anchor, and
                // both consumers already handle null non-destructively — the
                // relocate path with `if (newDate == null) continue;`, and
                // IsSameRecurrencePeriod by returning its tri-state null
                // ("don't know"), which never unlocks the retract branch.
                var month = planning.StartDate.Month;
                return DayOfMonthPatternDate(oldDeadline.Year, month,
                    planning.DayOfMonth ?? oldDeadline.Day);
            }
            default:
                return null; // Day / None — no single per-period anchor to relocate.
        }
    }

    // #1122 §3 — does `newAnchor` fall in the SAME recurrence period as
    // `oldAnchor` under the rule's CURRENT (post-edit) pattern?
    //
    // Deliberately NOT a second notion of "period". NewPatternDateForPeriodOf
    // above already IS the codebase's definition: it maps an arbitrary date to
    // the single occurrence that its recurrence period gets — the Monday-aligned
    // week for a single-weekday weekly rule, the (year, month) for a monthly
    // one, the year for a yearly one. Two dates therefore share a period exactly
    // when that mapper sends them to the same date. So the gate is that one
    // function applied twice, and it cannot drift from the relocation it gates.
    //
    // TRI-STATE, and that is the whole point:
    //   true  — positively the same period.
    //   false — positively a DIFFERENT period. The only value that may unlock
    //           the destructive retract branch.
    //   null  — cannot be answered for this rule kind, so the caller must fall
    //           back to its non-destructive default.
    //
    // A null from the mapper means "this kind has no single per-period anchor"
    // (RepeatType.Day, a weekly rule whose RepeatWeekdaysCsv names more than one
    // day, or a non-recurring task). Since #1289 an Nth-weekday ordinal that
    // spills past the month is NOT null any more: it maps to that month's last
    // occurrence, which is still inside the month, so the Month partition is
    // unchanged and such a pair now gets the definite (and correct) same- /
    // different-month verdict instead of "don't know". That is a statement about REPRESENTABILITY, not about the dates.
    // Collapsing it to false was a live defect: on `stable` the relocate path
    // handled the same null with `if (newDate == null) continue;` — a complete
    // no-op — so folding it into "different period" turned a no-op into a
    // CaseDelete of every open occurrence, reachable from the ordinary
    // single-task edit modal. Unrepresentable now means "don't know", the caller
    // relocates, and relocate no-ops exactly as it always did.
    //
    // #1207's anchor-awareness in the Month arm cannot move a verdict in an
    // unsafe direction — but NOT because the mapper is one-date-per-month.
    // It is not (see "Known and accepted" below). The argument is:
    //   * The start-month guard calls MonthStartAnchorIsStartMonthOccurrence with
    //     planning.StartDate, never the probe date, so it is CONSTANT for a
    //     given (planning, arp). Call it A.
    //   * A false — the mapper is identical to the pre-#1207 one, so no
    //     verdict can move at all.
    //   * A true — the start month's representative becomes
    //     planning.StartDate.Date, which is itself inside the start month, so
    //     a probe outside that month still maps into its own month and
    //     cross-month pairs still compare unequal.
    //   * null never becomes a definite verdict: A true requires
    //     MonthPatternDateForStartMonth to be non-null, and in the ordinal arm
    //     that is the SAME NthWeekdayOfMonth call the old code makes (the
    //     guard only fires for probes in the start month). Ordinal < 1 or an
    //     out-of-range weekday leave A false and
    //     fall through to the unchanged old code. That matters because false
    //     is the ONLY value that unlocks the destructive retract branch.
    //   * The DayOfMonth == null shape below is the one case where the
    //     partition itself changes: the fallback is Math.Min(StartDate.Day,
    //     28), so A is true only when StartDate.Day > 28, and the start month
    //     goes from "each date maps to its own day" to "every date maps to
    //     the anchor" — strictly MORE collapsing. That can only turn false
    //     into true, i.e. LOCK the retract branch and relocate instead. The
    //     safe direction, never the reverse.
    //
    // Known and accepted: for a monthly rule whose Planning.DayOfMonth is null
    // the mapper falls back to the probe date's own day, so two dates in the
    // same calendar month can map apart and be reported as different periods.
    // That errs toward retract-and-redeploy, which is the correct outcome there
    // anyway: with no stored DayOfMonth the pattern day IS the anchor day, so
    // relocate would leave the row on the old day while the rule renders on the
    // new one.
    //
    // #1217 made the Year arm anchor-aware too, and the same argument carries
    // over unchanged (A is again constant per (planning, arp) — the guard reads
    // planning.StartDate, never the probe — and when it is true the start
    // year's representative becomes planning.StartDate.Date, which is inside
    // the start year, so cross-year pairs still compare unequal). The one
    // difference worth recording is that the DayOfMonth == null shape is
    // STRICTLY safer for Year than for Month: YearPatternDateForStartYear
    // deliberately omits the 28-cap (#922), so with DayOfMonth null the pattern
    // date is Math.Min(StartDate.Day, DaysInMonth(StartDate)) == StartDate.Date
    // exactly (both enumerators and this mapper pass planning.StartDate.Date,
    // so there is no time component to make it sort earlier). The predicate is
    // `pattern < startDate`, so A is ALWAYS false for that shape and the Year
    // partition literally cannot change — no Month-style "more collapsing"
    // case to reason about. DayOfMonth == 0 (legacy) yields a null pattern
    // date, which also leaves A false and now returns null from the mapper
    // instead of throwing, i.e. the tri-state "don't know".
    internal static bool? IsSameRecurrencePeriod(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning arp,
        DateTime oldAnchor,
        DateTime newAnchor)
    {
        // dateChanged can be true for a time-only edit of a one-off (no
        // OriginalDate on the wire). Same day == same period, always.
        if (oldAnchor.Date == newAnchor.Date) return true;

        var oldPeriodDate = NewPatternDateForPeriodOf(planning, arp, oldAnchor.Date);
        var newPeriodDate = NewPatternDateForPeriodOf(planning, arp, newAnchor.Date);
        if (oldPeriodDate == null || newPeriodDate == null) return null;

        return oldPeriodDate.Value.Date == newPeriodDate.Value.Date;
    }

    public async Task<OperationResult> MoveTask(CalendarTaskMoveRequestModel moveModel)
    {
        try
        {
            var newDate = DateTime.Parse(moveModel.NewDate, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

            var taskDateTime = newDate.AddHours(moveModel.NewStartHour);

            var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == moveModel.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (arp == null)
            {
                return new OperationResult(false,
                    localizationService.GetString("AreaRulePlanningNotFound"));
            }

            // The client sends the day the round is shown on; the round is found by its original date. For other
            // tasks the two are the same.
            var rounds = await RoundsOfAsync(arp);
            DateTime? roundDate = null;
            if (!string.IsNullOrEmpty(moveModel.OriginalDate))
            {
                roundDate = await OriginalDateAsync(rounds, DateTime.Parse(moveModel.OriginalDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date);
            }

            // Defence-in-depth move guards. The frontend already prevents
            // both cases (drag handle hidden on completed tasks, drop
            // rejected when a future task is dropped before now), but a
            // direct API call could bypass that.
            if (!string.IsNullOrEmpty(moveModel.OriginalDate))
            {
                var origDate = DateTime.Parse(moveModel.OriginalDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;

                if (await IsRoundCompletedAsync(arp, rounds, roundDate!.Value))
                {
                    return new OperationResult(false,
                        localizationService.GetString("CannotMoveCompletedTask"));
                }

                var oldCalConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();
                var origStartHour = oldCalConfig?.StartHour ?? 9.0;
                var origDateTime = origDate.AddHours(origStartHour);
                var nowUtc = UtcNow();
                if (origDateTime >= nowUtc && taskDateTime < nowUtc)
                {
                    return new OperationResult(false,
                        localizationService.GetString("CannotMoveFutureTaskToPast"));
                }
            }

            var scope = moveModel.Scope ?? "all";

            if (rounds != null && scope != "all" && roundDate.HasValue)
            {
                // Checked before anything is written.
                var refusePlanning = await itemsPlanningPnDbContext.Plannings.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId);
                if (await IsDayOfAnotherRoundAsync(rounds, refusePlanning, roundDate.Value, newDate,
                        onlyRows: scope == "thisAndFollowing"))
                {
                    return AnotherRoundIsOnThatDay();
                }
            }

            if (scope == "this" && !string.IsNullOrEmpty(moveModel.OriginalDate))
            {
                var originalDate = roundDate!.Value;

                // The frontend sends the DISPLAYED date as OriginalDate. Prefer
                // an exception keyed on that natural date; otherwise (if a prior
                // scope=this move relocated a DIFFERENT occurrence onto the
                // displayed date) reuse THAT move's exception, matched by its
                // NewDate. Without the NewDate fallback, dragging an
                // already-moved occurrence again — or back to its natural day —
                // orphans the original row and the tile never moves (#953,
                // mirrors the delete-after-move fix #915).
                var exception = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.OriginalDate == originalDate)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (exception == null)
                {
                    // No natural-keyed exception: look for an occurrence a prior
                    // move relocated onto this displayed date. The
                    // OriginalDate != displayedDate guard keeps this strictly to
                    // moved-away occurrences (a same-day override stores
                    // NewDate = null, so it is never matched here anyway).
                    exception = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                        .Where(x => x.AreaRulePlanningId == moveModel.Id)
                        .Where(x => x.NewDate.HasValue && x.NewDate.Value.Date == originalDate
                                    && x.OriginalDate.Date != originalDate)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .FirstOrDefaultAsync();
                }

                if (exception != null)
                {
                    // Clear the override when the occurrence lands back on its
                    // own natural day; otherwise relocate it.
                    exception.NewDate = newDate.Date != exception.OriginalDate.Date ? newDate : null;
                    exception.StartHour = moveModel.NewStartHour;
                    exception.UpdatedByUserId = userService.UserId;
                    await exception.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    exception = new CalendarOccurrenceException
                    {
                        AreaRulePlanningId = moveModel.Id,
                        OriginalDate = originalDate,
                        IsDeleted = false,
                        NewDate = newDate.Date != originalDate ? newDate : null,
                        StartHour = moveModel.NewStartHour,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await exception.Create(backendConfigurationPnDbContext);
                }

                if (rounds != null)
                {
                    // One round, one row: the row is shown on the day the round is.
                    await MoveRowOfRoundAsync(rounds, originalDate, newDate);
                }
            }
            else if (scope == "thisAndFollowing" && !string.IsNullOrEmpty(moveModel.OriginalDate))
            {
                var originalDate = roundDate!.Value;

                // Anchor every PAST occurrence with an exception holding the
                // OLD calConfig values BEFORE we shift planning.StartDate
                // forward. Past occurrences are then rendered by
                // GetTasksForWeek's orphan-exception branch (the recurrence
                // rule will no longer generate them after the shift).
                var oldPlanning = await itemsPlanningPnDbContext.Plannings
                    .Where(x => x.Id == arp.ItemPlanningId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();
                var oldCalConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (oldPlanning != null)
                {
                    var oldStartHour = oldCalConfig?.StartHour ?? 9.0;
                    var oldDuration = oldCalConfig?.Duration ?? 1.0;

                    var existingPastDates = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                        .Where(x => x.AreaRulePlanningId == moveModel.Id)
                        .Where(x => x.OriginalDate < originalDate)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(x => x.OriginalDate)
                        .ToListAsync();
                    var existingSet = new HashSet<DateTime>(existingPastDates);

                    // Skip dates that already deployed a case (incl. completed
                    // ones whose Compliance row was soft-deleted after
                    // Status=100): the compliance loop renders those, so an
                    // orphan anchor here would resurrect a completed occurrence
                    // as not-done (#930).
                    var compliancePastDates = new HashSet<DateTime>(
                        await backendConfigurationPnDbContext.Compliances
                            .Where(x => x.PlanningId == oldPlanning.Id)
                            .Where(x => (x.OriginalDate ?? x.Deadline) < originalDate)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                                        || x.MicrotingSdkCaseId > 0)
                            .Select(x => (x.OriginalDate ?? x.Deadline).Date)
                            .ToListAsync());

                    foreach (var occDate in EnumerateOccurrences(oldPlanning, oldPlanning.StartDate.Date, originalDate, arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek))
                    {
                        if (existingSet.Contains(occDate)) continue;
                        if (compliancePastDates.Contains(occDate)) continue;
                        var anchor = new CalendarOccurrenceException
                        {
                            AreaRulePlanningId = moveModel.Id,
                            OriginalDate = occDate,
                            IsDeleted = false,
                            NewDate = null,
                            StartHour = oldStartHour,
                            Duration = oldDuration,
                            CreatedByUserId = userService.UserId,
                            UpdatedByUserId = userService.UserId
                        };
                        await anchor.Create(backendConfigurationPnDbContext);
                    }
                }
                else
                {
                    logger.LogWarning(
                        "MoveTask thisAndFollowing backfill skipped: planning {ItemPlanningId} for AreaRulePlanning {ArpId} not found",
                        arp.ItemPlanningId, moveModel.Id);
                }

                if (rounds != null && oldPlanning != null)
                {
                    SaveFieldCycle(arp, oldPlanning, originalDate, newDate);
                }

                arp.StartDate = newDate;
                // Re-derive the recurrence weekday from the drop date so the
                // moved series follows the new weekday instead of snapping back
                // to the original one (#926). For an Nth-weekday-of-month rule
                // also re-derive the ordinal week; for a single-day weekly rule
                // rewrite the explicit weekday CSV. Multi-day weekly CSVs are
                // left untouched (a single drag has no single target weekday).
                if (arp.RepeatOrdinalWeek.HasValue)
                {
                    arp.DayOfWeek = (int)newDate.DayOfWeek;
                    arp.RepeatOrdinalWeek = OrdinalWeekOf(newDate);
                    SyncNthWeekdayCsv(arp);
                }
                else if (!string.IsNullOrEmpty(arp.RepeatWeekdaysCsv)
                         && !arp.RepeatWeekdaysCsv.Contains(','))
                {
                    arp.RepeatWeekdaysCsv = ((int)newDate.DayOfWeek).ToString(CultureInfo.InvariantCulture);
                    arp.DayOfWeek = (int)newDate.DayOfWeek;
                }
                // Yearly rules anchor on a fixed (month, day-of-month). The
                // month follows StartDate, but the day-of-month is read from
                // DayOfMonth by the yearly render; carry it to the drop day or
                // the occurrence re-pins to the original day and snaps back
                // (#952).
                if (arp.RepeatType == (int)Infrastructure.Enums.RepeatType.Year)
                {
                    arp.DayOfMonth = newDate.Day;
                }
                arp.UpdatedByUserId = userService.UserId;
                await arp.Update(backendConfigurationPnDbContext);

                if (oldPlanning != null)
                {
                    oldPlanning.StartDate = newDate;
                    // Keep the items-planning scheduler master in sync with the
                    // new weekday so NextExecutionTime does not pull the series
                    // back to the old day (the two-master defect, #925/#926).
                    oldPlanning.DayOfWeek = newDate.DayOfWeek;
                    oldPlanning.RepeatOrdinalWeek = arp.RepeatOrdinalWeek;
                    if (arp.RepeatType == (int)Infrastructure.Enums.RepeatType.Year)
                    {
                        oldPlanning.DayOfMonth = newDate.Day;
                    }
                    SnapWeeklyNextExecutionToRule(oldPlanning, arp); // #1375
                    oldPlanning.UpdatedByUserId = userService.UserId;
                    await oldPlanning.Update(itemsPlanningPnDbContext);
                }

                if (oldCalConfig != null)
                {
                    oldCalConfig.StartHour = moveModel.NewStartHour;
                    oldCalConfig.UpdatedByUserId = userService.UserId;
                    await oldCalConfig.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    var calConfig = new CalendarConfiguration
                    {
                        AreaRulePlanningId = moveModel.Id,
                        StartHour = moveModel.NewStartHour,
                        Duration = 1.0,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await calConfig.Create(backendConfigurationPnDbContext);
                }

                // For a backward move the new anchor precedes originalDate, so
                // drop backfilled anchors at/after the new anchor too — otherwise
                // they double-render the re-anchored series' own days with stale
                // values (companion to the #927 cutoff fix).
                var staleCutoff = newDate < originalDate ? newDate : originalDate;
                var staleExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.OriginalDate >= staleCutoff)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();

                // #1290: a deleted COMPLETED log's marker survives the purge.
                foreach (var stale in await ExcludeDeletedCompletedLogMarkers(moveModel.Id, staleExceptions))
                {
                    await stale.Delete(backendConfigurationPnDbContext);
                }
            }
            else
            {
                arp.StartDate = newDate;
                // Re-derive the recurrence weekday/ordinal from the drop date so
                // a whole-series move follows the new weekday instead of snapping
                // back to the original one (#926), mirroring the thisAndFollowing
                // branch above.
                if (arp.RepeatOrdinalWeek.HasValue)
                {
                    arp.DayOfWeek = (int)newDate.DayOfWeek;
                    arp.RepeatOrdinalWeek = OrdinalWeekOf(newDate);
                    SyncNthWeekdayCsv(arp);
                }
                else if (!string.IsNullOrEmpty(arp.RepeatWeekdaysCsv)
                         && !arp.RepeatWeekdaysCsv.Contains(','))
                {
                    arp.RepeatWeekdaysCsv = ((int)newDate.DayOfWeek).ToString(CultureInfo.InvariantCulture);
                    arp.DayOfWeek = (int)newDate.DayOfWeek;
                }
                // Carry the yearly day-of-month to the drop day (#952); see the
                // thisAndFollowing branch above for the rationale.
                if (arp.RepeatType == (int)Infrastructure.Enums.RepeatType.Year)
                {
                    arp.DayOfMonth = newDate.Day;
                }
                arp.UpdatedByUserId = userService.UserId;
                await arp.Update(backendConfigurationPnDbContext);

                var planning = await itemsPlanningPnDbContext.Plannings
                    .Where(x => x.Id == arp.ItemPlanningId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (planning != null)
                {
                    planning.StartDate = newDate;
                    planning.DayOfWeek = newDate.DayOfWeek;
                    planning.RepeatOrdinalWeek = arp.RepeatOrdinalWeek;
                    if (arp.RepeatType == (int)Infrastructure.Enums.RepeatType.Year)
                    {
                        planning.DayOfMonth = newDate.Day;
                    }
                    SnapWeeklyNextExecutionToRule(planning, arp); // #1375
                    planning.UpdatedByUserId = userService.UserId;
                    await planning.Update(itemsPlanningPnDbContext);
                }

                var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (calConfig != null)
                {
                    calConfig.StartHour = moveModel.NewStartHour;
                    calConfig.UpdatedByUserId = userService.UserId;
                    await calConfig.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    calConfig = new CalendarConfiguration
                    {
                        AreaRulePlanningId = moveModel.Id,
                        StartHour = moveModel.NewStartHour,
                        Duration = 1.0,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await calConfig.Create(backendConfigurationPnDbContext);
                }

                var allExceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == moveModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();

                // #1290: a deleted COMPLETED log's marker survives the purge.
                foreach (var ex in await ExcludeDeletedCompletedLogMarkers(moveModel.Id, allExceptions))
                {
                    await ex.Delete(backendConfigurationPnDbContext);
                }
            }

            // #954: a series-level move ("thisAndFollowing"/"all") shifts the
            // recurrence anchor but leaves the dragged occurrence's Compliance
            // row at its old Deadline, so the compliance loop keeps painting a
            // tile on the old day while the recurrence paints one on the new day
            // — a duplicate. Carry that occurrence's Compliance row to the new
            // date so a single tile remains (the dedup gate then suppresses the
            // recurrence tile on that day). Scope "this" is excluded: it is
            // rendered through the per-occurrence exception the compliance loop
            // already consults. The move guard above rejected completed
            // occurrences, so the row at originalDate is open; Compliance rows on
            // other dates (incl. completed history) stay pinned. A 3-day window
            // + in-memory .Date match avoids DateTime.Kind drift (mirrors
            // IsTaskOccurrenceCompleted).
            var roundRowMoved = false;
            if (scope != "this" && rounds != null && roundDate.HasValue)
            {
                // The moved round's row: found by its original date, and on the new date in the new pattern.
                // The guard above refused a completed round. A row that cannot be read is moved as before.
                var (read, row) = await TryFindRowAsync(rounds, roundDate.Value);
                roundRowMoved = read;
                if (row != null && row.WorkflowState != Constants.WorkflowStates.Removed)
                {
                    await ReanchorRowAsync(row, newDate, newDate, keepTimeOfDay: false);
                }
            }

            if (!roundRowMoved && scope != "this" && !string.IsNullOrEmpty(moveModel.OriginalDate))
            {
                var origComplianceDate = DateTime.Parse(moveModel.OriginalDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                var windowStart = origComplianceDate.AddDays(-1);
                var windowEnd = origComplianceDate.AddDays(2);
                var complianceCandidates = await backendConfigurationPnDbContext.Compliances
                    .Where(x => x.PlanningId == arp.ItemPlanningId)
                    .Where(x => x.Deadline >= windowStart && x.Deadline < windowEnd)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();
                var complianceAtOriginalDate = complianceCandidates
                    .Where(c => c.Deadline.Date == origComplianceDate)
                    .ToList();

                // Never relocate a COMPLETED occurrence's row: completed history
                // stays pinned to its date even if (data anomaly) it shares the
                // day with the open occurrence the move guard cleared. The guard
                // only inspects one row per day (FirstOrDefault), so re-check
                // completion here against the backing SDK case (Status == 100).
                var caseIds = complianceAtOriginalDate
                    .Select(c => c.MicrotingSdkCaseId)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();
                var completedCaseIds = new HashSet<int>();
                if (caseIds.Count > 0)
                {
                    var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
                    await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
                    completedCaseIds = (await sdkDbContext.Cases
                        .Where(c => caseIds.Contains(c.Id) && c.Status == 100)
                        .Select(c => c.Id)
                        .ToListAsync()).ToHashSet();
                }

                foreach (var compliance in complianceAtOriginalDate
                             .Where(c => !(c.MicrotingSdkCaseId > 0
                                           && completedCaseIds.Contains(c.MicrotingSdkCaseId))))
                {
                    compliance.Deadline = newDate.Date;
                    compliance.UpdatedByUserId = userService.UserId;
                    await compliance.Update(backendConfigurationPnDbContext);
                }
            }

            if (rounds != null && scope != "this")
            {
                // The series moved or started over: open rounds may now miss a field.
                await RecalculateOpenRoundsSafelyAsync(arp);
            }

            return new OperationResult(true,
                localizationService.GetString("CalendarTaskMovedSuccessfully"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.MoveTask: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileMovingCalendarTask")}: {e.Message}");
        }
    }

    public async Task<OperationResult> ResizeTask(CalendarTaskResizeRequestModel resizeModel)
    {
        try
        {
            // Resize is allowed on past events (extending a currently-running
            // task is legitimate). The block is on completed tasks — their
            // outcome is already recorded and the duration should not shift
            // retroactively.

            var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == resizeModel.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (arp == null)
            {
                return new OperationResult(false,
                    localizationService.GetString("AreaRulePlanningNotFound"));
            }

            // The client sends the day shown; the round is found by its original date.
            var rounds = await RoundsOfAsync(arp);
            if (rounds != null && !string.IsNullOrEmpty(resizeModel.OriginalDate))
            {
                resizeModel.OriginalDate = (await OriginalDateAsync(rounds, DateTime.Parse(resizeModel.OriginalDate,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date))
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrEmpty(resizeModel.OriginalDate))
            {
                var origDate = DateTime.Parse(resizeModel.OriginalDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                if (await IsRoundCompletedAsync(arp, rounds, origDate))
                {
                    return new OperationResult(false,
                        localizationService.GetString("CannotMoveCompletedTask"));
                }
            }

            var scope = resizeModel.Scope ?? "all";

            if (scope == "this" && !string.IsNullOrEmpty(resizeModel.OriginalDate))
            {
                var originalDate = DateTime.Parse(resizeModel.OriginalDate, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;

                var exception = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => x.AreaRulePlanningId == resizeModel.Id)
                    .Where(x => x.OriginalDate == originalDate)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                if (exception != null)
                {
                    exception.StartHour = resizeModel.NewStartHour;
                    exception.Duration = resizeModel.NewDuration;
                    exception.UpdatedByUserId = userService.UserId;
                    await exception.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    exception = new CalendarOccurrenceException
                    {
                        AreaRulePlanningId = resizeModel.Id,
                        OriginalDate = originalDate,
                        IsDeleted = false,
                        NewDate = null, // resize does not change the date
                        StartHour = resizeModel.NewStartHour,
                        Duration = resizeModel.NewDuration,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await exception.Create(backendConfigurationPnDbContext);
                }
            }
            else
            {
                // 'thisAndFollowing' and 'all' both update the series-wide
                // CalendarConfiguration; we deliberately do NOT touch
                // arp.StartDate or planning.StartDate (resize is not a move).
                var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                    .Where(x => x.AreaRulePlanningId == resizeModel.Id)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .FirstOrDefaultAsync();

                // For 'thisAndFollowing', anchor every PAST occurrence to its
                // CURRENT (pre-resize) StartHour/Duration before we mutate
                // calConfig — otherwise past occurrences without their own
                // exception row would resolve through the new calConfig and
                // visually shift to the new times. (See GetTasksForWeek's
                // `exception ?? calConfig ?? defaults` resolution chain.)
                if (scope == "thisAndFollowing" && !string.IsNullOrEmpty(resizeModel.OriginalDate))
                {
                    var anchorDate = DateTime.Parse(resizeModel.OriginalDate, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                    var oldStartHour = calConfig?.StartHour ?? 9.0;
                    var oldDuration = calConfig?.Duration ?? 1.0;

                    var planning = await itemsPlanningPnDbContext.Plannings
                        .Where(x => x.Id == arp.ItemPlanningId)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .FirstOrDefaultAsync();

                    if (planning == null)
                    {
                        // calConfig is about to be updated; without anchors, past
                        // occurrences will silently shift to the new times. Log so
                        // the issue is observable rather than invisible.
                        logger.LogWarning(
                            "ResizeTask thisAndFollowing backfill skipped: planning {ItemPlanningId} for AreaRulePlanning {ArpId} not found",
                            arp.ItemPlanningId, resizeModel.Id);
                    }
                    else
                    {
                        var existingPastDates = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                            .Where(x => x.AreaRulePlanningId == resizeModel.Id)
                            .Where(x => x.OriginalDate < anchorDate)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Select(x => x.OriginalDate)
                            .ToListAsync();
                        var existingSet = new HashSet<DateTime>(existingPastDates);

                        foreach (var occDate in EnumerateOccurrences(planning, planning.StartDate.Date, anchorDate, arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek))
                        {
                            if (existingSet.Contains(occDate)) continue;
                            var anchor = new CalendarOccurrenceException
                            {
                                AreaRulePlanningId = resizeModel.Id,
                                OriginalDate = occDate,
                                IsDeleted = false,
                                NewDate = null,
                                StartHour = oldStartHour,
                                Duration = oldDuration,
                                CreatedByUserId = userService.UserId,
                                UpdatedByUserId = userService.UserId
                            };
                            await anchor.Create(backendConfigurationPnDbContext);
                        }
                    }
                }

                if (calConfig != null)
                {
                    calConfig.StartHour = resizeModel.NewStartHour;
                    calConfig.Duration = resizeModel.NewDuration;
                    calConfig.UpdatedByUserId = userService.UserId;
                    await calConfig.Update(backendConfigurationPnDbContext);
                }
                else
                {
                    calConfig = new CalendarConfiguration
                    {
                        AreaRulePlanningId = resizeModel.Id,
                        StartHour = resizeModel.NewStartHour,
                        Duration = resizeModel.NewDuration,
                        CreatedByUserId = userService.UserId,
                        UpdatedByUserId = userService.UserId
                    };
                    await calConfig.Create(backendConfigurationPnDbContext);
                }

                // For thisAndFollowing, drop per-occurrence overrides from
                // OriginalDate forward — they are superseded by the new
                // series-wide values. For 'all', drop every override.
                IQueryable<CalendarOccurrenceException> staleQuery =
                    backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                        .Where(x => x.AreaRulePlanningId == resizeModel.Id)
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

                if (scope == "thisAndFollowing" && !string.IsNullOrEmpty(resizeModel.OriginalDate))
                {
                    var originalDate = DateTime.Parse(resizeModel.OriginalDate, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).Date;
                    staleQuery = staleQuery.Where(x => x.OriginalDate >= originalDate);
                }

                var stales = await staleQuery.ToListAsync();
                // #1290: a deleted COMPLETED log's marker survives the purge.
                foreach (var stale in await ExcludeDeletedCompletedLogMarkers(resizeModel.Id, stales))
                {
                    await stale.Delete(backendConfigurationPnDbContext);
                }
            }

            return new OperationResult(true,
                localizationService.GetString("CalendarTaskUpdatedSuccessfully"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.ResizeTask: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileUpdatingCalendarTask")}: {e.Message}");
        }
    }

    public async Task<OperationDataResult<CalendarToggleCompleteResult>> ToggleComplete(
        int id, bool completed, int? complianceId, string? occurrenceDate, int? workerId = null)
    {
        // Calendar "complete from indicator" — resolves the specific Compliance
        // occurrence the user clicked (via complianceId from the calendar
        // response), then either completes the SDK case in place (no mandatory
        // fields) or returns RequiresForm=true with the route params the
        // frontend needs to open the compliance form.
        //
        // When the nightly batch has not yet deployed the occurrence (no
        // complianceId in the row, or the lookup misses), we materialise it
        // on demand via IEventDeployService so the user does not have to
        // wait until the next morning to complete a future event.
        //
        // See spec: docs/superpowers/specs/2026-05-21-calendar-complete-case-from-indicator-design.md
        //           docs/superpowers/specs/2026-05-21-calendar-ensure-compliance-on-complete-design.md
        try
        {
            if (!completed)
            {
                return new OperationDataResult<CalendarToggleCompleteResult>(false,
                    localizationService.GetString("UncompleteNotSupported"));
            }

            var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.AreaRule)
                .Include(x => x.PlanningSites)
                .Where(x => x.Id == id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (arp == null)
            {
                return new OperationDataResult<CalendarToggleCompleteResult>(false,
                    localizationService.GetString("AreaRulePlanningNotFound"));
            }

            // The calendar's worker picker lists GetLinkedSites(propertyId, false):
            // the NON-RESIGNED active PropertyWorkers of the event's property
            // (#1184 dropped resigned SDK workers from that list). This guard is
            // deliberately wider: it accepts ANY active PropertyWorker, resigned or
            // not, so completing on behalf of a since-resigned worker via the API
            // (e.g. a past occurrence from the compliance page) stays possible.
            // Picker and guard are asymmetric by decision (#1184, decision 2).
            // Anything outside the property's workers is still rejected up front,
            // so a stray id can never attribute a completion to an unrelated site
            // on either the on-demand-materialise path or the pre-existing-
            // compliance path below. (This also matches EventDeployService's leak
            // guard, which refuses to deploy an on-demand case to a
            // non-property-worker site — #932/#1377.)
            if (workerId.HasValue)
            {
                var workerAllowed = await backendConfigurationPnDbContext.PropertyWorkers
                    .AsNoTracking()
                    .AnyAsync(pw =>
                        pw.PropertyId == arp.PropertyId
                        && pw.WorkerId == workerId.Value
                        && pw.WorkflowState != Constants.WorkflowStates.Removed);
                if (!workerAllowed)
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("SelectedWorkerNotAssignedToTask"));
                }
            }

            // Look up the SPECIFIC compliance row the user clicked. Previously
            // this queried by PlanningId and took "latest by Deadline" — that
            // silently picked the wrong week when a planning had multiple
            // compliance occurrences (e.g. an overdue January row alongside a
            // pending May row), completing or navigating to the wrong case.
            Compliance? compliance = null;
            if (complianceId is > 0)
            {
                compliance = await backendConfigurationPnDbContext.Compliances
                    .Where(c => c.Id == complianceId.Value
                             && c.PlanningId == arp.ItemPlanningId
                             && c.WorkflowState != Constants.WorkflowStates.Removed
                             && c.MicrotingSdkCaseId > 0)
                    .FirstOrDefaultAsync();
            }

            if (compliance == null)
            {
                // The user clicked an occurrence whose Compliance row has not
                // yet been materialised (nightly batch has not run, or this
                // is a future-day recurrence). Try to materialise on demand.
                //
                // Genuinely non-compliance events (no EformId on the AreaRule)
                // still get the deterministic "no-op" result — there is
                // nothing to complete for those.
                if (arp.AreaRule == null
                    || arp.AreaRule.EformId == null
                    || arp.AreaRule.EformId == 0)
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                // Resolve the SDK site to materialise the on-demand case for.
                //
                // When the caller picks a worker (already validated against the
                // property's workers above), the case is materialised for that
                // site so the completion is attributed to the picked worker.
                //
                // When no worker is picked, keep the historical default: pick the
                // first non-removed PlanningSite assigned to the task.
                int targetSiteId;
                if (workerId.HasValue)
                {
                    targetSiteId = workerId.Value;
                }
                else
                {
                    var defaultSiteId = await ResolveDefaultTargetSiteIdAsync(arp).ConfigureAwait(false);
                    if (defaultSiteId == null)
                    {
                        return new OperationDataResult<CalendarToggleCompleteResult>(false,
                            localizationService.GetString("NoAssignedWorker"));
                    }
                    targetSiteId = defaultSiteId.Value;
                }

                if (string.IsNullOrWhiteSpace(occurrenceDate))
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                // Compliance.Deadline is persisted as DateTimeKind.Unspecified
                // 00:00 calendar-day — parse strictly so we never end up
                // with an off-by-one across the UTC/local boundary.
                if (!DateTime.TryParseExact(occurrenceDate, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }
                var deadline = parsedDate.Date;

                var ensure = await eventDeployService
                    .EnsureComplianceForOccurrenceAsync(arp, deadline, targetSiteId)
                    .ConfigureAwait(false);
                if (ensure == null || ensure.ComplianceId <= 0)
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                compliance = await backendConfigurationPnDbContext.Compliances
                    .FirstOrDefaultAsync(c => c.Id == ensure.ComplianceId
                                           && c.WorkflowState != Constants.WorkflowStates.Removed
                                           && c.MicrotingSdkCaseId > 0);

                if (compliance == null)
                {
                    return new OperationDataResult<CalendarToggleCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }
            }

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            var sdkCase = await sdkDbContext.Cases
                .FirstOrDefaultAsync(c => c.Id == compliance.MicrotingSdkCaseId);

            if (sdkCase == null)
            {
                return new OperationDataResult<CalendarToggleCompleteResult>(false,
                    localizationService.GetString("SdkCaseNotFound"));
            }

            // No CheckListId → no template to inspect; treat as form-required so the
            // user opens the case form path (which has its own error handling).
            if (sdkCase.CheckListId == null)
            {
                return new OperationDataResult<CalendarToggleCompleteResult>(false,
                    localizationService.GetString("SdkCaseNotFound"));
            }

            // Canonical event start (UTC) for this occurrence — Compliance.Deadline
            // gives the calendar day (Kind=Unspecified, semantically UTC midnight
            // per the rest of this file's convention); CalendarConfiguration.StartHour
            // gives the hour-of-day the calendar shows for the ARP, and any "this"-
            // scope CalendarOccurrenceException overrides per-rotation. Same triple
            // the read path uses to project StartHour at line 703.
            //
            // We default to 9.0 (matches the read path's calConfig?.StartHour ?? 9.0
            // fallback) when no CalendarConfiguration exists for the ARP.
            var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.AreaRulePlanningId == arp.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();
            var complianceException = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .Where(x => x.AreaRulePlanningId == arp.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.OriginalDate.Date == (compliance.OriginalDate ?? compliance.Deadline).Date)
                .FirstOrDefaultAsync();
            var effectiveStartHour = complianceException?.StartHour ?? calConfig?.StartHour ?? 9.0;
            var startHourWhole = (int)Math.Floor(effectiveStartHour);
            var startMinuteWhole = (int)Math.Round((effectiveStartHour - startHourWhole) * 60);
            var deadlineDayUtc = DateTime.SpecifyKind(
                await ShownDayOfRowAsync(arp, compliance, complianceException), DateTimeKind.Utc);
            var eventStart = deadlineDayUtc.AddHours(startHourWhole).AddMinutes(startMinuteWhole);
            var eventStartIso = eventStart.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

            // A required field left out of this round does not need the form.
            var excludedFieldIds = roundFieldsService == null
                ? LeftOutFields.None
                : await LeftOutFields.ReadAsync(sdkCore, sdkCase.Id, logger).ConfigureAwait(false);
            var hasMandatory = await HasMandatoryFields(sdkCore, sdkCase.CheckListId.Value, excludedFieldIds)
                .ConfigureAwait(false);

            if (hasMandatory)
            {
                return new OperationDataResult<CalendarToggleCompleteResult>(true,
                    new CalendarToggleCompleteResult
                    {
                        RequiresForm = true,
                        SdkCaseId = sdkCase.Id,
                        TemplateId = sdkCase.CheckListId,
                        PropertyId = compliance.PropertyId,
                        ComplianceId = compliance.Id,
                        // Route the compliance form to the worker the user picked
                        // in the calendar's select-worker modal (any property
                        // worker), falling back to the case's deployed site when
                        // no explicit pick was made (gRPC / legacy callers).
                        // Mirrors the task-tracker, which routes the selected
                        // worker even for pre-existing cases.
                        WorkerId = workerId ?? sdkCase.SiteId,
                        // ISO 8601 with millisecond precision to match the format
                        // the task-tracker uses (`task.deadlineTask.toISOString()`
                        // at task-tracker-table.component.ts:187). The
                        // compliance-case route resolver expects this shape.
                        //
                        // Compliance.Deadline is persisted as DateTimeKind.Unspecified
                        // but semantically holds a UTC instant (matches how the
                        // existing code in this file treats it — e.g. the week-range
                        // filter at line 86). Calling ToUniversalTime() on an
                        // Unspecified-kind would *shift* by the server's local
                        // offset; SpecifyKind(..., Utc) re-tags without shifting,
                        // then ToString("…Z") just emits the raw clock value as UTC.
                        Deadline = DateTime.SpecifyKind(compliance.Deadline, DateTimeKind.Utc)
                            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        // event.start (Deadline day + calendar-config StartHour, UTC) so the
                        // modal can default Case.DoneAt / DoneAtUserModifiable to the scheduled
                        // moment rather than "now".
                        EventStart = eventStartIso
                    });
            }

            // No mandatory fields → complete the SDK case in place. Mirrors
            // CompliancesGrpcService:159-174 (the form-submit path) — set
            // Status=100 + done-at timestamps so subsequent reads of the SDK
            // case report the case as fully completed. DoneAt mirrors the
            // calendar's scheduled event-start moment (Deadline day + StartHour)
            // rather than "now" so reports reflect when the work was scheduled,
            // not when the user happened to tap Complete.
            sdkCase.Status = 100;
            sdkCase.WorkflowState = Constants.WorkflowStates.Created;
            sdkCase.DoneAt = eventStart;
            sdkCase.DoneAtUserModifiable = eventStart;
            // Re-home the case to the picked worker so SDK-level attribution
            // matches the form route (BackendConfigurationCompliancesService.
            // UpdateCase sets foundCase.SiteId = model.SiteId) — otherwise the
            // same user gesture would attribute differently depending on
            // whether the template happens to have mandatory fields.
            if (workerId.HasValue)
            {
                sdkCase.SiteId = workerId.Value;
            }
            await sdkCase.Update(sdkDbContext).ConfigureAwait(false);

            // Mirror the gRPC completion sync (EventsGrpcService:1668-1705) so the
            // admin reports (reportsv2 → PlanningCases WHERE Status=100 AND
            // MicrotingSdkCaseDoneAt in range) pick up this in-place completion.
            // Without this, only the SDK Case is updated and the completion is
            // invisible in reports. We write eventStart (the scheduled, possibly
            // PAST, moment — equal to sdkCase.DoneAt) so the row lands in the
            // period the event was placed in, not "now".
            // Attribute the completion to the worker picked in the calendar's
            // select-worker modal when one was picked (validated above as a
            // property worker); otherwise keep the historical attribution to
            // the case's deployed site.
            var doneBySiteId = workerId ?? sdkCase.SiteId ?? 0;
            var siteName = (await sdkDbContext.Sites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x => x.Id == doneBySiteId)
                .ConfigureAwait(false))?.Name ?? string.Empty;

            var planningCaseSite = await itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x => x.MicrotingSdkCaseId == sdkCase.Id)
                .ConfigureAwait(false);

            if (planningCaseSite != null)
            {
                planningCaseSite.Status = 100;
                planningCaseSite.MicrotingSdkCaseId = sdkCase.Id;
                planningCaseSite.MicrotingSdkCaseDoneAt = eventStart;
                planningCaseSite.DoneByUserId = doneBySiteId;
                planningCaseSite.DoneByUserName = siteName;
                await planningCaseSite.Update(itemsPlanningPnDbContext).ConfigureAwait(false);

                var planningCase = await itemsPlanningPnDbContext.PlanningCases
                    .SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId)
                    .ConfigureAwait(false);

                if (planningCase.Status != 100)
                {
                    planningCase.Status = 100;
                    planningCase.MicrotingSdkCaseDoneAt = eventStart;
                    planningCase.MicrotingSdkCaseId = sdkCase.Id;
                    planningCase.DoneByUserId = doneBySiteId;
                    planningCase.DoneByUserName = siteName;
                    planningCase.WorkflowState = Constants.WorkflowStates.Processed;
                    await planningCase.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
                }

                planningCaseSite.PlanningCaseId = planningCase.Id;
                await planningCaseSite.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
            }

            return new OperationDataResult<CalendarToggleCompleteResult>(true,
                new CalendarToggleCompleteResult
                {
                    RequiresForm = false
                });
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.ToggleComplete: {Message}", e.Message);
            return new OperationDataResult<CalendarToggleCompleteResult>(false,
                $"{localizationService.GetString("ErrorWhileUpdatingCalendarTask")}: {e.Message}");
        }
    }

    /// <summary>
    /// The site an on-demand occurrence is materialised for when the caller picked no
    /// worker: the first explicit assignee, as always; for a task assigned only to a
    /// team (#1352) the lowest-id live team member linked to the event's property — the
    /// same set <see cref="CalendarAssignmentResolver"/> deploys the team to. The site is
    /// only where the case is created; whoever completes it is picked in the modal and
    /// written to the case on save. <c>null</c> when nobody is assigned at all.
    /// </summary>
    private async Task<int?> ResolveDefaultTargetSiteIdAsync(AreaRulePlanning arp)
    {
        var planningSite = arp.PlanningSites?.FirstOrDefault(s =>
            s.WorkflowState != Constants.WorkflowStates.Removed);
        if (planningSite != null)
        {
            return planningSite.SiteId;
        }

        var effectiveSiteIds = await new CalendarAssignmentResolver(
                backendConfigurationPnDbContext, workerTagMembershipService)
            .ResolveEffectiveSiteIdsAsync(arp.Id)
            .ConfigureAwait(false);
        return effectiveSiteIds.Count > 0 ? effectiveSiteIds.Min() : null;
    }

    /// <summary>
    /// Materialises/resolves the occurrence the combined complete modal is about
    /// to fill, WITHOUT completing anything and WITHOUT a worker (the worker is
    /// committed on save via PUT compliances/cases). Deliberately duplicates
    /// <see cref="ToggleComplete"/>'s resolution steps rather than refactoring
    /// them out — <see cref="ToggleComplete"/> backs mobile/gRPC. The two share only
    /// the default-site choice, <see cref="ResolveDefaultTargetSiteIdAsync"/> (#1352).
    /// </summary>
    public async Task<OperationDataResult<CalendarPrepareCompleteResult>> PrepareComplete(
        int id, int? complianceId, string occurrenceDate, string source = null)
    {
        try
        {
            var arp = await backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.AreaRule)
                .Include(x => x.PlanningSites)
                .Where(x => x.Id == id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (arp == null)
            {
                return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                    localizationService.GetString("AreaRulePlanningNotFound"));
            }

            // #1300: the compliance pages may not complete a task dated after today
            // (Copenhagen date). The calendar shares this endpoint and completes future
            // occurrences EARLY on purpose, so the block only runs for the explicit
            // compliance-page source. Checked twice: here, on the requested occurrence
            // date, BEFORE the on-demand branch below can materialise anything; and again
            // on the resolved compliance's own effective date, so a mismatched
            // occurrenceDate cannot talk its way past the second check.
            var fromCompliancePage = ComplianceFutureTaskGuard.IsCompliancePageSource(source);
            if (fromCompliancePage
                && !string.IsNullOrWhiteSpace(occurrenceDate)
                && DateTime.TryParseExact(occurrenceDate, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var requestedDate)
                && ComplianceFutureTaskGuard.IsFutureTask(requestedDate, UtcNow()))
            {
                return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                    localizationService.GetString("FutureTaskCannotBeCompleted"));
            }

            Compliance? compliance = null;
            if (complianceId is > 0)
            {
                compliance = await backendConfigurationPnDbContext.Compliances
                    .Where(c => c.Id == complianceId.Value
                             && c.PlanningId == arp.ItemPlanningId
                             && c.WorkflowState != Constants.WorkflowStates.Removed
                             && c.MicrotingSdkCaseId > 0)
                    .FirstOrDefaultAsync();
            }

            if (compliance == null)
            {
                if (arp.AreaRule == null
                    || arp.AreaRule.EformId == null
                    || arp.AreaRule.EformId == 0)
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                var defaultSiteId = await ResolveDefaultTargetSiteIdAsync(arp).ConfigureAwait(false);
                if (defaultSiteId == null)
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("NoAssignedWorker"));
                }
                var targetSiteId = defaultSiteId.Value;

                if (string.IsNullOrWhiteSpace(occurrenceDate))
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                if (!DateTime.TryParseExact(occurrenceDate, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }
                var deadline = parsedDate.Date;

                var ensure = await eventDeployService
                    .EnsureComplianceForOccurrenceAsync(arp, deadline, targetSiteId)
                    .ConfigureAwait(false);
                if (ensure == null || ensure.ComplianceId <= 0)
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }

                compliance = await backendConfigurationPnDbContext.Compliances
                    .FirstOrDefaultAsync(c => c.Id == ensure.ComplianceId
                                           && c.WorkflowState != Constants.WorkflowStates.Removed
                                           && c.MicrotingSdkCaseId > 0);

                if (compliance == null)
                {
                    return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                        localizationService.GetString("TaskHasNoComplianceCase"));
                }
            }

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            var sdkCase = await sdkDbContext.Cases
                .FirstOrDefaultAsync(c => c.Id == compliance.MicrotingSdkCaseId);

            if (sdkCase == null || sdkCase.CheckListId == null)
            {
                return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                    localizationService.GetString("SdkCaseNotFound"));
            }

            // Canonical event start — same triple as ToggleComplete (~line 3237).
            var calConfig = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.AreaRulePlanningId == arp.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();
            var complianceException = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                .Where(x => x.AreaRulePlanningId == arp.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.OriginalDate.Date == (compliance.OriginalDate ?? compliance.Deadline).Date)
                .FirstOrDefaultAsync();
            var effectiveStartHour = complianceException?.StartHour ?? calConfig?.StartHour ?? 9.0;
            var startHourWhole = (int)Math.Floor(effectiveStartHour);
            var startMinuteWhole = (int)Math.Round((effectiveStartHour - startHourWhole) * 60);
            var deadlineDayUtc = DateTime.SpecifyKind(
                await ShownDayOfRowAsync(arp, compliance, complianceException), DateTimeKind.Utc);
            var eventStart = deadlineDayUtc.AddHours(startHourWhole).AddMinutes(startMinuteWhole);

            // #1300, second check: the resolved occurrence's own date as the compliance
            // pages show it (a "this"-scope move applies its NewDate). Nothing above has
            // mutated on the existing-compliance path.
            if (fromCompliancePage
                && ComplianceFutureTaskGuard.IsFutureTask(
                    complianceException?.NewDate?.Date ?? compliance.Deadline.Date, UtcNow()))
            {
                return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                    localizationService.GetString("FutureTaskCannotBeCompleted"));
            }

            // eForm-mismatch diagnostics for the complete modal: the case's eForm (may be a
            // removed one, which is exactly the case worth showing), the task's, and the
            // scheduler's. Translations of a removed eForm are allowed on purpose.
            var userLanguageId = (await userService.GetCurrentUserLanguage())?.Id;
            var caseEformName = await sdkDbContext.CheckListTranslations
                .AsNoTracking()
                .Where(x => x.CheckListId == sdkCase.CheckListId)
                .OrderBy(x => x.LanguageId == userLanguageId ? 0 : 1)
                .ThenBy(x => x.WorkflowState == Constants.WorkflowStates.Removed ? 1 : 0)
                .ThenBy(x => x.Id)
                .Select(x => x.Text)
                .FirstOrDefaultAsync();
            var planningEformId = await itemsPlanningPnDbContext.Plannings
                .AsNoTracking()
                .Where(x => x.Id == arp.ItemPlanningId)
                .Select(x => (int?)x.RelatedEFormId)
                .FirstOrDefaultAsync();

            return new OperationDataResult<CalendarPrepareCompleteResult>(true,
                new CalendarPrepareCompleteResult
                {
                    SdkCaseId = sdkCase.Id,
                    TemplateId = sdkCase.CheckListId,
                    PropertyId = compliance.PropertyId,
                    ComplianceId = compliance.Id,
                    AssignedSiteId = sdkCase.SiteId,
                    Deadline = DateTime.SpecifyKind(compliance.Deadline, DateTimeKind.Utc)
                        .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    EventStart = eventStart.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    CaseEformName = caseEformName,
                    TaskEformId = arp.AreaRule?.EformId,
                    PlanningEformId = planningEformId
                });
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.PrepareComplete: {Message}", e.Message);
            return new OperationDataResult<CalendarPrepareCompleteResult>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    /// <summary>
    /// Returns true iff the eForm template referenced by <paramref name="checkListId"/>
    /// contains at least one mandatory <see cref="Field"/>. Recurses through
    /// <see cref="FieldContainer"/> so grouped/container-nested fields are inspected too.
    /// Used by <see cref="ToggleComplete"/> to decide whether the calendar can complete
    /// the case in place or must hand the user off to the form route.
    /// A field in <paramref name="excludedFieldIds"/>, or in a group that is, is left out of
    /// the round and is not asked; an empty set gives the template's own answer.
    /// </summary>
    private async Task<bool> HasMandatoryFields(eFormCore.Core core, int checkListId,
        IReadOnlySet<int> excludedFieldIds)
    {
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var language = await sdkDbContext.Languages.FirstAsync().ConfigureAwait(false);
        var mainElement = await core.ReadeForm(checkListId, language).ConfigureAwait(false);

        if (mainElement?.ElementList == null) return false;

        foreach (var element in mainElement.ElementList)
        {
            if (element is DataElement dataElement)
            {
                if (AnyMandatoryDataItem(dataElement.DataItemList, excludedFieldIds)) return true;

                // DataItemGroup in this SDK doesn't nest further groups
                // (it has only DataItemList; groups-inside-groups isn't
                // representable in the type), so a single-level walk
                // covers every group-scoped field.
                if (dataElement.DataItemGroupList != null)
                {
                    foreach (var group in dataElement.DataItemGroupList)
                    {
                        if (group == null || IsExcludedGroup(group.Id, excludedFieldIds)) continue;
                        if (AnyMandatoryDataItem(group.DataItemList, excludedFieldIds)) return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsExcludedGroup(string groupId, IReadOnlySet<int> excludedFieldIds) =>
        int.TryParse(groupId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
        && excludedFieldIds.Contains(id);

    private static bool AnyMandatoryDataItem(List<DataItem> items, IReadOnlySet<int> excludedFieldIds)
    {
        if (items == null) return false;

        foreach (var item in items)
        {
            if (item == null || excludedFieldIds.Contains(item.Id)) continue;

            // Containers (FieldContainer / group-as-container) hold nested items; recurse
            // before checking Mandatory so a container itself with Mandatory=false doesn't
            // mask a mandatory child.
            if (item is FieldContainer container)
            {
                if (AnyMandatoryDataItem(container.DataItemList, excludedFieldIds)) return true;
                continue;
            }

            if (item.Mandatory) return true;
        }

        return false;
    }

    public async Task<OperationDataResult<List<CalendarBoardModel>>> GetBoards(int propertyId)
    {
        try
        {
            var boards = await backendConfigurationPnDbContext.CalendarBoards
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.PropertyId == propertyId)
                .Select(x => new CalendarBoardModel
                {
                    Id = x.Id,
                    Name = x.Name,
                    Color = x.Color,
                    PropertyId = x.PropertyId,
                })
                .ToListAsync();

            // Auto-create "Default" board if none exist
            if (boards.Count == 0)
            {
                var defaultBoard = new CalendarBoard
                {
                    Name = "Default",
                    Color = "#c30000",
                    PropertyId = propertyId,
                };
                await defaultBoard.Create(backendConfigurationPnDbContext);

                boards.Add(new CalendarBoardModel
                {
                    Id = defaultBoard.Id,
                    Name = defaultBoard.Name,
                    Color = defaultBoard.Color,
                    PropertyId = defaultBoard.PropertyId,
                });
            }

            // Alphabetical in the CALLER'S language — a Danish user must see
            // æ/ø/å sorted after z (a…zæøå), not interleaved among a/o as the
            // default comparer does; an English user keeps plain a–z order.
            // The frontend picks the DEFAULT board by lowest id, not by list
            // position, so reordering here is display-only.
            var nameComparer = await UserNameComparerHelper.GetForCurrentUser(userService, logger);
            boards = boards.OrderBy(x => x.Name, nameComparer).ToList();

            return new OperationDataResult<List<CalendarBoardModel>>(true, boards);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.GetBoards: {Message}", e.Message);
            return new OperationDataResult<List<CalendarBoardModel>>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarBoards")}: {e.Message}");
        }
    }

    public async Task<OperationResult> CreateBoard(CalendarBoardCreateModel model)
    {
        try
        {
            var board = new CalendarBoard
            {
                Name = model.Name,
                Color = model.Color,
                PropertyId = model.PropertyId,
            };
            await board.Create(backendConfigurationPnDbContext);

            return new OperationResult(true,
                localizationService.GetString("CalendarBoardCreatedSuccessfully"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.CreateBoard: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileCreatingCalendarBoard")}: {e.Message}");
        }
    }

    public async Task<OperationResult> UpdateBoard(CalendarBoardUpdateModel model)
    {
        try
        {
            var board = await backendConfigurationPnDbContext.CalendarBoards
                .Where(x => x.Id == model.Id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (board == null)
            {
                return new OperationResult(false,
                    localizationService.GetString("CalendarBoardNotFound"));
            }

            board.Name = model.Name;
            board.Color = model.Color;
            await board.Update(backendConfigurationPnDbContext);

            return new OperationResult(true,
                localizationService.GetString("CalendarBoardUpdatedSuccessfully"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.UpdateBoard: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileUpdatingCalendarBoard")}: {e.Message}");
        }
    }

    /// <summary>
    /// Deletes a calendar board and every event placed on it.
    ///
    /// The cascade reuses the per-event series-delete path, but with
    /// <c>deferRetraction: true</c>, i.e.
    /// <see cref="IBackendConfigurationTaskWizardService.DeleteTaskDeferredRetraction"/>
    /// rather than <see cref="IBackendConfigurationTaskWizardService.DeleteTask"/>.
    /// Both soft-delete the same rows; the deferred variant runs the external
    /// <c>core.CaseDelete</c> retractions fire-and-forget instead of awaiting one
    /// per deployed case per assignee inside this request. That is the same trade
    /// BackendConfigurationTaskListService.Delete makes for its batch delete.
    /// Every database write the request is responsible for still happens before
    /// it returns, so the board and its events are gone from the very next read.
    ///
    /// Failure handling: events first, board last, and the loop aborts on the
    /// first failing series before <c>board.Delete</c> — so the board and every
    /// series not yet processed survive a mid-way failure, and the caller (who is
    /// still waiting, since this stays synchronous) is told it failed. Re-issuing
    /// the delete resumes: the series already removed no longer have a live
    /// CalendarConfiguration and are not collected again, while the failing
    /// series still has one and is collected and retried.
    ///
    /// What "retried" is worth depends on how far the wizard got. DeleteEntireSeries
    /// leaves the failing series' CALENDAR-side rows (CalendarConfiguration,
    /// CalendarOccurrenceExceptions, AreaRulePlanningWorkerTags) untouched, which is
    /// what keeps the series reachable for a second attempt. The wizard's own deletes
    /// are not transactional (PnBase.Delete saves per entity), so they may be partial —
    /// several of its failure modes do leave nothing written (see DeleteEntireSeries),
    /// but not all of them. So the honest guarantee is: the board survives, the
    /// unprocessed series survive whole, and the failing series stays reachable and
    /// gets another attempt — not that the failing series is bit-for-bit as it was.
    /// If the wizard did get as far as removing the AreaRulePlanning itself,
    /// DeleteEntireSeries takes its already-removed branch on the retry and clears
    /// the calendar rows without calling the wizard again.
    ///
    /// The DB cascade deliberately is NOT moved to a background task. The two
    /// DbContexts it writes through are registered with AddDbContextPool
    /// (EformBackendConfigurationPlugin.ConfigureDbContext), so the instances
    /// this service holds go back to the pool when the request scope ends, and
    /// the UpdatedByUserId every Delete() stamps comes from IUserService, which
    /// reads the request's own principal. A background cascade would also have
    /// to report its partial failures to a user who has already navigated away.
    /// Keeping the DB work in the request preserves both the intact-board
    /// guarantee and a synchronous error for the caller; the only work that
    /// moves off the request is the device retraction, which was already
    /// best-effort (neither wizard variant consumes its result).
    /// </summary>
    public async Task<OperationResult> DeleteBoard(int id)
    {
        try
        {
            var board = await backendConfigurationPnDbContext.CalendarBoards
                .Where(x => x.Id == id)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (board == null)
            {
                return new OperationResult(false,
                    localizationService.GetString("CalendarBoardNotFound"));
            }

            var arpIds = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.BoardId == id)
                .Select(x => x.AreaRulePlanningId)
                .Distinct()
                .ToListAsync();

            var deletedSeries = 0;
            foreach (var arpId in arpIds)
            {
                var seriesResult = await DeleteEntireSeries(arpId, deferRetraction: true);
                if (!seriesResult.Success)
                {
                    logger.LogError(
                        "BackendConfigurationCalendarService.DeleteBoard: aborting; failed to delete event series {ArpId} for board {BoardId}. {DeletedSeries} of {TotalSeries} series were deleted; the board and the remaining {RemainingSeries} series are left in place and the delete can be re-issued. Reason: {Reason}",
                        arpId, id, deletedSeries, arpIds.Count, arpIds.Count - deletedSeries,
                        seriesResult.Message);
                    return new OperationResult(false,
                        $"{localizationService.GetString("ErrorWhileDeletingCalendarBoard")}: {seriesResult.Message}");
                }

                deletedSeries++;
            }

            await board.Delete(backendConfigurationPnDbContext);

            return new OperationResult(true,
                localizationService.GetString("CalendarBoardDeletedSuccessfully"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.DeleteBoard: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileDeletingCalendarBoard")}: {e.Message}");
        }
    }

    public async Task<OperationDataResult<int>> GetBoardEventCount(int id)
    {
        try
        {
            var count = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.BoardId == id)
                .Select(x => x.AreaRulePlanningId)
                .Distinct()
                .CountAsync();

            return new OperationDataResult<int>(true, count);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.GetBoardEventCount: {Message}", e.Message);
            return new OperationDataResult<int>(false,
                $"{localizationService.GetString("ErrorWhileReadingCalendarBoard")}: {e.Message}");
        }
    }

    // Parses a comma-separated weekday CSV (e.g. "1,3,5") into a sorted,
    // de-duplicated array of JS-style weekday ints (0=Sun..6=Sat). Returns
    // an empty array on null/empty/all-invalid input — callers treat empty
    // as "no multi-day expansion, fall back to single-day weekly behavior".
    /// <summary>
    /// Period bucket key used for completed-occurrence suppression (#960).
    /// A completed occurrence freezes its whole recurrence period so a
    /// re-anchored rule cannot render a phantom not-completed sibling there.
    ///
    /// Returns null when period-level suppression must NOT apply, i.e. when the
    /// rule has more than one occurrence per period and the per-(planning,date)
    /// complianceDateSet already handles suppression exactly:
    ///   * Day / every-N-day — one occurrence per day == the date key itself.
    ///   * multi-day weekly (CSV has 2+ weekdays) — independent per-day
    ///     occurrences; bucketing by week would wrongly hide live siblings.
    ///
    /// Granularity for single-occurrence-per-period kinds:
    ///   * single-weekday weekly → Monday-aligned ISO week (matches the
    ///     Monday-aligned stride bucketing in GetOccurrencesInWeek's multi-day
    ///     branch).
    ///   * monthly → year+month.
    ///   * yearly (RepeatType cast 4) → year.
    ///
    /// internal (not private) so the compliance report's projected rows (#1332)
    /// suppress the same completed periods the week view does.
    /// </summary>
    internal static string? CompletedPeriodKey(
        Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType repeatType,
        string? repeatWeekdaysCsv,
        DateTime date)
    {
        switch ((int)repeatType)
        {
            case 2: // Week
                if (ParseWeekdaysCsv(repeatWeekdaysCsv).Length > 1) return null;
                // Monday of the date's week (ISO Mon=0..Sun=6).
                return "W:" + MondayOf(date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case 3: // Month
                return $"M:{date.Year:D4}-{date.Month:D2}";
            case 4: // Year (enum has no member; cast used throughout this file)
                return $"Y:{date.Year:D4}";
            default: // Day / None — covered exactly by the per-date dedup set.
                return null;
        }
    }

    /// <summary>
    /// The canonical "which occurrence of its weekday is this date" ordinal
    /// (1..5): days 1–7 are the 1st, 8–14 the 2nd, 15–21 the 3rd, 22–28 the
    /// 4th and 29–31 the 5th. Every path that moves the anchor of an
    /// Nth-weekday-of-month rule must re-derive RepeatOrdinalWeek through this
    /// ONE helper (#1289) — MoveTask (#926), the "all" / "thisAndFollowing"
    /// edits, the task-list batch "Skift startdato" + Copy, and the
    /// change-start-date preview (CalendarPastSeriesBackfillService
    /// .ApplyProspectiveAnchor). The frontend twins are
    /// CalendarRepeatService.buildRepeatSelectOptions / reanchorMetaToDate
    /// (<c>Math.ceil(dom / 7)</c>, the same function).
    /// </summary>
    internal static int OrdinalWeekOf(DateTime d) => (d.Day - 1) / 7 + 1;

    /// <summary>
    /// Midnight of the Monday of <paramref name="date"/>'s week. Weekly rules stride, bucket
    /// and relocate by Monday-aligned weeks throughout this service.
    /// </summary>
    internal static DateTime MondayOf(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>
    /// #1375 — the first date on or after <paramref name="from"/> on <paramref name="weekday"/>
    /// in a week a weekly rule draws: every <paramref name="repeatEvery"/>th Monday-aligned
    /// week from the week of <paramref name="startDate"/>, the stride GetOccurrencesInWeek
    /// uses. Keeps the time of day of <paramref name="from"/>.
    /// </summary>
    internal static DateTime NextWeeklyOccurrenceOnOrAfter(DateTime startDate, int repeatEvery, DayOfWeek weekday,
        DateTime from)
    {
        var every = Math.Max(repeatEvery, 1);
        var startMonday = MondayOf(startDate);
        var candidate = from.AddDays(((int)weekday - (int)from.DayOfWeek + 7) % 7);
        while (((MondayOf(candidate) - startMonday).Days / 7 % every + every) % every != 0)
        {
            candidate = candidate.AddDays(7);
        }
        return candidate;
    }

    /// <summary>
    /// #1375 — after an edit gave a single-weekday weekly rule another weekday or anchor,
    /// moves <c>Planning.NextExecutionTime</c> onto the rule: the first rule occurrence on or
    /// after the later of the series start and the Monday of the next run's week. The items-planning
    /// scheduler only ever adds <c>RepeatEvery * 7</c> days, so the weekday the next run is
    /// on is the weekday it deploys on from then on; left on the old weekday, the calendar
    /// drew the task twice a week. Projecting within the next run's week keeps it in step
    /// with the open compliance (its deadline is that next run), which the relocation moves
    /// within the same Monday-aligned week. Multi-day rules have no single weekday and are
    /// left alone; so is a planning without a next run. Call after StartDate is final.
    /// </summary>
    internal void SnapWeeklyNextExecutionToRule(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning, AreaRulePlanning arp)
    {
        if (planning.RepeatType != Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Week
            || planning.NextExecutionTime is not { } next)
        {
            return;
        }
        var csv = ParseWeekdaysCsv(arp.RepeatWeekdaysCsv);
        if (csv.Length > 1)
        {
            return;
        }
        // The weekday the week view draws: the single CSV day, else (legacy single-day
        // path) StartDate's weekday — MoveTask does not rewrite arp.DayOfWeek for those.
        var weekday = csv.Length == 1 ? (DayOfWeek)csv[0] : planning.StartDate.DayOfWeek;
        // Not before the series start (the rule draws nothing earlier). Deliberately NOT
        // floored at today: when the new weekday of the old next run's week has already
        // passed, a next run on it lets the scheduler deploy that week on its next pass
        // instead of skipping a whole week.
        var mondayOfNext = MondayOf(next);
        var from = mondayOfNext > planning.StartDate.Date ? mondayOfNext : planning.StartDate.Date;
        var snapped = NextWeeklyOccurrenceOnOrAfter(planning.StartDate, planning.RepeatEvery, weekday, from);
        var newNext = DateTime.SpecifyKind(snapped.Date, next.Kind).Add(next.TimeOfDay);
        if (newNext == next)
        {
            return;
        }
        logger.LogInformation(
            "Calendar edit: weekly planning {PlanningId} NextExecutionTime {OldNext:yyyy-MM-dd} -> {NewNext:yyyy-MM-dd} (rule weekday {Weekday})",
            planning.Id, next, newNext, weekday);
        planning.NextExecutionTime = newNext;
    }

    /// <summary>
    /// #1294 — the weekday an Nth-weekday-of-month rule recurs on. The dialog
    /// ships the picked weekday ONLY as <c>RepeatWeekdaysCsv</c> ("Månedligt på
    /// den første &lt;ugedag&gt;"); the start date is whatever cell was clicked
    /// and is never reconciled to it, so reading <c>StartDate.DayOfWeek</c>
    /// silently discarded the user's choice. The CSV wins only while the anchor
    /// stays put: when the anchor moves (MoveTask, a date change in the dialog,
    /// the task-list batch "Skift startdato"), the ordinal is re-derived from
    /// the new date (#1289) and the weekday must come from that same date, or
    /// the (ordinal, weekday) pair would describe two different days.
    /// </summary>
    /// <param name="storedDayOfWeek">The rule's current weekday when it already is an
    /// Nth-weekday rule, else null. Used when the anchor stays and the request names no
    /// weekday (the built-in Month presets send none): a title-only edit opened from any
    /// tile must not re-derive the weekday from that tile's date.</param>
    internal static int NthWeekdayRuleDayOfWeek(string repeatWeekdaysCsv, DateTime startDate, bool anchorMoved,
        int? storedDayOfWeek = null)
    {
        if (anchorMoved)
        {
            return (int)startDate.DayOfWeek;
        }
        return ParseWeekdaysCsv(repeatWeekdaysCsv) is [var picked]
            ? picked
            : storedDayOfWeek ?? (int)startDate.DayOfWeek;
    }

    /// <summary>
    /// Writes the rule weekday onto <paramref name="arp"/> for the kinds that
    /// carry one (Nth-weekday-of-month and weekly); returns whether it did, so
    /// the caller mirrors it into <c>Planning.DayOfWeek</c> — the value the
    /// items-planning scheduler snaps with (#1294: one source of truth).
    /// Must run AFTER <c>arp.RepeatWeekdaysCsv</c> and <c>arp.RepeatOrdinalWeek</c> have
    /// been assigned from the request — it reads both from <paramref name="arp"/>.
    /// </summary>
    internal static bool ApplyRuleWeekday(AreaRulePlanning arp, int repeatType,
        DateTime startDate, bool anchorMoved, int? storedDayOfWeek)
    {
        if (arp.RepeatOrdinalWeek.HasValue)
        {
            arp.DayOfWeek = NthWeekdayRuleDayOfWeek(arp.RepeatWeekdaysCsv, startDate, anchorMoved, storedDayOfWeek);
            SyncNthWeekdayCsv(arp);
            return true;
        }
        if (repeatType == (int)Infrastructure.Enums.RepeatType.Week)
        {
            // #1375 — the weekday the rule draws: its single weekday-list day, which since
            // the cadence-based conversion may differ from StartDate's; StartDate's weekday
            // only for the legacy no-list shape (and multi-day lists, as before).
            arp.DayOfWeek = ParseWeekdaysCsv(arp.RepeatWeekdaysCsv) is [var listed]
                ? listed
                : (int)startDate.DayOfWeek;
            return true;
        }
        return false;
    }

    /// <summary>
    /// #1294 — the anchor of a pattern-only "thisAndFollowing" split: the new rule's
    /// date in the edited occurrence's month (<see cref="NthWeekdayOfMonth"/>, with
    /// its 5th→4th spill), so the new anchor satisfies its own rule. Falls back to
    /// <paramref name="originalDate"/> (logged) when no such date exists or another
    /// compliance of the planning already holds it — the relocation could not move
    /// the edited row there, and an anchor on it would paint a second tile next to
    /// that row; on the clicked date the anchor is that month's occurrence instead
    /// (<see cref="MonthStartAnchorIsStartMonthOccurrence"/>).
    /// </summary>
    private async Task<DateTime> PatternAnchorForSplitAsync(int planningId, DateTime originalDate,
        int newOrdinal, int newDayOfWeek)
    {
        var patternDate = NthWeekdayOfMonth(originalDate.Year, originalDate.Month, newOrdinal, newDayOfWeek)?.Date;
        if (patternDate == null)
        {
            logger.LogWarning(
                "UpdateTaskThisAndFollowing: no {Ordinal}. weekday {DayOfWeek} in {Month:yyyy-MM}; the split stays at {OriginalDate:yyyy-MM-dd}",
                newOrdinal, newDayOfWeek, originalDate, originalDate);
            return originalDate;
        }
        var taken = await backendConfigurationPnDbContext.Compliances
            .AnyAsync(c => c.PlanningId == planningId && c.Deadline.Date == patternDate.Value);
        if (taken)
        {
            logger.LogWarning(
                "UpdateTaskThisAndFollowing: planning {PlanningId} already has a compliance on {PatternDate:yyyy-MM-dd}; the split stays at {OriginalDate:yyyy-MM-dd}",
                planningId, patternDate.Value, originalDate);
            return originalDate;
        }
        return DateTime.SpecifyKind(patternDate.Value, DateTimeKind.Utc);
    }

    /// <summary>
    /// #1294 — <c>Planning.NextExecutionTime</c> re-snapped to <paramref name="pattern"/>
    /// within its own month, via the same Month producer the renderer uses. Returns
    /// <c>NewNext</c> when it should change; when the snap would pull a next run that
    /// is today-or-later into the past (the scheduler would fire at once and deploy
    /// the next period early) it returns <c>RefusedTarget</c> instead and nothing is
    /// changed. Shared by UpdateTask and the monthly re-anchor repair.
    /// </summary>
    internal static (DateTime? NewNext, DateTime? RefusedTarget) ResnapNextExecutionTime(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning pattern,
        DateTime today)
    {
        if (planning.NextExecutionTime is not { } next) return (null, null);
        var target = NewPatternDateForPeriodOf(planning, pattern, next);
        if (target == null || target.Value.Date == next.Date) return (null, null);
        if (target.Value.Date < today && next.Date >= today) return (null, target.Value.Date);
        return (DateTime.SpecifyKind(target.Value.Date, next.Kind).Add(next.TimeOfDay), null);
    }

    private void ResnapNextExecutionTimeToRule(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning, AreaRulePlanning arp)
    {
        var (newNext, refused) = ResnapNextExecutionTime(planning, arp,
            ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow()));
        if (newNext.HasValue)
        {
            planning.NextExecutionTime = newNext;
        }
        else if (refused.HasValue)
        {
            logger.LogWarning(
                "UpdateTask: planning {PlanningId} NextExecutionTime {Next:yyyy-MM-dd} kept — the new pattern date {Target:yyyy-MM-dd} is in the past",
                planning.Id, planning.NextExecutionTime, refused.Value);
        }
    }

    /// <summary>
    /// #1294 — an Nth-weekday rule that stayed one but now names another weekday or
    /// week. (A change of rule KIND is left alone: its old occurrences have no
    /// same-period counterpart to move to.)
    /// </summary>
    private static bool NthWeekdayPatternChanged(int? previousOrdinal, int previousDayOfWeek,
        int? newOrdinal, int newDayOfWeek)
        => previousOrdinal.HasValue && newOrdinal.HasValue
           && (newDayOfWeek != previousDayOfWeek || newOrdinal != previousOrdinal);

    /// <summary>
    /// A Month rule's CSV only ever holds its one weekday; keep it equal to
    /// <c>DayOfWeek</c> so a later save that trusts the CSV (see
    /// <see cref="NthWeekdayRuleDayOfWeek"/>) cannot resurrect a stale weekday.
    /// </summary>
    private static void SyncNthWeekdayCsv(AreaRulePlanning arp)
    {
        if (!string.IsNullOrEmpty(arp.RepeatWeekdaysCsv))
        {
            arp.RepeatWeekdaysCsv = arp.DayOfWeek.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The Nth-weekday-of-month date (e.g. "2nd Tuesday of March 2026").
    /// When the ordinal spills past the month (a 5th occurrence in a month
    /// with only four) it FALLS BACK TO THE LAST occurrence of that weekday in
    /// the month (#1289) — exactly the items-planning scheduler's rule
    /// (eform-service-items-planning-plugin SearchListJob:
    /// <c>NthWeekdayOfMonth(..., ordinal, ...) ?? NthWeekdayOfMonth(..., 4, ...)
    /// ?? NthWeekdayOfMonth(..., 3, ...)</c>). Before #1289 this returned null
    /// and the calendar skipped the month while the scheduler deployed on the
    /// 4th occurrence, so the calendar and the deployed case disagreed.
    /// Every month has at least four of every weekday, so the result is
    /// non-null for any ordinal &gt;= 1; the nullable return type is kept
    /// only for the ordinal &lt; 1 guard.
    ///
    /// Single source of truth shared by ALL THREE Month-date producers — the
    /// recurrence enumerators (GetOccurrencesInWeek / EnumerateOccurrences)
    /// and NewPatternDateForPeriodOf (the "all" re-pattern relocation #960 and
    /// the #1122 relocate-vs-retract gate) — plus
    /// MonthPatternDateForStartMonth (#1207), so none of them can drift.
    /// </summary>
    /// <param name="ordinal">1..5 (1 = first).</param>
    /// <param name="targetDow">Target day-of-week, 0=Sun..6=Sat.</param>
    internal static DateTime? NthWeekdayOfMonth(int year, int month, int ordinal, int targetDow)
    {
        if (ordinal < 1) return null;
        return RawNthWeekdayOfMonth(year, month, ordinal, targetDow)
               ?? RawNthWeekdayOfMonth(year, month, 4, targetDow)
               ?? RawNthWeekdayOfMonth(year, month, 3, targetDow);
    }

    // The literal Nth occurrence, or null when it spills into the next month.
    // Byte-for-byte the scheduler's DateTimeExtensions.NthWeekdayOfMonth.
    private static DateTime? RawNthWeekdayOfMonth(int year, int month, int ordinal, int targetDow)
    {
        var firstOfMonth = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        int dowOffset = (targetDow - (int)firstOfMonth.DayOfWeek + 7) % 7;
        var candidate = firstOfMonth.AddDays(dowOffset + (ordinal - 1) * 7);
        return candidate.Month != month ? null : candidate;
    }

    /// <summary>
    /// True when a RepeatType.Month series' own StartDate is the occurrence of
    /// its START MONTH (#1207, extended by #1294) — emitted by both enumerators
    /// in place of that month's pattern date, which they then skip. Two cases:
    /// <list type="number">
    /// <item><b>#1207 option (b)</b>: the start month's pattern date sorts
    /// strictly before the anchor, so without this the month's occurrence would
    /// be lost (details below).</item>
    /// <item><b>#1294</b>: an Nth-weekday rule whose weekday is NOT the anchor's
    /// own (the dialog's "Månedligt på den første &lt;ugedag&gt;" picked another
    /// day than the clicked cell). The anchor can never be a pattern date then;
    /// it is the start month's occurrence even when the pattern date falls after
    /// it — the task shows on the day it was created, as the scheduler deploys
    /// it (SearchListJob: <c>NextExecutionTime ??= StartDate</c>). Rules whose
    /// weekday IS the anchor's are unaffected: for them only case 1 applies.</item>
    /// </list>
    /// Either way the start month carries exactly one occurrence.
    ///
    /// Semantics: <b>the anchor is occurrence #1; the pattern governs #2
    /// onward.</b> Before #1207 both enumerators treated StartDate purely as a
    /// lower bound on a pure pattern, so a Month rule whose start date does not
    /// itself satisfy the rule lost its first occurrence entirely: the start
    /// month's pattern date sorts BEFORE the anchor and is discarded by the
    /// <c>&gt;= rangeStart</c> / <c>&gt;= weekStart</c> guard, after which the
    /// cursor jumps a whole repeatEvery period. The customer's series (start
    /// Tue 2026-09-08, every 12 months, "first Tuesday" — and 2026-09-01 is
    /// itself a Tuesday) first fired 2027-09-07 instead of 2026-09-08.
    ///
    /// <b>Option (b) of #1207 — emit the anchor ONLY when the start month's
    /// pattern date is STRICTLY EARLIER than the anchor</b>, i.e. only when an
    /// occurrence would otherwise be lost. When the pattern date falls AFTER
    /// the anchor inside the start month (start 2026-09-08 with "third
    /// Tuesday" -> 2026-09-15) the anchor is NOT added, so September keeps the
    /// 15th alone. That is deliberate and load-bearing: CompletedPeriodKey
    /// assumes exactly one Month occurrence per calendar month (it returns
    /// "M:yyyy-MM"), so two occurrences in one month would mean completing one
    /// silently suppresses the other — the very anchor the customer asked for
    /// could vanish once its sibling is completed.
    ///
    /// When the anchor already IS the pattern date (start 2026-09-01 with
    /// "first Tuesday"; DayOfMonth = 8 with a start on the 8th) this returns
    /// false, so the anchor is emitted exactly once by the normal pattern loop
    /// — no duplicate. The test is on the COMPUTED pattern date for the start
    /// month, never on a boolean flag.
    ///
    /// <b>SCOPE: RepeatType.Month only, both arms</b> (Nth-weekday and
    /// day-of-month-number; #1207 CASE 4/4b show the day-number arm has the
    /// identical defect). Year has its OWN twin of this helper,
    /// <see cref="YearStartAnchorIsDroppedOccurrence"/> (#1217) — a yearly rule
    /// anchors on StartDate's month + day only while planning.DayOfMonth agrees
    /// with StartDate.Day, which the legacy pre-#933 cohort does not.
    /// Deliberately NOT applied to:
    ///   * Day   — the anchor is always emitted.
    ///   * Week  — the anchor is emitted iff its own weekday is in the CSV,
    ///             and deselecting your own start weekday is a coherent
    ///             instruction, not a defect.
    /// Do NOT "complete" this fix by extending it to those types.
    ///
    /// Both enumerators (EnumerateOccurrences and GetOccurrencesInWeek) call
    /// this ONE helper, per the invariant stated on EnumerateOccurrences:
    /// never a second implementation, or a backfilled occurrence and a
    /// rendered occurrence could land on different days for the same rule.
    /// </summary>
    private static bool MonthStartAnchorIsStartMonthOccurrence(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime startDate,
        int? repeatOrdinalWeek,
        int? dayOfWeekOverride)
    {
        var patternDate = MonthPatternDateForStartMonth(planning, startDate, repeatOrdinalWeek, dayOfWeekOverride);
        // No pattern date for the start month (an unusable rule shape; a
        // 5th-weekday spill falls back to the last occurrence since #1289)
        // means nothing is lost that month — do not synthesise an anchor there.
        if (!patternDate.HasValue) return false;
        if (patternDate.Value < startDate) return true;
        // #1294 — an Nth-weekday rule whose weekday is NOT the anchor's own (the
        // dialog's "Månedligt på den første <ugedag>" picked another day than the
        // clicked cell; before #1294 CreateTask overwrote the pick with the
        // anchor's weekday, so this shape could not arise). The anchor can never
        // be a pattern date then, so under option (b) alone it would be dropped
        // whenever the start month's pattern date falls after it, and the task
        // would not show on the day it was created. Here the anchor IS the start
        // month's occurrence — replacing that month's pattern date, so the
        // one-occurrence-per-month invariant holds (both enumerators then start
        // their pattern loop one period later) — which is also what the scheduler
        // does: SearchListJob deploys first on StartDate (NextExecutionTime ??=
        // StartDate) and snaps to the pattern from the next period on.
        return repeatOrdinalWeek.HasValue && dayOfWeekOverride.HasValue
               && dayOfWeekOverride.Value != (int)startDate.DayOfWeek;
    }


    /// <summary>
    /// The date a RepeatType.Month rule produces for the calendar month that
    /// contains <paramref name="startDate"/>, or null when the month has no
    /// such date. Mirrors the two arms of the Month branch in both
    /// enumerators exactly.
    /// </summary>
    private static DateTime? MonthPatternDateForStartMonth(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime startDate,
        int? repeatOrdinalWeek,
        int? dayOfWeekOverride)
    {
        if (repeatOrdinalWeek.HasValue)
        {
            var ordinal = repeatOrdinalWeek.Value; // 1..5
            if (ordinal < 1) return null;
            var targetDow = dayOfWeekOverride ?? (int)startDate.DayOfWeek; // 0=Sun..6=Sat
            if (targetDow is < 0 or > 6) return null;
            // NOTE: the day-of-month arm below is NEVER evaluated when
            // RepeatOrdinalWeek has a value. DayOfMonth = 0 is exactly the
            // column shape the frontend writes for "monthlyFirstWeekday", and
            // evaluating it would hit the latent
            // ArgumentOutOfRangeException described below.
            return NthWeekdayOfMonth(startDate.Year, startDate.Month, ordinal, targetDow);
        }

        // Legacy day-of-month path. Defensive: Math.Min(DayOfMonth ?? .., 28)
        // yields 0 for the DayOfMonth = 0 rows the frontend writes, and
        // new DateTime(y, m, 0) throws ArgumentOutOfRangeException. Return
        // null rather than crash — a 0 day-of-month is not a pattern date.
        return DayOfMonthPatternDate(startDate.Year, startDate.Month,
            Math.Min(planning.DayOfMonth ?? startDate.Day, 28));
    }

    /// <summary>
    /// The date a day-of-month rule produces inside (<paramref name="year"/>,
    /// <paramref name="month"/>), clamped to that month's length, or null when
    /// <paramref name="dom"/> is not a usable day number.
    ///
    /// Shared by <see cref="MonthPatternDateForStartMonth"/> (which caps
    /// <paramref name="dom"/> at 28 before calling) and
    /// <see cref="YearPatternDateForStartYear"/> (which does NOT cap — a yearly
    /// rule stays in one fixed month, so the real day-of-month survives, #922).
    /// One implementation so the <c>dom &lt; 1</c> defense cannot drift apart.
    /// </summary>
    private static DateTime? DayOfMonthPatternDate(int year, int month, int dom)
    {
        if (dom < 1) return null;
        var daysInMonth = DateTime.DaysInMonth(year, month);
        return new DateTime(year, month, Math.Min(dom, daysInMonth), 0, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>
    /// True when a yearly series (RepeatType cast 4) must emit its own
    /// StartDate as an occurrence in its own right (#1217).
    ///
    /// The Year twin of <see cref="MonthStartAnchorIsStartMonthOccurrence"/>, with
    /// the identical option-(b) rule: emit the anchor ONLY when the start
    /// YEAR's pattern date sorts STRICTLY EARLIER than it, i.e. only when an
    /// occurrence would otherwise be lost. Strictness is what makes a duplicate
    /// impossible — when the anchor already IS the pattern date (the ordinary
    /// case, since <c>DeriveDayOfMonth</c> returns <c>startDate.Day</c> for
    /// Year) this returns false and the pattern loop emits it exactly once.
    /// When the pattern date falls AFTER the anchor inside the start year
    /// (start 2026-09-08 with <c>planning.DayOfMonth</c> 20) the anchor is NOT
    /// added, so 2026 keeps the 20th alone: <c>CompletedPeriodKey</c> buckets a
    /// yearly occurrence as "Y:yyyy", so two occurrences in one year would mean
    /// completing one silently suppresses the other.
    ///
    /// The exposed cohort is legacy data where <c>planning.DayOfMonth</c>
    /// diverges from <c>StartDate.Day</c> — pre-#933 rows, where the custom
    /// dialog hard-coded 1 January regardless of the chosen start date.
    ///
    /// Both enumerators (EnumerateOccurrences and GetOccurrencesInWeek) and the
    /// "all"-scope relocation mapper (NewPatternDateForPeriodOf) call this ONE
    /// helper, per the invariant stated on EnumerateOccurrences: never a second
    /// implementation, or a backfilled occurrence and a rendered occurrence
    /// could land on different days for the same rule.
    /// </summary>
    private static bool YearStartAnchorIsDroppedOccurrence(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime startDate)
    {
        var patternDate = YearPatternDateForStartYear(planning, startDate);
        // No usable pattern date (DayOfMonth = 0) means nothing is lost that
        // year — do not synthesise an anchor there.
        return patternDate.HasValue && patternDate.Value < startDate;
    }

    /// <summary>
    /// The date a yearly rule produces for the year that contains
    /// <paramref name="startDate"/>. A yearly rule stays in StartDate's month
    /// and keeps the real day-of-month (no 28-cap, #922), clamped to the
    /// month's length. Mirrors the Year branch of both enumerators exactly.
    /// </summary>
    private static DateTime? YearPatternDateForStartYear(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime startDate)
        => DayOfMonthPatternDate(startDate.Year, startDate.Month,
            planning.DayOfMonth ?? startDate.Day);

    internal static int[] ParseWeekdaysCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return [];
        return csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var n) ? n : -1)
            .Where(n => n is >= 0 and <= 6)
            .Distinct()
            .OrderBy(n => n)
            .ToArray();
    }

    // Yields every occurrence of `planning` whose date is in
    // [fromInclusive, toExclusive). Unlike GetOccurrencesInWeek (which
    // assumes a week-sized range and caps Month/Year iteration), this is
    // safe for arbitrary multi-month / multi-year ranges. Used by
    // ResizeTask's 'thisAndFollowing' past-anchor backfill.
    //
    // Returns empty for non-recurring plannings (RepeatType.None / default
    // branch) — there are no past occurrences to anchor in that case.
    //
    // When repeatWeekdaysCsv is non-empty and the planning is RepeatType.Week,
    // the weekly branch emits one occurrence per matching weekday in each
    // matching week (anchored to startDate's week, every repeatEvery weeks).
    // Null/empty CSV preserves the legacy single-day-per-week behavior.
    //
    // internal (not private) for the same reason as ApplyRepeatEndBound below:
    // #1122's past-series backfill (CalendarPastSeriesBackfillService) must
    // enumerate with EXACTLY this iterator, never a second implementation, or a
    // backfilled occurrence and a rendered occurrence could land on different
    // days for the same rule.
    internal static IEnumerable<DateTime> EnumerateOccurrences(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime fromInclusive, DateTime toExclusive,
        string? repeatWeekdaysCsv = null,
        int? repeatOrdinalWeek = null,
        int? dayOfWeekOverride = null)
    {
        var startDate = planning.StartDate.Date;
        var rangeStart = fromInclusive.Date > startDate ? fromInclusive.Date : startDate;
        var rangeEnd = toExclusive.Date;
        if (rangeEnd <= rangeStart) yield break;
        var repeatEvery = Math.Max(planning.RepeatEvery, 1);

        switch (planning.RepeatType)
        {
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Day:
            {
                var step = repeatEvery;
                var daysSinceStart = (rangeStart - startDate).Days;
                var skip = daysSinceStart > 0 ? (int)Math.Ceiling((double)daysSinceStart / step) : 0;
                var candidate = startDate.AddDays(skip * step);
                while (candidate < rangeEnd)
                {
                    if (candidate >= rangeStart) yield return candidate;
                    candidate = candidate.AddDays(step);
                }
                break;
            }
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Week:
            {
                var weekdays = ParseWeekdaysCsv(repeatWeekdaysCsv);
                if (weekdays.Length == 0)
                {
                    // Legacy single-day path: step 7*repeatEvery from startDate.
                    var step = repeatEvery * 7;
                    var daysSinceStart = (rangeStart - startDate).Days;
                    var skip = daysSinceStart > 0 ? (int)Math.Ceiling((double)daysSinceStart / step) : 0;
                    var candidate = startDate.AddDays(skip * step);
                    while (candidate < rangeEnd)
                    {
                        if (candidate >= rangeStart) yield return candidate;
                        candidate = candidate.AddDays(step);
                    }
                }
                else
                {
                    // Multi-day path: anchor week is the Sunday-based week
                    // containing startDate (matches JS getDay() numbering).
                    // For each candidate day in [rangeStart, rangeEnd), emit
                    // it iff its weekday is in the CSV AND its week is a
                    // multiple of repeatEvery weeks from the anchor week.
                    var anchorWeekStart = startDate.AddDays(-(int)startDate.DayOfWeek);
                    var rangeStartWeek = rangeStart.AddDays(-(int)rangeStart.DayOfWeek);
                    // Align rangeStart back to its week-start so we iterate
                    // whole-week buckets cleanly.
                    var weeksFromAnchor = (rangeStartWeek - anchorWeekStart).Days / 7;
                    if (weeksFromAnchor < 0)
                    {
                        // Range begins before the anchor week — clamp.
                        weeksFromAnchor = 0;
                        rangeStartWeek = anchorWeekStart;
                    }
                    // Skip forward to the next "matching" week (k*repeatEvery
                    // weeks past the anchor).
                    var remainder = ((weeksFromAnchor % repeatEvery) + repeatEvery) % repeatEvery;
                    if (remainder != 0)
                    {
                        rangeStartWeek = rangeStartWeek.AddDays((repeatEvery - remainder) * 7);
                    }
                    var weekCursor = rangeStartWeek;
                    while (weekCursor < rangeEnd)
                    {
                        foreach (var wd in weekdays)
                        {
                            var candidate = weekCursor.AddDays(wd);
                            if (candidate < startDate) continue;
                            if (candidate < rangeStart) continue;
                            if (candidate >= rangeEnd) continue;
                            yield return candidate;
                        }
                        weekCursor = weekCursor.AddDays(repeatEvery * 7);
                    }
                }
                break;
            }
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Month:
            {
                // #1207 / #1294: when StartDate itself is the start month's
                // occurrence (its pattern date sorts before the anchor, or an
                // Nth-weekday rule's weekday is not the anchor's — see
                // MonthStartAnchorIsStartMonthOccurrence), emit it and start the
                // pattern loop one period later, so the start month never
                // carries a second occurrence. Yielded FIRST keeps the sequence
                // ascending: every pattern candidate is then a whole period later.
                var anchorIsStartMonthOccurrence =
                    MonthStartAnchorIsStartMonthOccurrence(planning, startDate, repeatOrdinalWeek, dayOfWeekOverride);
                if (startDate >= rangeStart && startDate < rangeEnd && anchorIsStartMonthOccurrence)
                {
                    yield return startDate;
                }
                var monthsSinceStart = (rangeStart.Year - startDate.Year) * 12 + rangeStart.Month - startDate.Month;
                var skip = monthsSinceStart > 0 ? (int)Math.Ceiling((double)monthsSinceStart / repeatEvery) : 0;
                var candidateMonth = startDate.AddMonths(skip * repeatEvery);
                if (anchorIsStartMonthOccurrence
                    && candidateMonth.Year == startDate.Year && candidateMonth.Month == startDate.Month)
                {
                    candidateMonth = candidateMonth.AddMonths(repeatEvery);
                }
                if (repeatOrdinalWeek.HasValue)
                {
                    // Nth-weekday-of-month path (e.g. "2nd Tuesday of each month").
                    int ordinal = repeatOrdinalWeek.Value; // 1..5
                    int targetDow = dayOfWeekOverride ?? (int)startDate.DayOfWeek; // 0=Sun..6=Sat
                    while (true)
                    {
                        // A 5th-weekday ordinal in a month with only four falls
                        // back to the LAST occurrence (#1289, the scheduler's
                        // rule) inside NthWeekdayOfMonth, so null now means only
                        // an unusable ordinal (< 1) — no month can ever match it.
                        var candidate = NthWeekdayOfMonth(candidateMonth.Year, candidateMonth.Month, ordinal, targetDow);
                        if (candidate == null) break;
                        if (candidate.Value >= rangeEnd) break;
                        if (candidate.Value >= rangeStart) yield return candidate.Value;
                        candidateMonth = candidateMonth.AddMonths(repeatEvery);
                    }
                }
                else
                {
                    // Legacy day-of-month path.
                    var dom = Math.Min(planning.DayOfMonth ?? startDate.Day, 28);
                    while (true)
                    {
                        var daysInMonth = DateTime.DaysInMonth(candidateMonth.Year, candidateMonth.Month);
                        var candidate = new DateTime(candidateMonth.Year, candidateMonth.Month,
                            Math.Min(dom, daysInMonth), 0, 0, 0, DateTimeKind.Utc);
                        if (candidate >= rangeEnd) break;
                        if (candidate >= rangeStart) yield return candidate;
                        candidateMonth = candidateMonth.AddMonths(repeatEvery);
                    }
                }
                break;
            }
            case (Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType)4: // Year
            {
                // Yearly stays in a fixed month (from StartDate); keep the real
                // day-of-month and clamp it to the candidate month's length
                // (#922), mirroring GetOccurrencesInWeek's Year branch so the two
                // enumerators never drift (#952 follow-up). Without this case the
                // iterator yielded nothing for yearly tasks, breaking the
                // "after N occurrences" cap and every thisAndFollowing
                // past-anchor backfill (MoveTask / ResizeTask / UpdateTask).
                // #1217: the anchor is occurrence #1; the pattern governs #2
                // onward — the rule #1207 established for Month, now reached for
                // Year by the legacy cohort whose planning.DayOfMonth diverges
                // from StartDate.Day. Emitted FIRST keeps the sequence
                // ascending: this fires only when the start year's pattern date
                // sorts strictly before startDate, hence strictly before
                // rangeStart, so the loop's first emitted candidate is a whole
                // repeatEvery period later. See
                // YearStartAnchorIsDroppedOccurrence — the SAME helper
                // GetOccurrencesInWeek's Year branch calls.
                if (startDate >= rangeStart && startDate < rangeEnd
                    && YearStartAnchorIsDroppedOccurrence(planning, startDate))
                {
                    yield return startDate;
                }
                var yearDom = planning.DayOfMonth ?? startDate.Day;
                var yearMonth = startDate.Month;
                var yearsSinceStart = rangeStart.Year - startDate.Year;
                var yearPeriods = yearsSinceStart > 0
                    ? (int)Math.Ceiling((double)yearsSinceStart / repeatEvery) : 0;
                var candidateYear = startDate.Year + yearPeriods * repeatEvery;
                while (true)
                {
                    // Shared helper (no 28-cap; it clamps to the candidate
                    // month's length only) so the `dom < 1` guard applies here
                    // too: legacy DayOfMonth = 0 rows used to reach
                    // new DateTime(y, m, 0) and throw.
                    var candidate = DayOfMonthPatternDate(candidateYear, yearMonth, yearDom);
                    // BREAK, not skip: yearDom is loop-invariant, so a null is
                    // null for EVERY candidate year — `continue` would spin
                    // forever in this unbounded loop. The rule simply has no
                    // representable pattern date, and the anchor arm above
                    // already declined to synthesise one (its helper returns
                    // false on a null pattern date), so the iterator yields
                    // nothing at all for that shape.
                    if (candidate == null) break;
                    if (candidate.Value >= rangeEnd) break;
                    if (candidate.Value >= rangeStart) yield return candidate.Value;
                    candidateYear += repeatEvery;
                }
                break;
            }
            default:
                // Non-recurring (RepeatType.None) — no past occurrences to anchor.
                yield break;
        }
    }

    // Applies the rule's repeat-END bound to an already-enumerated occurrence
    // list, IN PLACE. EnumerateOccurrences/GetOccurrencesInWeek generate the
    // recurrence pattern but deliberately know nothing about where it stops, so
    // every consumer must call this or it will render/deploy past the end of the
    // series. The bound fields live on the AreaRulePlanning (arp), not on the
    // items-planning Planning.
    //
    //   RepeatEndMode 2 ("until date")  -> drop everything after RepeatUntilDate
    //   RepeatEndMode 1 ("after N")     -> drop everything after the Nth
    //                                      occurrence counted from the anchor
    //   anything else                   -> unbounded, list untouched
    //
    // rangeEndInclusive is the last date the caller cares about; the after-N
    // branch needs it because the cumulative count has to be re-derived from the
    // series anchor, not from the (possibly windowed) list handed in.
    // internal (not private) so the #1122 past-series backfill can share it from
    // wherever it ends up living in this assembly, and so it is directly unit
    // testable (InternalsVisibleTo BackendConfiguration.Pn.Integration.Test).
    internal static void ApplyRepeatEndBound(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning arp,
        List<DateTime> occurrences,
        DateTime rangeEndInclusive)
    {
        if (arp.RepeatEndMode == 2 && arp.RepeatUntilDate.HasValue)
        {
            // Inclusive, by DAY (#1293): the until date is the last day the
            // series appears. Compare calendar days, and normalise the stored
            // value first so a legacy tz-shifted row (10 Dec stored as
            // 2026-12-09T23:00) still keeps its 10 Dec occurrence.
            var lastDay = NormalizeRepeatUntilDate(arp.RepeatUntilDate)!.Value.Date;
            occurrences.RemoveAll(d => d.Date > lastDay);
        }
        else if (arp.RepeatEndMode == 1 && arp.RepeatOccurrences.HasValue)
        {
            // Use EnumerateOccurrences (week-loop iterator) instead of
            // GetOccurrencesInWeek for the cumulative count: the latter's
            // multi-day weekly branch emits at most one matching week, so
            // the after-cap would never fire for CSV rules. Upper bound
            // on EnumerateOccurrences is exclusive — add a day.
            var allOccsSince = EnumerateOccurrences(planning,
                planning.StartDate.Date, rangeEndInclusive.AddDays(1),
                arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek).ToList();
            var maxOcc = arp.RepeatOccurrences.Value;
            if (allOccsSince.Count > maxOcc)
            {
                var cutoff = allOccsSince[maxOcc - 1];
                occurrences.RemoveAll(d => d > cutoff);
            }
        }
    }

    /// <summary>
    /// How many upcoming occurrences the <c>tasks/index</c> endpoint reports per
    /// recurring series (see <see cref="GetUpcomingOccurrenceDates"/>). Three is
    /// enough for the client: the window starts at UTC yesterday, so at most
    /// "yesterday" and "today" can already have started in the browser's own
    /// time zone, which leaves at least one that has not.
    /// </summary>
    internal const int UpcomingOccurrenceCount = 3;

    /// <summary>
    /// #1302 / #1140 — the first <paramref name="count"/> occurrences of a
    /// recurring series on or after <paramref name="fromInclusive"/>, ascending.
    ///
    /// Built ONLY from the iterators the calendar itself renders and deploys
    /// with — <see cref="EnumerateOccurrences"/> for the pattern and
    /// <see cref="ApplyRepeatEndBound"/> for "until date" / "after N" — so the
    /// task list opens its edit modal on a date the calendar really shows,
    /// for every repeat kind, instead of a second, drifting implementation.
    ///
    /// Dates in <paramref name="suppressedOriginalDates"/> are skipped: an
    /// occurrence deleted ("this"-scope delete) or moved away through a
    /// CalendarOccurrenceException no longer renders on its rule date, so a
    /// "this"-scope edit keyed on that date would edit something invisible.
    ///
    /// Returns an empty list for a non-recurring task (<c>arp.RepeatType</c>
    /// null or 0 — the same signal UpdateTask's scope logic uses) and for a
    /// series that has ended.
    /// </summary>
    internal static List<DateTime> GetUpcomingOccurrenceDates(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning arp,
        DateTime fromInclusive,
        ICollection<DateTime> suppressedOriginalDates,
        int count)
    {
        if (count <= 0 || !(arp.RepeatType is > 0))
        {
            return [];
        }

        // The iterators are lazy (`yield`), so the horizon only has to be FAR
        // enough — Take(count) stops the walk as soon as the dates are found.
        // count + 2 periods of the rule's own unit always contain `count`
        // occurrences of a live series; clamped so a bogus RepeatEvery cannot
        // push the horizon past DateTime.MaxValue.
        var from = fromInclusive.Date;
        var horizonYears = Math.Min(100, Math.Max(planning.RepeatEvery, 1) * (count + 2));
        var horizon = from.AddYears(horizonYears);

        var occurrences = EnumerateOccurrences(planning, from, horizon,
                arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek)
            .Where(d => !suppressedOriginalDates.Contains(d.Date))
            .Take(count)
            .ToList();
        if (occurrences.Count == 0)
        {
            return occurrences;
        }

        ApplyRepeatEndBound(planning, arp, occurrences, occurrences[^1]);
        return occurrences;
    }

    /// <summary>
    /// #1332 — every date the calendar WEEK VIEW renders for one series in
    /// [<paramref name="fromInclusive"/>, <paramref name="toInclusive"/>], ascending,
    /// for ranges of any length.
    ///
    /// It is exactly the two calls <see cref="GetTasksForWeek"/> makes per week —
    /// <see cref="GetOccurrencesInWeek"/> then <see cref="ApplyRepeatEndBound"/> —
    /// walked over consecutive 7-day windows. The week-view enumerator is used rather
    /// than <see cref="EnumerateOccurrences"/> on purpose: it is what the calendar
    /// paints AND what <c>EventDeployService.EnsureDeployedAsync</c> deploys from, and
    /// the two differ (a one-off task and <c>Planning.RepeatUntil</c> are honoured only
    /// by the week view; a multi-day every-Nth-week rule buckets Monday- vs
    /// Sunday-aligned). A projected occurrence must be one that will really appear.
    ///
    /// Occurrence exceptions are NOT applied here — callers key them on the dates
    /// returned, as the week view does.
    /// </summary>
    internal static List<DateTime> GetWeekViewOccurrences(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        AreaRulePlanning arp,
        DateTime fromInclusive,
        DateTime toInclusive)
    {
        var from = fromInclusive.Date;
        var to = toInclusive.Date;
        var occurrences = new List<DateTime>();
        // GetOccurrencesInWeek assumes a week-sized window (its multi-day weekly
        // branch paints one 7-day window and its Month/Year branches cap their
        // candidates), so a longer range is walked in disjoint 7-day windows.
        for (var weekStart = from; weekStart <= to; weekStart = weekStart.AddDays(7))
        {
            var weekEnd = weekStart.AddDays(7).AddTicks(-1);
            occurrences.AddRange(GetOccurrencesInWeek(planning, weekStart, weekEnd,
                    arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek)
                .Where(d => d.Date <= to));
        }

        ApplyRepeatEndBound(planning, arp, occurrences, to);
        occurrences.Sort();
        return occurrences;
    }

    private static List<DateTime> GetOccurrencesInWeek(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning planning,
        DateTime weekStart, DateTime weekEnd,
        string? repeatWeekdaysCsv = null,
        int? repeatOrdinalWeek = null,
        int? dayOfWeekOverride = null)
    {
        var occurrences = new List<DateTime>();
        var startDate = planning.StartDate.Date;
        var repeatEvery = Math.Max(planning.RepeatEvery, 1);

        switch (planning.RepeatType)
        {
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Day:
            {
                // Find the first occurrence on or after weekStart
                if (startDate > weekEnd) break;
                var daysSinceStart = (weekStart.Date - startDate).Days;
                var periods = daysSinceStart > 0 ? (int)Math.Ceiling((double)daysSinceStart / repeatEvery) : 0;
                var candidate = startDate.AddDays(periods * repeatEvery);
                while (candidate <= weekEnd)
                {
                    if (candidate >= weekStart)
                        occurrences.Add(candidate);
                    candidate = candidate.AddDays(repeatEvery);
                }
                break;
            }
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Week:
            {
                if (startDate > weekEnd) break;
                var weekdays = ParseWeekdaysCsv(repeatWeekdaysCsv);
                if (weekdays.Length == 0)
                {
                    // Legacy single-day path: step 7*repeatEvery from startDate.
                    var daysBetween = repeatEvery * 7;
                    var daysSinceStart = (weekStart.Date - startDate).Days;
                    var periods = daysSinceStart > 0 ? (int)Math.Ceiling((double)daysSinceStart / daysBetween) : 0;
                    var candidate = startDate.AddDays(periods * daysBetween);
                    while (candidate <= weekEnd)
                    {
                        if (candidate >= weekStart)
                            occurrences.Add(candidate);
                        candidate = candidate.AddDays(daysBetween);
                    }
                }
                else
                {
                    // Multi-day path: only emit occurrences in this week if
                    // the requested week is a multiple of repeatEvery weeks
                    // past the anchor week.
                    //
                    // Bucket weeks MONDAY-aligned (ISO: Mon=0..Sun=6) so all 7
                    // days of one Mon–Sun week share a single stride bucket. A
                    // Sunday-aligned grid puts the trailing Sunday in the NEXT
                    // bucket, so an every-Nth-week rule (N>1) dropped it — an
                    // all-days every-2nd-week rule lost Sunday (#922 CR04), and
                    // a mixed Wed+Sun set split across two buckets. The per-day
                    // projection below MUST still use the caller's weekStart
                    // (the caller's week may be Mon-Sun while wd uses JS
                    // getDay() Sun=0..Sat=6), so candidates land in
                    // [weekStart, weekStart+6]; only the stride bucketing is
                    // Monday-aligned.
                    var anchorWeekStart = MondayOf(startDate);
                    var weekStartDow = (int)weekStart.Date.DayOfWeek;
                    foreach (var wd in weekdays)
                    {
                        // Days from weekStart to the date in the same
                        // 7-day window with DayOfWeek == wd. candidate is by
                        // construction in [weekStart, weekStart+6].
                        var offset = ((wd - weekStartDow) % 7 + 7) % 7;
                        var candidate = weekStart.Date.AddDays(offset);
                        if (candidate < startDate) continue;
                        // Gate the stride PER CANDIDATE on the candidate's own
                        // Monday-aligned week, so every day of a Mon–Sun week
                        // (including the trailing Sunday) maps to the same week
                        // bucket as its anchor. This keeps all-days and mixed
                        // Wed+Sun multi-day sets together under every-Nth-week
                        // cadences instead of splitting the Sunday off (#922).
                        var candidateWeekStart = MondayOf(candidate);
                        var weeksFromAnchor = (candidateWeekStart - anchorWeekStart).Days / 7;
                        if (weeksFromAnchor >= 0 && weeksFromAnchor % repeatEvery == 0)
                            occurrences.Add(candidate);
                    }
                }
                break;
            }
            case Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Month:
            {
                if (startDate > weekEnd) break;
                // #1207 / #1294: mirror of EnumerateOccurrences' Month branch —
                // emit the series anchor itself when it is the start month's
                // occurrence, and start the pattern loop one period later. Both
                // enumerators MUST agree (see the invariant on
                // EnumerateOccurrences), so the test lives in the single shared
                // helper MonthStartAnchorIsStartMonthOccurrence.
                var anchorIsStartMonthOccurrence =
                    MonthStartAnchorIsStartMonthOccurrence(planning, startDate, repeatOrdinalWeek, dayOfWeekOverride);
                if (startDate >= weekStart && startDate <= weekEnd && anchorIsStartMonthOccurrence)
                {
                    occurrences.Add(startDate);
                }
                // Find starting month
                var monthsSinceStart = (weekStart.Year - startDate.Year) * 12 + weekStart.Month - startDate.Month;
                var periods = monthsSinceStart > 0 ? (int)Math.Ceiling((double)monthsSinceStart / repeatEvery) : 0;
                var candidateMonth = startDate.AddMonths(periods * repeatEvery);
                if (anchorIsStartMonthOccurrence
                    && candidateMonth.Year == startDate.Year && candidateMonth.Month == startDate.Month)
                {
                    candidateMonth = candidateMonth.AddMonths(repeatEvery);
                }
                if (repeatOrdinalWeek.HasValue)
                {
                    // Nth-weekday-of-month path (e.g. "2nd Tuesday of each month").
                    // At most 3 candidate months can overlap a 7-day window.
                    int ordinal = repeatOrdinalWeek.Value; // 1..5
                    int targetDow = dayOfWeekOverride ?? (int)startDate.DayOfWeek; // 0=Sun..6=Sat
                    for (var i = 0; i < 3; i++)
                    {
                        // 5th-weekday spill falls back to the LAST occurrence
                        // (#1289) — mirror of EnumerateOccurrences; null means
                        // only an unusable ordinal (< 1).
                        var candidate = NthWeekdayOfMonth(candidateMonth.Year, candidateMonth.Month, ordinal, targetDow);
                        if (candidate == null) break;
                        if (candidate.Value > weekEnd) break;
                        // >= startDate (#1207): this branch used to gate on
                        // weekStart alone, so a pattern date EARLIER than the
                        // series start painted here while EnumerateOccurrences
                        // (which floors its range at startDate) yielded nothing
                        // — a live divergence between the two enumerators IN
                        // THE MONTH BRANCH. The Year branch below carried the
                        // identical leak when planning.DayOfMonth precedes
                        // startDate.Day in the start year; out of scope for
                        // #1207 (Month-only), closed by #1217.
                        if (candidate.Value >= weekStart && candidate.Value >= startDate)
                            occurrences.Add(candidate.Value);
                        candidateMonth = candidateMonth.AddMonths(repeatEvery);
                    }
                }
                else
                {
                    // Legacy day-of-month path.
                    var dom = Math.Min(planning.DayOfMonth ?? startDate.Day, 28);
                    for (var i = 0; i < 3; i++) // at most 3 months can overlap a week
                    {
                        var candidate = new DateTime(candidateMonth.Year, candidateMonth.Month,
                            Math.Min(dom, DateTime.DaysInMonth(candidateMonth.Year, candidateMonth.Month)),
                            0, 0, 0, DateTimeKind.Utc);
                        if (candidate > weekEnd) break;
                        // >= startDate (#1207): same pre-start leak as the
                        // ordinal arm above.
                        if (candidate >= weekStart && candidate >= startDate)
                            occurrences.Add(candidate);
                        candidateMonth = candidateMonth.AddMonths(repeatEvery);
                    }
                }
                // The anchor is prepended above while the pattern loop appends
                // in ascending order; sort so callers never see a descending
                // list when both share one week (#1207).
                occurrences.Sort();
                break;
            }
            case (Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType)4: // Year
            {
                if (startDate > weekEnd) break;
                // #1217: mirror of EnumerateOccurrences' Year branch — emit the
                // series anchor itself when the start YEAR's pattern date sorts
                // before it. Both enumerators MUST agree (see the invariant on
                // EnumerateOccurrences), so the test lives in the single shared
                // helper. Placed above the period maths so the skip can never
                // shadow it.
                if (startDate >= weekStart && startDate <= weekEnd
                    && YearStartAnchorIsDroppedOccurrence(planning, startDate))
                {
                    occurrences.Add(startDate);
                }
                // Yearly stays in a fixed month, so keep the real day-of-month
                // and clamp it to the candidate month's length below (#922) —
                // unlike Month, which caps to 28 to dodge short-month overflow.
                var yearDom = planning.DayOfMonth ?? startDate.Day;
                var yearMonth = startDate.Month;
                var yearsSinceStart = weekStart.Year - startDate.Year;
                // #1217: no `if (yearsSinceStart < 0) break;` here any more. A
                // week that STRADDLES New Year has weekStart in the year before
                // the start year (a series starting Thu 2026-01-01 rendered in
                // Mon 2025-12-29..Sun 2026-01-04), and bailing out dropped the
                // series' own first occurrence while EnumerateOccurrences —
                // which floors its range at startDate — yielded it: a second
                // divergence inside this very branch. A negative value simply
                // means period 0, and the `startDate > weekEnd` guard above
                // already rejects every week that ends before the series begins.
                var yearPeriods = yearsSinceStart > 0 ? (int)Math.Ceiling((double)yearsSinceStart / repeatEvery) : 0;
                for (var i = 0; i < 2; i++)
                {
                    var candidateYear = startDate.Year + (yearPeriods + i) * repeatEvery;
                    // Shared helper (no 28-cap; it clamps to the candidate
                    // month's length only) so the `dom < 1` guard applies here
                    // too. Legacy DayOfMonth = 0 rows used to reach
                    // new DateTime(y, m, 0) and throw, and #1217's removal of
                    // the `yearsSinceStart < 0` bail-out newly ROUTED the
                    // New-Year-straddling week into this loop — a series
                    // starting 2026-01-01 rendered in Mon 2025-12-29..Sun
                    // 2026-01-04 went from returning [] to throwing, which
                    // GetTasksForWeek's outer try turns into a failure of the
                    // WHOLE week for that property, not just this series.
                    var candidate = DayOfMonthPatternDate(candidateYear, yearMonth, yearDom);
                    // BREAK, not skip: yearDom is loop-invariant, so a null is
                    // null for both i values — breaking and skipping are
                    // equivalent, and break matches the `candidate > weekEnd`
                    // exit right below. The week is still returned (with the
                    // anchor if one fired), never thrown out.
                    if (candidate == null) break;
                    if (candidate.Value > weekEnd) break;
                    // >= startDate (#1217): this branch used to gate on weekStart
                    // alone, so a pattern date EARLIER than the series start
                    // painted here — start 2026-09-08 with planning.DayOfMonth 7
                    // rendered 2026-09-07, one day before the series exists —
                    // while EnumerateOccurrences yielded nothing. The Year twin
                    // of the Month leak #1207 closed.
                    if (candidate.Value >= weekStart && candidate.Value >= startDate)
                        occurrences.Add(candidate.Value);
                }
                // Defensive symmetry with the Month branch only — NOT a state
                // this branch can reach. Unlike Month, a yearly rule cannot put
                // two occurrences in one week: the anchor fires only when the
                // START YEAR's pattern date sorts strictly before startDate, and
                // that same date is then rejected by the `candidate >=
                // startDate` guard in the loop; every other candidate is a
                // whole repeatEvery (>= 1)
                // year away, hence far past weekEnd. So this list holds at most
                // one element and Sort() is a no-op. Kept so the two branches
                // stay textually parallel and a future second contribution
                // cannot silently ship a descending list (#1207).
                occurrences.Sort();
                break;
            }
            default:
            {
                // No repeat — show on StartDate if it falls in the week
                if (startDate >= weekStart && startDate <= weekEnd)
                    occurrences.Add(startDate);
                break;
            }
        }

        // Respect RepeatUntil if set
        if (planning.RepeatUntil.HasValue)
            occurrences.RemoveAll(d => d > planning.RepeatUntil.Value);

        return occurrences;
    }

    // Shared expiry predicate for compliance/calendar rows: a row is expired
    // when its SDK case is retracted (WorkflowState=Removed AND Status=77) OR it
    // is past due (effectiveDate < now) and not completed (Status != 100). Rows
    // with no live SDK case fall back to the deadline-only check.
    // Shared all-day predicate for every calendar/task-list projection: a series is
    // all-day only when it has no CalendarConfiguration AND no real recurrence.
    // "Always" (RepeatType 1 with RepeatEvery 0) is not a real recurrence, so it
    // stays all-day; anything else falls back to the 09:00-10:00 read default.
    // Kept in one place deliberately -- this expression was previously copied at
    // six sites, and the copy in Index drifted to a midnight default, which put
    // un-configured series in the 00:00 row and let the edit modal persist that
    // back through UpdateTask.
    internal static bool ComputeIsAllDay(AreaRulePlanning? arp, CalendarConfiguration? calConfig)
    {
        if (calConfig != null)
        {
            return false;
        }

        var isRepeatAlways = arp is { RepeatType: 1 } && (arp.RepeatEvery ?? 0) == 0;
        var hasNonAlwaysRepeat = arp is { RepeatType: > 0 } && !isRepeatAlways;
        return !hasNonAlwaysRepeat;
    }

    /// <summary>
    /// #1371 — for each REMOVED compliance whose own case is not completed in
    /// <paramref name="loadedCases"/>, the case another assigned worker completed for the
    /// same occurrence, keyed by the compliance's own case id (see
    /// <see cref="CompletedSiblingCases"/>).
    /// </summary>
    private Task<Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case>> FindCompletedSiblingsAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        IEnumerable<Compliance> compliances,
        Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case> loadedCases)
        => CompletedSiblingCases.FindAsync(itemsPlanningPnDbContext, sdkDbContext,
            compliances.Where(c => c.WorkflowState == Constants.WorkflowStates.Removed
                                   && loadedCases.GetValueOrDefault(c.MicrotingSdkCaseId)?.Status != 100)
                .Select(c => c.MicrotingSdkCaseId));

    /// <summary>
    /// #1371 — makes a compliance's own case id resolve to the case a sibling worker
    /// completed, so every done-ness check, DoneAt and "Udført af" read below follows it
    /// without touching the (tracked) Compliance entity.
    /// </summary>
    private static void ApplyCompletedSiblings(
        Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case> cases,
        Dictionary<int, Microting.eForm.Infrastructure.Data.Entities.Case> completedSiblings)
    {
        foreach (var (ownCaseId, sibling) in completedSiblings)
        {
            cases[ownCaseId] = sibling;
        }
    }

    private static bool ComputeTaskIsExpired(
        Microting.eForm.Infrastructure.Data.Entities.Case? sdkCase,
        DateTime effectiveDate,
        DateTime now)
    {
        if (sdkCase == null)
        {
            return effectiveDate.Date < now.Date;
        }
        var retracted = sdkCase.WorkflowState == Constants.WorkflowStates.Removed && sdkCase.Status == 77;
        return retracted || (effectiveDate.Date < now.Date && sdkCase.Status != 100);
    }

    /// <param name="effectiveWorkerTagIds">
    /// Pre-resolved once per request by <see cref="GetTasksForWeek"/>: the caller's
    /// explicit <c>WorkerTagIds</c> plus every worker tag the caller's <c>SiteIds</c>
    /// are members of. Passed in rather than derived here on purpose — this predicate
    /// runs per task per week, and resolving tag membership inside it would issue a
    /// query per event.
    /// </param>
    private static bool ShouldIncludeTask(
        CalendarTaskResponseModel task,
        CalendarTaskRequestModel filter,
        HashSet<int> effectiveWorkerTagIds)
    {
        if (filter.BoardIds is { Count: > 0 } && task.BoardId.HasValue &&
            !filter.BoardIds.Contains(task.BoardId.Value))
        {
            return false;
        }

        if (filter.TagNames is { Count: > 0 } &&
            !task.Tags.Any(t => filter.TagNames.Contains(t)))
        {
            return false;
        }

        // Assignee filter (#1212). SiteIds and WorkerTagIds are two independent
        // selections that combine with OR, never AND: a task survives when its
        // explicit assignees intersect the requested sites, OR its assigned
        // worker tags intersect the effective tag set (the requested tags plus
        // every tag the requested sites belong to — see GetTasksForWeek).
        // Neither list given => no assignee filtering at all, i.e. bit-identical
        // to the pre-#1212 behaviour.
        var hasSiteFilter = filter.SiteIds is { Count: > 0 };
        var hasWorkerTagFilter = filter.WorkerTagIds is { Count: > 0 };
        if (hasSiteFilter || hasWorkerTagFilter)
        {
            var siteMatch = hasSiteFilter
                            && task.AssigneeIds != null
                            && task.AssigneeIds.Any(id => filter.SiteIds.Contains(id));

            var workerTagMatch = effectiveWorkerTagIds is { Count: > 0 }
                                 && task.WorkerTagIds != null
                                 && task.WorkerTagIds.Any(effectiveWorkerTagIds.Contains);

            if (!siteMatch && !workerTagMatch)
            {
                return false;
            }
        }

        return true;
    }

    internal async Task<int?> ResolveOrCreateLogbøgerFolderAsync(int propertyId)
    {
        // 1) Folder already linked to this property? Use it.
        var existingFolder = await backendConfigurationPnDbContext.ProperyAreaFolders
            .Include(f => f.AreaProperty)
            .ThenInclude(a => a.Area)
            .ThenInclude(a => a.AreaTranslations)
            .Where(f => f.AreaProperty.PropertyId == propertyId)
            .Where(f => f.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(f => f.AreaProperty.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(f => f.AreaProperty.Area.AreaTranslations
                .Any(t => t.Name == "00. Logbøger"))
            .FirstOrDefaultAsync();

        if (existingFolder != null)
        {
            return existingFolder.FolderId;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        // 2) Resolve the Logbøger Area — if it's missing (or its translations are),
        // seed from BackendConfigurationSeedAreas — same source the plugin-init
        // seed loop uses (EformBackendConfigurationPlugin.SeedDatabase).
        int areaId;
        List<Microting.eForm.Infrastructure.Models.CommonTranslationsModel> areaFolderTranslations;

        var existingAreaTranslations = await backendConfigurationPnDbContext.AreaTranslations
            .Where(x => x.Name == "00. Logbøger")
            .ToListAsync();

        if (existingAreaTranslations.Count > 0)
        {
            var sampleAreaId = existingAreaTranslations[0].AreaId;
            areaId = sampleAreaId;
            areaFolderTranslations = await backendConfigurationPnDbContext.AreaTranslations
                .Where(x => x.AreaId == sampleAreaId)
                .Select(x => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                {
                    Name = x.Name,
                    LanguageId = x.LanguageId,
                    Description = ""
                })
                .ToListAsync();
        }
        else
        {
            var seededArea = Infrastructure.Data.Seed.Data.BackendConfigurationSeedAreas.AreasSeed
                .Where(a => a.IsDisabled == false)
                .FirstOrDefault(a => a.AreaTranslations != null
                    && a.AreaTranslations.Any(t => t.Name == "00. Logbøger"));
            if (seededArea == null)
            {
                logger.LogError("Logbøger area is missing from seed data — cannot resolve folder for property {PropertyId}", propertyId);
                return null;
            }

            // Seed translations carry seed ids (1=da, 2=en-US, 3=de-DE); store the tenant's
            // real SDK language ids, as the plugin-start area seed does.
            await AreaRuleLanguageHelper.RemapSeedLanguageIdsAsync(seededArea.AreaTranslations, sdkDbContext)
                .ConfigureAwait(false);

            var existingArea = await backendConfigurationPnDbContext.Areas
                .FirstOrDefaultAsync(a => a.Id == seededArea.Id);
            if (existingArea == null)
            {
                // Fresh Area + its translations — cascades via EF navigation.
                await seededArea.Create(backendConfigurationPnDbContext).ConfigureAwait(false);
                areaId = seededArea.Id;
            }
            else
            {
                // Area row exists but translations don't — reseed translations only.
                foreach (var translation in seededArea.AreaTranslations)
                {
                    var translationCopy = new AreaTranslation
                    {
                        AreaId = existingArea.Id,
                        LanguageId = translation.LanguageId,
                        Name = translation.Name,
                        Description = translation.Description,
                        InfoBox = translation.InfoBox,
                        Placeholder = translation.Placeholder,
                        NewItemName = translation.NewItemName
                    };
                    await translationCopy.Create(backendConfigurationPnDbContext).ConfigureAwait(false);
                }
                areaId = existingArea.Id;
            }

            areaFolderTranslations = seededArea.AreaTranslations
                .Select(t => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                {
                    Name = t.Name,
                    LanguageId = t.LanguageId,
                    Description = ""
                })
                .ToList();
        }

        // 3) Inline only the creation portion of BackendConfigurationPropertyAreasServiceHelper.Update's
        // default branch — create AreaProperty + SDK folder + ProperyAreaFolder + seed AreaRules.
        // We skip the Update(...) call because it also computes assignmentsForDelete, which would
        // destroy any OTHER active AreaProperties this property already has.

        var property = await backendConfigurationPnDbContext.Properties
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.Id == propertyId)
            .FirstAsync();

        var newAreaProperty = new AreaProperty
        {
            CreatedByUserId = userService.UserId,
            UpdatedByUserId = userService.UserId,
            AreaId = areaId,
            PropertyId = propertyId,
            Checked = true
        };
        await newAreaProperty.Create(backendConfigurationPnDbContext).ConfigureAwait(false);

        var folderId = await core.FolderCreate(areaFolderTranslations, property.FolderId).ConfigureAwait(false);

        var newAreaFolder = new ProperyAreaFolder
        {
            FolderId = folderId,
            ProperyAreaAsignmentId = newAreaProperty.Id
        };
        await newAreaFolder.Create(backendConfigurationPnDbContext).ConfigureAwait(false);

        var seedRules = Infrastructure.Data.Seed.Data.BackendConfigurationSeedAreas.AreaRules
            .Where(x => x.AreaId == areaId)
            .ToList();
        await AreaRuleLanguageHelper.RemapSeedLanguageIdsAsync(seedRules, sdkDbContext).ConfigureAwait(false);
        foreach (var seedRule in seedRules)
        {
            seedRule.PropertyId = property.Id;
            seedRule.FolderId = folderId;
            seedRule.CreatedByUserId = userService.UserId;
            seedRule.UpdatedByUserId = userService.UserId;
            seedRule.ComplianceModifiable = true;
            seedRule.NotificationsModifiable = true;
            if (!string.IsNullOrEmpty(seedRule.EformName))
            {
                var eformId = await sdkDbContext.CheckListTranslations
                    .Where(x => x.Text == seedRule.EformName)
                    .Select(x => x.CheckListId)
                    .FirstOrDefaultAsync();
                if (eformId != 0)
                {
                    seedRule.EformId = eformId;
                }
            }

            await seedRule.Create(backendConfigurationPnDbContext).ConfigureAwait(false);
        }

        return folderId;
    }

    // ---------------------------------------------------------------------
    // Attachment-related helpers + endpoints (calendar event-attachments)
    // ---------------------------------------------------------------------

    private const long MaxAttachmentBytes = 25L * 1024 * 1024;
    private const int MaxAttachmentsPerPlanning = 10;

    private static readonly Dictionary<string, string[]> AllowedMimeExtensions = new()
    {
        ["application/pdf"] = new[] { ".pdf" },
        ["image/png"] = new[] { ".png" },
        ["image/jpeg"] = new[] { ".jpg", ".jpeg" }
    };

    /// <summary>
    /// Project the eager-loaded AreaRulePlanningFiles collection (filtered to
    /// non-removed rows) onto the calendar response DTO. Returns an empty
    /// list when the navigation is null or all rows are soft-deleted.
    /// </summary>
    private static List<CalendarTaskAttachmentDto> MapAttachments(AreaRulePlanning? arp)
    {
        if (arp?.AreaRulePlanningFiles == null) return new List<CalendarTaskAttachmentDto>();
        return arp.AreaRulePlanningFiles
            .Where(f => f.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(f => new CalendarTaskAttachmentDto
            {
                Id = f.Id,
                OriginalFileName = f.OriginalFileName ?? string.Empty,
                MimeType = f.MimeType ?? string.Empty,
                SizeBytes = f.SizeBytes,
                DownloadUrl = $"/api/backend-configuration-pn/calendar/tasks/{arp.Id}/files/{f.Id}",
                DriveFileId = f.DriveFileId,
                DriveModifiedTime = f.DriveModifiedTime,
                // PR-8: only Drive-sourced rows carry refresh/revoke metadata.
                // Use DriveModifiedTime as the proxy for "last refreshed at"
                // (the change-processor advances it on every accepted refetch
                // — see PR-7). For non-Drive rows both fields stay null/false.
                LastRefreshedAt = f.DriveFileId != null ? f.DriveModifiedTime : null,
                DriveRevoked = f.DriveFileId != null
                    && f.GoogleOAuthToken != null
                    && f.GoogleOAuthToken.RevokedAt != null
            })
            .ToList();
    }

    public async Task<OperationDataResult<CalendarTaskAttachmentDto>> UploadFile(int taskId, IFormFile file)
    {
        try
        {
            // Defensive: reject empty multipart parts immediately so the
            // remainder of the pipeline can assume a real binary.
            if (file == null || file.Length == 0)
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("FileNotFound"));
            }

            if (file.Length > MaxAttachmentBytes)
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("FileTooLarge"));
            }

            // Browsers may attach a parameter such as ";charset=binary" to the
            // Content-Type header — strip parameters before comparing against
            // the allow-list, otherwise legitimate uploads get rejected.
            var mimeType = (file.ContentType ?? string.Empty)
                .Split(';')[0]
                .Trim()
                .ToLowerInvariant();
            if (!AllowedMimeExtensions.TryGetValue(mimeType, out var allowedExts))
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("FileTypeNotAllowed"));
            }

            // Defence-in-depth: even when the MIME is one we accept, the file
            // extension must agree — otherwise an attacker could upload an
            // executable disguised as a PDF and rely on the browser sniffing
            // the content type back to something dangerous.
            var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
            if (string.IsNullOrEmpty(ext) || !allowedExts.Contains(ext))
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("FileExtensionMimeMismatch"));
            }

            var planning = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == taskId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();
            if (planning == null)
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("AreaRulePlanningNotFound"));
            }

            var existingCount = await backendConfigurationPnDbContext.AreaRulePlanningFiles
                .Where(x => x.AreaRulePlanningId == taskId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .CountAsync();
            if (existingCount >= MaxAttachmentsPerPlanning)
            {
                return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                    localizationService.GetString("AttachmentLimitReached"));
            }

            // We stage the upload to an intermediate file first so we can MD5
            // the on-disk copy — the same pattern used by
            // BackendConfigurationFilesService.Create and EFormFilesController.
            // Once we know the checksum we move the bytes to a deterministic
            // canonical path keyed on the checksum, then hand it to the SDK
            // for storage. The intermediate (ticks/guid-named) file is
            // *always* deleted in the finally block — that prevents the
            // disk leak that the previous implementation produced. The
            // canonical-named file is what FileLocation records and is what
            // the S3-disabled fallback in DownloadFile reads from, so it is
            // intentionally retained.
            var folder = Path.Combine(Path.GetTempPath(), "calendar-attachments");
            Directory.CreateDirectory(folder);
            var intermediatePath = Path.Combine(folder, $"{DateTime.UtcNow.Ticks}_{Guid.NewGuid():N}{ext}");

            try
            {
                await using (var stream = new FileStream(intermediatePath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                string checksum;
                using (var md5 = MD5.Create())
                {
                    await using var stream = System.IO.File.OpenRead(intermediatePath);
                    var hashBytes = await md5.ComputeHashAsync(stream);
                    checksum = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
                }

                var storageFileName = $"{checksum}{ext}";
                var canonicalPath = Path.Combine(folder, storageFileName);

                // Move staged bytes to the canonical path. If the canonical
                // file already exists (same checksum re-upload) keep it as-is.
                if (System.IO.File.Exists(canonicalPath))
                {
                    System.IO.File.Delete(intermediatePath);
                }
                else
                {
                    System.IO.File.Move(intermediatePath, canonicalPath);
                }

                var core = await coreHelper.GetCore().ConfigureAwait(false);
                var sdkDbContext = core.DbContextHelper.GetDbContext();

                // Mirror EFormFilesController.AddNewImage's UploadedData
                // shape — the SDK UploadedData does NOT carry the audit
                // fields (those live on the Backend-Configuration-side
                // UploadedData, a different entity). We attribute the
                // upload to the user via UploaderId; UploaderType is left
                // unset to match the canonical platform pattern (the
                // earlier "system" value mis-reported a user-initiated
                // upload as a background-system action).
                var uploadedData = new SdkUploadedData
                {
                    Checksum = checksum,
                    FileName = storageFileName,
                    FileLocation = canonicalPath,
                    Extension = ext.TrimStart('.'),
                    CurrentFile = storageFileName,
                    UploaderId = userService.UserId
                };
                await uploadedData.Create(sdkDbContext).ConfigureAwait(false);

                // SDK PutFileToStorageSystem is a no-op when S3 is disabled.
                // In that case the canonical file we just moved IS the
                // persistence layer, and DownloadFile reads it back via
                // FileLocation. When S3 is enabled the SDK uploads from the
                // canonical path; the canonical local file is left in place
                // (matching the existing platform behaviour in
                // BackendConfigurationFilesService.Create).
                await core.PutFileToStorageSystem(canonicalPath, storageFileName).ConfigureAwait(false);

                var arpFile = new AreaRulePlanningFile
                {
                    AreaRulePlanningId = taskId,
                    UploadedDataId = uploadedData.Id,
                    OriginalFileName = file.FileName ?? string.Empty,
                    MimeType = mimeType,
                    SizeBytes = file.Length,
                    CreatedByUserId = userService.UserId,
                    UpdatedByUserId = userService.UserId
                };
                await arpFile.Create(backendConfigurationPnDbContext).ConfigureAwait(false);

                return new OperationDataResult<CalendarTaskAttachmentDto>(true, new CalendarTaskAttachmentDto
                {
                    Id = arpFile.Id,
                    OriginalFileName = arpFile.OriginalFileName,
                    MimeType = arpFile.MimeType,
                    SizeBytes = arpFile.SizeBytes,
                    DownloadUrl = $"/api/backend-configuration-pn/calendar/tasks/{taskId}/files/{arpFile.Id}"
                });
            }
            finally
            {
                // Belt-and-braces: ensure the intermediate (ticks/guid-named)
                // staging file is gone regardless of which code path ran.
                // The canonical (checksum-named) file is the one we keep.
                try
                {
                    if (System.IO.File.Exists(intermediatePath))
                    {
                        System.IO.File.Delete(intermediatePath);
                    }
                }
                catch
                {
                    // Cleanup is best-effort — we don't want a stale-handle
                    // exception masking the original outcome.
                }
            }
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.UploadFile: {Message}", e.Message);
            return new OperationDataResult<CalendarTaskAttachmentDto>(false,
                $"{localizationService.GetString("ErrorWhileUploadingAttachment")}: {e.Message}");
        }
    }

    public async Task<OperationDataResult<List<CalendarTaskAttachmentDto>>> ListFiles(int taskId)
    {
        try
        {
            var files = await backendConfigurationPnDbContext.AreaRulePlanningFiles
                .Where(x => x.AreaRulePlanningId == taskId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(x => x.Id)
                .Select(x => new CalendarTaskAttachmentDto
                {
                    Id = x.Id,
                    OriginalFileName = x.OriginalFileName ?? string.Empty,
                    MimeType = x.MimeType ?? string.Empty,
                    SizeBytes = x.SizeBytes,
                    DownloadUrl = $"/api/backend-configuration-pn/calendar/tasks/{taskId}/files/{x.Id}",
                    DriveFileId = x.DriveFileId,
                    DriveModifiedTime = x.DriveModifiedTime,
                    // PR-8: same proxy as MapAttachments — DriveModifiedTime
                    // is what the change-processor bumps on every accepted
                    // refetch, so it doubles as "last refreshed at" for the UI.
                    LastRefreshedAt = x.DriveFileId != null ? x.DriveModifiedTime : null,
                    DriveRevoked = x.DriveFileId != null
                        && x.GoogleOAuthToken != null
                        && x.GoogleOAuthToken.RevokedAt != null
                })
                .ToListAsync();
            return new OperationDataResult<List<CalendarTaskAttachmentDto>>(true, files);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.ListFiles: {Message}", e.Message);
            return new OperationDataResult<List<CalendarTaskAttachmentDto>>(false,
                $"{localizationService.GetString("ErrorWhileListingAttachments")}: {e.Message}");
        }
    }

    public async Task<CalendarFileDownload?> DownloadFile(int taskId, int fileId)
    {
        try
        {
            var arpFile = await backendConfigurationPnDbContext.AreaRulePlanningFiles
                .Where(x => x.Id == fileId)
                .Where(x => x.AreaRulePlanningId == taskId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();
            if (arpFile == null) return null;

            var core = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();

            var uploadedData = await sdkDbContext.UploadedDatas
                .Where(x => x.Id == arpFile.UploadedDataId)
                .FirstOrDefaultAsync();
            if (uploadedData == null) return null;

            // Determine S3-vs-local through the SAME mechanism the SDK itself
            // uses for PutFileToStorageSystem (Core.GetSdkSetting). This way
            // the read path can never disagree with the write path: if the
            // SDK persisted to S3, we read from S3; if the SDK no-op'd, we
            // read the canonical local file that UploadFile retained at
            // FileLocation.
            var s3Setting = await core.GetSdkSetting(Settings.s3Enabled).ConfigureAwait(false);
            var s3Enabled = string.Equals(s3Setting, "true", StringComparison.OrdinalIgnoreCase);

            Stream content;
            if (s3Enabled)
            {
                var s3Response = await core.GetFileFromS3Storage(uploadedData.FileName);
                content = s3Response.ResponseStream;
            }
            else
            {
                if (!System.IO.File.Exists(uploadedData.FileLocation))
                {
                    return null;
                }
                content = new FileStream(uploadedData.FileLocation, FileMode.Open, FileAccess.Read);
            }

            return new CalendarFileDownload
            {
                Content = content,
                MimeType = string.IsNullOrEmpty(arpFile.MimeType) ? "application/octet-stream" : arpFile.MimeType,
                FileName = arpFile.OriginalFileName ?? string.Empty
            };
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.DownloadFile: {Message}", e.Message);
            return null;
        }
    }

    public async Task<OperationResult> DeleteFile(int taskId, int fileId)
    {
        try
        {
            var arpFile = await backendConfigurationPnDbContext.AreaRulePlanningFiles
                .Where(x => x.Id == fileId)
                .Where(x => x.AreaRulePlanningId == taskId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();
            if (arpFile == null)
            {
                return new OperationResult(false, localizationService.GetString("FileNotFound"));
            }

            arpFile.UpdatedByUserId = userService.UserId;
            // Soft-delete the join row; intentionally do NOT delete the SDK
            // UploadedData so the audit chain to the original blob survives.
            await arpFile.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);

            return new OperationResult(true);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.DeleteFile: {Message}", e.Message);
            return new OperationResult(false,
                $"{localizationService.GetString("ErrorWhileDeletingAttachment")}: {e.Message}");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Implementation mirrors the compliance branch of
    /// <see cref="GetTasksForWeek"/> (lines 514-583) AND the angular
    /// <c>BackendConfigurationTaskTrackerHelper.Index</c> path
    /// (Infrastructure/Helpers/BackendConfigurationTaskTrackerHelper.cs:46-351),
    /// but without a deadline window — every non-removed compliance under
    /// the property is returned. The SDK Case is loaded in one batched IN
    /// query so we can populate <see cref="CalendarTaskResponseModel.Completed"/>
    /// (<c>Case.Status == 100</c>) and
    /// <see cref="CalendarTaskResponseModel.TaskIsExpired"/>
    /// (<c>(Case.WorkflowState=Removed AND Status=77) OR
    /// (compliance.Deadline &lt; UtcNow AND Status != 100)</c>).
    /// Expired, uncompleted rows of a task with <c>ComplianceEnabled = false</c> are left
    /// out (#1325, <see cref="HiddenOverdueRule"/>).
    /// </remarks>
    public Task<OperationDataResult<List<CalendarTaskResponseModel>>> GetTaskTrackerList(
        int propertyId, int? sdkSiteIdForFilter, int? languageId = null) =>
        TaskTrackerListAsync(propertyId, sdkSiteIdForFilter, languageId, bySite: null);

    /// <inheritdoc />
    public async Task<OperationDataResult<Dictionary<int, List<CalendarTaskResponseModel>>>> GetTaskTrackerListsBySite(
        int propertyId, IReadOnlyCollection<int> sdkSiteIds, int? languageId)
    {
        var bySite = sdkSiteIds.Distinct().ToDictionary(site => site, _ => new List<CalendarTaskResponseModel>());
        var result = await TaskTrackerListAsync(propertyId, null, languageId, bySite).ConfigureAwait(false);
        return result.Success
            ? new OperationDataResult<Dictionary<int, List<CalendarTaskResponseModel>>>(true, bySite)
            : new OperationDataResult<Dictionary<int, List<CalendarTaskResponseModel>>>(false, result.Message);
    }

    /// <summary>
    /// The body of <see cref="GetTaskTrackerList"/>. With <paramref name="bySite"/> (and no
    /// <paramref name="sdkSiteIdForFilter"/>) every row is also added to the list of each site
    /// key it passes the per-row Worker filter for, exactly as a call filtered on that site
    /// would keep it.
    /// </summary>
    private async Task<OperationDataResult<List<CalendarTaskResponseModel>>> TaskTrackerListAsync(
        int propertyId, int? sdkSiteIdForFilter, int? languageId,
        Dictionary<int, List<CalendarTaskResponseModel>>? bySite)
    {
        try
        {
            // gRPC mobile-worker path passes the worker's Site.LanguageId; web
            // passes null and keeps the current-user language.
            var userLanguageId = languageId ?? (await userService.GetCurrentUserLanguage()).Id;
            var dateTimeNow = UtcNow();
            var result = new List<CalendarTaskResponseModel>();

            // Default board for missing-board fallback (parity with GetTasksForWeek line 53-59).
            var defaultBoard = await backendConfigurationPnDbContext.CalendarBoards
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.PropertyId == propertyId)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync();
            var defaultBoardId = defaultBoard?.Id;

            // Full-scope compliance load — no deadline window, property scoped.
            // Mirrors BackendConfigurationTaskTrackerHelper.cs:59-65 + 67-76.
            // WorkflowState NULL is treated as "not removed" to match the
            // ActionableOnly branch convention applied to other mobile-worker
            // queries on this service.
            var compliances = await backendConfigurationPnDbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.PropertyId == propertyId)
                .OrderBy(x => x.Deadline)
                .ToListAsync();

            if (compliances.Count == 0)
            {
                return new OperationDataResult<List<CalendarTaskResponseModel>>(true, result);
            }

            // Batch-fetch the SDK Cases backing those compliances so we can
            // derive Completed + TaskIsExpired without an N+1 round-trip.
            var sdkCaseIds = compliances
                .Select(c => c.MicrotingSdkCaseId)
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContextLocal = sdkCore.DbContextHelper.GetDbContext();
            var sdkCasesById = await sdkDbContextLocal.Cases
                .Where(c => sdkCaseIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id);

            var planningIds = compliances.Select(x => x.PlanningId).Distinct().ToList();

            // Batch-load AreaRulePlannings (mirrors GetTasksForWeek lines 480-488).
            var complianceArps = await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => planningIds.Contains(x.ItemPlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Include(x => x.AreaRule)
                    .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRulePlanningFiles)
                .ToListAsync();
            var complianceArpDict = complianceArps.ToDictionary(x => x.ItemPlanningId);

            var complianceArpIds = complianceArps.Select(x => x.Id).ToList();

            // Load CalendarOccurrenceExceptions for the compliance ARPs so that
            // single-occurrence deletes (scope="this" via DeleteOccurrence) AND
            // scope="this" moves (NewDate override) are both honoured here,
            // mirroring GetTasksForWeek lines 335-348 + 805-823.
            // Last-wins on duplicate OriginalDate per ARP: nothing enforces a
            // unique (AreaRulePlanningId, OriginalDate) at the DB level, and the
            // move/delete write paths key by OriginalDate best-effort, so two
            // non-Removed exceptions can collide. A plain ToDictionary would throw
            // here; the inner GroupBy + last-wins mirrors the indexer-assignment
            // top-up in GetTasksForWeek (lines 717-725).
            var occExceptionsByArpId = (await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
                    .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync())
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionary(
                    g => g.Key,
                    g => g.GroupBy(x => x.OriginalDate.Date)
                        .ToDictionary(inner => inner.Key, inner => inner.Last()));

            var complianceCalConfigs = await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToDictionaryAsync(x => x.AreaRulePlanningId);

            // Raw worker-tag links per compliance ARP so models round-trip them.
            var complianceWorkerTagIdsByArpId = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(x => x.TagId).ToList());

            // #1236 — live members for every distinct worker tag, resolved for the whole
            // list in one batched round trip rather than inside the row loop below.
            // Property scope (#1256): expanded against each event's own property — the
            // members the team actually deploys the event to.
            var complianceArpPropertyIdById = complianceArps.ToDictionary(x => x.Id, x => x.PropertyId);
            var memberSiteIdsByPropertyAndTag = await workerTagMembershipService
                .GetLiveMemberSiteIdsByPropertyAndTagAsync(complianceWorkerTagIdsByArpId
                    .Where(x => complianceArpPropertyIdById.ContainsKey(x.Key))
                    .SelectMany(x => x.Value.Select(tagId => (complianceArpPropertyIdById[x.Key], tagId)))
                    .Distinct()
                    .ToList())
                .ConfigureAwait(false);

            var complianceArpTags = await backendConfigurationPnDbContext.AreaRulePlanningTags
                .Where(x => complianceArpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync();

            var complianceTagItemIds = complianceArpTags.Select(x => x.ItemPlanningTagId).Distinct().ToList();
            var compliancePlanningTagNames = await itemsPlanningPnDbContext.PlanningTags
                .Where(x => complianceTagItemIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name);

            var compliancePlanningsDict = await itemsPlanningPnDbContext.Plannings
                .Where(x => planningIds.Contains(x.Id))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToDictionaryAsync(x => x.Id);

            // PlanningSite ↔ Site mapping for the per-row Worker filter.
            // Parity with BackendConfigurationTaskTrackerHelper's planningSiteIds read.
            var planningSiteIdsByPlanning = await itemsPlanningPnDbContext.PlanningSites
                .Where(x => planningIds.Contains(x.PlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .GroupBy(x => x.PlanningId)
                .ToDictionaryAsync(g => g.Key, g => g.Select(p => p.SiteId).Distinct().ToList());

            // #1231 — the worker tags the filtered site is a live member of, resolved
            // once for the whole list rather than per row. Empty when no site filter is
            // in play (admin-style callers), which leaves the loop's filter untouched.
            // Property scope (#1256): only the teams the site is in while linked to this
            // property — a team never deploys this property's events to a site on
            // another property, so it must not list them for that site either.
            HashSet<int> effectiveWorkerTagIds = sdkSiteIdForFilter.HasValue
                ? await workerTagMembershipService
                    .GetTagIdsForSitesOnPropertyAsync([sdkSiteIdForFilter.Value], propertyId)
                    .ConfigureAwait(false)
                : [];

            // Split by site: the members of (propertyId, T) are the reverse of GetTagIdsForSitesOnPropertyAsync.
            var teamMembersOnProperty = bySite is { Count: > 0 }
                ? await workerTagMembershipService
                    .GetLiveMemberSiteIdsByPropertyAndTagAsync(complianceWorkerTagIdsByArpId.Values
                        .SelectMany(tagIds => tagIds).Distinct().Select(tagId => (propertyId, tagId)).ToList())
                    .ConfigureAwait(false)
                : new Dictionary<(int PropertyId, int TagId), HashSet<int>>();

            foreach (var compliance in compliances)
            {
                complianceArpDict.TryGetValue(compliance.PlanningId, out var arp);
                if (arp == null) continue;

                // Honour scope=this moves and deletes, mirroring GetTasksForWeek lines 805-823.
                occExceptionsByArpId.TryGetValue(arp.Id, out var arpExceptions);
                CalendarOccurrenceException? occException = null;
                // The round's exception is keyed on its original date (field frequency); else its Deadline.
                arpExceptions?.TryGetValue((compliance.OriginalDate ?? compliance.Deadline).Date, out occException);

                // Skip single-occurrence-deleted events, mirroring GetTasksForWeek line 813.
                if (occException?.IsDeleted == true)
                {
                    continue;
                }

                // Use NewDate if the occurrence was moved (scope=this), so the task
                // appears on its new date rather than the original compliance.Deadline.
                var effectiveDate = occException?.NewDate?.Date ?? compliance.Deadline.Date;

                complianceCalConfigs.TryGetValue(arp.Id, out var calConfig);

                if (!compliancePlanningsDict.TryGetValue(compliance.PlanningId, out var planning))
                {
                    // Mirrors TaskTrackerHelper.cs:142-145 — orphan compliance, skip.
                    continue;
                }

                // Per-row Worker filter (parity with TaskTrackerHelper.cs's WorkerIds
                // filter, collapsed to a single sdk-site check because the mobile worker
                // call passes exactly one site id; null disables the filter for
                // admin-style callers).
                //
                // #1231 — the explicit site match is unchanged; a worker-tag ("team")
                // match is OR'd beside it, exactly as ShouldIncludeTask does on the week
                // view. complianceWorkerTagIdsByArpId is already loaded above for the
                // response's WorkerTagIds field, so the tag half costs no extra query.
                if (sdkSiteIdForFilter.HasValue)
                {
                    var siteMatch =
                        planningSiteIdsByPlanning.TryGetValue(compliance.PlanningId, out var planningSiteIds)
                        && planningSiteIds.Contains(sdkSiteIdForFilter.Value);

                    var workerTagMatch =
                        effectiveWorkerTagIds.Count > 0
                        && complianceWorkerTagIdsByArpId.TryGetValue(arp.Id, out var arpWorkerTagIds)
                        && arpWorkerTagIds.Any(effectiveWorkerTagIds.Contains);

                    if (!siteMatch && !workerTagMatch)
                    {
                        continue;
                    }
                }

                List<int>? matchedSites = null;
                if (bySite != null)
                {
                    planningSiteIdsByPlanning.TryGetValue(compliance.PlanningId, out var rowPlanningSiteIds);
                    var rowTagIds = complianceWorkerTagIdsByArpId.GetValueOrDefault(arp.Id);
                    matchedSites = bySite.Keys
                        .Where(site => rowPlanningSiteIds?.Contains(site) == true
                                       || rowTagIds?.Any(tagId =>
                                           teamMembersOnProperty.TryGetValue((propertyId, tagId), out var members)
                                           && members.Contains(site)) == true)
                        .ToList();
                    if (matchedSites.Count == 0)
                    {
                        continue;
                    }
                }

                var title = ResolveTaskTitle(arp?.AreaRule?.AreaRuleTranslations, userLanguageId, compliance.ItemName);

                // Description in the caller/worker language (same selection as the
                // title and as GetTasksForWeek): caller language, else first
                // translation, else the single planning description.
                var descriptionHtml = planning.Description;
                if (arp?.AreaRule?.AreaRuleTranslations != null)
                {
                    descriptionHtml = arp.AreaRule.AreaRuleTranslations
                        .Where(t => t.LanguageId == userLanguageId)
                        .Select(t => t.Description)
                        .FirstOrDefault()
                        ?? arp.AreaRule.AreaRuleTranslations.Select(t => t.Description).FirstOrDefault()
                        ?? planning.Description;
                }

                var tags = arp != null
                    ? complianceArpTags
                        .Where(x => x.AreaRulePlanningId == arp.Id)
                        .Select(x => compliancePlanningTagNames.TryGetValue(x.ItemPlanningTagId, out var name) ? name : null)
                        .Where(x => x != null)
                        .OrderBy(n => n, TagNameComparer.Danish)
                        .ToList()
                    : [];

                var compIsAllDay = ComputeIsAllDay(arp, calConfig);

                // Per-row Completed + TaskIsExpired derivation. Predicate
                // matches the spec: completed = Case.Status==100;
                // task_is_expired = (Case.WorkflowState=Removed AND
                // Status=77) OR (effectiveDate < UtcNow.Date AND
                // Status != 100). Uses effectiveDate so a moved occurrence is
                // judged against its new date, not the original deadline.
                // Recurrence-only or missing-Case rows fall back to the
                // deadline-only check (no Status to consult, so they are
                // treated as not-completed).
                var sdkCase = compliance.MicrotingSdkCaseId > 0
                    ? sdkCasesById.GetValueOrDefault(compliance.MicrotingSdkCaseId)
                    : null;
                bool completed = sdkCase?.Status == 100;
                var taskIsExpired = ComputeTaskIsExpired(sdkCase, effectiveDate, dateTimeNow);

                // #1325 — the app's "Forfaldne opgaver" banner is built from these rows.
                // One live ARP per planning here (the ToDictionary above), so its flag is
                // the planning's.
                if (HiddenOverdueRule.IsHiddenOverdue(arp.ComplianceEnabled, taskIsExpired, completed))
                {
                    continue;
                }

                var rowWorkerTagIds = arp != null
                    ? complianceWorkerTagIdsByArpId.GetValueOrDefault(arp.Id, new List<int>())
                    : new List<int>();
                var rowTeamAssigneeIds = new List<int>();
                var seenRowTeamAssigneeIds = new HashSet<int>();
                foreach (var workerTagId in rowWorkerTagIds)
                {
                    if (arp == null
                        || !memberSiteIdsByPropertyAndTag.TryGetValue((arp.PropertyId, workerTagId), out var memberSiteIds)) continue;
                    foreach (var memberSiteId in memberSiteIds)
                    {
                        if (seenRowTeamAssigneeIds.Add(memberSiteId))
                        {
                            rowTeamAssigneeIds.Add(memberSiteId);
                        }
                    }
                }

                var model = new CalendarTaskResponseModel
                {
                    Id = arp?.Id ?? 0,
                    Title = title,
                    StartHour = compIsAllDay ? 0 : calConfig?.StartHour ?? 9.0,
                    Duration = compIsAllDay ? 0 : calConfig?.Duration ?? 1.0,
                    TaskDate = effectiveDate.ToString("yyyy-MM-dd"),
                    Tags = tags,
                    AssigneeIds = arp?.PlanningSites?
                        .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(ps => (int)ps.SiteId)
                        .ToList() ?? [],
                    BoardId = calConfig?.BoardId ?? defaultBoardId,
                    Color = calConfig?.Color,
                    RepeatType = arp?.RepeatType ?? 0,
                    RepeatEvery = arp?.RepeatEvery ?? 1,
                    RepeatEndMode = arp?.RepeatEndMode,
                    RepeatOccurrences = arp?.RepeatOccurrences,
                    RepeatUntilDate = NormalizeRepeatUntilDate(arp?.RepeatUntilDate),
                    DayOfWeek = arp?.DayOfWeek,
                    DayOfMonth = arp?.DayOfMonth,
                    RepeatOrdinalWeek = arp?.RepeatOrdinalWeek,
                    RepeatWeekdaysCsv = arp?.RepeatWeekdaysCsv,
                    Completed = completed,
                    Status = arp?.Status ?? false,
                    ComplianceEnabled = arp?.ComplianceEnabled ?? false,
                    PropertyId = compliance.PropertyId,
                    ComplianceId = compliance.Id,
                    IsFromCompliance = true,
                    Deadline = compliance.Deadline,
                    NextExecutionTime = planning.NextExecutionTime,
                    PlanningId = compliance.PlanningId,
                    IsAllDay = compIsAllDay,
                    EformId = arp?.AreaRule?.EformId,
                    SdkCaseId = compliance.MicrotingSdkCaseId,
                    ItemPlanningTagId = arp?.ItemPlanningTagId,
                    DescriptionHtml = descriptionHtml,
                    Attachments = MapAttachments(arp),
                    TaskIsExpired = taskIsExpired,
                    WorkerTagIds = rowWorkerTagIds,
                    // #1236 — the team half of the assignment, beside AssigneeIds.
                    TeamAssigneeIds = rowTeamAssigneeIds
                };

                result.Add(model);
                foreach (var site in matchedSites ?? []) bySite![site].Add(model);
            }

            return new OperationDataResult<List<CalendarTaskResponseModel>>(true, result);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationCalendarService.GetTaskTrackerList: {Message}", e.Message);
            return new OperationDataResult<List<CalendarTaskResponseModel>>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    /// <summary>
    /// Resolves a calendar task title with a robust, cross-language fallback chain:
    /// 1) the user-language translation with a non-empty name,
    /// 2) any translation with a non-empty name (cross-language fallback),
    /// 3) the caller-supplied final fallback (e.g. compliance.ItemName), else "".
    /// Uses string.IsNullOrWhiteSpace (NOT ??) so empty-string names also fall through.
    /// </summary>
    internal static string ResolveTaskTitle(
        IEnumerable<AreaRuleTranslation> translations, int userLanguageId, string finalFallback)
    {
        var list = translations?.ToList() ?? new List<AreaRuleTranslation>();
        // 1) user-language, non-empty name
        var byLang = list.FirstOrDefault(t => t.LanguageId == userLanguageId
                                              && !string.IsNullOrWhiteSpace(t.Name))?.Name;
        if (!string.IsNullOrWhiteSpace(byLang)) return byLang!;
        // 2) any translation with a non-empty name (cross-language fallback)
        var any = list.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name))?.Name;
        if (!string.IsNullOrWhiteSpace(any)) return any!;
        // 3) caller-supplied fallback (e.g. compliance.ItemName), else empty
        return string.IsNullOrWhiteSpace(finalFallback) ? "" : finalFallback!;
    }
}
