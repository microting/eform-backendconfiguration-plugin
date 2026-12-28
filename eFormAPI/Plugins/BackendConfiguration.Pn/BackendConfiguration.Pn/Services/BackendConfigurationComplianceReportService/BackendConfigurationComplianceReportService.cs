using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceCleanup;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using Sentry;
using CalendarService =
    BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;
using SdkDbContext = Microting.eForm.Infrastructure.MicrotingDbContext;
using Planning = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;

/// <summary>
/// Read model behind the standalone Compliance page (#1160 / #1161).
///
/// This is the former <c>BackendConfigurationCalendarService.GetComplianceReport</c>,
/// restructured into five phases so that paging, sorting and per-row enrichment
/// have somewhere to live:
///
///   A — SQL in the BC context: date window, the soft-removed rule, removed properties
///       (#1531), PropertyId, TagIds and SiteIds. Projected, not materialised as
///       entities. Completed logs done in the window but dated outside it join by SDK
///       case id (#1370).
///       Completions of "no repeat" tasks, which have no Compliance row at all, are
///       read from items-planning PlanningCases (#5467, Detaljer and Rapport only).
///   B — one SQL query in the SDK context: the backing cases for the candidates.
///   C — in memory: occurrence-exception delete/move, effective board + BoardIds,
///       and the status filter.
///   P — in memory, Detaljer only (#1332): the planned occurrences after today that
///       no Compliance row backs yet. <c>Total</c> is the count at the END of this phase.
///   D — sort, then Skip/Take.
///   E — enrich the RETURNED PAGE only: titles, tag names, worker names, board
///       and property names.
///
/// Phase E is the performance point of the exercise: all of that enrichment used
/// to run over the entire match set.
///
/// <see cref="CalendarService.ResolveTaskTitle"/> and
/// <see cref="CalendarService.ComputeIsAllDay"/> are CALLED, never copied — they
/// are shared with GetTasksForWeek and a copy would drift (see #1160).
/// </summary>
public class BackendConfigurationComplianceReportService(
    IBackendConfigurationLocalizationService localizationService,
    IUserService userService,
    BackendConfigurationPnDbContext backendConfigurationPnDbContext,
    IEFormCoreService coreHelper,
    ItemsPlanningPnDbContext itemsPlanningPnDbContext,
    ILogger<BackendConfigurationComplianceReportService> logger,
    // #1232 — the employee filter and the worker column both have to see worker-tag
    // ("team") assignment, not only explicit PlanningSites rows. This is the single
    // owner of the membership rule, shared with the calendar week view and the task
    // tracker. Required rather than optional: an optional one would make the tag
    // expansion opt-in per caller and let a fixture that omitted it pass vacuously.
    WorkerTagMembership.IWorkerTagMembershipService workerTagMembershipService,
    // Optional so fixtures that build this class directly need not supply it; DI always does.
    IPastOccurrenceCatchUpService? pastOccurrenceCatchUpService = null)
    : IBackendConfigurationComplianceReportService, IControlRoundReader
{
    /// <inheritdoc />
    Task<IReadOnlyList<Infrastructure.Models.ComplianceStatus.ControlRound>> IControlRoundReader.ReadControlRoundsAsync(
        IReadOnlyCollection<int> planningIds, IReadOnlyCollection<int> propertyIds, DateTime from, DateTime to, DateTime today,
        CancellationToken ct) =>
        ReadControlRoundsAsync(planningIds, propertyIds, from, to, today, ct);

    /// <summary>
    /// Hard ceiling on the number of rows one call may return. It mainly bites on
    /// the unpaged path (<c>PageSize &lt;= 0</c>), which #1167/#1169 need; the
    /// cap is applied silently and logged, rather than thrown, so an export of a
    /// too-wide filter degrades instead of failing.
    /// </summary>
    public const int MaxRowsReturned = 5000;

    /// <summary>
    /// Clock seam (#1332), the same shape as <c>BackendConfigurationCalendarService.UtcNow</c>:
    /// instance-level so a test can pin "now" around Copenhagen midnight without
    /// affecting fixtures running in parallel.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// The inclusive end-of-day boundary of the report window's last day. The last day
    /// of the calendar (9999-12-31) has no "next day" to step back from, so it maps to
    /// <see cref="DateTime.MaxValue"/> instead of overflowing — a hand-edited or
    /// open-ended period must not fail the report.
    /// </summary>
    internal static DateTime EndOfDay(DateTime date) =>
        date.Date == DateTime.MaxValue.Date ? DateTime.MaxValue : date.Date.AddDays(1).AddTicks(-1);

    /// <inheritdoc />
    public async Task<OperationDataResult<ComplianceReportPagedModel>> Index(
        ComplianceReportRequestModel requestModel)
    {
        try
        {
            await CatchUpPastOccurrencesAsync(requestModel.PropertyId is { } p ? [p] : null);
            var userLanguageId = (await userService.GetCurrentUserLanguage()).Id;
            var dateFrom = requestModel.DateFrom.Date;
            var dateTo = EndOfDay(requestModel.DateTo);
            // One read of the clock for the whole request, as the Copenhagen date —
            // the same "today" Overview uses (#1374), so the #1325 hidden-overdue rule
            // agrees between Detaljer and Oversigt across midnight.
            var today = ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            // NOTE: this context stays alive for the whole method — phase E reads
            // Sites from it. Disposing it right after BuildCandidateSet (which
            // owns phase B) would blow up only on the code path where a page
            // actually has assigned workers.
            await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            // ==========================================================
            // Phases A, B and C — SHARED with Overview (#1162).
            // ==========================================================
            var candidateSet = await BuildCandidateSet(
                new CandidateFilter
                {
                    PropertyId = requestModel.PropertyId,
                    BoardIds = requestModel.BoardIds,
                    TagIds = requestModel.TagIds,
                    SiteIds = requestModel.SiteIds,
                    DateFrom = dateFrom,
                    DateTo = dateTo,
                    Status = requestModel.Status,
                    ComputeDisplayFields = true,
                    // #1332 — Detaljer (and its export) opt in to the planned,
                    // not-yet-deployed occurrences after today. Index is the ONLY
                    // caller that may set this; see CandidateFilter.IncludeProjected.
                    IncludeProjected = requestModel.IncludeProjected,
                    // #5467 — Detaljer lists the completions of "no repeat" tasks.
                    IncludeOnDemandCompletions = true,
                    Today = today,
                    ProjectionToday = today
                },
                sdkDbContext);

            var matched = candidateSet.MatchedRows;
            var boardNamesById = candidateSet.BoardNamesById;

            // Total is the count AFTER the exception delete, the NewDate range
            // re-check, the board filter and the status filter — never a
            // CountAsync() at the end of phase A, which would over-count by every
            // row those four drop.
            var total = matched.Count;

            // ==========================================================
            // Phase D — sort, then page.
            // ==========================================================
            var sortKey = NormaliseSortKey(requestModel.Sort);

            // A sort on a DISPLAY column needs that one column for the whole match
            // set: a set cannot be ordered by a value computed for only one page
            // of it. So the sort resolves exactly the requested column over the
            // matched rows and nothing else — the rest of the enrichment still
            // runs page-only in phase E. taskDate/completed/doneAt need nothing.
            Dictionary<int, AreaRulePlanning> arpDetailsById = null;
            Dictionary<int, string> propertyNamesById = null;

            switch (sortKey)
            {
                case SortKeys.Title:
                    arpDetailsById = await LoadArpDetails(matched);
                    ApplyTitles(matched, arpDetailsById, userLanguageId);
                    break;
                case SortKeys.PropertyName:
                    propertyNamesById = await LoadPropertyNames(matched);
                    ApplyPropertyNames(matched, propertyNamesById);
                    break;
                case SortKeys.BoardName:
                    // Board names are already in memory (one row per board).
                    ApplyBoardNames(matched, boardNamesById);
                    break;
            }

            var sorted = Sort(matched, sortKey, requestModel.IsSortDsc);

            List<MatchedRow> page;
            if (requestModel.PageSize <= 0)
            {
                // Unpaged: #1167 groups the whole filtered set, #1169 exports it.
                if (sorted.Count > MaxRowsReturned)
                {
                    page = CapRows(sorted, out var plannedDropped, out var realDropped);
                    logger.LogWarning(
                        "BackendConfigurationComplianceReportService.Index: unpaged request matched {Total} rows, "
                        + "truncated to the {Cap}-row cap ({PlannedDropped} planned and {RealDropped} deployed "
                        + "rows dropped). Filters: propertyId={PropertyId}, status={Status}, "
                        + "dateFrom={DateFrom:yyyy-MM-dd}, dateTo={DateTo:yyyy-MM-dd}",
                        sorted.Count, MaxRowsReturned, plannedDropped, realDropped, requestModel.PropertyId,
                        requestModel.Status, dateFrom, dateTo);
                }
                else
                {
                    page = sorted;
                }
            }
            else
            {
                var take = Math.Min(requestModel.PageSize, MaxRowsReturned);
                if (take < requestModel.PageSize)
                {
                    logger.LogWarning(
                        "BackendConfigurationComplianceReportService.Index: PageSize {PageSize} exceeds the "
                        + "{Cap}-row cap and was clamped.", requestModel.PageSize, MaxRowsReturned);
                }

                // Skip is computed from the EFFECTIVE page size (take), not the
                // requested one: when PageSize is clamped to the cap, a skip based
                // on the requested size would leave the rows between the two sizes
                // unreachable from every PageIndex while Total still claims they
                // exist. Paging from `take` keeps the pages contiguous.
                // long arithmetic: PageIndex * page size can overflow int when a
                // caller sends a large page size with a non-zero index.
                var skip = (long)Math.Max(0, requestModel.PageIndex) * take;
                page = skip >= sorted.Count
                    ? new List<MatchedRow>()
                    : sorted.Skip((int)skip).Take(take).ToList();
            }

            // ==========================================================
            // Phase E — enrich the RETURNED PAGE only.
            // ==========================================================
            arpDetailsById ??= await LoadArpDetails(page);
            propertyNamesById ??= await LoadPropertyNames(page);

            var pageArpIds = page
                .Where(r => r.Arp != null)
                .Select(r => r.Arp.Id)
                .Distinct()
                .ToList();

            var arpTags = new List<AreaRulePlanningTag>();
            if (pageArpIds.Count > 0)
            {
                arpTags = await backendConfigurationPnDbContext.AreaRulePlanningTags
                    .Where(x => pageArpIds.Contains(x.AreaRulePlanningId))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync();
            }
            var tagIdsByArpId = arpTags
                .GroupBy(x => x.AreaRulePlanningId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ItemPlanningTagId).ToList());

            // The only cross-database hop left, and it is page-sized: tag ids live
            // in the BC database, tag NAMES in the items-planning one.
            var tagItemIds = arpTags.Select(x => x.ItemPlanningTagId).Distinct().ToList();
            var planningTagNames = tagItemIds.Count > 0
                ? await itemsPlanningPnDbContext.PlanningTags
                    .Where(x => tagItemIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.Name)
                : new Dictionary<int, string>();

            var siteSetsByArpId = await ResolveWorkerSiteIdsByArpId(pageArpIds, arpDetailsById);

            var siteIdsNeeded = siteSetsByArpId.Values.SelectMany(x => x.AllSiteIds).Distinct().ToList();
            var siteNamesById = siteIdsNeeded.Count > 0
                ? await sdkDbContext.Sites
                    .Where(s => siteIdsNeeded.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, s => s.Name)
                : new Dictionary<int, string>();

            var completerNames = await LoadCompleterNames(page, sdkDbContext);

            ApplyTitles(page, arpDetailsById, userLanguageId);
            ApplyPropertyNames(page, propertyNamesById);
            ApplyBoardNames(page, boardNamesById);

            var entities = new List<ComplianceReportRowModel>(page.Count);
            foreach (var row in page)
            {
                var rowTagIds = row.Arp != null
                    ? tagIdsByArpId.GetValueOrDefault(row.Arp.Id, new List<int>())
                    : new List<int>();
                var rowSiteSets = row.Arp != null
                    ? siteSetsByArpId.GetValueOrDefault(row.Arp.Id, WorkerSiteSets.Empty)
                    : WorkerSiteSets.Empty;
                var rowSiteIds = rowSiteSets.AllSiteIds;
                var arpDetail = row.Arp != null ? arpDetailsById.GetValueOrDefault(row.Arp.Id) : null;

                entities.Add(new ComplianceReportRowModel
                {
                    ComplianceId = row.Candidate.ComplianceId,
                    TaskDate = row.EffectiveTaskDate.ToString("yyyy-MM-dd"),
                    StartHour = row.StartHour,
                    Duration = row.Duration,
                    IsAllDay = row.IsAllDay,
                    Title = row.Title,
                    PropertyId = row.Candidate.PropertyId,
                    PropertyName = row.PropertyName ?? string.Empty,
                    BoardId = row.EffectiveBoardId == 0 ? null : row.EffectiveBoardId,
                    BoardName = row.BoardName ?? string.Empty,
                    Tags = rowTagIds
                        .Select(id => planningTagNames.GetValueOrDefault(id))
                        .Where(n => n != null)
                        .OrderBy(n => n, TagNameComparer.Danish)
                        .ToList(),
                    // #1333: a completed row names the ONE worker who did it; an open
                    // row names who it is assigned to.
                    WorkerNames = row.Completed
                        ? CompleterNameOf(row, completerNames)
                        : rowSiteIds
                            .Select(id => siteNamesById.GetValueOrDefault(id, string.Empty))
                            .Where(n => !string.IsNullOrEmpty(n))
                            .ToList(),
                    // DELIBERATELY the NARROW set — the ARP's own non-removed
                    // PlanningSites — while WorkerNames just above, on an OPEN row, is the
                    // WIDENED one (PlanningSites plus live worker-tag members, #1232). Do not
                    // "fix" the inconsistency by feeding it rowSiteIds: this field is
                    // not display-only. The frontend's compliance-details view passes
                    // it to the complete-event modal as assigneeIds, and the modal
                    // pre-selects the completing worker when it holds exactly one id.
                    // Widening it would auto-select a lone team member as the person
                    // who completed the case, which #1236 decided against.
                    WorkerSiteIds = rowSiteSets.PlanningSiteIds.ToList(),
                    // The team half of the same assignment, carried separately (#1236).
                    // The modal groups its dropdown on WorkerSiteIds ∪ TeamAssigneeIds,
                    // so a team's members appear under "assigned to this event" without
                    // reaching the pre-select above. The calendar grid feeds that modal
                    // the same two-field split (CalendarTaskResponseModel.AssigneeIds +
                    // TeamAssigneeIds), so the two views agree about who is assigned.
                    TeamAssigneeIds = rowSiteSets.TeamSiteIds.ToList(),
                    Completed = row.Completed,
                    DoneAt = row.DoneAt,
                    SdkCaseId = row.Candidate.MicrotingSdkCaseId,
                    EformId = arpDetail?.AreaRule?.EformId,
                    PlanningId = row.Candidate.PlanningId,
                    AreaRulePlanningId = row.Arp?.Id,
                    // The template ACTUALLY answered, from the SDK case — not
                    // AreaRule.EformId (current configuration) and not
                    // Compliance.MicrotingSdkeFormId. See #1160 finding 1.
                    CheckListId = row.SdkCase?.CheckListId,
                    IsProjected = row.IsProjected,
                    IsOnDemand = row.Candidate.IsOnDemand
                });
            }

            return new OperationDataResult<ComplianceReportPagedModel>(true, new ComplianceReportPagedModel
            {
                Total = total,
                Entities = entities
            });
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationComplianceReportService.Index: {Message}", e.Message);
            return new OperationDataResult<ComplianceReportPagedModel>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    // ==================================================================
    // Phases A, B and C — the SHARED candidate-set builder (#1162 §5).
    //
    // Everything here used to be inline in Index. It is EXTRACTED, not copied:
    // Index and Overview run byte-identical filtering, so a percentage in
    // Oversigt can never disagree with the row count in Detaljer for the same
    // filters. The only knobs are on CandidateFilter — status behaviour and
    // whether the occurrence display fields are computed.
    // ==================================================================

    /// <summary>
    /// Ids of the properties that are not removed (#1531): a deleted property leaves its
    /// Compliance rows behind, and must not reappear through them. Phase A's Compliances
    /// query is limited to these as an IN (subquery); the ARP-led sources check after
    /// their pin, through <see cref="LoadLivePropertyIds"/>.
    /// </summary>
    private IQueryable<int> LivePropertyIds =>
        backendConfigurationPnDbContext.Properties
            .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(p => p.Id);

    /// <summary>
    /// The live ones among <paramref name="propertyIds"/>. The projection and on-demand
    /// paths check the property AFTER pinning a planning's lowest-Id ARP (as they do the
    /// property filter), so a planning whose pinned ARP sits on a removed property is
    /// dropped rather than re-pinned onto another property's ARP.
    /// </summary>
    private async Task<HashSet<int>> LoadLivePropertyIds(IEnumerable<int> propertyIds)
    {
        var ids = propertyIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        return (await LivePropertyIds.Where(id => ids.Contains(id)).ToListAsync()).ToHashSet();
    }

    /// <summary>
    /// Runs phases A (BC-context SQL), B (SDK-context SQL for the backing cases)
    /// and C (in-memory occurrence-exception delete/move, effective board and the
    /// status filter) and returns the surviving rows.
    /// </summary>
    /// <param name="filter">
    /// The filter set. <c>DateFrom</c> must already be a date and <c>DateTo</c> an
    /// end-of-day boundary — the caller normalises them, exactly as Index always
    /// did.
    /// </param>
    /// <param name="sdkDbContext">
    /// The SDK DbContext, owned by the CALLER: Index's phase E reads Sites from it
    /// long after this method returns, so it must outlive the builder.
    /// </param>
    private async Task<CandidateSet> BuildCandidateSet(
        CandidateFilter filter, SdkDbContext sdkDbContext)
    {
        var dateFrom = filter.DateFrom;
        var dateTo = filter.DateTo;

        // ==========================================================
        // Phase A — BC context (plus the SDK lookup of the done half, #1370).
        // ==========================================================
        // The date window is applied at the END of phase A (see "Two date rules" below);
        // every other filter is built once on this query and shared by both halves.
        var complianceQuery = backendConfigurationPnDbContext.Compliances
            // Keep soft-removed rows that ever deployed a case: completed
            // occurrences are soft-removed but retain MicrotingSdkCaseId
            // (same shape as GetTasksForWeek's default branch).
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                        || x.MicrotingSdkCaseId > 0)
            .Where(x => LivePropertyIds.Contains(x.PropertyId));

        if (filter.PropertyId.HasValue)
        {
            complianceQuery = complianceQuery.Where(x => x.PropertyId == filter.PropertyId.Value);
        }

        if (filter.PlanningIds is { } planningIdFilter)
        {
            complianceQuery = complianceQuery.Where(x => planningIdFilter.Contains(x.PlanningId));
        }

        // TagIds / SiteIds push down as EXISTS, NOT as a join: a row that
        // matches two of the requested tags (or two of the requested sites)
        // must still come back exactly once, and a join would fan it out into
        // one duplicate per match — inflating Total and the page alike.
        // Both AreaRulePlanningTags and PlanningSites live in the SAME
        // DbContext as Compliances, so this is a genuine single-query filter;
        // only the tag NAMES come from the items-planning database, and names
        // are display-only, so that hop moves to page-sized enrichment.
        // Property patterns, so a body posting "tagIds": null (or a null
        // siteIds/boardIds) means "no filtering" exactly as an absent or
        // empty list does, instead of NRE-ing into the catch below.
        //
        // Each filter is expressed ONCE, as the set of planning ids it admits (an
        // IN (subquery) — still no join, so still no fan-out), and applied both to
        // the compliance rows here and to the series the #1332 projection phase
        // enumerates, so a planned row can never pass a filter its deployed
        // sibling would fail.
        IQueryable<int> tagScopedPlanningIds = null;
        if (filter.TagIds is { Count: > 0 } tagIds)
        {
            tagScopedPlanningIds = backendConfigurationPnDbContext.AreaRulePlannings
                .Where(arp => arp.WorkflowState != Constants.WorkflowStates.Removed
                              && backendConfigurationPnDbContext.AreaRulePlanningTags.Any(t =>
                                  t.AreaRulePlanningId == arp.Id
                                  && t.WorkflowState != Constants.WorkflowStates.Removed
                                  && tagIds.Contains(t.ItemPlanningTagId)))
                .Select(arp => arp.ItemPlanningId);
            complianceQuery = complianceQuery.Where(c => tagScopedPlanningIds.Contains(c.PlanningId));
        }

        IQueryable<int> siteScopedPlanningIds = null;
        if (filter.SiteIds is { Count: > 0 } siteIds)
        {
            // #1232 — an occurrence whose event is assigned to a worker tag ("team")
            // instead of to named individuals has NO PlanningSites row for the team's
            // members, so the EXISTS below could never reach it. The tag ids the
            // requested sites are live members of are resolved once, here, so the
            // widened predicate is still one SQL statement with an IN (...) — the
            // membership rule itself belongs to IWorkerTagMembershipService and is
            // not restated.
            //
            // The PlanningSites EXISTS is unchanged and the tag EXISTS is OR'd beside
            // it, both inside the SAME AreaRulePlannings.Any: the ARP that carries the
            // team must be the same ARP the compliance hangs off. With no live
            // membership the id list is empty, the tag half matches nothing, and the
            // result is exactly what it was.
            //
            // Property scope (#1256): the report spans properties and a team only
            // reaches its members linked to the EVENT'S property, so the tag half is
            // resolved per property and pre-matched to the team-assigned ARPs on that
            // property (one extra plugin-db statement), leaving the predicate a plain
            // IN (...) over ARP ids.
            var teamTagIdsByPropertyId = await workerTagMembershipService
                .GetTagIdsForSitesByPropertyAsync(siteIds)
                .ConfigureAwait(false);
            var teamMatchedArpIds = await WorkerTagMembership.WorkerTagAssignmentQueries
                .ArpIdsAssignedToTeamsOnPropertiesAsync(
                    backendConfigurationPnDbContext, teamTagIdsByPropertyId)
                .ConfigureAwait(false);

            siteScopedPlanningIds = backendConfigurationPnDbContext.AreaRulePlannings
                .Where(arp => arp.WorkflowState != Constants.WorkflowStates.Removed
                              && (backendConfigurationPnDbContext.PlanningSites.Any(ps =>
                                      ps.AreaRulePlanningsId == arp.Id
                                      && ps.WorkflowState != Constants.WorkflowStates.Removed
                                      && siteIds.Contains(ps.SiteId))
                                  || teamMatchedArpIds.Contains(arp.Id)))
                .Select(arp => arp.ItemPlanningId);
            complianceQuery = complianceQuery.Where(c => siteScopedPlanningIds.Contains(c.PlanningId));
        }

        // Two date rules (#1370 / #1373 option B). An OPEN occurrence belongs to its task
        // date, a COMPLETED log to the day it was done (CompletedLogPlacement). The deadline
        // half loads every row dated in the window — a completed one among them is dropped
        // in phase C when its done date lies outside. The done half adds the completed logs
        // whose deadline lies OUTSIDE the window but whose done date may lie inside: the
        // scheduler dates a cycle with the NEXT execution, so a log done early carries a
        // deadline up to one repeat interval later, and a late one an earlier deadline.
        // The done half is led from THIS side: the in-scope rows with a case and a deadline
        // near the window (CompletedLogPlacement.DeadlineReach), whose cases are then checked
        // in the SDK database by primary key. Phase C applies the exact Danish-date check.
        var candidates = await ProjectCandidates(
            complianceQuery.Where(x => x.Deadline >= dateFrom && x.Deadline <= dateTo));

        if (filter.Status is "done" or "all")
        {
            var outsideWindow = complianceQuery
                .Where(x => x.MicrotingSdkCaseId > 0)
                .Where(x => !(x.Deadline >= dateFrom && x.Deadline <= dateTo));
            var (reachFrom, reachTo) = CompletedLogPlacement.DeadlineReach(dateFrom, dateTo);
            var outside = await ProjectCandidates(outsideWindow
                .Where(x => x.Deadline >= reachFrom && x.Deadline < reachTo));
            // Tasks repeating less often than the default reach covers get their own,
            // wider one — only over their own plannings.
            var (longPlanningIds, longReachDays) = await CompletedLogPlacement
                .LoadLongIntervalPlanningsAsync(itemsPlanningPnDbContext)
                .ConfigureAwait(false);
            if (longPlanningIds.Count > 0)
            {
                var (longFrom, longTo) = CompletedLogPlacement.DeadlineReach(dateFrom, dateTo, longReachDays);
                var seen = outside.Select(x => x.ComplianceId).ToHashSet();
                outside.AddRange((await ProjectCandidates(outsideWindow
                        .Where(x => longPlanningIds.Contains(x.PlanningId))
                        .Where(x => x.Deadline >= longFrom && x.Deadline < longTo)))
                    .Where(x => !seen.Contains(x.ComplianceId)));
            }
            var doneCaseIds = await CompletedLogPlacement
                .FilterCaseIdsDoneBetweenAsync(
                    sdkDbContext, outside.Select(x => x.MicrotingSdkCaseId).ToList(), dateFrom, dateTo)
                .ConfigureAwait(false);
            candidates.AddRange(outside.Where(x => doneCaseIds.Contains(x.MicrotingSdkCaseId)));
        }

        // #5467 — completions of "no repeat" (always available) tasks. They never get a
        // Compliance row — the service plugin skips RepeatEvery 0 by design — so every
        // half above misses them, while reportsv2 lists them off items-planning
        // PlanningCases. They join as extra candidates, with ComplianceId 0, and from here
        // on take the same phases B and C as a completed compliance row.
        if (filter.IncludeOnDemandCompletions && (filter.Status is "done" or "all"))
        {
            candidates.AddRange(await LoadOnDemandCompletionCandidates(
                filter, tagScopedPlanningIds, siteScopedPlanningIds, sdkDbContext));
        }

        // ==========================================================
        // Phase B — one SQL query, SDK context (a DIFFERENT database).
        // ==========================================================
        var caseIds = candidates
            .Select(c => c.MicrotingSdkCaseId)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var casesById = caseIds.Count > 0
            ? await sdkDbContext.Cases
                .Where(c => caseIds.Contains(c.Id))
                .Select(c => new SdkCaseInfo
                {
                    Id = c.Id,
                    Status = c.Status,
                    DoneAt = c.DoneAt,
                    DoneAtUserModifiable = c.DoneAtUserModifiable,
                    CheckListId = c.CheckListId,
                    SiteId = c.SiteId
                })
                .ToDictionaryAsync(c => c.Id)
            : new Dictionary<int, SdkCaseInfo>();

        bool IsDone(CandidateRow c) =>
            c.MicrotingSdkCaseId > 0
            && casesById.TryGetValue(c.MicrotingSdkCaseId, out var sdk)
            && sdk.Status == 100;

        // #1371 — an occurrence completed by ANOTHER assigned worker: the removed
        // compliance still holds its own (retracted) case. Repoint the candidate at the
        // case that was completed, so done-ness, DoneAt, "Udført af" and the eForm
        // columns all read the completed case. Candidates are a projection; nothing is
        // written.
        var completedSiblings = await CompletedSiblingCases.FindAsync(
            itemsPlanningPnDbContext, sdkDbContext,
            candidates.Where(c => c.WorkflowState == Constants.WorkflowStates.Removed && !IsDone(c))
                .Select(c => c.MicrotingSdkCaseId));
        foreach (var candidate in candidates)
        {
            if (!completedSiblings.TryGetValue(candidate.MicrotingSdkCaseId, out var sibling)) continue;
            candidate.MicrotingSdkCaseId = sibling.Id;
            casesById.TryAdd(sibling.Id, new SdkCaseInfo
            {
                Id = sibling.Id,
                Status = sibling.Status,
                DoneAt = sibling.DoneAt,
                DoneAtUserModifiable = sibling.DoneAtUserModifiable,
                CheckListId = sibling.CheckListId,
                SiteId = sibling.SiteId
            });
        }

        // #5467 — an on-demand completion is listed once. Phase A already skipped every
        // case a Compliance row carries; this catches a compliance candidate repointed
        // to a sibling case just above. Then the row gets its occurrence date: a
        // completion has no deadline, so its Deadline is its Danish done date — the same
        // day phase C places it on, and the key an IsDeleted marker (#1290) on
        // (ARP, date) is looked up by.
        var complianceCaseIds = candidates
            .Where(c => !c.IsOnDemand && c.MicrotingSdkCaseId > 0)
            .Select(c => c.MicrotingSdkCaseId)
            .ToHashSet();
        candidates.RemoveAll(c => c.IsOnDemand && complianceCaseIds.Contains(c.MicrotingSdkCaseId));
        foreach (var candidate in candidates.Where(c => c.IsOnDemand))
        {
            var sdkCase = casesById.GetValueOrDefault(candidate.MicrotingSdkCaseId);
            candidate.Deadline = CompletedLogPlacement.DoneDate(sdkCase?.DoneAtUserModifiable, sdkCase?.DoneAt)
                                 ?? DateTime.MinValue;
        }

        // ==========================================================
        // Phase C — in-memory filters. Everything here is either
        // cross-database or a coalesce over rows that must be in memory
        // anyway; see the comments on each block.
        // ==========================================================

        // AreaRulePlannings WITHOUT the display includes: phase C needs only
        // the Id (to key exceptions and calendar configurations) and the two
        // repeat columns ComputeIsAllDay reads. Translations and PlanningSites
        // are loaded page-sized in phase E.
        var planningIds = candidates.Select(x => x.PlanningId).Distinct().ToList();
        var arps = await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => planningIds.Contains(x.ItemPlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        // Group, do NOT ToDictionary on ItemPlanningId: nothing in the schema
        // makes (ItemPlanningId, non-removed) unique, so two live ARPs on one
        // planning is a data anomaly rather than an impossibility — and this
        // set is now the PRE-status candidate set, so such a planning reaches
        // here even when all of its compliance rows would be filtered out
        // later. Failing the whole report over one anomalous planning is worse
        // than deterministically picking the lowest-Id ARP; the exception
        // grouping below already resolves its duplicates the same way.
        var arpByPlanningId = arps
            .GroupBy(x => x.ItemPlanningId)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.Id).First());
        var arpIds = arps.Select(x => x.Id).ToList();
        // #1325 — a planning shared by several live tasks hides missed occurrences only
        // when none of them reports them (HiddenOverdueRule), not by the pinned ARP alone.
        var reportingPlanningIds = arps.Where(x => x.ComplianceEnabled).Select(x => x.ItemPlanningId).ToHashSet();

        // Same reasoning as arpByPlanningId above: IX_CalendarConfigurations_
        // AreaRulePlanningId is a plain, non-unique index and the entity carries
        // no uniqueness annotation, so two live configurations on one ARP is a
        // data anomaly rather than an impossibility — and arpIds comes from the
        // PRE-status candidate set, so it is strictly wider than the baseline's.
        // Failing the whole report, for the entire date window, over one
        // anomalous ARP is worse than deterministically picking the lowest-Id
        // configuration.
        var calConfigList = await backendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => arpIds.Contains(x.AreaRulePlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var calConfigs = calConfigList
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).First());

        // "this"-scope occurrence exceptions: hide deleted occurrences, apply
        // date/hour/title/board overrides. These rows CANNOT be pushed into
        // SQL and dropped: they drive the IsDeleted skip and the NewDate move
        // as well as the board, so they are loaded here regardless.
        var exceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .Where(x => arpIds.Contains(x.AreaRulePlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var exceptionsByArpAndDate = exceptions
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g
                .GroupBy(x => x.OriginalDate.Date)
                .ToDictionary(gg => gg.Key, gg => gg.First()));

        var wantOpen = filter.Status is "open" or "all";
        var wantDone = filter.Status is "done" or "all";

        // #1332 — the series whose not-yet-deployed occurrences after today are
        // projected. Loaded BEFORE the boards, because a projected row needs its
        // property's default board exactly like a compliance row does.
        var projection = await LoadProjectionSources(
            filter, wantOpen, tagScopedPlanningIds, siteScopedPlanningIds, sdkDbContext);

        // Boards: one row per board, not per compliance row. Needed HERE
        // because the BoardIds filter runs in phase C — the effective board is
        // exception.BoardId ?? calConfig.BoardId ?? the property's lowest
        // non-removed board id, and the first arm only exists in memory.
        var propertyIds = candidates.Select(c => c.PropertyId)
            .Concat(projection?.Series.Select(x => x.Arp.PropertyId) ?? [])
            .Distinct()
            .ToList();
        var boardsForProperties = await backendConfigurationPnDbContext.CalendarBoards
            .Where(b => b.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(b => propertyIds.Contains(b.PropertyId))
            .ToListAsync();
        var boardNamesById = boardsForProperties.ToDictionary(b => b.Id, b => b.Name);
        var defaultBoardIdByProperty = boardsForProperties
            .GroupBy(b => b.PropertyId)
            .ToDictionary(g => g.Key, g => g.OrderBy(b => b.Id).First().Id);

        int EffectiveBoardIdOf(CalendarOccurrenceException exception, CalendarConfiguration calConfig, int propertyId) =>
            exception?.BoardId
            ?? calConfig?.BoardId
            ?? defaultBoardIdByProperty.GetValueOrDefault(propertyId, 0);

        // A property with no non-removed board yields 0, and such rows are
        // excluded whenever a board filter is set. Preserved deliberately.
        bool FailsBoardFilter(int effectiveBoardId) =>
            filter.BoardIds is { Count: > 0 } boardIds
            && (effectiveBoardId == 0 || !boardIds.Contains(effectiveBoardId));

        // Occurrence DISPLAY fields. Overview (#1162) reads none of them — it
        // aggregates over PropertyId / EffectiveTaskDate / Completed — so it opts
        // out and the coalesce chain is skipped entirely.
        MatchedRow CreateRow(
            CandidateRow candidate, AreaRulePlanning arp, CalendarConfiguration calConfig,
            CalendarOccurrenceException exception, DateTime effectiveTaskDate, int effectiveBoardId,
            bool done, SdkCaseInfo sdkCase, bool isProjected)
        {
            var isAllDay = filter.ComputeDisplayFields && CalendarService.ComputeIsAllDay(arp, calConfig);
            return new MatchedRow
            {
                Candidate = candidate,
                Arp = arp,
                Exception = exception,
                EffectiveTaskDate = effectiveTaskDate,
                EffectiveBoardId = effectiveBoardId,
                Completed = done,
                SdkCase = sdkCase,
                IsAllDay = isAllDay,
                StartHour = !filter.ComputeDisplayFields || isAllDay
                    ? 0
                    : exception?.StartHour ?? calConfig?.StartHour ?? 9.0,
                Duration = !filter.ComputeDisplayFields || isAllDay
                    ? 0
                    : exception?.Duration ?? calConfig?.Duration ?? 1.0,
                DoneAt = filter.ComputeDisplayFields && done
                    ? sdkCase?.DoneAtUserModifiable ?? sdkCase?.DoneAt
                    : null,
                IsProjected = isProjected
            };
        }

        var matched = new List<MatchedRow>();
        foreach (var candidate in candidates)
        {
            arpByPlanningId.TryGetValue(candidate.PlanningId, out var arp);
            CalendarConfiguration calConfig = null;
            if (arp != null) calConfigs.TryGetValue(arp.Id, out calConfig);

            CalendarOccurrenceException exception = null;
            if (arp != null && exceptionsByArpAndDate.TryGetValue(arp.Id, out var perDate))
            {
                // Keyed on the round's original date (field frequency); for other rows its Deadline.
                perDate.TryGetValue((candidate.OriginalDate ?? candidate.Deadline).Date, out exception);
            }

            // A deleted occurrence is never returned, for ANY status.
            //
            // This is also THE marker for a deleted COMPLETED log (#1290):
            // BackendConfigurationCompliancesService.Delete upserts an IsDeleted exception
            // for (lowest-Id live ARP, Deadline date) — the same ARP pinned above — so the
            // log disappears from Rapport, Detaljer and Oversigt alike. The calendar's
            // series-level exception purges keep these markers
            // (ExcludeDeletedCompletedLogMarkers), so a later series edit cannot bring
            // the log back. Two other signals
            // were rejected deliberately and must NOT be added as filters here:
            //  - the SDK case's WorkflowState: every completion path ends with
            //    core.CaseDelete on the completed case itself (device retraction), so
            //    "SDK case Removed" describes most legitimately completed logs;
            //  - the PlanningCaseSite's WorkflowState: property delete and area unassign
            //    soft-delete every PlanningCaseSite of the planning, completed ones
            //    included, while the completed history must stay in the report.
            if (exception?.IsDeleted == true) continue;

            var done = IsDone(candidate);
            // #5467 — an on-demand completion exists only while its SDK case IS done: one
            // reopened since phase A's lookup is no row at all, never an open one.
            if (candidate.IsOnDemand && !done) continue;
            var sdkCase = candidate.MicrotingSdkCaseId > 0
                ? casesById.GetValueOrDefault(candidate.MicrotingSdkCaseId)
                : null;

            // #1370 / #1373: a completed log is placed on its done date (see phase A's
            // "Two date rules"); an open one on its task date. The exception is still
            // looked up by Deadline — it identifies the occurrence, not its placement.
            var effectiveTaskDate =
                (done ? CompletedLogPlacement.DoneDate(sdkCase?.DoneAtUserModifiable, sdkCase?.DoneAt) : null)
                ?? exception?.NewDate?.Date
                ?? candidate.Deadline.Date;
            // A moved occurrence, or a log done outside the window, lands outside it.
            if (effectiveTaskDate < dateFrom || effectiveTaskDate > dateTo) continue;

            // BOARD FILTER — deliberately NOT pushed into SQL. The effective
            // board is a three-arm coalesce whose first arm lives on the
            // occurrence-exception rows, and those rows have to be in memory
            // anyway (the IsDeleted skip and the NewDate move above). The SQL
            // form would need a LEFT JOIN on DATE(OriginalDate) = DATE(Deadline)
            // — non-sargable, so it defeats every index — plus a correlated
            // MIN(Id) sub-select, in exchange for zero extra narrowing over a
            // set already cut down by date, property, tags and sites.
            var effectiveBoardId = EffectiveBoardIdOf(exception, calConfig, candidate.PropertyId);
            if (FailsBoardFilter(effectiveBoardId)) continue;

            // STATUS FILTER — structurally impossible in SQL. Done-ness is
            // sdkCase.Status == 100 and Cases lives in the SDK database behind
            // a different DbContext; EF cannot join across two contexts.
            // Compliance carries no completion column, so there is no
            // same-database proxy either. This is also why paging cannot be a
            // plain SQL Skip/Take.
            if (done)
            {
                if (!wantDone) continue;
            }
            else
            {
                // Not done + soft-removed = user-deleted occurrence: never shown.
                if (candidate.WorkflowState == Constants.WorkflowStates.Removed) continue;
                // #1325 — a missed occurrence of a task with "Overskredet opgave vises
                // ikke i app" is neither open in Detaljer nor overdue/due in Oversigt.
                if (arp != null && HiddenOverdueRule.IsHiddenOverdue(
                        reportingPlanningIds.Contains(candidate.PlanningId),
                        HiddenOverdueRule.IsPastDue(effectiveTaskDate, filter.Today),
                        completed: false))
                {
                    continue;
                }
                if (!wantOpen) continue;
            }

            matched.Add(CreateRow(candidate, arp, calConfig, exception, effectiveTaskDate,
                effectiveBoardId, done, sdkCase, isProjected: false));
        }

        // ==========================================================
        // Phase P (#1332) — project the planned occurrences after today.
        //
        // A future Compliance row exists only once something has deployed that
        // occurrence (the mobile watch window, on-demand completion, or the
        // scheduler's current cycle), so without this phase a long period stops
        // about a month ahead. The rows are built in memory, BEFORE the sort and
        // page of phase D, so Total and every page include them. They are open
        // ("Planlagt"), never done and never overdue.
        // ==========================================================
        if (projection != null)
        {
            foreach (var (arp, planning) in projection.Series)
            {
                projection.CalConfigByArpId.TryGetValue(arp.Id, out var calConfig);
                var exceptionsByDate = projection.ExceptionsByArpAndDate.GetValueOrDefault(arp.Id)
                                       ?? new Dictionary<DateTime, CalendarOccurrenceException>();

                void Project(DateTime originalDate, CalendarOccurrenceException exception)
                {
                    if (exception?.IsDeleted == true) return;
                    var effectiveTaskDate = exception?.NewDate?.Date ?? originalDate;
                    if (effectiveTaskDate < projection.From || effectiveTaskDate > projection.To) return;
                    // Stricter than the week view, which dedups on the original date only:
                    // a moved deployed occurrence carries its NEW date as Deadline (MoveTask),
                    // and phase C already lists it there, so either date suppresses the row.
                    if (projection.IsMaterialised(planning.Id, originalDate)
                        || projection.IsMaterialised(planning.Id, effectiveTaskDate)) return;
                    // The week view's completed-period backstop (#960): a period that
                    // already holds a completed occurrence renders no further sibling.
                    var periodKey = CalendarService.CompletedPeriodKey(
                        planning.RepeatType, arp.RepeatWeekdaysCsv, originalDate);
                    if (periodKey != null && projection.CompletedPeriods.Contains($"{planning.Id}:{periodKey}")) return;

                    var effectiveBoardId = EffectiveBoardIdOf(exception, calConfig, arp.PropertyId);
                    if (FailsBoardFilter(effectiveBoardId)) return;

                    matched.Add(CreateRow(
                        new CandidateRow
                        {
                            // The title fallback ApplyTitles uses when the task has no
                            // translation — the planning name, as on a deployed row.
                            ItemName = projection.ItemNameByPlanningId.GetValueOrDefault(planning.Id),
                            PlanningId = planning.Id,
                            PropertyId = arp.PropertyId,
                            Deadline = originalDate,
                            WorkflowState = Constants.WorkflowStates.Created
                        },
                        arp, calConfig, exception, effectiveTaskDate, effectiveBoardId,
                        done: false, sdkCase: null, isProjected: true));
                }

                var ruleDates = CalendarService.GetWeekViewOccurrences(planning, arp, projection.From, projection.To);
                foreach (var ruleDate in ruleDates)
                {
                    Project(ruleDate, exceptionsByDate.GetValueOrDefault(ruleDate));
                }

                // Exceptions keyed on a date the loop above did not visit: an
                // occurrence MOVED into the window from today, the past or beyond it
                // (the week view's movedInExceptions pass), and an anchor the rule no
                // longer produces (its orphan pass). Project applies the same delete,
                // range and dedup rules to both.
                var visited = ruleDates.ToHashSet();
                foreach (var orphan in exceptionsByDate.Values.Where(x => !visited.Contains(x.OriginalDate.Date)))
                {
                    Project(orphan.OriginalDate.Date, orphan);
                }
            }
        }

        return new CandidateSet
        {
            MatchedRows = matched,
            BoardNamesById = boardNamesById
        };
    }

    /// <summary>
    /// Phase A's projection. Rather than materialised entities: nothing downstream writes a
    /// Compliance, and these seven columns are all that is read.
    /// </summary>
    private static Task<List<CandidateRow>> ProjectCandidates(IQueryable<Compliance> query) =>
        query
            .Select(x => new CandidateRow
            {
                ComplianceId = x.Id,
                ItemName = x.ItemName,
                PlanningId = x.PlanningId,
                PropertyId = x.PropertyId,
                Deadline = x.Deadline,
                OriginalDate = x.OriginalDate,
                MicrotingSdkCaseId = x.MicrotingSdkCaseId,
                WorkflowState = x.WorkflowState
            })
            .ToListAsync();

    /// <summary>
    /// #5467 — the completed cases of "no repeat" tasks done in the window, as phase-A
    /// candidates. A "no repeat" (always available) task is an items-planning
    /// <c>Planning</c> with <c>RepeatType == Day</c> and <c>RepeatEvery == 0</c>; the
    /// service plugin never writes a Compliance row for it, so its completions exist only
    /// as <c>PlanningCases</c> (Status 100) pointing at an SDK case.
    ///
    /// <para><b>Filters</b> — the ones a compliance row gets in phase A, applied the same
    /// way: the TagIds and SiteIds scopes are the very planning-id subqueries phase A
    /// uses, and PropertyId is read off the lowest-Id live ARP of the planning, the ARP
    /// phase C pins (no Compliance.PropertyId exists to read). The window is the DONE
    /// date, by the #1370 rule every completed log follows
    /// (<see cref="CompletedLogPlacement"/>): <c>FilterCaseIdsDoneBetweenAsync</c> narrows
    /// by primary key here, and phase C applies the exact Danish-date check. BoardIds,
    /// the IsDeleted marker and done-ness itself are left to phase C like any candidate.</para>
    ///
    /// <para><b>Live ARP</b> is <c>WorkflowState != Removed</c>, which EF Core translates
    /// with C# null semantics (<c>&lt;&gt; 'removed' OR IS NULL</c>), so an ARP whose
    /// WorkflowState was never set still counts. The PlanningCase must be live and point
    /// at a case; the SDK case's WorkflowState is NOT read — every completion ends with
    /// the device case retracted (see phase C).</para>
    ///
    /// <para><b>Never twice:</b> a case any Compliance row carries, in any workflow state,
    /// is left to phase A's compliance halves — including one that skipped this window or
    /// was deleted (#1290), which must not come back through this path.</para>
    ///
    /// <para>Six set-based round trips at most (the SDK one chunked), across the three
    /// databases, each led by what the previous one narrowed to.</para>
    /// </summary>
    private async Task<List<CandidateRow>> LoadOnDemandCompletionCandidates(
        CandidateFilter filter, IQueryable<int> tagScopedPlanningIds, IQueryable<int> siteScopedPlanningIds,
        SdkDbContext sdkDbContext)
    {
        var noRepeatPlanningIds = await itemsPlanningPnDbContext.Plannings
            .Where(p => p.RepeatType == RepeatType.Day && p.RepeatEvery == 0)
            .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(p => p.Id)
            .ToListAsync();
        if (noRepeatPlanningIds.Count == 0) return [];

        var arpQuery = backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => noRepeatPlanningIds.Contains(x.ItemPlanningId));
        if (tagScopedPlanningIds != null)
        {
            arpQuery = arpQuery.Where(x => tagScopedPlanningIds.Contains(x.ItemPlanningId));
        }
        if (siteScopedPlanningIds != null)
        {
            arpQuery = arpQuery.Where(x => siteScopedPlanningIds.Contains(x.ItemPlanningId));
        }

        // Pin first, then filter the property — the order LoadProjectionSources uses, so
        // a planning is judged by the ARP phase C will attach to its row.
        var pinned = (await arpQuery
                .Select(x => new { x.Id, x.ItemPlanningId, x.PropertyId })
                .ToListAsync())
            .GroupBy(x => x.ItemPlanningId)
            .Select(g => g.OrderBy(a => a.Id).First())
            .Where(a => !filter.PropertyId.HasValue || a.PropertyId == filter.PropertyId.Value)
            .ToList();
        var livePinnedPropertyIds = await LoadLivePropertyIds(pinned.Select(a => a.PropertyId));
        var propertyIdByPlanningId = pinned
            .Where(a => livePinnedPropertyIds.Contains(a.PropertyId))
            .ToDictionary(a => a.ItemPlanningId, a => a.PropertyId);
        if (propertyIdByPlanningId.Count == 0) return [];

        var scopedPlanningIds = propertyIdByPlanningId.Keys.ToList();
        var planningIdByCaseId = (await itemsPlanningPnDbContext.PlanningCases
                .Where(pc => scopedPlanningIds.Contains(pc.PlanningId))
                .Where(pc => pc.Status == 100 && pc.MicrotingSdkCaseId > 0)
                .Where(pc => pc.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(pc => new { pc.Id, pc.PlanningId, pc.MicrotingSdkCaseId })
                .ToListAsync())
            .GroupBy(pc => pc.MicrotingSdkCaseId)
            .ToDictionary(g => g.Key, g => g.OrderBy(pc => pc.Id).First().PlanningId);
        if (planningIdByCaseId.Count == 0) return [];

        // SDK Status == 100 is checked here as well as in phase C, so a case reopened in
        // the SDK never reaches the candidate set.
        var doneInWindow = await CompletedLogPlacement
            .FilterCaseIdsDoneBetweenAsync(sdkDbContext, planningIdByCaseId.Keys, filter.DateFrom, filter.DateTo)
            .ConfigureAwait(false);
        if (doneInWindow.Count == 0) return [];

        var complianceCaseIds = await backendConfigurationPnDbContext.Compliances
            .Where(c => doneInWindow.Contains(c.MicrotingSdkCaseId))
            .Select(c => c.MicrotingSdkCaseId)
            .ToListAsync();
        doneInWindow.ExceptWith(complianceCaseIds);
        if (doneInWindow.Count == 0) return [];

        var itemNameByPlanningId = await LoadItemNamesByPlanningId(
            doneInWindow.Select(id => planningIdByCaseId[id]).Distinct().ToList());

        return doneInWindow
            .Select(caseId =>
            {
                var planningId = planningIdByCaseId[caseId];
                return new CandidateRow
                {
                    ComplianceId = 0,
                    ItemName = itemNameByPlanningId.GetValueOrDefault(planningId),
                    PlanningId = planningId,
                    PropertyId = propertyIdByPlanningId[planningId],
                    // Set to the done date once phase B has read the case.
                    Deadline = DateTime.MinValue,
                    MicrotingSdkCaseId = caseId,
                    WorkflowState = Constants.WorkflowStates.Created,
                    IsOnDemand = true
                };
            })
            .ToList();
    }

    /// <summary>
    /// A planning name per planning: the title fallback of a row no Compliance backs
    /// (phase P's planned rows, #5467's on-demand completions). Language-agnostic on
    /// purpose: it is only the fallback behind the task's own translation, exactly as
    /// Compliance.ItemName is on a deployed row.
    /// </summary>
    private async Task<Dictionary<int, string>> LoadItemNamesByPlanningId(List<int> planningIds) =>
        (await itemsPlanningPnDbContext.PlanningNameTranslation
            .Where(x => planningIds.Contains(x.PlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.Id, x.PlanningId, x.Name })
            .ToListAsync())
        .GroupBy(x => x.PlanningId)
        .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).First().Name);

    /// <summary>
    /// The furthest ahead the #1332 projection enumerates, counted from today. The
    /// largest period preset is "År til dato + 1 år"; a hand-picked "Sæt periode"
    /// range reaching further is projected up to this horizon only (logged), so a
    /// window ending in year 9999 cannot enumerate millions of occurrences in memory.
    /// </summary>
    internal const int MaxProjectionYears = 5;

    /// <summary>
    /// Loads everything phase P needs, or returns <c>null</c> when nothing is to be
    /// projected: the caller did not opt in, the status excludes open rows, the window
    /// holds no day after today, or no series matches the filters.
    ///
    /// <para><b>"After today" starts TOMORROW</b>, where "today" is the COPENHAGEN date
    /// (<see cref="CandidateFilter.ProjectionToday"/>) — the product's future-task
    /// boundary (<c>ComplianceFutureTaskGuard</c>, and <c>isFutureTask</c> in the
    /// browser). Between Copenhagen and UTC midnight the UTC date is still yesterday, and
    /// a UTC "tomorrow" would be the local today. Today's occurrence is never projected:
    /// the scheduler dates the CURRENT cycle's compliance with the NEXT occurrence's date
    /// (<c>Planning.NextExecutionTime</c>), so a planned row for today would count the
    /// running cycle twice. Phase C's <see cref="CandidateFilter.Today"/> is the same
    /// Copenhagen date (#1374).</para>
    ///
    /// <para><b>Which series:</b> the lowest-Id live ARP per planning (the pin phase C
    /// uses), active (<c>Status</c> true — an inactive task deploys nothing, and its
    /// compliance rows are retracted on deactivation), on a live planning, matching
    /// the property filter and the same tag and employee scopes as phase A.
    /// <c>ComplianceEnabled</c> ("Overskredet opgave vises ikke i app") is
    /// deliberately NOT a filter: planned rows are future, never overdue.</para>
    ///
    /// <para><b>Dedup:</b> a (planning, date) with ANY Compliance row, in ANY workflow
    /// state, is not projected. A live row is shown by phase C already (or, for a
    /// multi-worker task, represents the occurrence); a soft-removed row is a
    /// completed, deleted or retracted occurrence, which
    /// <c>EventDeployService.EnsureDeployedAsync</c> likewise never re-deploys. On top
    /// of that, the week view's completed-period backstop applies.</para>
    /// </summary>
    private async Task<ProjectionSources> LoadProjectionSources(
        CandidateFilter filter, bool wantOpen,
        IQueryable<int> tagScopedPlanningIds, IQueryable<int> siteScopedPlanningIds,
        SdkDbContext sdkDbContext)
    {
        if (!filter.IncludeProjected || !wantOpen)
        {
            return null;
        }

        var from = filter.DateFrom.Date > filter.ProjectionToday.AddDays(1)
            ? filter.DateFrom.Date
            : filter.ProjectionToday.AddDays(1);
        var to = filter.DateTo.Date;
        var horizon = filter.ProjectionToday.AddYears(MaxProjectionYears);
        if (to > horizon)
        {
            logger.LogWarning(
                "BackendConfigurationComplianceReportService: the period ends {DateTo:yyyy-MM-dd}; planned "
                + "occurrences are projected only up to {Horizon:yyyy-MM-dd} ({Years} years ahead).",
                to, horizon, MaxProjectionYears);
            to = horizon;
        }

        if (from > to)
        {
            return null;
        }

        var arpQuery = backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.ItemPlanningId > 0);
        if (filter.PropertyId.HasValue)
        {
            arpQuery = arpQuery.Where(x => x.PropertyId == filter.PropertyId.Value);
        }
        if (tagScopedPlanningIds != null)
        {
            arpQuery = arpQuery.Where(x => tagScopedPlanningIds.Contains(x.ItemPlanningId));
        }
        if (siteScopedPlanningIds != null)
        {
            arpQuery = arpQuery.Where(x => siteScopedPlanningIds.Contains(x.ItemPlanningId));
        }

        var scopedPlanningIds = await arpQuery.Select(x => x.ItemPlanningId).Distinct().ToListAsync();
        if (scopedPlanningIds.Count == 0)
        {
            return null;
        }

        // Pin the lowest-Id live ARP per planning — the same rule as phase C — and
        // only then apply the per-series conditions, so a planning is judged by the
        // same ARP whether its occurrence is projected or already deployed.
        var pinnedArps = (await backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => scopedPlanningIds.Contains(x.ItemPlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync())
            .GroupBy(x => x.ItemPlanningId)
            .Select(g => g.OrderBy(a => a.Id).First())
            .Where(a => a.Status)
            .Where(a => !filter.PropertyId.HasValue || a.PropertyId == filter.PropertyId.Value)
            .ToList();
        var livePinnedPropertyIds = await LoadLivePropertyIds(pinnedArps.Select(a => a.PropertyId));
        pinnedArps = pinnedArps.Where(a => livePinnedPropertyIds.Contains(a.PropertyId)).ToList();

        var pinnedPlanningIds = pinnedArps.Select(a => a.ItemPlanningId).ToList();
        var planningsById = pinnedPlanningIds.Count > 0
            ? await itemsPlanningPnDbContext.Plannings
                .Where(p => pinnedPlanningIds.Contains(p.Id))
                .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
                .ToDictionaryAsync(p => p.Id)
            : new Dictionary<int, Planning>();

        var series = pinnedArps
            .Where(a => planningsById.ContainsKey(a.ItemPlanningId))
            .Select(a => (Arp: a, Planning: planningsById[a.ItemPlanningId]))
            .ToList();
        if (series.Count == 0)
        {
            return null;
        }

        var arpIds = series.Select(x => x.Arp.Id).ToList();
        var planningIds = series.Select(x => x.Planning.Id).ToList();

        // Lowest-Id configuration per ARP, as phase C.
        var calConfigByArpId = (await backendConfigurationPnDbContext.CalendarConfigurations
                .Where(x => arpIds.Contains(x.AreaRulePlanningId))
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync())
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).First());

        var windowEnd = to.AddDays(1); // exclusive
        var exceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions
            .Where(x => arpIds.Contains(x.AreaRulePlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => (x.OriginalDate >= from && x.OriginalDate < windowEnd)
                        || (x.NewDate.HasValue && x.NewDate.Value >= from && x.NewDate.Value < windowEnd))
            .ToListAsync();
        var exceptionsByArpAndDate = exceptions
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g
                .GroupBy(x => x.OriginalDate.Date)
                .ToDictionary(gg => gg.Key, gg => gg.First()));

        // Compliance rows are read NARROWLY — only what phase P can look up:
        //  - dedup keys on an occurrence's original and effective date. Effective
        //    dates lie in the window; original dates too, except for an exception
        //    that moves an occurrence in from outside it, whose original date is
        //    added explicitly;
        //  - completed-period suppression, which only matters for a series with a
        //    period key (single-weekday weekly, monthly, yearly) and only for the
        //    periods overlapping the dates that series projects. Only those rows'
        //    SDK cases are looked up.
        var outsideOriginalDates = exceptions
            .Select(x => x.OriginalDate.Date)
            .Where(d => d < from || d >= windowEnd)
            .Distinct()
            .ToList();
        var materialisedDates = (await backendConfigurationPnDbContext.Compliances
                .Where(x => planningIds.Contains(x.PlanningId))
                .Where(x => (x.Deadline >= from && x.Deadline < windowEnd)
                            || outsideOriginalDates.Contains(x.Deadline.Date)
                            // A row of a task with field frequencies also stands for its original date.
                            || (x.OriginalDate >= from && x.OriginalDate < windowEnd)
                            || (x.OriginalDate != null && outsideOriginalDates.Contains(x.OriginalDate.Value.Date)))
                .Select(x => new { x.PlanningId, x.Deadline, x.OriginalDate })
                .ToListAsync())
            .SelectMany(x => x.OriginalDate is { } originalDate
                ? new[] { (x.PlanningId, x.Deadline.Date), (x.PlanningId, originalDate.Date) }
                : new[] { (x.PlanningId, x.Deadline.Date) })
            .ToHashSet();

        var periodRangeByPlanningId = new Dictionary<int, (DateTime Start, DateTime End)>();
        foreach (var (arp, planning) in series)
        {
            var originals = exceptionsByArpAndDate.GetValueOrDefault(arp.Id)?.Keys ?? Enumerable.Empty<DateTime>();
            var first = originals.Append(from).Min();
            var last = originals.Append(to).Max();
            if (CompletedPeriodRange(planning, arp, first, last) is { } range)
            {
                periodRangeByPlanningId[planning.Id] = range;
            }
        }

        var completedPeriods = new HashSet<string>();
        if (periodRangeByPlanningId.Count > 0)
        {
            var keyedPlanningIds = periodRangeByPlanningId.Keys.ToList();
            var rangeStart = periodRangeByPlanningId.Values.Min(r => r.Start);
            var rangeEnd = periodRangeByPlanningId.Values.Max(r => r.End);
            var periodRows = (await backendConfigurationPnDbContext.Compliances
                    .Where(x => keyedPlanningIds.Contains(x.PlanningId))
                    .Where(x => x.MicrotingSdkCaseId > 0)
                    .Where(x => x.Deadline >= rangeStart && x.Deadline < rangeEnd)
                    .Select(x => new { x.PlanningId, x.Deadline, x.OriginalDate, x.MicrotingSdkCaseId, x.WorkflowState })
                    .ToListAsync())
                // Each series only cares about its OWN periods.
                .Where(x => x.Deadline >= periodRangeByPlanningId[x.PlanningId].Start
                            && x.Deadline < periodRangeByPlanningId[x.PlanningId].End)
                .ToList();

            var caseIds = periodRows.Select(x => x.MicrotingSdkCaseId).Distinct().ToList();
            var completedCaseIds = caseIds.Count > 0
                ? (await sdkDbContext.Cases
                    .Where(c => caseIds.Contains(c.Id) && c.Status == 100)
                    .Select(c => c.Id)
                    .ToListAsync()).ToHashSet()
                : [];
            // #1371 — a period another assigned worker completed is completed too.
            completedCaseIds.UnionWith((await CompletedSiblingCases.FindAsync(
                    itemsPlanningPnDbContext, sdkDbContext,
                    periodRows.Where(x => x.WorkflowState == Constants.WorkflowStates.Removed
                                          && !completedCaseIds.Contains(x.MicrotingSdkCaseId))
                        .Select(x => x.MicrotingSdkCaseId)))
                .Keys);

            var seriesByPlanningId = series.ToDictionary(x => x.Planning.Id);
            foreach (var c in periodRows.Where(x => completedCaseIds.Contains(x.MicrotingSdkCaseId)))
            {
                var (arp, planning) = seriesByPlanningId[c.PlanningId];
                // A row counts in the period of its round's original date (field frequency).
                var key = CalendarService.CompletedPeriodKey(planning.RepeatType, arp.RepeatWeekdaysCsv,
                    c.OriginalDate ?? c.Deadline);
                if (key != null) completedPeriods.Add($"{c.PlanningId}:{key}");
            }
        }

        var itemNameByPlanningId = await LoadItemNamesByPlanningId(planningIds);

        return new ProjectionSources
        {
            From = from,
            To = to,
            Series = series,
            CalConfigByArpId = calConfigByArpId,
            ExceptionsByArpAndDate = exceptionsByArpAndDate,
            MaterialisedDates = materialisedDates,
            CompletedPeriods = completedPeriods,
            ItemNameByPlanningId = itemNameByPlanningId
        };
    }

    /// <summary>
    /// The half-open date range covering every <see cref="CalendarService.CompletedPeriodKey"/>
    /// period that contains a day in [<paramref name="first"/>, <paramref name="last"/>], or
    /// <c>null</c> when the series has no period key (daily, multi-day weekly, one-off) and
    /// completed-period suppression therefore never applies. Its granularity mirrors that
    /// key's: a Monday-aligned week, a month or a year.
    /// </summary>
    private static (DateTime Start, DateTime End)? CompletedPeriodRange(
        Planning planning, AreaRulePlanning arp, DateTime first, DateTime last)
    {
        if (CalendarService.CompletedPeriodKey(planning.RepeatType, arp.RepeatWeekdaysCsv, first) == null)
        {
            return null;
        }

        static DateTime MondayOf(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

        return (int)planning.RepeatType switch
        {
            2 => (MondayOf(first), MondayOf(last).AddDays(7)),
            3 => (new DateTime(first.Year, first.Month, 1), new DateTime(last.Year, last.Month, 1).AddMonths(1)),
            _ => (new DateTime(first.Year, 1, 1), new DateTime(last.Year + 1, 1, 1))
        };
    }

    /// <summary>
    /// Per-property compliance aggregation for the Oversigt view (#1162).
    ///
    /// <para>
    /// The MATHS are a direct port of the prototype's <c>buildCompanySummaries</c>
    /// (<c>lorem-ipsum/kalender/compliance-overview.js:27-82</c>): each row counts
    /// its own occurrences, plus a WEIGHTED totals row — the summed numerators over
    /// the summed denominators, never an average of the per-property percentages.
    /// WHICH rows exist is no longer the prototype's rule; see
    /// <see cref="LoadAlwaysListedProperties"/> (#1278).
    /// </para>
    ///
    /// <para>
    /// <b>"Today" is the Copenhagen date</b> (<c>ComplianceFutureTaskGuard.TodayInCopenhagen</c>,
    /// the #1300 future-task boundary), read ONCE from the <see cref="UtcNow"/> seam at
    /// the top of this method and passed down, so that two rows can never be classified
    /// against different "todays" across a midnight boundary. #1374 moved it off the UTC
    /// date: with UTC, between 00:00 and 01:00/02:00 Danish time a task dated today
    /// would still be in the future and one dated yesterday not yet overdue. Every
    /// threshold below — due, overdue and the #1325 hidden-overdue rule — hangs off
    /// this one value.
    /// </para>
    /// </summary>
    public async Task<OperationDataResult<ComplianceReportOverviewModel>> Overview(
        ComplianceReportOverviewRequestModel requestModel)
    {
        try
        {
            await CatchUpPastOccurrencesAsync(requestModel.PropertyId is { } p ? [p] : null);
            // Hoisted: ONE read of the clock per request, before any I/O, so no
            // two rows in one response can be classified against different
            // "todays" across a midnight boundary. Passed down to Aggregate.
            // The Danish date (#1374), consistent with the #1300 boundary.
            var today = ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());

            var dateFrom = requestModel.DateFrom.Date;
            var dateTo = EndOfDay(requestModel.DateTo);

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            // The SAME builder Index runs — see BuildCandidateSet. Status is "all"
            // because Oversigt aggregates done AND not-done rows together; that
            // path still drops user-deleted occurrences (soft-removed and not
            // done), which are never a compliance failure.
            var candidateSet = await BuildCandidateSet(
                new CandidateFilter
                {
                    PropertyId = requestModel.PropertyId,
                    BoardIds = requestModel.BoardIds,
                    TagIds = requestModel.TagIds,
                    SiteIds = requestModel.SiteIds,
                    DateFrom = dateFrom,
                    DateTo = dateTo,
                    Status = StatusAll,
                    // No titles, no all-day/StartHour/Duration, no DoneAt, no tag,
                    // worker or board NAMES, no CheckListId. Property names are the
                    // only lookup the aggregation needs.
                    ComputeDisplayFields = false,
                    Today = today
                },
                sdkDbContext);

            var matched = candidateSet.MatchedRows;
            var propertyNamesById = await LoadPropertyNames(matched);

            var overviewCandidates = matched.Select(r => new OverviewCandidate
            {
                PropertyId = r.Candidate.PropertyId,
                PropertyName = propertyNamesById.GetValueOrDefault(r.Candidate.PropertyId, string.Empty),
                // InvariantCulture deliberately: this format and the TryParseExact
                // in Aggregate use the same culture, so the round-trip holds
                // whatever the server's CurrentCulture is (under a non-Gregorian
                // calendar such as th-TH or ar-SA the year would differ).
                // Index formats the same value with the current culture
                // (ComplianceReportRowModel.TaskDate, :255). That inconsistency
                // predates #1162 and is deliberately not changed here — Index's
                // output is certified unchanged by this work.
                TaskDate = r.EffectiveTaskDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Completed = r.Completed
            });

            // #1278 — the properties Oversigt lists whatever the window holds; see
            // LoadAlwaysListedProperties.
            var alwaysListed = await LoadAlwaysListedProperties(requestModel);

            return new OperationDataResult<ComplianceReportOverviewModel>(
                true, Aggregate(overviewCandidates, today, alwaysListed));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationComplianceReportService.Overview: {Message}", e.Message);
            return new OperationDataResult<ComplianceReportOverviewModel>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    /// <summary>
    /// The pure aggregation half of <see cref="Overview"/>, split out so the
    /// prototype's maths suite can be ported against it directly — including the
    /// unparseable-date case, which the database cannot produce
    /// (<c>Compliance.Deadline</c> is a non-null <c>DateTime</c>) but which the
    /// prototype's NaN semantics still define.
    ///
    /// <para>
    /// <paramref name="today"/> is passed in, never read from the clock here: the
    /// caller hoists the Copenhagen date so every row in one response is
    /// classified against one value.
    /// </para>
    /// </summary>
    /// <param name="alwaysListedProperties">
    /// The properties that get a row whatever the window holds (#1278) — which ones,
    /// and why, is <see cref="LoadAlwaysListedProperties"/>. Seeded FIRST, so a
    /// property that does have occurrences keeps this name and never reaches the
    /// lazy branch below. With no seed — what the ported maths suite passes — rows
    /// exist only for candidates.
    /// </param>
    internal static ComplianceReportOverviewModel Aggregate(
        IEnumerable<OverviewCandidate> candidates, DateTime today,
        IReadOnlyDictionary<int, string> alwaysListedProperties = null)
    {
        var byProperty = new Dictionary<int, ComplianceReportOverviewRowModel>();

        if (alwaysListedProperties != null)
        {
            foreach (var (propertyId, propertyName) in alwaysListedProperties)
            {
                byProperty[propertyId] = new ComplianceReportOverviewRowModel
                {
                    PropertyId = propertyId,
                    PropertyName = propertyName ?? string.Empty
                };
            }
        }

        foreach (var candidate in candidates ?? [])
        {
            if (!byProperty.TryGetValue(candidate.PropertyId, out var row))
            {
                // Rows are created lazily for anything NOT seeded above: a
                // property excluded from the seed by a calendar/tag/employee
                // filter. A removed property never gets here — BuildCandidateSet
                // drops its rows (#1531).
                row = new ComplianceReportOverviewRowModel
                {
                    PropertyId = candidate.PropertyId,
                    PropertyName = candidate.PropertyName ?? string.Empty
                };
                byProperty[candidate.PropertyId] = row;
            }

            var parsed = DateTime.TryParseExact(
                candidate.TaskDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var taskDate);
            DateTime? taskDay = parsed ? taskDate.Date : null;

            // DUE = in the compliance denominator. #1374: a task dated TODAY is not a
            // failure until the day is over, so it is due only once it is completed —
            // an open task dated today is in neither DueTotal nor Overdue. Hence
            // 0 overdue gives 100 % (or no percentage when nothing has fallen due).
            //
            // A row whose date cannot be read — the prototype's NaN
            // (compliance-overview.js:15-20, :50) — must NOT silently vanish out of the
            // denominator, so it counts as DUE. It is deliberately NOT overdue below;
            // keep the asymmetry.
            var datedBeforeToday = taskDay < today;   // false for an unreadable date
            var isDue = taskDay is null
                        || datedBeforeToday
                        || (taskDay == today && candidate.Completed);

            row.Total++;
            if (isDue)
            {
                row.DueTotal++;
                if (candidate.Completed) row.DueDone++;
            }

            if (candidate.Completed)
            {
                row.Done++;
            }
            // STRICTLY before today: a task due TODAY and not done is not overdue
            // (and, per isDue above, not in the denominator either).
            else if (datedBeforeToday)
            {
                row.Overdue++;
            }
        }

        var totals = new ComplianceReportOverviewRowModel
        {
            PropertyId = 0,
            // No "I alt" here — the label is #1164's; the API carries no Danish.
            PropertyName = null
        };

        foreach (var row in byProperty.Values)
        {
            row.CompliancePct = Percent(row.DueDone, row.DueTotal);
            totals.Total += row.Total;
            totals.Done += row.Done;
            totals.Overdue += row.Overdue;
            totals.DueTotal += row.DueTotal;
            totals.DueDone += row.DueDone;
        }

        // WEIGHTED: summed numerators over summed denominators, computed once at
        // the end. Averaging Rows[].CompliancePct reads naturally and is wrong by
        // a factor of 50 in the pinned 1/1 + 0/100 case (which must give 1).
        totals.CompliancePct = Percent(totals.DueDone, totals.DueTotal);

        return new ComplianceReportOverviewModel
        {
            // Documented stable default order — reproducible in CI, not a contract:
            // #1164 sorts client-side. PropertyId breaks ties between same-named
            // properties so the order is total.
            Rows = byProperty.Values
                .OrderBy(r => r.PropertyName ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(r => r.PropertyId)
                .ToList(),
            Totals = totals
        };
    }

    /// <summary>
    /// <c>round(done / total * 100)</c>, or <c>null</c> when <paramref name="total"/>
    /// is 0 (the prototype's <c>percentOf</c>, <c>compliance-overview.js:22-25</c>:
    /// <c>if (!total) return null</c>) — never 0, never NaN.
    ///
    /// <para>
    /// <b><c>MidpointRounding.AwayFromZero</c> is load-bearing.</b> C#'s
    /// <c>Math.Round(double)</c> defaults to BANKER'S rounding (ToEven); JS
    /// <c>Math.round</c> rounds halves up. They disagree on every exact midpoint:
    /// 1 of 8 due is 12.5, which is 12 under ToEven and 13 under AwayFromZero /
    /// JS. Percentages here are never negative, so away-from-zero and half-up
    /// coincide. The prototype's pinned 33/41 case (80.4878…) is NOT a midpoint
    /// and does NOT discriminate between the two modes — which is exactly why
    /// ComplianceReportOverviewTests carries the 1/8 case as well.
    /// </para>
    /// </summary>
    private static int? Percent(int done, int total) =>
        total == 0
            ? null
            : (int)Math.Round(done / (double)total * 100d, MidpointRounding.AwayFromZero);


    /// <summary>
    /// The Rapport view's read model (#1166, regrouped by #1188): the filtered
    /// compliance set grouped by REPORT HEADLINE
    /// (<c>AreaRulePlanning.ItemPlanningTagId</c>), each group carrying the
    /// group's tag names as a caption and one table per eForm template answered
    /// in it (#1276, see ComplianceReportTemplateTableModel).
    ///
    /// <para>
    /// <b>Rows without a report headline are excluded</b> (#1301): a task created
    /// without a "Rapportoverskrift" is not part of the report — neither this view
    /// nor the PDF/CSV export (which reuses this method). That includes a row whose
    /// planning has no live ARP. They are filtered BEFORE the
    /// <see cref="MaxRowsReturned"/> cap, so they never consume the budget.
    /// Oversigt (<see cref="Overview"/>) and Detaljer (<see cref="Index"/>) do not
    /// go through this method and still count and list them.
    /// </para>
    ///
    /// <para>
    /// Runs the SAME <see cref="BuildCandidateSet"/> as <see cref="Index"/> and
    /// <see cref="Overview"/>, so a Rapport section can never disagree with the
    /// Detaljer row count or the Oversigt percentage for identical filters.
    /// </para>
    ///
    /// <para>
    /// <b>Unpaged by design.</b> <c>PageIndex</c>, <c>PageSize</c>, <c>Sort</c> and
    /// <c>IsSortDsc</c> on the request are IGNORED here — Rapport groups the whole
    /// filtered set — and the same <see cref="MaxRowsReturned"/> ceiling applies,
    /// silently and logged, so a too-wide filter degrades instead of failing.
    /// </para>
    ///
    /// <para>
    /// <b>Rows with no answered template are dropped.</b> A compliance row with no
    /// backing SDK case (never deployed) or whose case has a null
    /// <c>CheckListId</c> has no answers and therefore no column set to render
    /// against. Rapport is a report of answers, so those rows form no group; the
    /// number dropped is logged rather than silently swallowed. Detaljer (#1165)
    /// still shows them.
    /// </para>
    /// </summary>
    public async Task<OperationDataResult<List<ComplianceReportHeadlineGroupModel>>> EformColumns(
        ComplianceReportRequestModel requestModel)
    {
        try
        {
            // The SDK Language entity, not just its id: Advanced_TemplateFieldReadAll
            // takes one, and the option/checklist translation fallbacks key off it.
            var userLanguage = await userService.GetCurrentUserLanguage();
            var dateFrom = requestModel.DateFrom.Date;
            var dateTo = EndOfDay(requestModel.DateTo);

            var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
            // Must outlive every enrichment pass below — worker names, the column
            // derivation and all of the answer/image loading read from it.
            await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();

            var candidateSet = await BuildCandidateSet(
                new CandidateFilter
                {
                    PropertyId = requestModel.PropertyId,
                    BoardIds = requestModel.BoardIds,
                    TagIds = requestModel.TagIds,
                    SiteIds = requestModel.SiteIds,
                    DateFrom = dateFrom,
                    DateTo = dateTo,
                    Status = requestModel.Status,
                    // DoneAt is the "Udført dato" column, so the display fields are on.
                    ComputeDisplayFields = true,
                    // #5467 — a "no repeat" task's completion is an answered case too.
                    IncludeOnDemandCompletions = true,
                    Today = ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow())
                },
                sdkDbContext);

            // Rows with no answered template, and rows with no REPORT HEADLINE
            // (#1301 — AreaRulePlanning.ItemPlanningTagId unset, or no live ARP at
            // all), are dropped BEFORE the cap, never after. Capping first and filtering second makes the cap mean
            // something unpredictable — 6000 matches of which half never deployed
            // would yield ~2500 groups while the log claimed a 5000-row
            // truncation. Filtering first makes MaxRowsReturned a ceiling on the
            // rows actually RENDERED, which is what the number is for.
            var withTemplate = candidateSet.MatchedRows
                .Where(r => r.Candidate.MicrotingSdkCaseId > 0 && r.SdkCase?.CheckListId != null)
                .ToList();

            var withoutTemplate = candidateSet.MatchedRows.Count - withTemplate.Count;
            if (withoutTemplate > 0)
            {
                logger.LogInformation(
                    "BackendConfigurationComplianceReportService.EformColumns: {Dropped} of {Total} matching rows "
                    + "have no answered template (no SDK case, or the case has no CheckListId) and form no group.",
                    withoutTemplate, candidateSet.MatchedRows.Count);
            }

            // Compliance template forms are in none of the plugin's form lists (ControlTemplateCheckLists), except while a live control has a task of one (ControlReportForms). A tenant
            // without templates reads an empty set and keeps every row.
            var templateForms = await ControlReportForms.ExcludedAsync(backendConfigurationPnDbContext,
                CancellationToken.None);
            if (templateForms.Count > 0)
            {
                withTemplate = withTemplate.Where(r => !templateForms.Contains(r.SdkCase.CheckListId.Value)).ToList();
            }

            // #1301 (product decision 2026-09-18): a task without a report headline
            // is not shown in Rapport or its export. Detaljer and Oversigt are
            // unchanged — they do not come through here.
            var answerable = withTemplate
                .Where(r => HeadlineTagIdOf(r.Arp).HasValue)
                .ToList();

            var withoutHeadline = withTemplate.Count - answerable.Count;
            if (withoutHeadline > 0)
            {
                logger.LogInformation(
                    "BackendConfigurationComplianceReportService.EformColumns: {Dropped} of {Total} answered rows "
                    + "have no report headline and are excluded from the report.",
                    withoutHeadline, withTemplate.Count);
            }

            // One deterministic order for the whole response: cases appear inside
            // every headline group in occurrence-date order, oldest first, with the
            // compliance id as the tiebreak — and the SDK case id after it, because
            // every on-demand completion (#5467) carries ComplianceId 0. The cap is
            // applied to that order, so it truncates the tail rather than an arbitrary slice.
            var answered = answerable
                .OrderBy(r => r.EffectiveTaskDate)
                .ThenBy(r => r.Candidate.ComplianceId)
                .ThenBy(r => r.Candidate.MicrotingSdkCaseId)
                .ToList();

            if (answered.Count > MaxRowsReturned)
            {
                logger.LogWarning(
                    "BackendConfigurationComplianceReportService.EformColumns: {Total} rows with an answered "
                    + "template, truncated to the {Cap}-row cap. Filters: propertyId={PropertyId}, "
                    + "status={Status}, dateFrom={DateFrom:yyyy-MM-dd}, dateTo={DateTo:yyyy-MM-dd}",
                    answered.Count, MaxRowsReturned, requestModel.PropertyId, requestModel.Status,
                    dateFrom, dateTo);
                answered = answered.Take(MaxRowsReturned).ToList();
            }

            if (answered.Count == 0)
            {
                return new OperationDataResult<List<ComplianceReportHeadlineGroupModel>>(
                    true, new List<ComplianceReportHeadlineGroupModel>());
            }

            // ==========================================================
            // Enrichment — the same helpers Index's phase E uses.
            // ==========================================================
            var arpDetailsById = await LoadArpDetails(answered);
            var propertyNamesById = await LoadPropertyNames(answered);
            ApplyTitles(answered, arpDetailsById, userLanguage.Id);
            ApplyPropertyNames(answered, propertyNamesById);

            var arpIds = answered
                .Where(r => r.Arp != null)
                .Select(r => r.Arp.Id)
                .Distinct()
                .ToList();

            // Tags are read per PLANNING, over EVERY live ARP on it — not off
            // row.Arp alone. BuildCandidateSet pins row.Arp to the LOWEST-Id live
            // ARP (a deliberate, documented choice for the two-live-ARPs-on-one-
            // planning data anomaly), while its tag filter is an EXISTS over ANY
            // live ARP of the planning. Reading tags off row.Arp only would let a
            // row whose tag sits on a higher-Id ARP pass the filter and then show
            // an empty caption inside a report the user filtered TO a named tag.
            // One join, no per-row query. (The HEADLINE, by contrast, IS read off
            // row.Arp alone — see the grouping below.)
            var planningIdsForTags = answered
                .Select(r => r.Candidate.PlanningId)
                .Distinct()
                .ToList();

            // No emptiness guard needed: answered.Count == 0 already returned above,
            // so planningIdsForTags always holds at least one id.
            var arpTags = await backendConfigurationPnDbContext.AreaRulePlanningTags
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Join(
                    backendConfigurationPnDbContext.AreaRulePlannings
                        .Where(a => a.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(a => planningIdsForTags.Contains(a.ItemPlanningId)),
                    tag => tag.AreaRulePlanningId,
                    arp => arp.Id,
                    (tag, arp) => new { arp.ItemPlanningId, tag.ItemPlanningTagId })
                .Distinct()
                .ToListAsync();

            var tagIdsByPlanningId = arpTags
                .GroupBy(x => x.ItemPlanningId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ItemPlanningTagId).Distinct().ToList());

            // Tag ids live in the BC database, tag NAMES in the items-planning one.
            // The HEADLINE ids (AreaRulePlanning.ItemPlanningTagId, #1188) are
            // ordinary PlanningTag ids too, so they join the SAME single lookup —
            // one query resolves both the captions and the section headings.
            var tagItemIds = arpTags.Select(x => x.ItemPlanningTagId)
                .Concat(answered.Select(r => HeadlineTagIdOf(r.Arp)).Where(id => id.HasValue).Select(id => id.Value))
                .Distinct()
                .ToList();
            var planningTagNames = tagItemIds.Count > 0
                ? await itemsPlanningPnDbContext.PlanningTags
                    .Where(x => tagItemIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.Name)
                : new Dictionary<int, string>();

            // "Udført af" (#1333): the worker who completed the case, never the
            // assignees — an open row has no performer and shows nobody.
            var completerNames = await LoadCompleterNames(answered, sdkDbContext);

            // #1373 — Rapport opens the Detaljer dialog for a row, which groups and
            // pre-selects workers off the task's assignment exactly as Detaljer does.
            var siteSetsByArpId = await ResolveWorkerSiteIdsByArpId(arpIds, arpDetailsById);

            // ==========================================================
            // Column schemas, answers and images — ONCE per template, never
            // per case, and every bulk query led by FieldId (#1160 finding 2).
            // ==========================================================
            var projector = new ComplianceReportEformProjector(sdkCore, sdkDbContext, userLanguage, logger);

            var caseIdsByCheckList = answered
                .GroupBy(r => r.SdkCase.CheckListId.Value)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(r => r.Candidate.MicrotingSdkCaseId).Distinct().ToList());

            var projections = new Dictionary<int, ComplianceReportEformProjector.TemplateProjection>();
            foreach (var (checkListId, caseIds) in caseIdsByCheckList)
            {
                projections[checkListId] = await projector.ProjectAsync(checkListId, caseIds);
            }

            // ==========================================================
            // Headline grouping (#1188): ONE section per report headline.
            // ==========================================================
            // The section key is the task's REPORT HEADLINE —
            // AreaRulePlanning.ItemPlanningTagId, the calendar modal's
            // "Rapportoverskrift" select, which the wizard labels "the report
            // table header tag" and which the old Rapport
            // (BackendConfigurationReportService.GenerateReportV2) always grouped
            // on. It is read off row.Arp, which BuildCandidateSet pins to the
            // LOWEST-Id live ARP of the planning (a deliberate, documented choice
            // for the two-live-ARPs-on-one-planning data anomaly — do not "fix" it
            // here). Rows with no headline (including a planning with no live ARP,
            // whose row.Arp is null) were already excluded above (#1301). The ARP column is used rather than the mirrored
            // Planning.ReportGroupPlanningTagId because it is already in memory
            // and the wizard writes both from one value.
            //
            // This REVERSES #1160 decision 5 / #1166 / #1167 (tag → template
            // grouping, template name as heading): see the header comment on
            // ComplianceReportHeadlineGroupModel for the four reversed decisions
            // and the PDF evidence behind them.
            //
            // Under each headline, one table per template (#1276, see
            // ComplianceReportTemplateTableModel).
            var groupsByHeadlineId = new Dictionary<int, HeadlineGroupBuilder>();

            foreach (var row in answered)
            {
                var checkListId = row.SdkCase.CheckListId.Value;
                var projection = projections[checkListId];
                var sdkCaseId = row.Candidate.MicrotingSdkCaseId;
                // Never null here: headline-less rows were filtered out above.
                var headlineTagId = HeadlineTagIdOf(row.Arp).Value;

                var images = projection.ImagesByCaseId.GetValueOrDefault(sdkCaseId, []);
                // row.Arp is never null here: a row without one has no headline.
                var rowSiteSets = siteSetsByArpId.GetValueOrDefault(row.Arp.Id, WorkerSiteSets.Empty);

                // The row's tags, read per PLANNING over every live ARP (see the
                // tag lookup above), EXCLUDING the headline id. The exclusion is
                // required, not defensive: the legacy area-rule path
                // (BackendConfigurationTaskWizardService.UpdateTags) pairs the
                // headline into AreaRulePlanningTags as well, so without it a
                // legacy task captions as "Flydelag - Flydelag".
                //
                // A tag id whose NAME cannot be resolved is kept as "#{id}", never
                // dropped: tag ids live in the BC database and names in the
                // items-planning one with no foreign key between them, and a
                // silently vanishing tag would make the caption disagree with the
                // Detaljer row. Same neutral form the export uses for a nameless
                // headline.
                //
                // The request's TAG FILTER is deliberately NOT applied here (the
                // pre-#1188 "selected tags only" predicate is gone): tags no longer
                // key anything, so the caption shows the row's FULL membership.
                // Filter semantics themselves are unchanged (#1188 decision 6):
                // TagIds still matches AreaRulePlanningTags only, so filtering by a
                // tag that is used solely as a headline returns nothing.
                var rowTagNames = tagIdsByPlanningId
                    .GetValueOrDefault(row.Candidate.PlanningId, [])
                    .Where(id => id != headlineTagId)
                    .Select(id => TagLabel(id, planningTagNames))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, TagNameComparer.Danish)
                    .ToList();

                // ONE model per compliance row, in exactly ONE group and, inside
                // it, exactly ONE template table (#1276). It carries its own
                // CheckListId — always the table's — because the consumer's edit
                // route reads it off the row.
                var caseModel = new ComplianceReportCaseModel
                {
                    ComplianceId = row.Candidate.ComplianceId,
                    IsOnDemand = row.Candidate.IsOnDemand,
                    SdkCaseId = sdkCaseId,
                    CheckListId = checkListId,
                    PropertyId = row.Candidate.PropertyId,
                    PropertyName = row.PropertyName ?? string.Empty,
                    Title = row.Title,
                    TaskDate = row.EffectiveTaskDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Completed = row.Completed,
                    // Case METADATA — the prototype's "Udført dato". Never an answer
                    // field (#1160 finding 7).
                    DoneAt = row.DoneAt,
                    WorkerNames = CompleterNameOf(row, completerNames),
                    CompletedBySiteId = row.Completed ? row.SdkCase?.SiteId : null,
                    AreaRulePlanningId = row.Arp?.Id,
                    WorkerSiteIds = rowSiteSets.PlanningSiteIds.ToList(),
                    TeamAssigneeIds = rowSiteSets.TeamSiteIds.ToList(),
                    Tags = rowTagNames,
                    Cells = projection.CellsByCaseId.GetValueOrDefault(sdkCaseId, new Dictionary<string, string>()),
                    ImagesCount = images.Count,
                    Images = images
                };

                if (!groupsByHeadlineId.TryGetValue(headlineTagId, out var group))
                {
                    // A headline id with no PlanningTags row keeps its OWN group
                    // with a null name (the consumer renders "#{id}").
                    group = new HeadlineGroupBuilder(
                        headlineTagId, planningTagNames.GetValueOrDefault(headlineTagId));
                    groupsByHeadlineId[headlineTagId] = group;
                }

                group.Add(caseModel, checkListId, rowTagNames);
            }

            var built = groupsByHeadlineId.Values.Select(g => g.Build(projections)).ToList();

            // Stable output order (#1188 decision 5): by CAPTION — the PDF's
            // sections are ordered "Miljøtilsyn - Brand", "… - Dokumentation",
            // "… - EL", "… - Kontrol", i.e. by the tag line, not the headline —
            // then by headline name, then by headline id.
            var result = built
                .OrderBy(g => g.TagsCaption ?? string.Empty, TagNameComparer.Danish)
                .ThenBy(g => g.HeadlineName ?? string.Empty, TagNameComparer.Danish)
                .ThenBy(g => g.HeadlineTagId ?? int.MaxValue)
                .ToList();

            return new OperationDataResult<List<ComplianceReportHeadlineGroupModel>>(true, result);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "BackendConfigurationComplianceReportService.EformColumns: {Message}", e.Message);
            return new OperationDataResult<List<ComplianceReportHeadlineGroupModel>>(false,
                $"{localizationService.GetString("ErrorWhileGettingCalendarTasks")}: {e.Message}");
        }
    }

    /// <summary>
    /// The report headline of a row: <c>AreaRulePlanning.ItemPlanningTagId</c> of
    /// its (lowest-Id live) ARP, normalised so that <c>null</c>, a null ARP and a
    /// non-positive id all mean "no headline". A <c>PlanningTag</c> with id 0
    /// cannot exist, so 0 is a cleared select, not a headline.
    /// </summary>
    private static int? HeadlineTagIdOf(AreaRulePlanning arp) =>
        arp?.ItemPlanningTagId is > 0 ? arp.ItemPlanningTagId : null;

    /// <summary>
    /// A tag's display name, or the neutral <c>#{id}</c> when the id has no
    /// <c>PlanningTags</c> row — visibly not a name, never dropped.
    /// </summary>
    private static string TagLabel(int tagId, Dictionary<int, string> planningTagNames)
    {
        var name = planningTagNames.GetValueOrDefault(tagId);
        return string.IsNullOrWhiteSpace(name) ? $"#{tagId}" : name;
    }

    /// <summary>
    /// Accumulates one headline group's rows — per template — and tag names while
    /// <see cref="EformColumns"/> walks the answered rows, and materialises the
    /// DTO once every row is in (#1276, see ComplianceReportTemplateTableModel).
    /// </summary>
    private sealed class HeadlineGroupBuilder(int? headlineTagId, string headlineName)
    {
        // Rows are appended in the response's one deterministic order (date, then
        // compliance id), so each template's list is already in that order.
        private readonly Dictionary<int, List<ComplianceReportCaseModel>> _casesByCheckListId = new();
        private readonly HashSet<string> _tagNames = new(StringComparer.OrdinalIgnoreCase);

        public void Add(ComplianceReportCaseModel caseModel, int checkListId, List<string> tagNames)
        {
            if (!_casesByCheckListId.TryGetValue(checkListId, out var cases))
            {
                cases = [];
                _casesByCheckListId[checkListId] = cases;
            }

            cases.Add(caseModel);
            _tagNames.UnionWith(tagNames);
        }

        public ComplianceReportHeadlineGroupModel Build(
            Dictionary<int, ComplianceReportEformProjector.TemplateProjection> projections)
        {
            // Tables by translated name, then id — so structurally identical
            // clones (same name, different ids) stay two adjacent tables, lower id
            // first.
            var templates = _casesByCheckListId
                .OrderBy(entry => projections[entry.Key].Schema.CheckListName ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Key)
                .Select(entry =>
                {
                    var schema = projections[entry.Key].Schema;

                    // A field removed from the form is a column only where it was ANSWERED: the
                    // projection is per template over every headline, so a table none of whose own
                    // cases has a real answer in it leaves it out (as report v2 does). A
                    // "Ikke i denne runde" cell is no answer. The table that keeps the column still
                    // shows that text for its rounds that left the field out.
                    var unansweredMerged = schema.MergedFieldIds
                        .Select(ComplianceReportEformProjector.CellKey)
                        .Where(key => !entry.Value.Any(c => c.Cells.TryGetValue(key, out var value)
                                                            && value != ComplianceReportEformProjector.NotInThisRound))
                        .ToHashSet(StringComparer.Ordinal);
                    if (unansweredMerged.Count > 0)
                    {
                        // Every cell keeps a column: drop the "Ikke i denne runde" cells of the left-out
                        // columns, on a copy (the dictionary is the projection's).
                        foreach (var caseModel in entry.Value.Where(c => c.Cells.Keys.Any(unansweredMerged.Contains)))
                        {
                            caseModel.Cells = caseModel.Cells.Where(cell => !unansweredMerged.Contains(cell.Key))
                                .ToDictionary(cell => cell.Key, cell => cell.Value);
                        }
                    }

                    return new ComplianceReportTemplateTableModel
                    {
                        CheckListId = entry.Key,
                        CheckListName = schema.CheckListName ?? string.Empty,
                        SchemaUnavailable = schema.SchemaUnavailable,
                        // A FRESH list of FRESH column objects per table.
                        // schema.Columns is the projector's cached list, shared by
                        // every table answered on that template in every headline;
                        // handing out that reference would let one table's consumer
                        // (or a later change here) reach every other table's. Keys
                        // are f{fieldId}, one per field, so DistinctBy never drops a
                        // real column; it is there so a field the SDK flattener
                        // returned twice can never reach the consumer's table, where
                        // a repeated column key throws (the guard #1188's union had).
                        Columns = schema.Columns
                            .Where(column => !unansweredMerged.Contains(column.Key))
                            .DistinctBy(column => column.Key, StringComparer.Ordinal)
                            .Select(column => new ComplianceReportColumnModel
                            {
                                Key = column.Key,
                                FieldId = column.FieldId,
                                Label = column.Label,
                                FieldType = column.FieldType
                            })
                            .ToList(),
                        Cases = entry.Value
                    };
                })
                .ToList();

            return new ComplianceReportHeadlineGroupModel
            {
                HeadlineTagId = headlineTagId,
                HeadlineName = headlineName,
                // Distinct union of the group's tag names, alphabetical, joined
                // " - " (hyphen-minus with spaces — the PDF's separator, NOT the
                // en dash the export uses for empty cells).
                TagsCaption = string.Join(" - ", _tagNames.OrderBy(n => n, TagNameComparer.Danish)),
                Templates = templates
            };
        }
    }

    // ------------------------------------------------------------------
    // Shared-builder input / output shapes
    // ------------------------------------------------------------------

    /// <summary>"all": done AND open. The only status Overview ever asks for.</summary>
    private const string StatusAll = "all";

    /// <summary>
    /// Everything <see cref="BuildCandidateSet"/> filters on. A type rather than a
    /// parameter list so that Index and Overview cannot drift apart by one caller
    /// quietly gaining an argument.
    /// </summary>
    private sealed class CandidateFilter
    {
        public int? PropertyId { get; init; }
        /// <summary>
        /// Only the rounds of these plannings (the Status tab's controls, p4s3). Null = today's behaviour: every
        /// existing caller leaves it null.
        /// </summary>
        public IReadOnlyCollection<int> PlanningIds { get; init; }
        public List<int> BoardIds { get; init; }
        public List<int> TagIds { get; init; }
        public List<int> SiteIds { get; init; }
        /// <summary>Already normalised to a date by the caller.</summary>
        public DateTime DateFrom { get; init; }
        /// <summary>Already normalised to an end-of-day boundary by the caller.</summary>
        public DateTime DateTo { get; init; }
        /// <summary>"open" | "done" | "all"; anything else matches nothing, as before.</summary>
        public string Status { get; init; }

        /// <summary>
        /// Whether to fill the occurrence display fields (IsAllDay, StartHour,
        /// Duration, DoneAt). Index passes <c>true</c> — its rows carry them.
        /// Overview passes <c>false</c>: it aggregates over PropertyId, task date
        /// and completedness only, and must not pay for enrichment it discards.
        /// This flag can change NOTHING that the filtering above reads.
        /// </summary>
        public bool ComputeDisplayFields { get; init; } = true;

        /// <summary>
        /// "Today" for the #1325 hidden-overdue rule: the Copenhagen date
        /// (<c>ComplianceFutureTaskGuard.TodayInCopenhagen</c>), read once per request.
        /// Required, so every view states it and Oversigt, Detaljer and Rapport hide the
        /// same missed occurrences across midnight (#1374). Overview passes the value it
        /// classifies overdue rows against, so the two can never disagree.
        /// </summary>
        public required DateTime Today { get; init; }

        /// <summary>
        /// #1332 — add the planned, not-yet-deployed occurrences after <see cref="Today"/>
        /// (phase P). Only <see cref="Index"/> sets it, and only when its caller asks:
        /// Detaljer and its export. Oversigt keeps counting deployed occurrences, and
        /// Rapport is a report of answers, which a planned occurrence has none of.
        /// </summary>
        public bool IncludeProjected { get; init; }

        /// <summary>
        /// #5467 — add the completed cases of "no repeat" tasks, which have no Compliance
        /// row (see <see cref="LoadOnDemandCompletionCandidates"/>). <see cref="Index"/>
        /// and <see cref="EformColumns"/> set it: Detaljer and Rapport list what was done.
        /// Oversigt does NOT: an on-demand completion has no deadline, so it was never due
        /// and must not move the compliance percentage.
        /// </summary>
        public bool IncludeOnDemandCompletions { get; init; }

        /// <summary>
        /// The Copenhagen date phase P projects AFTER — see <see cref="LoadProjectionSources"/>.
        /// Read only when <see cref="IncludeProjected"/> is set.
        /// </summary>
        public DateTime ProjectionToday { get; init; }
    }

    /// <summary>What phase P reads — see <see cref="LoadProjectionSources"/>.</summary>
    private sealed class ProjectionSources
    {
        /// <summary>First projected day (tomorrow at the earliest).</summary>
        public DateTime From { get; init; }
        /// <summary>Last projected day, inclusive.</summary>
        public DateTime To { get; init; }
        public List<(AreaRulePlanning Arp, Planning Planning)> Series { get; init; }
        public Dictionary<int, CalendarConfiguration> CalConfigByArpId { get; init; }
        public Dictionary<int, Dictionary<DateTime, CalendarOccurrenceException>> ExceptionsByArpAndDate { get; init; }
        /// <summary>
        /// (PlanningId, Deadline date) of every Compliance row, any workflow state, dated
        /// in the window or on an exception's original date — the only dates phase P
        /// looks up.
        /// </summary>
        public HashSet<(int PlanningId, DateTime Date)> MaterialisedDates { get; init; }
        /// <summary>"{planningId}:{CompletedPeriodKey}" of every completed period overlapping the projection.</summary>
        public HashSet<string> CompletedPeriods { get; init; }
        /// <summary>A planning name per planning — the title fallback of a projected row.</summary>
        public Dictionary<int, string> ItemNameByPlanningId { get; init; }

        public bool IsMaterialised(int planningId, DateTime date) => MaterialisedDates.Contains((planningId, date.Date));
    }

    /// <summary>What phases A-C produce.</summary>
    private sealed class CandidateSet
    {
        public List<MatchedRow> MatchedRows { get; init; }
        /// <summary>Board id → name, one entry per board (not per row). Index's phases D/E read it.</summary>
        public Dictionary<int, string> BoardNamesById { get; init; }
    }

    /// <summary>
    /// The four fields the Oversigt aggregation reads. <c>TaskDate</c> is the
    /// yyyy-MM-dd STRING (as on <see cref="ComplianceReportRowModel.TaskDate"/>)
    /// rather than a DateTime, so the prototype's unparseable-date branch is
    /// expressible and testable.
    /// </summary>
    internal sealed class OverviewCandidate
    {
        public int PropertyId { get; init; }
        public string PropertyName { get; init; }
        public string TaskDate { get; init; }
        public bool Completed { get; init; }
    }

    // ------------------------------------------------------------------
    // Enrichment helpers. Each takes the row set it must cover, so the same
    // code serves "the page" (phase E) and "the match set" (a display-column
    // sort in phase D).
    // ------------------------------------------------------------------

    private async Task<Dictionary<int, AreaRulePlanning>> LoadArpDetails(List<MatchedRow> rows)
    {
        var ids = rows.Where(r => r.Arp != null).Select(r => r.Arp.Id).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, AreaRulePlanning>();

        return await backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => ids.Contains(x.Id))
            .Include(x => x.AreaRule)
            .ThenInclude(x => x.AreaRuleTranslations)
            .Include(x => x.PlanningSites)
            .ToDictionaryAsync(x => x.Id);
    }

    /// <summary>
    /// "Udført af" (#1333): the name of the ONE worker who completed each COMPLETED
    /// row's case, keyed by SDK case id. The completer is <c>Case.SiteId</c> — set by
    /// the device and by the calendar's complete modal — never the assignment, which
    /// lists every assignee and every live team member.
    /// </summary>
    /// <remarks>
    /// Sites are read WITHOUT a workflow-state filter: a worker removed since still
    /// did the work. A case whose <c>SiteId</c> is null or no longer resolves falls
    /// back to the items-planning mirror, <c>PlanningCase.DoneByUserName</c>; with
    /// neither, the case has no entry and the row shows nobody — never the assignees.
    /// </remarks>
    private async Task<Dictionary<int, string>> LoadCompleterNames(
        List<MatchedRow> rows, SdkDbContext sdkDbContext)
    {
        var completedCases = rows
            .Where(r => r.Completed && r.SdkCase != null)
            .Select(r => r.SdkCase)
            .DistinctBy(c => c.Id)
            .ToList();
        var names = new Dictionary<int, string>();
        if (completedCases.Count == 0) return names;

        var siteIds = completedCases
            .Where(c => c.SiteId.HasValue)
            .Select(c => c.SiteId.Value)
            .Distinct()
            .ToList();
        var siteNamesById = siteIds.Count > 0
            ? await sdkDbContext.Sites
                .Where(s => siteIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Name)
            : new Dictionary<int, string>();

        foreach (var sdkCase in completedCases)
        {
            if (sdkCase.SiteId is { } siteId
                && siteNamesById.TryGetValue(siteId, out var name)
                && !string.IsNullOrEmpty(name))
            {
                names[sdkCase.Id] = name;
            }
        }

        var unresolved = completedCases.Select(c => c.Id).Where(id => !names.ContainsKey(id)).ToList();
        if (unresolved.Count > 0)
        {
            var mirrored = await itemsPlanningPnDbContext.PlanningCases
                .Where(pc => unresolved.Contains(pc.MicrotingSdkCaseId)
                             && pc.DoneByUserName != null && pc.DoneByUserName != "")
                .OrderByDescending(pc => pc.Id)
                .Select(pc => new { pc.MicrotingSdkCaseId, pc.DoneByUserName })
                .ToListAsync();
            foreach (var pc in mirrored)
            {
                names.TryAdd(pc.MicrotingSdkCaseId, pc.DoneByUserName);
            }
        }

        return names;
    }

    private static List<string> CompleterNameOf(MatchedRow row, Dictionary<int, string> completerNames) =>
        completerNames.TryGetValue(row.Candidate.MicrotingSdkCaseId, out var name) ? [name] : [];

    /// <summary>
    /// The two worker-site sets one ARP resolves to. <see cref="AllSiteIds"/> is what
    /// the worker COLUMN renders; <see cref="PlanningSiteIds"/> is the assignment the
    /// complete-event modal acts on. They differ only for a worker-tag ("team")
    /// assignment, and the difference is deliberate — see the <c>WorkerSiteIds</c>
    /// assignment in <see cref="Index"/>.
    /// </summary>
    /// <param name="PlanningSiteIds">The ARP's own non-removed <c>PlanningSites</c>
    /// site ids, in row order and without de-duplication: exactly the list the
    /// pre-#1232 projection produced.</param>
    /// <param name="AllSiteIds"><paramref name="PlanningSiteIds"/> followed by the live
    /// members of every worker tag the ARP is assigned to, appended only when not
    /// already present.</param>
    /// <param name="TeamSiteIds">The live members of every worker tag the ARP is
    /// assigned to, de-duplicated among themselves and grouped in tag order — tag by
    /// tag, but with the members WITHIN one tag in the membership set's own unspecified
    /// enumeration order — and WITHOUT the
    /// <paramref name="PlanningSiteIds"/> PREFIX that <paramref name="AllSiteIds"/>
    /// carries. It is not the complement of that half: a site that is both an explicit
    /// assignee and a live team member appears here AND in
    /// <paramref name="PlanningSiteIds"/>, because the two are separate halves the
    /// client unions rather than a partition (see
    /// <c>CalendarTaskResponseModel.TeamAssigneeIds</c>, which says the same of the
    /// calendar's pair). Empty for an ARP with no worker tag. This is the row's team
    /// assignment (#1236) — <c>ComplianceReportRowModel.TeamAssigneeIds</c>.</param>
    private sealed record WorkerSiteSets(
        List<int> PlanningSiteIds, List<int> AllSiteIds, List<int> TeamSiteIds)
    {
        /// <summary>The all-empty value used for a row with no ARP. Three distinct
        /// lists, and never handed to a caller that mutates them.</summary>
        public static WorkerSiteSets Empty => new([], [], []);
    }

    /// <summary>
    /// The SDK Site ids the worker column renders for each of the given ARPs: the
    /// explicit <c>PlanningSites</c> rows first, then the live members of any worker
    /// tag ("team") the ARP is assigned to (#1232) — plus, alongside it, the
    /// PlanningSites-only set on its own, because the two are NOT interchangeable
    /// downstream (<see cref="WorkerSiteSets"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only <see cref="Index"/> calls this: since #1333 a completed row's worker
    /// column is the completer (<see cref="LoadCompleterNames"/>), so the assignee sets
    /// feed only Detaljer's OPEN rows and the complete-event modal. Rapport
    /// (<see cref="EformColumns"/>) names the completer alone.
    /// </para>
    /// <para>
    /// Additive by construction: the PlanningSites half is appended first, in its
    /// original order and without de-duplication, and tag members are appended only
    /// when not already present. An ARP with no worker tags therefore gets an
    /// <c>AllSiteIds</c> list identical to the one the old projection produced — and
    /// <c>PlanningSiteIds</c> is that same half, kept separately rather than
    /// recomputed, so the narrow set can never drift from the wide one's prefix.
    /// </para>
    /// <para>
    /// Membership is resolved per TAG rather than flattened, because the worker column
    /// has to attribute members to the right row. It is ONE batched round trip covering
    /// every distinct worker tag on the page — not one round trip per tag — and none at
    /// all when no row on the page is team-assigned.
    /// </para>
    /// </remarks>
    private async Task<Dictionary<int, WorkerSiteSets>> ResolveWorkerSiteIdsByArpId(
        List<int> arpIds, Dictionary<int, AreaRulePlanning> arpDetailsById)
    {
        var siteIdsByArpId = new Dictionary<int, WorkerSiteSets>();
        if (arpIds.Count == 0)
        {
            return siteIdsByArpId;
        }

        // Each team link comes with its event's PropertyId (#1256): a team is expanded
        // only to its live members linked to the event's own property — the set the
        // deploy resolver sends the event to — so the worker column never names a
        // member on another property. Joined here rather than read off
        // arpDetailsById, which does not cover every ARP id (see the no-detail branch).
        var workerTagLinks = await backendConfigurationPnDbContext.AreaRulePlanningWorkerTags
            .Where(x => arpIds.Contains(x.AreaRulePlanningId))
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Join(backendConfigurationPnDbContext.AreaRulePlannings,
                wt => wt.AreaRulePlanningId, arp => arp.Id,
                (wt, arp) => new { wt.AreaRulePlanningId, arp.PropertyId, wt.TagId })
            .ToListAsync();

        var workerTagIdsByArpId = workerTagLinks
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.TagId).Distinct().ToList());
        var propertyIdByArpId = workerTagLinks
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g.First().PropertyId);

        var memberSiteIdsByPropertyAndTag = await workerTagMembershipService
            .GetLiveMemberSiteIdsByPropertyAndTagAsync(workerTagLinks
                .Select(x => (x.PropertyId, x.TagId))
                .Distinct()
                .ToList())
            .ConfigureAwait(false);

        foreach (var arpId in arpIds)
        {
            var planningSiteIds = new List<int>();

            if (arpDetailsById.TryGetValue(arpId, out var detail))
            {
                planningSiteIds.AddRange((detail.PlanningSites ?? new List<PlanningSite>())
                    .Where(ps => ps.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(ps => ps.SiteId));
            }
            else if (!workerTagIdsByArpId.ContainsKey(arpId))
            {
                // No detail and no team: the pre-#1232 code left such an ARP out of
                // the dictionary entirely. Keep doing that.
                continue;
            }

            // The team half on its own first, then appended to the PlanningSites half.
            // Building AllSiteIds FROM teamSiteIds rather than re-walking the tags is
            // what keeps AllSiteIds order-identical to the single-pass version this
            // replaces: teamSiteIds is de-duped in tag order, so appending it yields
            // exactly the order that loop produced.
            var teamSiteIds = new List<int>();
            var seenTeamSiteIds = new HashSet<int>();
            foreach (var tagId in workerTagIdsByArpId.GetValueOrDefault(arpId, []))
            {
                if (!propertyIdByArpId.TryGetValue(arpId, out var arpPropertyId)
                    || !memberSiteIdsByPropertyAndTag.TryGetValue((arpPropertyId, tagId), out var memberSiteIds)) continue;
                foreach (var siteId in memberSiteIds)
                {
                    if (seenTeamSiteIds.Add(siteId))
                    {
                        teamSiteIds.Add(siteId);
                    }
                }
            }

            var allSiteIds = new List<int>(planningSiteIds);
            var seenAllSiteIds = new HashSet<int>(planningSiteIds);
            foreach (var siteId in teamSiteIds)
            {
                if (seenAllSiteIds.Add(siteId))
                {
                    allSiteIds.Add(siteId);
                }
            }

            siteIdsByArpId[arpId] = new WorkerSiteSets(planningSiteIds, allSiteIds, teamSiteIds);
        }

        return siteIdsByArpId;
    }

    /// <summary>
    /// The properties Oversigt lists even when they have nothing in the window
    /// (#1278) — the one place this rule is argued; every other mention points here.
    ///
    /// <para>
    /// Oversigt is a per-property SUMMARY, not a list of occurrences: a property
    /// whose tasks simply are not due this period must read "0 overdue, no
    /// percentage" rather than vanish. A customer reported exactly that — a
    /// property whose yearly tasks fall just outside the default year-to-date
    /// window was absent from the page while still being selectable in its own
    /// property filter. Detaljer and Rapport ARE occurrence lists and keep their
    /// empty result; <see cref="BuildCandidateSet"/> is untouched.
    /// </para>
    ///
    /// <para>
    /// Only when NO calendar/tag/employee filter is set. Those filters are the
    /// user narrowing the page to what matches them, and seeding every property
    /// would answer an employee filter with properties that worker has nothing to
    /// do with. A property picked in the PROPERTY filter is still listed: "how is
    /// this property doing" deserves a row even when the answer is "nothing due".
    /// </para>
    ///
    /// <para>
    /// The predicate is the one <c>GetCommonDictionary</c> uses verbatim
    /// (non-removed, nothing else), because that endpoint fills the very property
    /// filter on this page — a property selectable there and missing here is the
    /// reported bug. A soft-removed property is in neither: <see cref="BuildCandidateSet"/>
    /// drops its occurrences too (#1531), so <see cref="Aggregate"/>'s lazy branch
    /// cannot bring it back.
    /// </para>
    /// </summary>
    private async Task<Dictionary<int, string>> LoadAlwaysListedProperties(
        ComplianceReportOverviewRequestModel requestModel)
    {
        var narrowedByFilter = requestModel.BoardIds is { Count: > 0 }
                               || requestModel.TagIds is { Count: > 0 }
                               || requestModel.SiteIds is { Count: > 0 };
        if (narrowedByFilter)
        {
            return new Dictionary<int, string>();
        }

        var query = backendConfigurationPnDbContext.Properties
            .AsNoTracking()
            .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed);

        if (requestModel.PropertyId.HasValue)
        {
            query = query.Where(p => p.Id == requestModel.PropertyId.Value);
        }

        return await query
            .Select(p => new { p.Id, p.Name })
            .ToDictionaryAsync(p => p.Id, p => p.Name);
    }

    private async Task<Dictionary<int, string>> LoadPropertyNames(List<MatchedRow> rows)
    {
        var ids = rows.Select(r => r.Candidate.PropertyId).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, string>();

        return await backendConfigurationPnDbContext.Properties
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name);
    }

    private static void ApplyTitles(
        List<MatchedRow> rows, Dictionary<int, AreaRulePlanning> arpDetailsById, int userLanguageId)
    {
        foreach (var row in rows)
        {
            // An occurrence-level title override wins over the series title.
            if (!string.IsNullOrEmpty(row.Exception?.Title))
            {
                row.Title = row.Exception.Title;
                continue;
            }

            var detail = row.Arp != null ? arpDetailsById.GetValueOrDefault(row.Arp.Id) : null;
            row.Title = CalendarService.ResolveTaskTitle(
                detail?.AreaRule?.AreaRuleTranslations, userLanguageId, row.Candidate.ItemName);
        }
    }

    private static void ApplyPropertyNames(List<MatchedRow> rows, Dictionary<int, string> propertyNamesById)
    {
        foreach (var row in rows)
        {
            row.PropertyName = propertyNamesById.GetValueOrDefault(row.Candidate.PropertyId, string.Empty);
        }
    }

    private static void ApplyBoardNames(List<MatchedRow> rows, Dictionary<int, string> boardNamesById)
    {
        foreach (var row in rows)
        {
            row.BoardName = boardNamesById.GetValueOrDefault(row.EffectiveBoardId, string.Empty);
        }
    }

    /// <summary>
    /// Cuts an over-long unpaged result to <see cref="MaxRowsReturned"/>, keeping the
    /// given order. PLANNED rows (#1332) go first, furthest-future first: they are the
    /// newest rows, so under the default taskDate-descending sort a plain Take would
    /// fill the cap with planned occurrences and evict the deployed history the report
    /// exists for. Only once no planned row is left to drop is the tail of the deployed
    /// rows truncated, as before.
    /// </summary>
    private static List<MatchedRow> CapRows(List<MatchedRow> sorted, out int plannedDropped, out int realDropped)
    {
        var excess = sorted.Count - MaxRowsReturned;
        var dropped = sorted
            .Where(r => r.IsProjected)
            .OrderByDescending(r => r.EffectiveTaskDate)
            .ThenByDescending(r => r.Candidate.PlanningId)
            .Take(Math.Max(0, excess))
            .ToHashSet();
        plannedDropped = dropped.Count;

        var kept = sorted.Where(r => !dropped.Contains(r)).ToList();
        realDropped = Math.Max(0, kept.Count - MaxRowsReturned);
        return kept.Take(MaxRowsReturned).ToList();
    }

    // ------------------------------------------------------------------
    // Sorting
    // ------------------------------------------------------------------

    private static class SortKeys
    {
        public const string TaskDate = "taskdate";
        public const string Title = "title";
        public const string PropertyName = "propertyname";
        public const string BoardName = "boardname";
        public const string Completed = "completed";
        public const string DoneAt = "doneat";
    }

    /// <summary>
    /// Maps a caller-supplied sort key onto the allowed set, case-insensitively.
    /// Null, empty and unknown keys all fall back to <c>taskDate</c> — an unknown
    /// key must never throw.
    /// </summary>
    private static string NormaliseSortKey(string sort)
    {
        var key = (sort ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            SortKeys.Title => SortKeys.Title,
            SortKeys.PropertyName => SortKeys.PropertyName,
            SortKeys.BoardName => SortKeys.BoardName,
            SortKeys.Completed => SortKeys.Completed,
            SortKeys.DoneAt => SortKeys.DoneAt,
            _ => SortKeys.TaskDate
        };
    }

    private static List<MatchedRow> Sort(List<MatchedRow> rows, string sortKey, bool descending)
    {
        // ComplianceId is the tiebreak everywhere, so paging is stable: two
        // rows that compare equal on the requested key must not swap between page
        // requests.
        IOrderedEnumerable<MatchedRow> ordered = sortKey switch
        {
            SortKeys.Title => descending
                ? rows.OrderByDescending(r => r.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(r => r.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            SortKeys.PropertyName => descending
                ? rows.OrderByDescending(r => r.PropertyName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(r => r.PropertyName ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            SortKeys.BoardName => descending
                ? rows.OrderByDescending(r => r.BoardName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(r => r.BoardName ?? string.Empty, StringComparer.OrdinalIgnoreCase),
            SortKeys.Completed => descending
                ? rows.OrderByDescending(r => r.Completed)
                : rows.OrderBy(r => r.Completed),
            // Nulls last in BOTH directions: an unfinished task has no completion
            // date, and it does not belong at the top of "sorted by completion".
            SortKeys.DoneAt => descending
                ? rows.OrderBy(r => r.DoneAt.HasValue ? 0 : 1).ThenByDescending(r => r.DoneAt)
                : rows.OrderBy(r => r.DoneAt.HasValue ? 0 : 1).ThenBy(r => r.DoneAt),
            // taskDate sorts on the EFFECTIVE DateTime (not the yyyy-MM-dd string
            // the old code sorted on — same order for that format, but no longer
            // dependent on the format), with StartHour ascending as the tiebreak
            // in both directions.
            _ => descending
                ? rows.OrderByDescending(r => r.EffectiveTaskDate).ThenBy(r => r.StartHour)
                : rows.OrderBy(r => r.EffectiveTaskDate).ThenBy(r => r.StartHour)
        };

        // Projected rows (#1332) all carry ComplianceId 0, so they are ordered among
        // themselves by planning and date. On-demand completions (#5467) carry it too,
        // and one planning may hold several on one day: the SDK case id settles them.
        return ordered
            .ThenBy(r => r.Candidate.ComplianceId)
            .ThenBy(r => r.Candidate.PlanningId)
            .ThenBy(r => r.EffectiveTaskDate)
            .ThenBy(r => r.Candidate.MicrotingSdkCaseId)
            .ToList();
    }

    // ------------------------------------------------------------------
    // Internal row shapes
    // ------------------------------------------------------------------

    /// <summary>The phase-A projection: the only Compliance columns anything reads.</summary>
    // internal, not private: EF Core materialises this type from a projection,
    // and a compiled expression tree cannot construct a private nested type.
    internal sealed class CandidateRow
    {
        public int ComplianceId { get; set; }
        public string ItemName { get; set; }
        public int PlanningId { get; set; }
        public int PropertyId { get; set; }
        public DateTime Deadline { get; set; }
        /// <summary>The round's original date, for a task with field frequencies; null for every other row.</summary>
        public DateTime? OriginalDate { get; set; }
        public int MicrotingSdkCaseId { get; set; }
        public string WorkflowState { get; set; }
        /// <summary>
        /// #5467 — a completion of a "no repeat" task, read from items-planning
        /// PlanningCases: no Compliance row backs it (<see cref="ComplianceId"/> is 0) and
        /// its <see cref="Deadline"/> is its done date.
        /// </summary>
        public bool IsOnDemand { get; set; }
    }

    /// <summary>The phase-B projection: the only SDK Case columns anything reads.</summary>
    internal sealed class SdkCaseInfo
    {
        public int Id { get; set; }
        public int? Status { get; set; }
        public DateTime? DoneAt { get; set; }
        public DateTime? DoneAtUserModifiable { get; set; }
        public int? CheckListId { get; set; }
        /// <summary>The worker who completed the case (#1333) — "Udført af".</summary>
        public int? SiteId { get; set; }
    }

    /// <summary>A row that survived phase C, carrying what phases D and E need.</summary>
    private sealed class MatchedRow
    {
        public CandidateRow Candidate { get; init; }
        public AreaRulePlanning Arp { get; init; }
        public CalendarOccurrenceException Exception { get; init; }
        public DateTime EffectiveTaskDate { get; init; }
        public int EffectiveBoardId { get; init; }
        public bool Completed { get; init; }
        public SdkCaseInfo SdkCase { get; init; }
        public bool IsAllDay { get; init; }
        public double StartHour { get; init; }
        public double Duration { get; init; }
        public DateTime? DoneAt { get; init; }
        /// <summary>#1332 — a planned occurrence with no Compliance row (phase P).</summary>
        public bool IsProjected { get; init; }

        // Display columns, filled by the ApplyX helpers over either the page or
        // (for a display-column sort) the whole match set.
        public string Title { get; set; }
        public string PropertyName { get; set; }
        public string BoardName { get; set; }
    }

    /// <summary>
    /// The rounds of the Status tab (p4s3): the Compliance rows of <paramref name="planningIds"/> whose own deadline
    /// lies in [<paramref name="from"/>, <paramref name="to"/>], done or not, through the same phases A-C as the
    /// Compliance page, so #1371 (done by another worker), #1325 (hidden overdue) and the removed-row rules agree with
    /// it. The window is widened at both ends before the deadline cut: the start by
    /// <see cref="CompletedLogPlacement.DeadlineReachDays"/>, because phase C places a completed round on its done
    /// date and drops one done before the window, so a January round done on 30 December would otherwise be lost; the end to
    /// today, so a round done after the period is found. No projection, no on-demand completions.
    /// </summary>
    internal async Task<IReadOnlyList<Infrastructure.Models.ComplianceStatus.ControlRound>> ReadControlRoundsAsync(
        IReadOnlyCollection<int> planningIds, IReadOnlyCollection<int> propertyIds, DateTime from, DateTime to, DateTime today, CancellationToken ct = default)
    {
        if (planningIds.Count == 0) return [];
        await CatchUpPastOccurrencesAsync(propertyIds);
        var fromDate = from.Date;
        var toDate = to.Date;
        var sdkCore = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdkDbContext = sdkCore.DbContextHelper.GetDbContext();
        var candidateSet = await BuildCandidateSet(
            new CandidateFilter
            {
                PlanningIds = planningIds,
                DateFrom = fromDate.AddDays(-CompletedLogPlacement.DeadlineReachDays),
                DateTo = EndOfDay(toDate > today.Date ? toDate : today.Date),
                Status = StatusAll,
                ComputeDisplayFields = true,
                Today = today
            },
            sdkDbContext);
        ct.ThrowIfCancellationRequested();
        return candidateSet.MatchedRows
            .Where(x => x.Candidate.Deadline.Date >= fromDate && x.Candidate.Deadline.Date <= toDate)
            .Select(x => new Infrastructure.Models.ComplianceStatus.ControlRound(
                x.Candidate.ComplianceId,
                x.Candidate.PlanningId,
                x.Candidate.PropertyId,
                x.Candidate.MicrotingSdkCaseId,
                x.Candidate.Deadline,
                x.Completed,
                x.Completed ? CompletedLogPlacement.DoneDate(x.SdkCase?.DoneAtUserModifiable, x.SdkCase?.DoneAt) : null,
                x.SdkCase?.SiteId,
                x.Candidate.WorkflowState == Constants.WorkflowStates.Removed))
            .ToList();
    }

    private async Task CatchUpPastOccurrencesAsync(IReadOnlyCollection<int>? propertyIds)
    {
        try
        {
            if (pastOccurrenceCatchUpService == null) return;
            await pastOccurrenceCatchUpService.CatchUpAsync(propertyIds, bypassThrottle: false, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Never fail a list read because the catch-up failed; the list shows what exists.
            logger.LogError(e, "Past-occurrence catch-up failed before a list read");
        }
    }
}
