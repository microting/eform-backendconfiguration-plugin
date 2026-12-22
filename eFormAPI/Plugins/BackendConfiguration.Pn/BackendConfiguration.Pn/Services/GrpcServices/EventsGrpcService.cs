using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Documents;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.LiveChanges;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Google.Protobuf;
using Grpc.Core;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Delegates.CaseUpdate;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;
using SdkDataItem = Microting.eForm.Infrastructure.Models.DataItem;
using SdkElement = Microting.eForm.Infrastructure.Models.Element;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// gRPC adapter for the mobile "Event" feature.
/// Read-only RPCs (ListProperties / ListBoards / ListEvents) reuse the existing
/// Properties + Calendar service paths and reshape the result into the
/// microting.events wire contract. CompleteEvent performs the SDK-case
/// completion inline (mirroring CompliancesGrpcService.UpdateComplianceCase,
/// lines 159-174) for two reasons:
/// (1) the Event flow has no form data, so <c>core.CaseUpdate</c> with empty
///     field/checklist lists would be a no-op anyway; and
/// (2) the JSON-side parity, <c>BackendConfigurationCalendarService.ToggleComplete</c>
///     (line 1272), is a TODO stub returning <c>OperationResult(true)</c> — there
///     is no real implementation to delegate to.
/// SetComment stores worker-supplied comment text on the SDK case row's
/// existing free-form <c>Custom</c> column, JSON-encoded under an
/// <c>event_comment</c> envelope (see <see cref="SetComment"/> docs for the
/// rationale and collision analysis). No new EF entity / migration is
/// introduced.
/// UploadPhoto / RemovePhoto extend the same <c>Custom</c> envelope with an
/// <c>event_photos</c> array carrying <c>{slot, uploaded_data_id, ts_unix,
/// content_type}</c> per slot. Bytes are written to S3 via the eFormCore SDK's
/// <c>core.PutFileToS3Storage</c> (same path as
/// <c>BackendConfigurationTaskManagementService.CreateTask</c>); a row in the
/// SDK <c>uploaded_data</c> table tracks file metadata. RemovePhoto soft-
/// deletes the <c>UploadedData</c> row (<c>WorkflowState=Removed</c>) and
/// drops the slot entry from the envelope. Mobile clients consume those
/// photos via the dedicated photos-sync stream and render them in the
/// PhotoGrid surface; the <c>Event.attachments</c> wire field is reserved
/// for web-uploaded calendar files (see the 2026-05-19 design spec) and
/// is empty on this path. No new EF entity / migration is introduced; the
/// photo-upload pipeline reuses the existing TaskManagement S3 /
/// UploadedData pattern.
/// StreamEventChanges is a poll-based server stream: the server emits a
/// snapshot at subscribe time, then re-queries every ~5s and diffs against
/// the previous result by JSON state-hash to emit <c>upserted</c> for
/// new/changed tasks and <c>removed_id</c> for tasks that fell out of the
/// watch window. v2 will likely replace this with an event-bus push model
/// once the JSON write paths emit change notifications. See
/// <see cref="StreamEventChanges"/> for poll-window semantics.
///
/// Known divergences from the canonical
/// <c>BackendConfigurationCompliancesService.Update</c> JSON path.
/// CompleteEvent NOW performs (added in this PR):
/// <list type="bullet">
///   <item><description>SDK <c>Case</c> row update (DoneAt, DoneAtUserModifiable,
///     SiteId, Status=100, WorkflowState=Created — the latter REVIVES a
///     missed-deadline case whose WorkflowState was 'removed' so the admin
///     "filled cases" view can pick it up) — mirrors
///     <c>BackendConfigurationCompliancesService.cs:234-260</c>.</description></item>
///   <item><description><c>CaseUpdateDelegate</c> broadcast — mirrors lines
///     262-270; downstream subscribers (e.g. follow-on automation) get
///     notified the same way as on the angular admin path.</description></item>
///   <item><description><c>PlanningCaseSite</c> row update (Status=100,
///     MicrotingSdkCaseId, MicrotingSdkCaseDoneAt, DoneByUserId,
///     DoneByUserName) — mirrors lines 307-318.</description></item>
///   <item><description><c>PlanningCase</c> row update (Status=100,
///     WorkflowState=Processed, MicrotingSdkCaseDoneAt, DoneByUserId,
///     DoneByUserName) — mirrors lines 320-335.</description></item>
///   <item><description><c>core.CaseDelete</c> of the underlying microting
///     case — mirrors lines 373-389. This soft-deletes the SDK Case
///     (<c>WorkflowState='Removed'</c>) and writes a <c>CaseVersions</c>
///     snapshot row, matching the parity-harness's observed angular end
///     state. Required for s2/s3/s5 parity.</description></item>
/// </list>
/// Still omitted (deferred; closing the full gap requires factoring a shared
/// completion helper — out of scope for this PR):
/// <list type="bullet">
///   <item><description><c>Property.ComplianceStatus</c> /
///     <c>ComplianceStatusThirty</c> recomputation — lines 344-371. Without
///     this, the property compliance "dot" UI elsewhere in the system will be
///     stale.</description></item>
/// </list>
/// </summary>
public partial class EventsGrpcService(
    IBackendConfigurationCalendarService calendarService,
    IBackendConfigurationPropertiesService propertiesService,
    IBackendConfigurationUserPropertyAccess userPropertyAccess,
    IGrpcSiteResolver siteResolver,
    IEFormCoreService coreHelper,
    BackendConfigurationPnDbContext dbContext,
    ItemsPlanningPnDbContext itemsPlanningPnDbContext,
    IEventDeployService eventDeployService,
    ILogger<EventsGrpcService> logger,
    // Optional so fixtures that build this class directly need not supply it; DI always does.
    IPastOccurrenceCatchUpService? pastOccurrenceCatchUpService = null,
    // Live-update hints for the SDK-only writes (package 10); optional for the same reason.
    ILiveChanges liveChanges = null,
    // Per-customer minimum app versions for GetServerInfo; optional for the same reason.
    IPluginDbOptions<BackendConfigurationBaseSettings> appSettings = null,
    // Optional so fixtures that build this class directly need not supply it; DI always does.
    // Null (fixtures only) leaves frequencies out: every round gets the whole form.
    IRoundFieldsService? roundFieldsService = null,
    // Part 4b: the facts of control-template form fields (unit, limits, rules). Null (fixtures only) sends every
    // field as today and lists no "field_rules" capability.
    IControlFormFields? controlFormFields = null,
    // Part 4b: the answer rules run on a completion. Null (fixtures only) runs no rules, as today.
    IControlRuleRunner? controlRuleRunner = null)
    : Events.EventsBase
{
    public override async Task<ListPropertiesResponse> ListProperties(
        ListPropertiesRequest request,
        ServerCallContext context)
    {
        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync();
        var accessibleIds = (await userPropertyAccess
            .GetAccessiblePropertyIdsAsync(sdkSiteId)).ToHashSet();

        // fullNames: false matches the historical mobile call (short name only).
        var result = await propertiesService.GetCommonDictionary(false);

        var response = new ListPropertiesResponse();

        if (!result.Success || result.Model == null)
        {
            return response;
        }

        foreach (var item in result.Model)
        {
            if (item.Id is null || !accessibleIds.Contains(item.Id.Value))
            {
                continue;
            }

            // Fully-qualify the gRPC Property to disambiguate from
            // EformBackendConfigurationBase.*.Entities.Property which the
            // outer `using` import also pulls into scope.
            response.Properties.Add(new BackendConfiguration.Pn.Grpc.Events.Property
            {
                Id = item.Id.Value.ToString(CultureInfo.InvariantCulture),
                Name = item.Name ?? string.Empty
            });
        }

        return response;
    }

    public override async Task<ListBoardsResponse> ListBoards(
        ListBoardsRequest request,
        ServerCallContext context)
    {
        var propertyId = ParsePropertyId(request.PropertyId);

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync();
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, propertyId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the requested property."));
        }

        var result = await calendarService.GetBoards(propertyId);

        var response = new ListBoardsResponse();

        if (!result.Success || result.Model == null)
        {
            return response;
        }

        foreach (var board in result.Model)
        {
            response.Boards.Add(new Board
            {
                Id = board.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = board.PropertyId.ToString(CultureInfo.InvariantCulture),
                Name = board.Name ?? string.Empty,
                ColorHex = board.Color ?? string.Empty
            });
        }

        return response;
    }

    public override async Task<ListEventsResponse> ListEvents(
        ListEventsRequest request,
        ServerCallContext context)
    {
        var propertyId = ParsePropertyId(request.PropertyId);

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync();
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, propertyId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the requested property."));
        }

        // Eagerly deploy SDK cases + Compliance rows for rotations inside the
        // requested window so flutter-eform can complete future events
        // (today+1, today+2) via the existing CompleteEvent path.
        await eventDeployService.EnsureDeployedAsync(
            request.PropertyId ?? string.Empty,
            request.BoardIds,
            request.FromDateKey ?? string.Empty,
            request.ToDateKey ?? string.Empty,
            sdkSiteId,
            context.CancellationToken);

        // #931 — scope mobile reads to the caller's own site. The deploy
        // pass above intentionally enumerates property-wide and narrows
        // itself; this read, which is what the worker actually sees, must
        // only return events assigned to their site. Titles/descriptions in the
        // worker's own site language. The same request as ListChanges and the
        // task reminder planner (WorkerTaskListRequest).
        var model = WorkerTaskListRequest(propertyId, request.FromDateKey ?? string.Empty,
            request.ToDateKey ?? string.Empty, sdkSiteId,
            await siteResolver.GetSiteLanguageIdAsync(sdkSiteId), TryParseBoardIds(request.BoardIds));

        var result = await calendarService.GetTasksForWeek(model);

        var response = new ListEventsResponse();

        if (!result.Success || result.Model == null)
        {
            return response;
        }

        // Batch-fetch Case.Custom for every compliance-derived task so the
        // worker-supplied comment (written by SetComment) and photo metadata
        // (written by UploadPhoto / RemovePhoto, both stored as JSON in the
        // same Custom envelope) round-trip on subsequent reads. Recurrence-
        // only tasks have no SdkCaseId and therefore no Custom slot to read.
        var envelopeByTaskId = await LoadEnvelopeByTaskIdAsync(result.Model)
            .ConfigureAwait(false);

        // Pull eForm template field structure + current values per backing
        // SDK Case so the Flutter list view can render fields inline.
        // Recurrence-only tasks (no SdkCaseId yet) get no fields.
        var fieldsByTaskId = await LoadFieldsByTaskIdAsync(result.Model, ct: context.CancellationToken)
            .ConfigureAwait(false);

        // Completeness filter: drop in-flight tasks whose eForm template
        // structure has not yet materialised. A task with EformId > 0 but no
        // entry in fieldsByTaskId represents the create→deploy race window —
        // the planning has an eForm reference but LoadFieldsByTaskIdAsync
        // returned nothing (no SDK case row, or the case has no fields yet).
        // Emitting it would produce an empty tile on the Flutter client. The
        // task is re-evaluated on the next sync/poll; once field structure
        // is loaded it flows through. Tasks with no EformId (recurrence-only
        // rows with no template attached) are always deliverable.
        var deliverable = new List<CalendarTaskResponseModel>(result.Model.Count);
        foreach (var task in result.Model)
        {
            if (task.EformId is > 0 && !fieldsByTaskId.Has(task))
            {
                logger.LogDebug(
                    "EventsGrpcService.ListEvents dropped task {TaskId} (planning {PlanningId}): eForm field structure not yet loaded; will retry on next sync",
                    task.Id, task.PlanningId);
                continue;
            }
            deliverable.Add(task);
        }

        var decorated = new List<(Event, CalendarTaskResponseModel)>(deliverable.Count);
        foreach (var task in deliverable)
        {
            if (!IsOnWorkerList(task)) continue;

            // A round without a case yet has no answers: not the first round's comment either.
            var envelope = fieldsByTaskId.IsPlannedRound(task) ? null : envelopeByTaskId.GetValueOrDefault(task.Id);

            var comment = envelope?.EventComment?.Text ?? string.Empty;

            var evt = new Event
            {
                Id = task.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = task.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = task.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = task.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(task.StartHour),
                TaskText = task.Title ?? string.Empty,
                CalendarColor = task.Color ?? string.Empty,
                Completed = task.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = task.DescriptionHtml ?? string.Empty,
                Comment = comment,
                EformId = task.EformId ?? 0,
                // Stable-identity round-trip: emit the compliance + sdk case PKs
                // so the Flutter client can persist them and echo them back on
                // every write. Server then looks them up by Id directly,
                // avoiding the fuzzy OrderBy(Deadline).First() fallback (which
                // is non-deterministic when one planning has multiple
                // compliances on the same site). 0 = recurrence-only task with
                // no backing case yet — kept legacy fallback handles that
                // path safely.
                ComplianceId = task.ComplianceId ?? 0,
                MicrotingSdkCaseId = task.SdkCaseId ?? 0,
                TaskIsExpired = task.TaskIsExpired
                // updated_at: Timestamp default (zero) — no source field in CalendarTaskResponseModel.
            };

            if (fieldsByTaskId.TryGet(task, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, task.Id, dbContext, context.CancellationToken)
                .ConfigureAwait(false);

            response.Events.Add(evt);
            decorated.Add((evt, task));
        }

        // contract_version 1: due fields, version, etag (additive).
        await DecorateReadEventsAsync(decorated).ConfigureAwait(false);

        return response;
    }

    /// <summary>
    /// Full property-scoped events list for the mobile worker's "task
    /// tracker" view. Mirror of the angular admin's
    /// <c>BackendConfigurationTaskTrackerHelper.Index</c> (no deadline
    /// window — actionable + missed + completed rotations all returned),
    /// scoped to the calling worker's site via the same per-row Worker
    /// filter that the angular path applies (TaskTrackerHelper.cs:178-192,
    /// collapsed to a single sdk-site check on this RPC since the mobile
    /// worker passes exactly one site).
    ///
    /// Permission gate is identical to <see cref="ListEvents"/>: the
    /// caller must hold a PropertyWorker access entry for
    /// <c>request.PropertyId</c> on the resolved sdk site. Per-row Worker
    /// filtering then narrows the result set to events whose planning
    /// sites include the same sdk site (so a worker who has access to a
    /// property still only sees events that target their site).
    /// </summary>
    public override async Task<ListTaskTrackerResponse> ListTaskTracker(
        ListTaskTrackerRequest request,
        ServerCallContext context)
    {
        var propertyId = request.PropertyId;

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, propertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the requested property."));
        }

        await CatchUpPastOccurrencesAsync([propertyId]).ConfigureAwait(false);

        var result = await calendarService
            .GetTaskTrackerList(propertyId, (int)sdkSiteId, await siteResolver.GetSiteLanguageIdAsync((int)sdkSiteId))
            .ConfigureAwait(false);

        var response = new ListTaskTrackerResponse();
        if (!result.Success || result.Model == null)
        {
            return response;
        }

        // Reuse the same Case.Custom envelope + eForm field-structure
        // helpers as ListEvents so writes (comments, photos, field values)
        // round-trip identically across both views.
        var envelopeByTaskId = await LoadEnvelopeByTaskIdAsync(result.Model)
            .ConfigureAwait(false);
        var fieldsByTaskId = await LoadFieldsByTaskIdAsync(result.Model, ct: context.CancellationToken)
            .ConfigureAwait(false);

        var decorated = new List<(Event, CalendarTaskResponseModel)>(result.Model.Count);
        foreach (var task in result.Model)
        {
            // A round without a case yet has no answers: not the first round's comment either.
            var envelope = fieldsByTaskId.IsPlannedRound(task) ? null : envelopeByTaskId.GetValueOrDefault(task.Id);
            var comment = envelope?.EventComment?.Text ?? string.Empty;

            var evt = new Event
            {
                Id = task.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = task.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = task.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                // plan_day_key is reused for the compliance deadline (yyyy-MM-dd)
                // so the existing flutter Drift composite PK (id, planDayKey)
                // remains stable per-rotation: a planning whose deadline rolls
                // forward generates a new (id, planDayKey) pair rather than
                // mutating an old row in place. This matches the calendar
                // path, which also fills plan_day_key with the row's date.
                PlanDayKey = task.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(task.StartHour),
                TaskText = task.Title ?? string.Empty,
                CalendarColor = task.Color ?? string.Empty,
                Completed = task.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = task.DescriptionHtml ?? string.Empty,
                Comment = comment,
                EformId = task.EformId ?? 0,
                ComplianceId = task.ComplianceId ?? 0,
                MicrotingSdkCaseId = task.SdkCaseId ?? 0,
                TaskIsExpired = task.TaskIsExpired
            };

            if (fieldsByTaskId.TryGet(task, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, task.Id, dbContext, context.CancellationToken)
                .ConfigureAwait(false);

            response.Events.Add(evt);
            decorated.Add((evt, task));
        }

        // contract_version 1: due fields, version, etag (additive).
        await DecorateReadEventsAsync(decorated).ConfigureAwait(false);

        return response;
    }

    /// <summary>
    /// Reads the parsed Case.Custom envelope back for the given calendar
    /// tasks. Compliance-derived tasks carry the SDK Case id directly on
    /// the response model (see <c>BackendConfigurationCalendarService.cs</c>
    /// line 484), so we can batch-fetch the Cases in one query and parse
    /// their <c>Custom</c> column. Recurrence-only tasks (no Case yet) are
    /// skipped — there is no envelope storage slot for them in this PR.
    /// Non-envelope or malformed Custom values degrade silently to a null
    /// entry (the caller treats that as "no comment, no photos").
    /// </summary>
    private async Task<Dictionary<int, EventCustomEnvelope?>> LoadEnvelopeByTaskIdAsync(
        IReadOnlyCollection<CalendarTaskResponseModel> tasks)
    {
        // Distinct (task.Id → SdkCaseId). Tasks with no SdkCaseId are
        // recurrence-only and have no Case row to read from.
        var taskIdToCaseId = tasks
            .Where(t => t.SdkCaseId is > 0)
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First().SdkCaseId!.Value);

        if (taskIdToCaseId.Count == 0)
        {
            return new Dictionary<int, EventCustomEnvelope?>();
        }

        var caseIds = taskIdToCaseId.Values.Distinct().ToList();

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        // Single query for every relevant Case.Custom value.
        var customByCaseId = await sdkDbContext.Cases
            .Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Custom })
            .ToDictionaryAsync(c => c.Id, c => c.Custom)
            .ConfigureAwait(false);

        var result = new Dictionary<int, EventCustomEnvelope?>(taskIdToCaseId.Count);
        foreach (var (taskId, caseId) in taskIdToCaseId)
        {
            if (!customByCaseId.TryGetValue(caseId, out var customJson))
            {
                continue;
            }

            result[taskId] = TryParseEnvelope(customJson);
        }

        return result;
    }

    /// <summary>
    /// Reads the eForm template field structure + current values for each
    /// task that has a backing SDK Case. Uses
    /// <c>core.CaseRead(caseId, language)</c> — the same path
    /// <c>CompliancesGrpcService.ReadComplianceCase</c> takes — which
    /// returns a <see cref="ReplyElement"/> with <c>ElementList</c> already
    /// populated with each <see cref="SdkDataItem"/>'s definition AND its
    /// current worker-supplied value (where one exists), so a single call
    /// per Case yields everything we need (no separate template + values
    /// dance, no N templates lookup).
    ///
    /// Recurrence-only tasks (<c>SdkCaseId &lt;= 0</c>) are skipped — there
    /// is no Case row, so no fields can be reported. Per-task SDK lookup
    /// failures (Case missing, decode error) log a warning and produce an
    /// empty list for that task; the rest of the result set is unaffected.
    ///
    /// Field flattening: <see cref="GroupElement"/>s are walked recursively
    /// so nested fields surface alongside top-level fields in a single
    /// list — Flutter's inline renderer doesn't currently distinguish
    /// nesting depth.
    /// </summary>
    private async Task<TaskFields> LoadFieldsByTaskIdAsync(
        IReadOnlyCollection<CalendarTaskResponseModel> tasks,
        bool failOnReadError = false,
        CancellationToken ct = default)
    {
        var taskIdToCaseId = tasks
            .Where(t => t.SdkCaseId is > 0)
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First().SdkCaseId!.Value);

        var result = new TaskFields();
        if (taskIdToCaseId.Count == 0)
        {
            return result;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        // Serve the eForm template (field labels/descriptions/options) in the
        // worker's own site language; fall back to the DB-first language when the
        // worker has no resolvable site or no row for that language exists.
        var siteLanguageId = await siteResolver.GetSiteLanguageIdAsync().ConfigureAwait(false);
        var language = siteLanguageId.HasValue
            ? await sdkDbContext.Languages.FirstOrDefaultAsync(l => l.Id == siteLanguageId.Value).ConfigureAwait(false)
              ?? await sdkDbContext.Languages.FirstAsync().ConfigureAwait(false)
            : await sdkDbContext.Languages.FirstAsync().ConfigureAwait(false);

        // A task with frequencies reads every round's own case: its rounds can have
        // different fields, and each has its own answers. Every other task keeps
        // today's answer, the first round's case for all its rounds.
        var withFrequencies = await TasksWithFrequenciesAsync(tasks, sdkDbContext).ConfigureAwait(false);
        result.PerRoundTaskIds.UnionWith(withFrequencies.Keys);

        foreach (var (taskId, caseId) in taskIdToCaseId)
        {
            if (result.PerRoundTaskIds.Contains(taskId)) continue;
            var fields = await ReadCaseFieldsAsync(core, sdkDbContext, language, taskId, caseId, failOnReadError)
                .ConfigureAwait(false);
            if (fields != null) result.ByTaskId[taskId] = fields;
        }

        foreach (var round in tasks
                     .Where(t => t.SdkCaseId is > 0 && result.PerRoundTaskIds.Contains(t.Id))
                     .DistinctBy(t => t.SdkCaseId))
        {
            var caseId = round.SdkCaseId!.Value;
            var fields = await ReadCaseFieldsAsync(core, sdkDbContext, language, round.Id, caseId, failOnReadError)
                .ConfigureAwait(false);
            if (fields != null) result.ByCaseId[caseId] = fields;
        }

        foreach (var round in tasks.Where(t => t.SdkCaseId is not > 0 && result.PerRoundTaskIds.Contains(t.Id)))
        {
            var fields = await PlannedRoundFieldsAsync(round, tasks, result, withFrequencies[round.Id], sdkDbContext)
                .ConfigureAwait(false);
            if (fields != null) result.ByPlannedRound[(round.Id, round.TaskDate ?? string.Empty)] = fields;
        }

        await EnrichControlFieldsAsync(
                result.ByTaskId.Values.Concat(result.ByCaseId.Values).Concat(result.ByPlannedRound.Values),
                language.Id, ct: ct)
            .ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// The fields a round without a case yet WILL have, for a task with
    /// frequencies: the field structure of a round of the same task and form
    /// that has a case, without any answer, and without the fields the round
    /// leaves out on its original date. A case's form lacks the fields its own
    /// round left out, so only a round that left out nothing this round needs
    /// can serve. Null (the row is not listed) when the list has no such round,
    /// or the left-out fields can't be worked out.
    /// </summary>
    private async Task<List<FormField>?> PlannedRoundFieldsAsync(CalendarTaskResponseModel round,
        IReadOnlyCollection<CalendarTaskResponseModel> tasks, TaskFields loaded, AreaRulePlanning arp,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        var casedRounds = tasks
            .Where(t => t.Id == round.Id && t.EformId == round.EformId && t.SdkCaseId is > 0
                        && loaded.ByCaseId.GetValueOrDefault(t.SdkCaseId!.Value) != null)
            .Select(t => t.SdkCaseId!.Value)
            .Distinct()
            .ToList();
        if (casedRounds.Count == 0 || round.EformId is not > 0
            || !DateTime.TryParseExact(round.TaskDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var shownOn))
        {
            return null;
        }

        HashSet<int> leftOut;
        ILookup<int, int> leftOutOfCases;
        try
        {
            var eformId = round.EformId.Value;
            var originalDate = await roundFieldsService!.ToOriginalDate(arp, eformId, shownOn).ConfigureAwait(false);
            leftOut = (await roundFieldsService.GetExcludedFieldIds(arp, eformId, originalDate)
                .ConfigureAwait(false)).ToHashSet();
            if (leftOut.Count > 0)
            {
                // A left-out group leaves its fields out, as the SDK does for a case.
                var groupIds = leftOut.ToList();
                leftOut.UnionWith(await sdkDbContext.Fields.AsNoTracking()
                    .Where(x => x.ParentFieldId != null && groupIds.Contains((int)x.ParentFieldId))
                    .Select(x => x.Id).ToListAsync().ConfigureAwait(false));
            }

            leftOutOfCases = (await sdkDbContext.CaseExcludedFields.AsNoTracking()
                    .Where(x => casedRounds.Contains(x.CaseId))
                    .Select(x => new { x.CaseId, x.FieldId })
                    .ToListAsync().ConfigureAwait(false))
                .ToLookup(x => x.CaseId, x => x.FieldId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e,
                "EventsGrpcService: could not work out the fields of task {TaskId} on {Day}; the round is not listed",
                round.Id, round.TaskDate);
            return null;
        }
        var templateCaseId = casedRounds.FirstOrDefault(caseId => leftOutOfCases[caseId].All(leftOut.Contains));
        if (templateCaseId == 0)
        {
            logger.LogInformation(
                "EventsGrpcService: no round of task {TaskId} in the list has every field the round on {Day} needs; the round is not listed",
                round.Id, round.TaskDate);
            return null;
        }

        return loaded.ByCaseId[templateCaseId]!.Where(f => !leftOut.Contains(f.Id)).Select(f =>
        {
            var empty = f.Clone();
            empty.Value = string.Empty;
            return empty;
        }).ToList();
    }

    /// <summary>
    /// The fields of one case, as <c>Core.CaseRead</c> gives them: a field left
    /// out of the case is not in it, not even with a default value. Null when the
    /// case has no form (yet).
    /// </summary>
    private async Task<List<FormField>?> ReadCaseFieldsAsync(eFormCore.Core core,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        Microting.eForm.Infrastructure.Data.Entities.Language language, int taskId, int caseId,
        bool failOnReadError)
    {
        try
        {
            var theCase = await core.CaseRead(caseId, language).ConfigureAwait(false);
            if (theCase?.ElementList == null)
            {
                if (failOnReadError
                    && await CaseRowExistsOrUnavailableAsync(sdkDbContext, caseId).ConfigureAwait(false))
                {
                    // contract_version 1, GetEvent only. Core.CaseRead
                    // swallows its own exceptions and returns null, so
                    // "the case exists but could not be read" is a read
                    // FAILURE, not the create->deploy window (no case
                    // row yet), which keeps answering not-found.
                    throw new RpcException(new Status(StatusCode.Unavailable,
                        "The event's form could not be read right now; retry."));
                }

                return null;
            }

            var fields = new List<FormField>();
            foreach (var element in theCase.ElementList)
            {
                CollectFieldsFromElement(element, fields);
            }

            return fields;
        }
        catch (Exception ex) when (ex is not RpcException)
        {
            logger.LogWarning(ex,
                "EventsGrpcService.LoadFieldsByTaskIdAsync: failed to load FormField for task {TaskId} (SdkCaseId={CaseId})",
                taskId, caseId);
            if (failOnReadError)
            {
                // contract_version 1, GetEvent only: a failed read is not
                // an incomplete template; the client must retry rather
                // than conclude the occurrence is gone.
                throw new RpcException(new Status(StatusCode.Unavailable,
                    "The event's form could not be read right now; retry."));
            }

            return null;
        }
    }

    /// <summary>
    /// The tasks of the list that use frequencies, with their AreaRulePlanning.
    /// One query for the whole list first: when no form in it has a field with a
    /// frequency, no task is asked.
    /// </summary>
    private async Task<Dictionary<int, AreaRulePlanning>> TasksWithFrequenciesAsync(
        IReadOnlyCollection<CalendarTaskResponseModel> tasks,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        var result = new Dictionary<int, AreaRulePlanning>();
        if (roundFieldsService == null) return result;
        var withForm = tasks.Where(t => t.SdkCaseId is > 0 && t.EformId is > 0).DistinctBy(t => t.Id).ToList();
        var eformIds = withForm.Select(t => t.EformId!.Value).Distinct().ToList();
        if (eformIds.Count == 0) return result;
        try
        {
            var anyFrequency = await sdkDbContext.Fields.AsNoTracking()
                .AnyAsync(x => x.FrequencyUnit != null && x.WorkflowState != Constants.WorkflowStates.Removed
                               && (eformIds.Contains((int)x.CheckListId!)
                                   || eformIds.Contains((int)x.CheckList.ParentId!)
                                   || eformIds.Contains((int)x.CheckList.Parent.ParentId!)))
                .ConfigureAwait(false);
            if (!anyFrequency) return result;

            var eformIdByTaskId = withForm.ToDictionary(t => t.Id, t => t.EformId!.Value);
            var taskIds = eformIdByTaskId.Keys.ToList();
            var arps = await dbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => taskIds.Contains(x.Id)).ToListAsync().ConfigureAwait(false);
            foreach (var arp in arps)
            {
                if (await roundFieldsService.UsesFrequencies(arp, eformIdByTaskId[arp.Id]).ConfigureAwait(false))
                {
                    result[arp.Id] = arp;
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The list must not fail because of frequencies: every task is listed as before this feature.
            logger.LogWarning(ex,
                "EventsGrpcService.ListEvents: could not read which tasks use field frequencies; listing every task with its first round's case");
            return new Dictionary<int, AreaRulePlanning>();
        }
    }

    /// <summary>
    /// The fields to send per calendar row. A task without frequencies has one
    /// list for all its rounds (its first round's case); a task with frequencies
    /// has one per round, by the round's SDK case, and one per round without a
    /// case yet (<see cref="PlannedRoundFieldsAsync"/>), by task and day.
    /// </summary>
    private sealed class TaskFields
    {
        public Dictionary<int, List<FormField>> ByTaskId { get; } = new();
        public Dictionary<int, List<FormField>> ByCaseId { get; } = new();
        public Dictionary<(int TaskId, string Day), List<FormField>> ByPlannedRound { get; } = new();
        public HashSet<int> PerRoundTaskIds { get; } = [];

        public bool Has(CalendarTaskResponseModel task) => TryGet(task, out _);

        /// <summary>A round of a task with frequencies that has no case yet: it has no answers, no comment either.</summary>
        public bool IsPlannedRound(CalendarTaskResponseModel task) =>
            task.SdkCaseId is not > 0 && PerRoundTaskIds.Contains(task.Id);

        public bool TryGet(CalendarTaskResponseModel task, out List<FormField> fields)
        {
            if (IsPlannedRound(task))
            {
                return ByPlannedRound.TryGetValue((task.Id, task.TaskDate ?? string.Empty), out fields!);
            }

            if (PerRoundTaskIds.Contains(task.Id))
            {
                return ByCaseId.TryGetValue(task.SdkCaseId!.Value, out fields!);
            }

            return ByTaskId.TryGetValue(task.Id, out fields!);
        }
    }

    /// <summary>
    /// The fields left out of the case's round: they have no value row and take
    /// no value. Empty without the round-fields service, and when the read fails.
    /// </summary>
    private Task<IReadOnlySet<int>> LeftOutFieldIdsAsync(eFormCore.Core core, int caseId) =>
        roundFieldsService == null
            ? Task.FromResult(LeftOutFields.None)
            : LeftOutFields.ReadAsync(core, caseId, logger);

    private void LogIgnoredValue(string operation, int caseId, int fieldId) =>
        // Never the value: it can be anything the worker typed.
        logger.LogInformation(
            "EventsGrpcService.{Operation}: ignored a value for case {CaseId} field {FieldId}; the field is not in this round",
            operation, caseId, fieldId);

    /// <summary>
    /// Walks a <see cref="SdkElement"/> tree and appends every
    /// <see cref="SdkDataItem"/> it encounters to <paramref name="target"/>
    /// as a <see cref="FormField"/>. <see cref="GroupElement"/>s recurse;
    /// <see cref="DataElement"/> / <see cref="CheckListValue"/> emit their
    /// own <c>DataItemList</c> as well as fields nested under
    /// <see cref="DataItemGroup"/>s.
    /// </summary>
    internal static void CollectFieldsFromElement(SdkElement element, List<FormField> target)
    {
        var items = new List<SdkDataItem>();
        CollectDataItems(element, items);
        target.AddRange(items.Select(MapToFormField));
    }

    /// <summary>
    /// The one walk over a form element: appends every data item to
    /// <paramref name="into"/>, in form order. A <see cref="DataElement"/> /
    /// <see cref="CheckListValue"/> gives its own <c>DataItemList</c> first,
    /// then the items of its <see cref="DataItemGroup"/>s;
    /// <see cref="GroupElement"/>s recurse.
    /// </summary>
    internal static void CollectDataItems(SdkElement element, List<SdkDataItem> into)
    {
        switch (element)
        {
            case CheckListValue clv:
                AppendItemsThenGroupItems(clv.DataItemList, clv.DataItemGroupList, into);
                break;
            case DataElement de:
                AppendItemsThenGroupItems(de.DataItemList, de.DataItemGroupList, into);
                break;
            case GroupElement ge:
                if (ge.ElementList != null)
                {
                    foreach (var child in ge.ElementList)
                    {
                        CollectDataItems(child, into);
                    }
                }
                break;
        }
    }

    private static void AppendItemsThenGroupItems(List<SdkDataItem>? items, List<DataItemGroup>? groups,
        List<SdkDataItem> into)
    {
        if (items != null) into.AddRange(items);
        if (groups == null) return;
        foreach (var group in groups)
        {
            if (group.DataItemList != null) into.AddRange(group.DataItemList);
        }
    }

    /// <summary>
    /// Per-type extraction of the worker-facing value + selectable options
    /// for a <see cref="SdkDataItem"/>. Mirrors the dispatch in
    /// <c>CompliancesGrpcService.MapDataItems</c>; types not matched here
    /// fall through to an empty value (and field_type still carries the
    /// SDK class name so the client renders an "Unknown" placeholder).
    /// For a runtime <see cref="Field"/> of type EntitySelect / EntitySearch it
    /// also sets <see cref="FormField.EntityGroupId"/> and
    /// <see cref="FormField.ValueReadable"/>, and sends <c>""</c> (never the
    /// template default <c>"0"</c>) when the field is unanswered; other types
    /// leave both unset so their event etags do not change.
    /// </summary>
    internal static FormField MapToFormField(SdkDataItem di)
    {
        var field = new FormField
        {
            Id = di.Id,
            Label = di.Label ?? string.Empty,
            Description = di.Description?.InderValue ?? string.Empty,
            FieldType = di is Field sdkField ? sdkField.FieldType : di.GetType().Name,
            Required = di.Mandatory
        };

        switch (di)
        {
            case Date d:
                field.Value = d.DefaultValue ?? string.Empty;
                break;
            case Microting.eForm.Infrastructure.Models.Number n:
                field.Value = n.DefaultValue.ToString(CultureInfo.InvariantCulture);
                break;
            case NumberStepper ns:
                field.Value = ns.DefaultValue.ToString(CultureInfo.InvariantCulture);
                break;
            case Text t:
                field.Value = t.Value ?? string.Empty;
                break;
            case Comment c:
                field.Value = c.Value ?? string.Empty;
                break;
            case CheckBox cb:
                field.Value = cb.Selected ? "1" : "0";
                break;
            case ShowPdf sp:
                field.Value = sp.Value ?? string.Empty;
                break;
            case SaveButton sb:
                field.Value = sb.Value ?? string.Empty;
                break;
            case SingleSelect ss:
                // Template-only path (dead in practice — CheckRead always wraps
                // fields as Models.Field, not as SingleSelect — but kept for
                // defensive completeness). No per-case selection available here,
                // so fall back to the kvp.Selected flag.
                AppendKeyValuePairOptions(ss.KeyValuePairList, field, Array.Empty<string>());
                break;
            case MultiSelect ms:
                AppendKeyValuePairOptions(ms.KeyValuePairList, field, Array.Empty<string>());
                break;
            case EntitySearch es:
                field.Value = es.DefaultValue.ToString(CultureInfo.InvariantCulture);
                break;
            case EntitySelect el:
                field.Value = el.DefaultValue.ToString(CultureInfo.InvariantCulture);
                break;
            case Field f:
                // SDK runtime wrapper (returned by CaseRead) — carries the actual answer value
                // and the canonical FieldType string (e.g. "Text", "Number", "CheckBox", ...).
                if (f.FieldType is "EntitySelect" or "EntitySearch")
                {
                    // The answer is the local EntityItems.Id; "0" (the template
                    // default, also stored per case by older clients) means
                    // unanswered and is sent as "" with no readable name.
                    var answer = f.FieldValues?.FirstOrDefault();
                    field.EntityGroupId = f.EntityGroupId ?? 0;
                    if (answer != null && !string.IsNullOrEmpty(answer.Value) && answer.Value != "0")
                    {
                        field.Value = answer.Value;
                        field.ValueReadable = answer.ValueReadable ?? string.Empty;
                    }
                    else
                    {
                        field.Value = string.Empty;
                    }
                }
                else if (f.KeyValuePairList?.Count > 0)
                {
                    // SingleSelect / MultiSelect path. KeyValuePairList carries
                    // option definitions but its Selected flag is ALWAYS false
                    // here — SDK's DbFieldToField (eform-sdk/.../SqlController.cs
                    // lines 1948-1959 / 1974-1985) projects only Key/Value/
                    // DisplayOrder and leaves Selected at its default. The
                    // worker's actual selection lives in f.FieldValues[0].Value
                    // as the canonical FieldOption.Key (pipe-joined for
                    // MultiSelect); we extract those keys and pass them
                    // explicitly so AppendKeyValuePairOptions can emit the
                    // corresponding INDICES into the ordered options list.
                    // (Wire format symmetry with the write-side
                    // ResolveFieldOptionKeyAsync: read emits index, write
                    // accepts index.)
                    var rawSelectedValue = f.FieldValues?.FirstOrDefault()?.Value;
                    var selectedKeys = string.IsNullOrEmpty(rawSelectedValue)
                        ? Array.Empty<string>()
                        : rawSelectedValue.Split('|', StringSplitOptions.RemoveEmptyEntries);
                    AppendKeyValuePairOptions(f.KeyValuePairList, field, selectedKeys);
                }
                else
                {
                    // f.FieldValue (singular) is the *template* DefaultValue (e.g. "False"
                    // for a CheckBox, "" for Comment) — DbFieldToField sets it once from
                    // the eForm definition and never reassigns it from per-case data.
                    // The actual user-entered answer lives in f.FieldValues[0].Value
                    // (populated by SqlController's CaseRead at lines 1715-1724 / 1785-1789
                    // from the field_values table for this case). Without this, every
                    // stream poll overwrites the user's optimistic write with the template
                    // default, producing the "type → reset to empty" loop on the worker.
                    //
                    // Empty-string handling: IsNullOrEmpty treats both null and ""
                    // as "no per-case value" → fall back to template default. This means
                    // a user clearing a Comment to "" sees the default placeholder return
                    // (minor edge case; documented in fix commit).
                    var perCaseValue = f.FieldValues?.FirstOrDefault()?.Value;
                    field.Value = !string.IsNullOrEmpty(perCaseValue)
                        ? perCaseValue
                        : (f.FieldValue ?? string.Empty);
                }
                break;
            default:
                field.Value = string.Empty;
                break;
        }

        return field;
    }

    /// <summary>
    /// The sort key of an option's display order on the wire: the number, and an unparsable one last. One key for
    /// <see cref="AppendKeyValuePairOptions"/> and the option indices of the field rules (ControlFormFields), so a
    /// rule's index is an index into the options the app is sent.
    /// </summary>
    internal static int DisplayOrderKey(string? displayOrder) =>
        int.TryParse(displayOrder, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;

    /// <summary>
    /// Populates <see cref="FormField.Options"/> in display order and sets
    /// <see cref="FormField.Value"/> to the <c>"|"</c>-joined INDICES of the
    /// currently-selected entries (positions in the ordered list).
    /// <para>
    /// Wire format is symmetric with what Flutter sends in
    /// <c>CompleteEventRequest.field_values</c> for MultiSelect and
    /// SingleSelect: see <c>_MultiSelectFieldState._parse</c> /
    /// <c>_encode</c> in <c>form_fields_block.dart</c>, which splits on
    /// <c>"|"</c> only and expects integer indices into <c>field.options</c>.
    /// SingleSelect uses the same encoding (at most one index).
    /// </para>
    /// <para>
    /// <paramref name="selectedKeys"/> carries the per-case FieldOption.Key
    /// values for the worker's current selection (extracted from
    /// <c>FieldValues[0].Value</c> upstream). When non-empty it takes
    /// precedence over the kvp.Selected flag — necessary because SDK's
    /// <c>DbFieldToField</c> populates KeyValuePairList without ever setting
    /// Selected, so without an explicit selection set every read would emit
    /// an empty value and the worker's previously-stored choice would
    /// disappear on the next stream poll.
    /// </para>
    /// </summary>
    private static void AppendKeyValuePairOptions(
        List<Microting.eForm.Dto.KeyValuePair>? source,
        FormField field,
        IReadOnlyCollection<string> selectedKeys)
    {
        if (source == null) return;

        var ordered = source
            .OrderBy(kvp => DisplayOrderKey(kvp.DisplayOrder))
            .ToList();

        var selectedKeySet = selectedKeys.Count > 0
            ? new HashSet<string>(selectedKeys, StringComparer.Ordinal)
            : null;

        var selected = new List<string>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var kvp = ordered[i];
            field.Options.Add(kvp.Value ?? string.Empty);
            // Prefer the explicit per-case key set; only fall back to the
            // kvp.Selected flag when the caller couldn't supply one (template-
            // only path, e.g. the dead SingleSelect/MultiSelect DataItem
            // branch above).
            var isSelected = selectedKeySet != null
                ? !string.IsNullOrEmpty(kvp.Key) && selectedKeySet.Contains(kvp.Key)
                : kvp.Selected;
            if (isSelected)
            {
                selected.Add(i.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (selected.Count > 0)
        {
            field.Value = string.Join("|", selected);
        }
    }

    /// <summary>The event comment text of a <c>Case.Custom</c> value (null when there is none or the value is not an envelope).</summary>
    internal static string? ReadEventComment(string? customJson) => TryParseEnvelope(customJson ?? "")?.EventComment?.Text;

    /// <summary>
    /// Returns the parsed envelope from a <c>Case.Custom</c> string, or
    /// <c>null</c> if the value is missing, empty, or not in the expected
    /// shape (legacy free-form strings, garbage).
    /// </summary>
    private static EventCustomEnvelope? TryParseEnvelope(string customJson)
    {
        if (string.IsNullOrWhiteSpace(customJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<EventCustomEnvelope>(customJson);
        }
        catch (JsonException)
        {
            // Non-envelope / pre-existing free-form string — treat as empty.
            return null;
        }
    }

    /// <summary>
    /// Watch window for the streaming RPC: tasks scheduled within
    /// (today - <see cref="StreamWatchPastDays"/>) ..
    /// (today + <see cref="StreamWatchFutureDays"/>) are tracked. The bound
    /// keeps the per-subscriber state dictionary small (a few hundred entries
    /// in normal usage), and the past-days lookback ensures recently-completed
    /// tasks still emit a final upserted/removed event before falling out.
    /// </summary>
    private const int StreamWatchPastDays = 7;
    private const int StreamWatchFutureDays = 30;

    /// <summary>
    /// Poll cadence for <see cref="StreamEventChanges"/>. Five seconds is a
    /// trade-off: tight enough that workers see each other's edits before
    /// they're confused by stale UI, loose enough not to hammer the DB
    /// across hundreds of concurrent kiosk subscribers. The value is constant
    /// (no config knob yet) — v2 with event-bus push will retire this.
    /// </summary>
    private static readonly TimeSpan StreamPollInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Server-streaming RPC. Initial behaviour: emit one
    /// <c>EventChange{upserted}</c> per event currently in the watch window
    /// so the client gets a baseline; then poll the same window every
    /// <see cref="StreamPollInterval"/> and emit deltas.
    ///
    /// Delta detection is a JSON-hash diff over the proto Event's serialised
    /// form: any observable field change (comment, completion status, photo
    /// list, color, ...) flips the hash and produces a fresh
    /// <c>upserted</c> event. Tasks that disappear from the result set
    /// between polls produce <c>removed_id</c> events. The per-subscriber
    /// <c>seen</c> dictionary is bounded by the watch-window size — a few
    /// hundred entries in normal usage.
    ///
    /// Cancellation: <see cref="ServerCallContext.CancellationToken"/> is
    /// threaded through every <c>Task.Delay</c>, every DB query (via
    /// <c>GetTasksForWeek</c>'s underlying EF queries — they don't expose a
    /// CT, but the per-poll wait is bounded), and every
    /// <c>responseStream.WriteAsync</c>. Client disconnect / deadline exits
    /// the loop cleanly.
    ///
    /// Per-poll error isolation: a single DB hiccup logs and continues the
    /// loop instead of killing the stream. The two terminal exceptions are
    /// <see cref="OperationCanceledException"/> (cancellation token tripped)
    /// and any <see cref="RpcException"/> with a permission-denied / hard-
    /// state status — those propagate to the client.
    ///
    /// Concurrent subscribers: each call has its own state dictionary; the
    /// server holds no shared subscription registry. v2 with event-bus push
    /// will introduce one.
    /// </summary>
    public override async Task StreamEventChanges(
        StreamEventChangesRequest request,
        IServerStreamWriter<EventChange> responseStream,
        ServerCallContext context)
    {
        var propertyId = ParsePropertyId(request.PropertyId);

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, propertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the requested property."));
        }

        var boardFilter = TryParseBoardIds(request.BoardIds);
        var ct = context.CancellationToken;

        // Watch window is recomputed on every poll so the day-roll-over case
        // (a kiosk left subscribed across midnight) gradually shifts its
        // window forward without dropping the subscription.
        // ComputeWatchWindow uses today-N..today+M relative to UTC.

        // (eventId, planDayKey) → state-hash; composite so scope=this move emits removal+upsert.
        var seen = new Dictionary<(string EventId, string PlanDayKey), string>();

        // 1. Initial snapshot.
        try
        {
            var (initialStart, initialEnd) = ComputeWatchWindow();
            var initial = await LoadEventsAsync(
                propertyId, boardFilter, initialStart, initialEnd, sdkSiteId, ct, stampVersions: false)
                .ConfigureAwait(false);
            await StampEventsToSendAsync(initial).ConfigureAwait(false);
            foreach (var op in initial)
            {
                ct.ThrowIfCancellationRequested();
                await responseStream.WriteAsync(new EventChange { Upserted = op }, ct)
                    .ConfigureAwait(false);
                seen[(op.Id, op.PlanDayKey)] = ComputeStateHash(op);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // 2. Poll loop.
        // lastErrorType: tracks the exception class of the most recent
        // consecutive poll failure so we only emit a full stack trace on
        // the first occurrence (or whenever the failure class changes).
        // Reset to null on every successful poll.
        Type? lastErrorType = null;
        // Defect D in #935 — run eager deploy on every poll; PR-A's site-aware
        // idempotence keeps the steady-state case cheap (a couple of existence
        // queries), while for new plannings the deploy actually runs. The
        // completeness filter downstream (LoadEventsAsync) drops incomplete
        // events so the client never sees a half-built event on the wire.
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(StreamPollInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                var (windowStart, windowEnd) = ComputeWatchWindow();

                // Eager deploy runs every poll — no debounce. PR-A's site-aware
                // idempotence guard makes the no-op path cheap; for new
                // plannings the deploy actually runs, closing the create-time
                // race. Transient deploy failures are logged and swallowed so
                // the stream survives; cancellation propagates.
                try
                {
                    await eventDeployService.EnsureDeployedAsync(
                        request.PropertyId ?? string.Empty,
                        request.BoardIds,
                        windowStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        windowEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        sdkSiteId,
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Stream cancelled mid-deploy — fall through to the
                    // outer OperationCanceledException catch via the next
                    // ct.ThrowIfCancellationRequested in the read path.
                }
                catch (Exception deployEx)
                {
                    logger.LogWarning(deployEx,
                        "EventsGrpcService.StreamEventChanges eager deploy failed for sdkSiteId={SdkSiteId} property={PropertyId} — read path will still run; retry on next poll",
                        sdkSiteId, propertyId);
                }

                var current = await LoadEventsAsync(
                    propertyId, boardFilter, windowStart, windowEnd, sdkSiteId, ct, stampVersions: false)
                    .ConfigureAwait(false);

                var currentKeys = new HashSet<(string EventId, string PlanDayKey)>();
                var changed = new List<(Event Op, (string EventId, string PlanDayKey) Key, string Hash)>();

                foreach (var op in current)
                {
                    var seenKey = (op.Id, op.PlanDayKey);
                    currentKeys.Add(seenKey);

                    var hash = ComputeStateHash(op);
                    if (!seen.TryGetValue(seenKey, out var prevHash) || prevHash != hash)
                    {
                        changed.Add((op, seenKey, hash));
                    }
                }

                // contract_version 1: version + etag only for what is sent.
                await StampEventsToSendAsync(changed.Select(c => c.Op).ToList()).ConfigureAwait(false);
                foreach (var (op, seenKey, hash) in changed)
                {
                    ct.ThrowIfCancellationRequested();
                    await responseStream.WriteAsync(new EventChange { Upserted = op }, ct)
                        .ConfigureAwait(false);
                    seen[seenKey] = hash;
                }

                // Whole-event delete → RemovedId; partial → RemovedOccurrence per missing rotation.
                var lostKeys = seen.Keys.Where(k => !currentKeys.Contains(k)).ToList();
                var survivingEventIds = currentKeys.Select(k => k.EventId).ToHashSet();
                var fullyLostEventIds = lostKeys
                    .Select(k => k.EventId)
                    .Where(id => !survivingEventIds.Contains(id))
                    .ToHashSet();

                foreach (var eventId in fullyLostEventIds)
                {
                    ct.ThrowIfCancellationRequested();
                    await responseStream.WriteAsync(
                        new EventChange { RemovedId = eventId }, ct).ConfigureAwait(false);
                }

                foreach (var key in lostKeys)
                {
                    if (fullyLostEventIds.Contains(key.EventId)) continue;
                    ct.ThrowIfCancellationRequested();
                    await responseStream.WriteAsync(new EventChange
                    {
                        RemovedOccurrence = new RemovedOccurrence
                        {
                            EventId = key.EventId,
                            PlanDayKey = key.PlanDayKey,
                        }
                    }, ct).ConfigureAwait(false);
                }

                foreach (var key in lostKeys)
                {
                    seen.Remove(key);
                }

                // Successful poll — clear the consecutive-error tracker so the
                // next failure class (if any) gets a fresh full stack trace.
                lastErrorType = null;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // Per-poll failure (DB hiccup, transient I/O) — keep the
                // stream alive; clients can decide to reconnect on
                // noticeable staleness. To avoid log-spam during sustained
                // outages (12 stack traces per minute per subscriber), we
                // only emit a full stack trace on the first occurrence per
                // consecutive-error streak, and on every change of error
                // class. Subsequent identical failures get a single-line
                // warning with type + message.
                if (lastErrorType != ex.GetType())
                {
                    logger.LogError(ex,
                        "EventsGrpcService.StreamEventChanges poll failed for sdkSiteId={SdkSiteId} property={PropertyId}; suppressing further full stack traces until error class changes",
                        sdkSiteId, propertyId);
                    lastErrorType = ex.GetType();
                }
                else
                {
                    logger.LogWarning(
                        "EventsGrpcService.StreamEventChanges poll failed (repeating): {ExType}: {ExMessage}",
                        ex.GetType().Name, ex.Message);
                }
            }
        }
    }

    /// <summary>
    /// Today (UTC) - <see cref="StreamWatchPastDays"/> ..
    /// today + <see cref="StreamWatchFutureDays"/>. Recomputed every poll
    /// so the window shifts naturally across midnight rolls.
    /// </summary>
    private static (DateTime start, DateTime end) ComputeWatchWindow()
    {
        var todayUtc = DateTime.UtcNow.Date;
        return (todayUtc.AddDays(-StreamWatchPastDays),
                todayUtc.AddDays(StreamWatchFutureDays));
    }

    /// <summary>
    /// Loads the current Event set within the given window through the
    /// existing calendar service path. Reuses the
    /// <see cref="LoadEnvelopeByTaskIdAsync"/> helper from
    /// <see cref="ListEvents"/> so streamed Event messages carry the same
    /// comment shape as a one-shot list.
    ///
    /// Despite its name, <c>GetTasksForWeek</c> accepts arbitrary
    /// <c>WeekStart</c>/<c>WeekEnd</c> date strings (see
    /// <c>BackendConfigurationCalendarService.cs:40-43</c>) — the date range
    /// is forwarded to the EF compliance + occurrence queries verbatim, so a
    /// month-wide window is supported in a single call.
    /// </summary>
    private async Task<List<Event>> LoadEventsAsync(
        int propertyId,
        List<int> boardFilter,
        DateTime windowStart,
        DateTime windowEnd,
        int sdkSiteId,
        CancellationToken ct = default,
        bool stampVersions = true)
    {
        var model = new CalendarTaskRequestModel
        {
            PropertyId = propertyId,
            WeekStart = windowStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            WeekEnd = windowEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            BoardIds = boardFilter,
            TagNames = [],
            // #931 — the mobile stream only surfaces events assigned to the
            // caller's own site (the worker), never the whole property.
            SiteIds = [sdkSiteId],
            ActionableOnly = true,
            // Serve Title/Description in the worker's own site language.
            LanguageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId)
        };

        var result = await calendarService.GetTasksForWeek(model).ConfigureAwait(false);

        if (!result.Success || result.Model == null)
        {
            return [];
        }

        return await BuildEventsFromCalendarRowsAsync(result.Model, ct, stampVersions).ConfigureAwait(false);
    }

    /// <summary>
    /// The hydration half of <see cref="LoadEventsAsync"/> (envelope, fields,
    /// completeness filter, attachments, due / version / etag) over calendar
    /// rows already read. <c>GetEvent</c> calls it with the single row it
    /// selected, so it hydrates nothing else.
    /// </summary>
    private async Task<List<Event>> BuildEventsFromCalendarRowsAsync(
        IReadOnlyCollection<CalendarTaskResponseModel> rows,
        CancellationToken ct,
        bool stampVersions,
        bool failOnReadError = false)
    {
        var output = new List<Event>();

        var envelopeByTaskId = await LoadEnvelopeByTaskIdAsync(rows)
            .ConfigureAwait(false);

        var fieldsByTaskId = await LoadFieldsByTaskIdAsync(rows, failOnReadError, ct)
            .ConfigureAwait(false);

        // Completeness filter: drop in-flight tasks whose eForm template
        // structure has not yet materialised. See ListEvents for rationale —
        // this is the stream-poll path, identical semantics required so the
        // client never sees a half-built event over either RPC.
        var deliverable = new List<CalendarTaskResponseModel>(rows.Count);
        foreach (var task in rows)
        {
            if (task.EformId is > 0 && !fieldsByTaskId.Has(task))
            {
                logger.LogDebug(
                    "EventsGrpcService.LoadEventsAsync dropped task {TaskId} (planning {PlanningId}): eForm field structure not yet loaded; will retry on next sync",
                    task.Id, task.PlanningId);
                continue;
            }
            deliverable.Add(task);
        }

        var decorated = new List<(Event, CalendarTaskResponseModel)>(deliverable.Count);
        foreach (var task in deliverable)
        {
            if (!IsOnWorkerList(task)) continue;

            // A round without a case yet has no answers: not the first round's comment either.
            var envelope = fieldsByTaskId.IsPlannedRound(task) ? null : envelopeByTaskId.GetValueOrDefault(task.Id);
            var comment = envelope?.EventComment?.Text ?? string.Empty;

            var evt = new Event
            {
                Id = task.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = task.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = task.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = task.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(task.StartHour),
                TaskText = task.Title ?? string.Empty,
                CalendarColor = task.Color ?? string.Empty,
                Completed = task.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = task.DescriptionHtml ?? string.Empty,
                Comment = comment,
                EformId = task.EformId ?? 0,
                // See comment in ListEvents: stable-identity round-trip so
                // write handlers can resolve compliance + sdk case directly.
                ComplianceId = task.ComplianceId ?? 0,
                MicrotingSdkCaseId = task.SdkCaseId ?? 0,
                TaskIsExpired = task.TaskIsExpired
            };

            if (fieldsByTaskId.TryGet(task, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, task.Id, dbContext, ct)
                .ConfigureAwait(false);

            output.Add(evt);
            decorated.Add((evt, task));
        }

        // contract_version 1: due fields, version, etag (additive). The
        // stream passes stampVersions=false and stamps only what it sends
        // (StampEventsToSendAsync), so an unchanged poll costs no version
        // queries; its change hash ignores version/etag (ComputeStateHash).
        if (stampVersions)
        {
            await DecorateReadEventsAsync(decorated).ConfigureAwait(false);
        }
        else
        {
            await ApplyDueFieldsAsync(decorated).ConfigureAwait(false);
        }

        return output;
    }

    /// <summary>
    /// Stable SHA256 hash over the canonical protobuf wire-format bytes of
    /// the Event. <c>ToByteArray</c> emits a deterministic byte sequence
    /// for all current scalar/message field types, including future-added
    /// fields, so this is robust against schema evolution. (JSON-based
    /// hashing was sufficient for the present Event shape but would
    /// silently break the moment a <c>map&lt;...&gt;</c> field is added,
    /// since proto map-field serialisation is not order-stable.) We hash
    /// the bytes (instead of storing them directly) to keep the per-entry
    /// memory footprint small (~44 base64 chars) — the dictionary may hold
    /// a few hundred entries per subscriber.
    /// </summary>
    private static string ComputeStateHash(Event op)
    {
        // Same value as Event.etag: the content hash WITHOUT version/etag, so
        // a version that moves while the content stays put (an UpdatedAt bump
        // with no visible change) never re-sends the event.
        return ComputeEtag(op);
    }

    public override async Task<CompleteEventResponse> CompleteEvent(
        CompleteEventRequest request,
        ServerCallContext context)
    {
        var eventId = ParseEventId(request.EventId);

        // Permanent entry trace: captures the raw wire payload so we can tell
        // whether a client-side override (done_at_user_modifiable) actually
        // reached the server. Logged before any branching so idempotent
        // re-taps, legacy fallbacks, and the happy path all leave a record.
        logger.LogInformation(
            "CompleteEvent entry: eventId={EventId} completed={Completed} " +
            "complianceId={ComplianceId} microtingSdkCaseId={SdkCaseId} " +
            "doneAtUserModifiable=\"{DoneAtUserModifiable}\" clientTsUnix={ClientTsUnix} rulesAware={RulesAware}",
            request.EventId, request.Completed,
            request.ComplianceId, request.MicrotingSdkCaseId,
            request.DoneAtUserModifiable, request.ClientTsUnix,
            request.HasRulesAware ? request.RulesAware : (bool?)null);

        // contract_version 1: "" for every legacy request, which keeps every
        // branch below on exactly its pre-contract behaviour.
        var requestId = NormalizeRequestId(request.RequestId);

        // Idempotent re-tap path. The flutter UI sends `!o.completed` when a
        // worker re-taps a row, so a row whose local state already says
        // "completed" arrives here as Completed=false. There is nothing to
        // un-complete (un-completion would require re-creating the compliance
        // row, which is out of scope), so we treat this as a no-op AND return
        // the current authoritative server state so the client can reconcile
        // its optimistic flip back to the truth. Without this, an Unimplemented
        // throw triggers an infinite retry loop in the flutter outbox drainer
        // because StatusCode.Unimplemented is not in its permanent-error set.
        if (!request.Completed)
        {
            var (idempotent, resolvedCompliance) = await BuildIdempotentCompleteEventResponse(eventId, request, context)
                .ConfigureAwait(false);
            if (requestId.Length > 0)
            {
                // Stamp only from the compliance the helper resolved inside the
                // caller's authorised planning (never the raw request ids).
                await StampWriteReplyAsync(idempotent.Event,
                    resolvedCompliance?.Id ?? 0, resolvedCompliance?.MicrotingSdkCaseId ?? 0, null)
                    .ConfigureAwait(false);
            }
            return idempotent;
        }

        // Look up the AreaRulePlanning to learn its property + ItemPlanningId.
        // ItemPlanningId is the join key into Compliances.PlanningId.
        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // Resolve the Compliance row that links this ARP to a real SDK Case.
        // GetTasksForWeek treats compliance-derived rows as "completable" and
        // anything else as a future occurrence with no Case to update — so the
        // absence of a compliance row is a hard error here.
        //
        // Stable-identity path: when the client echoes the compliance_id from
        // the Event it received, look the row up by PK directly. This is
        // 100% deterministic — no OrderBy(Deadline).First() ambiguity when
        // one planning has multiple compliances on the same site (recurring
        // tasks, historical rows, overlapping windows). We still validate
        // the row matches the ARP's planning before trusting it.
        //
        // Legacy fallback (compliance_id == 0): older app builds that pre-
        // date this contract. Filter by the current worker's site: multi-
        // site plannings have one compliance per site. Without the site
        // filter we pick the OLDEST compliance across ALL sites — writing
        // against a stale case that doesn't belong to this worker (bug:
        // planning 3632, site 130 vs 142).
        var coreForCompliance = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContextForCompliance = coreForCompliance.DbContextHelper.GetDbContext();

        if (requestId.Length > 0)
        {
            // contract_version 1: look for this request's own record BEFORE
            // any live lookup. Without it, a retry carrying compliance_id = 0
            // would reach the legacy "earliest live occurrence" fallback after
            // the first delivery claimed its occurrence, and complete the NEXT
            // rotation. A request naming neither id has no usable identity
            // and keeps today's semantics.
            var (ownReplay, ownInFlight) = await ProbeOwnCompletionAsync(
                    request, requestId, arp.ItemPlanningId, arp.PropertyId, eventId, sdkSiteId,
                    sdkDbContextForCompliance, context.CancellationToken)
                .ConfigureAwait(false);
            if (ownReplay != null)
            {
                return ownReplay;
            }

            if (ownInFlight)
            {
                return await ResolveClaimedOccurrenceForRequestIdAsync(
                        null, waitForWinner: true, request, requestId, arp.ItemPlanningId, arp.PropertyId,
                        eventId, sdkSiteId, sdkDbContextForCompliance, context.CancellationToken)
                    .ConfigureAwait(false);
            }
        }
        Compliance? compliance;
        if (request.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.Id == (int)request.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(requestId, request.ComplianceId, request.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id completion that names its SDK
            // case acts on THAT case only (live, on this planning and the
            // caller's site), never on another occurrence.
            compliance = await FindComplianceForNamedCaseAsync(
                    request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: true,
                    sdkDbContextForCompliance, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — DO NOT remove. Older outbox payloads
            // queued before this contract landed will still drain through
            // here while the device cache catches up.
            // TODO: if a worker has a very large number of cases this list
            // could grow; consider a JOIN-based query if perf becomes an issue.
            //
            // Bug B fix (compliance 9810 / case 17701): the
            // c.WorkflowState != Removed filter previously hid retracted SDK
            // cases here, so any payload arriving with compliance_id=0 (legacy
            // clients, or a device whose Drift cached zero IDs because Bug A
            // emitted a recurrence-only row) could never resolve a
            // missed-deadline / retracted compliance. The PK branch above
            // doesn't filter by case state and the success path can revive a
            // retracted case, so the fallback should match — drop the filter.
            var validCaseIdsForSite = await sdkDbContextForCompliance.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        if (compliance == null)
        {
            // Incident (tenant 945, 2026-10-14): the compliance_id the client
            // echoed can be STALE — soft-deleted weeks earlier for a PRIOR
            // occurrence of this same planning — while microting_sdk_case_id
            // still points at the occurrence the worker actually meant to
            // complete. Redirect to that case's own, still-live Compliance row
            // before concluding "somebody else already finished this" and
            // discarding the payload. See
            // TryRecoverLiveComplianceForStaleRequestAsync for the full
            // precondition set.
            compliance = await TryRecoverLiveComplianceForStaleRequestAsync(
                    request, arp.ItemPlanningId, sdkSiteId, sdkDbContextForCompliance, eventId)
                .ConfigureAwait(false);
        }

        if (compliance == null)
        {
            // First completer wins. A Compliance row is shared by every assigned
            // worker, so "no live row" usually means somebody already completed
            // this occurrence rather than that anything is wrong. Losing that race
            // is a normal outcome, not a failure: discard this caller's payload and
            // tell them who finished it and when.
            //
            // Look for the soft-deleted row by the same key, WITHOUT the
            // WorkflowState filter. It still points at the winner's SDK case, which
            // is where the identity lives - Compliance itself has no completed-by or
            // completed-at column.
            var settled = NamesCaseOnly(requestId, request.ComplianceId, request.MicrotingSdkCaseId)
                ? await FindComplianceForNamedCaseAsync(
                        request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: false,
                        sdkDbContextForCompliance, context.CancellationToken)
                    .ConfigureAwait(false)
                : await dbContext.Compliances
                    .Where(x => x.Id == (int)request.ComplianceId)
                    .Where(x => x.PlanningId == arp.ItemPlanningId)
                    .FirstOrDefaultAsync()
                    .ConfigureAwait(false);

            // Arrived late: the winner had already committed before this
            // caller's lookup even ran. If the request carried answers, they
            // are discarded here too — flag it so the worker is told, instead
            // of the app silently treating this as a clean success.
            if (requestId.Length > 0)
            {
                // contract_version 1: the worker's own retry of a completion
                // that was applied (e.g. the response was lost to the app's
                // 30 s deadline) is answered as a success, not as "already
                // completed by you; answers discarded" + a Sentry error. A
                // different request keeps the answer below.
                return await ResolveClaimedOccurrenceForRequestIdAsync(
                        settled, LooksLikeClaimInFlight(settled), request, requestId, arp.ItemPlanningId,
                        arp.PropertyId, eventId, sdkSiteId, sdkDbContextForCompliance, context.CancellationToken)
                    .ConfigureAwait(false);
            }

            return await AlreadyCompletedWithDiscardTrackingAsync(
                    settled, eventId, sdkDbContextForCompliance, request, sdkSiteId)
                .ConfigureAwait(false);
        }

        // DoneAt and DoneAtUserModifiable both track the same target value:
        //
        //   • If the client sends an explicit `done_at_user_modifiable` override
        //     (the worker tapped the chip and picked a different date), both
        //     fields receive that override date combined with the wall-clock
        //     time-of-day. The worker's explicit choice trumps the auto
        //     deadline-dating, except that a date in the future is still
        //     capped to the completion time (see the clamp below).
        //
        //   • If no override is sent (worker tapped Complete without touching
        //     the chip), `userModifiable` falls back to `dayDoneAt`, which is
        //     composed from `compliance.Deadline` (date) + `request.ClientTsUnix`
        //     (wall-clock time). Missed-rotation reports therefore stay dated to
        //     the scheduled rotation day in this default path — a Monday closed
        //     on Wednesday produces a Monday-dated report so the angular admin
        //     "filled cases" view (queries PlanningCases WHERE
        //     MicrotingSdkCaseDoneAt >= fromDate) and per-rotation history line
        //     up — unless that date is in the future, then it is clamped to now
        //     (see the clamp below).
        //
        // Compliance.Deadline is non-nullable (DateTime, not DateTime?) but can
        // be default(DateTime) on legacy / partially-populated rows; the
        // != default guard mirrors lines 1681 / 1938 / 2734 in this file.
        // Falling back to DateTime.UtcNow keeps the previous behaviour for those
        // edge cases.
        var deadlineDate = compliance.Deadline != default
            ? compliance.Deadline
            : DateTime.UtcNow;

        // Restore wall-clock time from the client's tap timestamp; previously
        // truncated to midnight, but the worker's exact time-of-completion is
        // the more informative signal for reports. The DATE still comes from
        // compliance.Deadline so missed-rotation reports stay dated to the
        // scheduled rotation day. Falls back to UtcNow if ClientTsUnix is 0
        // (legacy clients pre-dating the field).
        var wall = request.ClientTsUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(request.ClientTsUnix).UtcDateTime
            : DateTime.UtcNow;
        var dayDoneAt = new DateTime(
            deadlineDate.Year, deadlineDate.Month, deadlineDate.Day,
            wall.Hour, wall.Minute, wall.Second,
            DateTimeKind.Utc);
        // User-overridable variant: the client may override the DATE while
        // wall-clock TIME is preserved. Both DoneAt and DoneAtUserModifiable
        // track this value (see rationale block above); when no override is
        // sent it falls back to dayDoneAt so the default path is unchanged
        // (unless clamped to now below).
        var userModifiable = dayDoneAt;
        if (!string.IsNullOrEmpty(request.DoneAtUserModifiable))
        {
            // Try full ISO datetime first: yyyy-MM-ddTHH:mm:ssZ.
            // Worker-picked datetime overrides the wall-clock time too —
            // this is the path used by the new editable planned-time chip
            // (flutter-eform) which sends a full UTC datetime when the
            // worker explicitly sets a time-of-day.
            if (DateTime.TryParseExact(
                    request.DoneAtUserModifiable,
                    "yyyy-MM-ddTHH:mm:ssZ",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var overrideDateTime))
            {
                userModifiable = DateTime.SpecifyKind(overrideDateTime, DateTimeKind.Utc);
            }
            // Fall back to date-only: combine with wall-clock time-of-day
            // for backward compatibility with older clients that send only
            // the override DATE and expect the server to pick up the TIME
            // from ClientTsUnix.
            else if (DateTime.TryParseExact(
                    request.DoneAtUserModifiable,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var overrideDate))
            {
                userModifiable = new DateTime(
                    overrideDate.Year, overrideDate.Month, overrideDate.Day,
                    wall.Hour, wall.Minute, wall.Second,
                    DateTimeKind.Utc);
            }
        }
        // Never date a completion in the future: a legacy task's Deadline is the
        // END of its period (the next run), and a future done date hid the
        // completion from the compliance report, which never looks past today.
        // Past dates (a missed rotation closed late) are unchanged.
        var serverNow = DateTime.UtcNow;
        if (userModifiable > serverNow)
        {
            userModifiable = wall < serverNow ? wall : serverNow;
        }
        // Wall-clock "when the worker actually closed this on the device" —
        // still used for the comment TsUnix audit trail below. DoneAt fields
        // now combine deadline DATE + wall TIME (see dayDoneAt above), unless
        // clamped to now.
        DateTime commentAtUtc = wall;

        var caseId = compliance.MicrotingSdkCaseId;

        // Soft-delete the compliance row so it disappears from outstanding
        // lists, then mark the SDK Case row as completed. This mirrors the
        // shape of CompliancesGrpcService.UpdateComplianceCase but skips the
        // core.CaseUpdate / CaseUpdateFieldValues calls — the Event flow has
        // no form fields, so those calls would just iterate empty lists.
        // Reuse the core/sdkDbContext already obtained for the compliance lookup above.
        var core = coreForCompliance;
        var sdkDbContext = sdkDbContextForCompliance;

        // Claim the shared occurrence before anything downstream is touched.
        var wonTheRace = await TryClaimOccurrenceAsync(compliance.Id).ConfigureAwait(false);

        if (!wonTheRace && requestId.Length > 0)
        {
            // contract_version 1: wait (bounded) for the winner's case update,
            // then replay / already-completed / ABORTED (retryable).
            return await ResolveClaimedOccurrenceForRequestIdAsync(
                    compliance, waitForWinner: true, request, requestId, arp.ItemPlanningId, arp.PropertyId, eventId, sdkSiteId,
                    sdkDbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }

        if (!wonTheRace)
        {
            // Lost a genuinely concurrent race. Same outcome as arriving late:
            // `compliance` is the shared row, so it still points at the winner's
            // SDK case even though this caller is the one holding it. Flag/log
            // the same way as the compliance == null path above if this
            // caller's answers are going to be discarded too (shared helper —
            // this is not a stale-id situation, so no recovery attempt here).
            return await AlreadyCompletedWithDiscardTrackingAsync(
                    compliance, eventId, sdkDbContext, request, sdkSiteId)
                .ConfigureAwait(false);
        }

        var foundCase = await sdkDbContext.Cases
            .FirstOrDefaultAsync(x => x.Id == caseId)
            .ConfigureAwait(false);

        if (foundCase != null)
        {
            // Fields left out of this round take no value: not the empty
            // value below, nor one the app sends. Read once for the request.
            var leftOut = await LeftOutFieldIdsAsync(core, foundCase.Id).ConfigureAwait(false);

            // Parity harness s3 (empty-complete) fix: mirror the angular
            // GET-then-PUT round-trip's writeback for NULL Number /
            // NumberStepper FieldValues. The chain is:
            //
            //  1) BackendConfigurationCompliancesService.Read(id) calls
            //     Core.CaseRead → SqlController.CheckRead, which builds the
            //     ReplyElement by walking the case's CheckList tree and
            //     materialising every Field's FieldValue
            //     (eform-sdk/eFormCore/Infrastructure/SqlController.cs lines
            //     1605-1796: Where(WorkflowState != Removed) ParentFieldId
            //     gating, plus per-FieldValue ReadFieldValue).
            //  2) ReadFieldValue serialises the FieldValue.Value verbatim
            //     EXCEPT for Number / NumberStepper / Date / a few others —
            //     those rewrite NULL → "" before JSON serialisation
            //     (SqlController.cs lines 2217-2231 for Number / NumberStepper,
            //     2233-2247 for Date).
            //  3) The harness round-trips the ReplyElement unchanged into
            //     CaseEditRequest[]; angular's
            //     CaseUpdateHelper.GetFieldValuesByRequestField
            //     (eFormApi.BasePn/.../CaseUpdateHelper.cs lines 95-103) emits
            //     a "[fieldValueId]|" pair for any Number whose Value is
            //     non-null on the wire — which after step 2 includes every
            //     NULL Number FieldValue. Date's TryParseExact("",...) fails
            //     so Date does NOT emit a pair (lines 113-137).
            //  4) BackendConfigurationCompliancesService.Update line 223 calls
            //     Core.CaseUpdate, which calls SqlController.FieldValueUpdate
            //     (Core.cs lines 1649-1654) — that writes Value="" to the
            //     matching FieldValue and PnBase.Update emits a Version row.
            //
            // Net: only Number / NumberStepper FieldValues whose Value is
            // NULL get rewritten to "". Mobile's CompleteEvent previously
            // skipped FieldValues entirely on empty-complete, so the angular
            // delta included a FieldValueVersion row plus an updated
            // FieldValue.Value="" that mobile didn't emit.
            //
            // The filter below is the EXACT canonical set: Field is in the
            // case's CheckList tree (Field.WorkflowState != Removed,
            // Field.CheckListId IN (case CheckList ∪ subtree CheckLists)),
            // FieldValue.CaseId == foundCase.Id, FieldValue.Value IS NULL,
            // FieldValue.WorkflowState != Removed, AND Field's FieldType is
            // Number or NumberStepper. Other types either keep NULL on the
            // wire (filtered out by GetFieldValuesByRequestField) or
            // round-trip through a parser that rejects "" (Date).
            //
            // Why scoped to the CheckList tree (not all FVs for the case):
            // SqlController.CheckRead only walks Fields whose CheckListId is
            // in the case's CheckList ∪ subtree (lines 1605-1668), so a
            // FieldValue whose Field belongs to an old/different template
            // version would not appear in the ReplyElement and angular's PUT
            // would not touch it.
            var caseChecklistIds = await sdkDbContext.CheckLists
                .Where(cl => cl.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(cl => cl.Id == foundCase.CheckListId
                          || cl.ParentId == foundCase.CheckListId
                          || (cl.ParentId != null
                              && sdkDbContext.CheckLists
                                  .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
                                  .Any(p => p.Id == cl.ParentId
                                         && p.ParentId == foundCase.CheckListId)))
                .Select(cl => cl.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            var numberFieldTypeIds = await sdkDbContext.FieldTypes
                .Where(ft => ft.Type == Constants.FieldTypes.Number
                          || ft.Type == Constants.FieldTypes.NumberStepper)
                .Select(ft => ft.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            var emptyFillTargets = await sdkDbContext.FieldValues
                .Where(fv => fv.CaseId == foundCase.Id
                          && fv.Value == null
                          && fv.WorkflowState != Constants.WorkflowStates.Removed)
                .Join(sdkDbContext.Fields
                          .Where(f => f.WorkflowState != Constants.WorkflowStates.Removed
                                   && f.FieldTypeId.HasValue
                                   && numberFieldTypeIds.Contains(f.FieldTypeId.Value)
                                   && caseChecklistIds.Contains((int)f.CheckListId)),
                      fv => fv.FieldId,
                      f => f.Id,
                      (fv, f) => new { fv.Id, fv.FieldId })
                .ToListAsync()
                .ConfigureAwait(false);
            emptyFillTargets.RemoveAll(x => x.FieldId is { } fieldId && leftOut.Contains(fieldId));
            if (emptyFillTargets.Count > 0)
            {
                var emptyPairs = emptyFillTargets
                    .Select(x => $"{x.Id}|")
                    .ToList();
                var languageForBatch = await sdkDbContext.Languages
                    .FirstAsync()
                    .ConfigureAwait(false);
                await core.CaseUpdate(caseId, emptyPairs, [])
                    .ConfigureAwait(false);
                await core.CaseUpdateFieldValues(caseId, languageForBatch)
                    .ConfigureAwait(false);
            }

            foundCase.DoneAtUserModifiable = userModifiable;
            foundCase.DoneAt = userModifiable;
            foundCase.SiteId = sdkSiteId;
            foundCase.Status = 100;
            // Direct WorkflowState assignment (not entity.Delete) is the
            // legitimate REVIVAL operation, mirroring
            // BackendConfigurationCompliancesService.Update line 259. A
            // missed-deadline rotation arrives here as Case.WorkflowState
            // ='removed' Status=77 — completing it un-retracts the case so
            // the admin "filled cases" view can pick it up. The standing
            // "no hard-deletes / use entity.Delete()" rule is about deletion;
            // this is the inverse (un-soft-delete) and is the only place in
            // this service that writes WorkflowState directly.
            foundCase.WorkflowState = Constants.WorkflowStates.Created;
            if (requestId.Length > 0)
            {
                // contract_version 1, phase 1: "this request is completing"
                // in the SAME update that sets Status = 100. The replay marker
                // is published only after the bundled answers (below).
                StampCompletionInFlight(foundCase, requestId);
            }
            await foundCase.Update(sdkDbContext).ConfigureAwait(false);

            // Broadcast the case update to any registered subscribers. Mirrors
            // BackendConfigurationCompliancesService.Update lines 262-270 — same
            // delegate, same invocation pattern. CaseUpdateDelegates is a
            // static registry in Microting.eFormApi.BasePn so no DI wiring is
            // required; if no subscribers are registered the delegate is null
            // and we skip.
            if (CaseUpdateDelegates.CaseUpdateDelegate != null)
            {
                var invocationList = CaseUpdateDelegates.CaseUpdateDelegate
                    .GetInvocationList();
                foreach (var func in invocationList)
                {
                    func.DynamicInvoke(foundCase.Id);
                }
            }

            // ---------------------------------------------------------------
            // Bundled field-value + comment writes (CompleteEvent bundle).
            //
            // Applied AFTER revival (foundCase.WorkflowState = Created) so
            // the case is alive for FieldValue writes, and BEFORE the
            // PlanningCase / PlanningCaseSite cascade + core.CaseDelete
            // soft-delete below — same lifecycle window as the angular admin
            // path (BackendConfigurationCompliancesService.Update lines 223-260
            // does the field-value PUT then the closure transitions in one
            // pass, against an alive case).
            //
            // Mobile previously emitted N-many SetFieldValue RPCs followed by
            // CompleteEvent; the bundle collapses that to a single round-
            // trip. Legacy clients (no field_values, comment="") fall through
            // unchanged. SetFieldValue / SetComment RPCs remain available for
            // legacy outbox rows still in flight.
            //
            // Field-value writes reuse the SetFieldValue handler's helpers:
            //   * (caseId, fieldId) → FieldValues.Id lookup, identical to
            //     line 2518's query.
            //   * CanonicalizeFieldValueAsync, identical to line 2552 — same
            //     CheckBox / Select normalization so values stored via the
            //     bundle are byte-identical with values stored via per-RPC
            //     SetFieldValue.
            //   * core.CaseUpdate(caseId, pipePairs, []) +
            //     core.CaseUpdateFieldValues — single batched call (not one
            //     per field) so we get one Versions row per FieldValue row,
            //     not one per write.
            //
            // Skipped on field_id <= 0 (proto-default zero value, same
            // convention as SetFieldValue's request validation at line 2431)
            // or when the (caseId, fieldId) pair has no FieldValues row —
            // the latter happens for legacy fields the client cached but
            // that no longer exist on the server-side template; silently
            // skipping keeps the bundle resilient.
            // ---------------------------------------------------------------
            if (request.FieldValues.Count > 0)
            {
                var bundleLanguage = await sdkDbContext.Languages
                    .FirstAsync()
                    .ConfigureAwait(false);

                // Mirror angular's GET /api/.../compliances/cases path which calls
                // Core.CaseRead before the per-field PUT. CaseRead lazy-materializes
                // the per-field FieldValues rows for the case (eform-sdk
                // SqlController.cs:CheckRead lines 1690-1723 / 1760-1789 — for any
                // (caseId, fieldId) pair without an existing row, a new FieldValues
                // row is created via fieldValue.Create(db)). Without this call,
                // the per-field row lookup below returns 0 (no row) for cases that
                // have never been read by an admin browser session — as is the
                // case for ListTaskTracker-fetched events — and every typed
                // value silently drops.
                //
                // Uses the (int id, Language) CaseRead overload (Core.cs:1132 →
                // SqlController.CheckRead:1557) which takes the SDK Cases.Id —
                // the same call shape as BackendConfigurationCompliancesService.Read
                // at line 173: core.CaseRead(id, language).
                await core.CaseRead(foundCase.Id, bundleLanguage).ConfigureAwait(false);

                var pipePairs = new List<string>(request.FieldValues.Count);
                foreach (var fvw in request.FieldValues)
                {
                    if (fvw.FieldId <= 0)
                    {
                        // Skip — same convention as SetFieldValue's input
                        // validation. We don't fail the whole bundle on one
                        // bad entry; the client may have queued a stale row.
                        continue;
                    }

                    if (leftOut.Contains(fvw.FieldId))
                    {
                        LogIgnoredValue(nameof(CompleteEvent), foundCase.Id, fvw.FieldId);
                        continue;
                    }

                    var fieldValueRowId = await sdkDbContext.FieldValues
                        .Where(fv => fv.CaseId == foundCase.Id && fv.FieldId == fvw.FieldId)
                        .Select(fv => fv.Id)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);
                    if (fieldValueRowId == 0)
                    {
                        // Legacy field that no longer exists on the case —
                        // skip rather than fail. Same defensive posture as
                        // the angular CaseUpdateHelper, which silently
                        // ignores unknown fieldValueIds.
                        continue;
                    }

                    var fieldTypeName = await sdkDbContext.Fields
                        .Where(f => f.Id == fvw.FieldId)
                        .Join(sdkDbContext.FieldTypes,
                            f => f.FieldTypeId,
                            ft => ft.Id,
                            (f, ft) => ft.Type)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);

                    var rawValue = fvw.Value ?? string.Empty;
                    var canonicalValue = await CanonicalizeFieldValueAsync(
                            sdkDbContext, fvw.FieldId, fieldTypeName, rawValue, bundleLanguage.Id)
                        .ConfigureAwait(false);

                    pipePairs.Add($"{fieldValueRowId}|{canonicalValue}");
                }

                if (pipePairs.Count > 0)
                {
                    var ok = await core.CaseUpdate(caseId, pipePairs, [])
                        .ConfigureAwait(false);
                    if (!ok)
                    {
                        logger.LogError(
                            "EventsGrpcService.CompleteEvent (bundle): "
                            + "Core.CaseUpdate returned false for event {EventId} caseId {CaseId} bundleSize {N}",
                            eventId, caseId, pipePairs.Count);
                        throw new RpcException(new Status(StatusCode.FailedPrecondition,
                            "CompleteEvent bundle: field-value persistence failed in SDK CaseUpdate"));
                    }
                    await core.CaseUpdateFieldValues(caseId, bundleLanguage)
                        .ConfigureAwait(false);
                }
            }

            // Bundled comment write — empty string means "no change", matching
            // proto3 default-value semantics. Non-empty replaces the
            // EventComment body verbatim (same shape SetComment writes at
            // line 1786-1796 above). We intentionally do NOT trim the empty
            // case to "" → null here: an explicit comment-clear is queued by
            // the legacy SetComment outbox path, not by the bundle.
            if (!string.IsNullOrEmpty(request.Comment))
            {
                var existingEnvelope = TryParseEnvelope(foundCase.Custom);
                var nextEnvelope = existingEnvelope ?? new EventCustomEnvelope();
                nextEnvelope.EventComment = new EventCommentBody
                {
                    Text = request.Comment,
                    TsUnix = ToUnixSeconds(commentAtUtc),
                };
                foundCase.Custom = SerializeEnvelopeOrEmpty(nextEnvelope);
                await foundCase.Update(sdkDbContext).ConfigureAwait(false);
            }

            if (requestId.Length > 0)
            {
                // contract_version 1, phase 2: the case update and the bundled
                // answers succeeded, so a repeat may now be answered as replayed.
                await PublishCompletionAppliedAsync(sdkDbContext, foundCase, requestId).ConfigureAwait(false);
            }

            // Mirror the post-update sequence from
            // BackendConfigurationCompliancesService.Update (lines 307-335):
            // set Status=100 on PlanningCaseSite + parent PlanningCase so the
            // admin "filled cases" view (queries PlanningCases WHERE Status=100
            // AND MicrotingSdkCaseDoneAt >= fromDate) picks up device completions.
            var siteName = (await sdkDbContext.Sites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x => x.Id == sdkSiteId)
                .ConfigureAwait(false))?.Name ?? string.Empty;

            var planningCaseSite = await itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .FirstOrDefaultAsync(x =>
                    x.MicrotingSdkCaseId == foundCase.Id)
                .ConfigureAwait(false);

            if (planningCaseSite != null)
            {
                planningCaseSite.Status = 100;
                planningCaseSite.MicrotingSdkCaseId = foundCase.Id;
                planningCaseSite.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                planningCaseSite.DoneByUserId = (int)sdkSiteId;
                planningCaseSite.DoneByUserName = siteName;
                await planningCaseSite.Update(itemsPlanningPnDbContext).ConfigureAwait(false);

                var planningCase = await itemsPlanningPnDbContext.PlanningCases
                    .SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId)
                    .ConfigureAwait(false);

                if (planningCase.Status != 100)
                {
                    planningCase.Status = 100;
                    planningCase.MicrotingSdkCaseDoneAt = foundCase.DoneAt;
                    planningCase.MicrotingSdkCaseId = foundCase.Id;
                    planningCase.DoneByUserId = (int)sdkSiteId;
                    planningCase.DoneByUserName = siteName;
                    planningCase.WorkflowState = Constants.WorkflowStates.Processed;
                    await planningCase.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
                }

                planningCaseSite.PlanningCaseId = planningCase.Id;
                await planningCaseSite.Update(itemsPlanningPnDbContext).ConfigureAwait(false);
            }

            // Mirror BackendConfigurationCompliancesService.Update lines 373-389
            // (canonical save path). After the SDK Case is updated to
            // Status=100 / WorkflowState=Created, the angular flow finishes by
            // calling core.CaseDelete on the case's MicrotingUid. Internally
            // (Core.cs:1748 → SqlController.CaseDelete:1069) that deletes the
            // case on the Microting server AND soft-deletes the local SDK Case
            // row via aCase.Delete(db) — which sets
            // WorkflowState='Removed' and writes a CaseVersions snapshot row.
            //
            // Without this step the parity harness reports two divergences on
            // s2/s3/s5: SDK.Cases.WorkflowState='created' (vs angular's
            // 'removed') and a missing CaseVersions row. Both are healed by
            // mirroring the same call here.
            //
            // Wrapped in the same try/catch shape as the angular code so a
            // server-side failure (e.g. transient XML rejection) is logged and
            // doesn't fail the whole CompleteEvent RPC. We use the
            // Core.CaseDelete helper (NOT a manual aCase.Delete) — same call,
            // same side effects, same retry-on-"Parsing in progress" handling.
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
                        .FirstOrDefaultAsync(x => x.Id == foundCase.Id)
                        .ConfigureAwait(false);
                    if (checkListSite != null)
                    {
                        await core.CaseDelete(checkListSite.MicrotingUid).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "core.CaseDelete failed for caseId={CaseId} microtingUid={MicrotingUid} — "
                    + "case completion otherwise succeeded; the row will linger as "
                    + "WorkflowState=Created on the SDK side until reconciliation.",
                    foundCase.Id, foundCase.MicrotingUid);
            }

            // Re-affirm DoneAt / DoneAtUserModifiable after the SDK helper
            // sequence (CaseUpdate / CaseUpdateFieldValues / CaseDelete). Each
            // loads the Case in a fresh DbContext and calls Update or Delete,
            // which preserves whatever was on the row when loaded — but the
            // user reported the persisted DoneAtUserModifiable diverging from
            // DoneAt after on-device completion despite both being set
            // identically at the primary assignment above. This
            // belt-and-suspenders re-load + re-write reads the row back
            // through a fresh sdkDbContext (so the change tracker is empty),
            // sets each column to userModifiable (which equals dayDoneAt when
            // no override is sent), and calls Update only when at least one
            // diverges. Logged at Debug level — divergence is expected
            // steady-state until the upstream mutator is identified; a Warning
            // here would spam prod logs.
            try
            {
                var sdkDbContextReread = core.DbContextHelper.GetDbContext();
                var reaffirmCase = await sdkDbContextReread.Cases
                    .FirstOrDefaultAsync(x => x.Id == foundCase.Id)
                    .ConfigureAwait(false);
                if (reaffirmCase != null
                    && (reaffirmCase.DoneAt != userModifiable
                        || reaffirmCase.DoneAtUserModifiable != userModifiable))
                {
                    logger.LogDebug(
                        "CompleteEvent: re-affirm correcting DoneAt/DoneAtUserModifiable "
                        + "for caseId={CaseId}: DoneAt was {DoneAt} expected {UserModifiable}, "
                        + "DoneAtUserModifiable was {DoneAtUserModifiable} expected {UserModifiable}.",
                        reaffirmCase.Id, reaffirmCase.DoneAt, userModifiable,
                        reaffirmCase.DoneAtUserModifiable, userModifiable);
                    reaffirmCase.DoneAt = userModifiable;
                    reaffirmCase.DoneAtUserModifiable = userModifiable;
                    await reaffirmCase.Update(sdkDbContextReread).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "CompleteEvent: DoneAt re-affirm failed for caseId={CaseId} — "
                    + "the values written at the primary assignment above should still be in place; "
                    + "this is a defensive no-op step.",
                    foundCase.Id);
            }

            // Part 4b: the answer rules of a control form, on the stored answers. Never fails the completion.
            await RunControlRulesAsync(foundCase.Id, compliance.Id).ConfigureAwait(false);
        }

        // Re-read the calendar tasks for the day in question so we can return
        // the freshly-completed Event in its new shape (now compliance-less,
        // so it will fall out of the recurrence/compliance branches — we look
        // it up by ARP id and synthesize a minimal mapping if it's gone).
        var dayKey = dayDoneAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (evt, echoTask) = await BuildCompletionEchoAsync(
                arp.PropertyId, eventId, dayKey, sdkSiteId, request.CompletedBy, context.CancellationToken)
            .ConfigureAwait(false);

        if (requestId.Length > 0)
        {
            await StampWriteReplyAsync(evt, compliance.Id, compliance.MicrotingSdkCaseId, echoTask)
                .ConfigureAwait(false);
        }

        return new CompleteEventResponse { Event = evt };
    }

    /// <summary>
    /// The Event a completion answers with: the day re-read through the
    /// calendar (scoped to the caller's site) with envelope, fields and
    /// attachments, or a synthesised minimal completed Event when the
    /// occurrence no longer surfaces. Shared by the success path and the
    /// contract-version-1 replay of an applied request id. Also returns the
    /// calendar row it was built from (null for the synthesised Event).
    /// </summary>
    private async Task<(Event Evt, CalendarTaskResponseModel Task)> BuildCompletionEchoAsync(
        int propertyId, int eventId, string dayKey, int sdkSiteId, string completedBy, CancellationToken ct)
    {
        var refreshed = await calendarService.GetTasksForWeek(new CalendarTaskRequestModel
        {
            PropertyId = propertyId,
            WeekStart = dayKey,
            WeekEnd = dayKey,
            BoardIds = [],
            TagNames = [],
            // #931 — scope the echo read to the caller's site, consistent with
            // the list/stream reads; a worker only ever sees their own events.
            SiteIds = [sdkSiteId],
            ActionableOnly = true,
            // Serve Title/Description in the worker's own site language.
            LanguageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId)
        }).ConfigureAwait(false);

        var refreshedTask = refreshed.Success && refreshed.Model != null
            ? refreshed.Model.FirstOrDefault(t => t.Id == eventId)
            : null;

        Event evt;
        if (refreshedTask != null)
        {
            // Reuse the same envelope + eForm field-structure helpers as
            // ListEvents / LoadEventsAsync so the response mirrors the
            // shape clients persist to Drift on a regular fetch. Without
            // this, the client merges an empty Fields list and the form
            // fields appear to "disappear" after completion.
            // The helpers run AFTER the bundled CaseUpdate above so values
            // reflect the current (post-bundle) case state.
            var refreshedSingleton = new[] { refreshedTask };
            var envelopeByTaskId =
                await LoadEnvelopeByTaskIdAsync(refreshedSingleton).ConfigureAwait(false);
            var fieldsByTaskId =
                await LoadFieldsByTaskIdAsync(refreshedSingleton).ConfigureAwait(false);

            envelopeByTaskId.TryGetValue(refreshedTask.Id, out var envelope);
            var comment = envelope?.EventComment?.Text ?? string.Empty;

            evt = new Event
            {
                Id = refreshedTask.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = refreshedTask.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = refreshedTask.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = refreshedTask.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(refreshedTask.StartHour),
                TaskText = refreshedTask.Title ?? string.Empty,
                CalendarColor = refreshedTask.Color ?? string.Empty,
                Completed = true,
                CompletedBy = completedBy ?? string.Empty,
                DescriptionHtml = refreshedTask.DescriptionHtml ?? string.Empty,
                Comment = comment,
                EformId = refreshedTask.EformId ?? 0,
                // Stable-identity round-trip — see ListEvents for rationale.
                ComplianceId = refreshedTask.ComplianceId ?? 0,
                MicrotingSdkCaseId = refreshedTask.SdkCaseId ?? 0
            };

            if (fieldsByTaskId.TryGet(refreshedTask, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, eventId, dbContext, ct)
                .ConfigureAwait(false);
        }
        else
        {
            // Compliance row is gone and no recurrence covered today —
            // synthesize a minimal "completed" Event so the client can
            // reconcile local state against the new server truth. Attachments
            // are still populated if available, though the task is no longer
            // actionable after completion.
            evt = new Event
            {
                Id = eventId.ToString(CultureInfo.InvariantCulture),
                PropertyId = propertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = string.Empty,
                PlanDayKey = dayKey,
                PlannedAt = string.Empty,
                TaskText = string.Empty,
                CalendarColor = string.Empty,
                Completed = true,
                CompletedBy = completedBy ?? string.Empty,
                DescriptionHtml = string.Empty,
                Comment = string.Empty
            };

            await PopulateCalendarAttachments(evt, eventId, dbContext, ct)
                .ConfigureAwait(false);
        }

        return (evt, refreshedTask);
    }

    /// <summary>
    /// Takes the "first completer wins" claim on the shared occurrence. Returns
    /// true only for the caller that actually flipped the row.
    /// </summary>
    /// <remarks>
    /// Two workers can both clear the compliance lookup before either has
    /// deleted, so the ROW - not the lookup - decides the winner. Lock it with
    /// <c>SELECT ... FOR UPDATE</c>, re-check under that lock, and soft-delete
    /// through <c>PnBase.Delete</c> so <c>Version</c> and the
    /// <c>ComplianceVersion</c> audit row are still written.
    /// <para>
    /// The transaction is deliberately scoped to the claim and nothing else. The
    /// completion cascade that follows a won claim calls <c>core.CaseDelete</c>,
    /// whose "Parsing in progress" retry loop (eform-sdk <c>Core.cs:1858</c>)
    /// sleeps for up to roughly seven hours in total - that must never run while
    /// a row lock is held.
    /// </para>
    /// </remarks>
    private async Task<bool> TryClaimOccurrenceAsync(int complianceId)
    {
        var claimStrategy = dbContext.Database.CreateExecutionStrategy();
        return await claimStrategy.ExecuteAsync(async () =>
        {
            await using var claimTx = await dbContext.Database
                .BeginTransactionAsync().ConfigureAwait(false);

            // AsNoTracking is load-bearing, not a micro-optimisation. This row was
            // already loaded (tracked) by the compliance lookup earlier in the
            // request, and EF's identity resolution hands a TRACKED query the
            // cached instance instead of the freshly read values - including for
            // raw SQL. Without this the re-check below would read our own stale
            // pre-lock copy, always conclude we won, and let both racers run the
            // full cascade: the lock would block correctly and protect nothing.
            var lockedState = await dbContext.Compliances
                .FromSqlInterpolated(
                    $"SELECT * FROM `Compliances` WHERE `Id` = {complianceId} FOR UPDATE")
                .AsNoTracking()
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);

            if (lockedState == null
                || lockedState.WorkflowState == Constants.WorkflowStates.Removed)
            {
                await claimTx.CommitAsync().ConfigureAwait(false);
                return false;
            }

            // Mutate through the tracked instance so PnBase writes Version and the
            // ComplianceVersion audit row; lockedState exists only to read state.
            var claimed = await dbContext.Compliances
                .FirstAsync(x => x.Id == complianceId)
                .ConfigureAwait(false);
            await claimed.Delete(dbContext).ConfigureAwait(false);
            await claimTx.CommitAsync().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// The single answer for every caller that did not win the occurrence:
    /// the benign "already completed by X on day Y" response when the winner can
    /// be identified, and the original anonymous <c>FailedPrecondition</c> when
    /// it cannot.
    /// </summary>
    /// <param name="settled">
    /// The shared <c>Compliance</c> row, or null when no row could be resolved at
    /// all - the latter can only end in the throw.
    /// </param>
    private static async Task<CompleteEventResponse> AlreadyCompletedOrThrowAsync(
        Compliance? settled,
        int eventId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        var alreadyCompleted = settled == null
            ? null
            : await BuildAlreadyCompletedResponseAsync(settled, eventId, sdkDbContext)
                .ConfigureAwait(false);

        return alreadyCompleted ?? throw new RpcException(new Status(
            StatusCode.FailedPrecondition,
            $"Event {eventId} has no pending compliance — there is no SDK case to complete."));
    }

    /// <summary>
    /// Builds the response for a caller who lost the completion race.
    /// </summary>
    /// <remarks>
    /// The occurrence is shared, so the loser is not in an error state - somebody
    /// simply got there first. Their payload is discarded and they are told who
    /// completed it and when, carried on two Event fields that are otherwise
    /// unused on every read path: <c>completed_by</c> (9) and <c>updated_at</c>
    /// (11). Using them avoids a proto change, so no client release is needed -
    /// older builds just ignore what they do not render.
    ///
    /// Returns null when the winner cannot be identified, so the caller can fall
    /// back to the original FailedPrecondition rather than invent an answer.
    /// </remarks>
    private static async Task<CompleteEventResponse?> BuildAlreadyCompletedResponseAsync(
        Compliance settled,
        int eventId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        if (settled.MicrotingSdkCaseId <= 0)
        {
            return null;
        }

        var winningCase = await sdkDbContext.Cases
            .Where(x => x.Id == settled.MicrotingSdkCaseId)
            .Select(x => new { x.SiteId, x.DoneAt, x.Status })
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (winningCase == null)
        {
            return null;
        }

        // A soft-deleted Compliance row does NOT imply somebody completed the
        // occurrence. The same Delete() runs when an admin unassigns the last
        // worker (CalendarAssignmentReconciliationService) or deletes the task
        // (BackendConfigurationTaskWizardService), and in those paths the backing
        // case was never completed. Reporting "already completed by X" there
        // would invent a person and a moment that never existed - worse than the
        // anonymous error it replaces. Only speak when the case really is done.
        if (winningCase.Status != 100 || winningCase.DoneAt == null)
        {
            return null;
        }

        var completedBy = string.Empty;
        if (winningCase.SiteId is { } winningSiteId)
        {
            completedBy = await sdkDbContext.Sites
                .Where(x => x.Id == winningSiteId)
                .Select(x => x.Name)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false) ?? string.Empty;
        }

        var evt = new Event
        {
            Id = eventId.ToString(CultureInfo.InvariantCulture),
            Completed = true,
            CompletedBy = completedBy
        };

        if (winningCase.DoneAt is { } doneAt)
        {
            evt.UpdatedAt = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(
                DateTime.SpecifyKind(doneAt, DateTimeKind.Utc));
        }

        return new CompleteEventResponse { Event = evt };
    }

    /// <summary>
    /// Stale-<c>compliance_id</c> recovery (incident: tenant 945, 2026-10-14).
    /// The client echoes <c>compliance_id</c> from whatever <c>Event</c> it last
    /// cached; when that row was soft-deleted weeks earlier - completed for a
    /// PRIOR occurrence of the same planning, not this one - the PK lookup
    /// above correctly resolves nothing. But the request also carries
    /// <c>microting_sdk_case_id</c>, which still names the occurrence the
    /// worker actually meant to complete. When that case backs a DIFFERENT,
    /// still-live <c>Compliance</c> row on the same planning, belongs to the
    /// caller's own site, and is not already done, redirect to THAT row
    /// instead of discarding the payload as "somebody already completed
    /// this". Returns null when no such row exists, so the caller falls back
    /// to the existing first-completer-wins response.
    /// </summary>
    private async Task<Compliance?> TryRecoverLiveComplianceForStaleRequestAsync(
        CompleteEventRequest request,
        int itemPlanningId,
        int sdkSiteId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int eventId)
    {
        if (request.MicrotingSdkCaseId <= 0)
        {
            return null;
        }

        var recovered = await dbContext.Compliances
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .Where(x => x.PlanningId == itemPlanningId)
            .Where(x => x.MicrotingSdkCaseId == (int)request.MicrotingSdkCaseId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (recovered == null)
        {
            return null;
        }

        var recoveredCase = await sdkDbContext.Cases
            .Where(x => x.Id == recovered.MicrotingSdkCaseId)
            .Select(x => new { x.SiteId, x.Status, x.DoneAt })
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (recoveredCase == null
            || recoveredCase.SiteId != sdkSiteId
            || recoveredCase.Status == 100
            || recoveredCase.DoneAt != null)
        {
            return null;
        }

        logger.LogInformation(
            "CompleteEvent: stale complianceId redirected eventId={EventId} "
            + "requestedComplianceId={RequestedComplianceId} usedComplianceId={UsedComplianceId} "
            + "microtingSdkCaseId={SdkCaseId}",
            eventId, request.ComplianceId, recovered.Id, request.MicrotingSdkCaseId);

        return recovered;
    }

    /// <summary>
    /// Wraps <see cref="AlreadyCompletedOrThrowAsync"/> so EVERY caller that
    /// can end in a discarded submission - the <c>compliance == null</c>
    /// branch above, the lost-claim branch further down, AND the anonymous
    /// <c>FailedPrecondition</c> throw when no winner can be identified at
    /// all (e.g. the Compliance row was removed WITHOUT being completed -
    /// task deleted / worker unassigned - or no row could be resolved) -
    /// flags/logs it the SAME way. One helper, no duplicated logic (see
    /// brief: "if the claim-lost race path returns the already-completed
    /// response while the request carried answers, it must set the same
    /// flag and log the same way").
    /// </summary>
    private async Task<CompleteEventResponse> AlreadyCompletedWithDiscardTrackingAsync(
        Compliance? settled,
        int eventId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        CompleteEventRequest request,
        int sdkSiteId)
    {
        var hasAnswers = HasAnswers(request);
        try
        {
            var response = await AlreadyCompletedOrThrowAsync(settled, eventId, sdkDbContext)
                .ConfigureAwait(false);
            if (hasAnswers)
            {
                response.AnswersDiscarded = true;
                response.DiscardedReason = BuildDiscardedReason(response.Event);
                LogDiscardedAnswers(request, eventId, sdkSiteId);
            }
            return response;
        }
        catch (RpcException) when (hasAnswers)
        {
            // No winner could be identified, so AlreadyCompletedOrThrowAsync
            // threw the original anonymous FailedPrecondition instead of
            // returning a response - there is no Event to flag and no
            // CompletedBy/UpdatedAt to build a reason from, so the caller
            // just gets that throw, same as before this fix. The answers are
            // STILL discarded though, so log them the same way rather than
            // losing the record silently, then let the throw continue.
            LogDiscardedAnswers(request, eventId, sdkSiteId);
            throw;
        }
    }

    /// <summary>
    /// True when <paramref name="request"/> carries anything that would be
    /// lost by a first-completer-wins response: any <c>field_values</c>
    /// entry or a non-empty <c>comment</c>.
    /// </summary>
    private static bool HasAnswers(CompleteEventRequest request) =>
        request.FieldValues.Count > 0 || !string.IsNullOrEmpty(request.Comment);

    /// <summary>
    /// Logs at Error (so it reaches Sentry) the full submission of a worker
    /// whose answers were just discarded - either a flagged first-completer-
    /// wins response or the anonymous throw when no winner could be
    /// identified - so it can be recovered by hand (incident: tenant 945,
    /// 2026-10-14 - a worker's field_values + comment were discarded with no
    /// record anywhere). The sole call sites are the two branches of
    /// <see cref="AlreadyCompletedWithDiscardTrackingAsync"/>.
    /// </summary>
    private void LogDiscardedAnswers(CompleteEventRequest request, int eventId, int sdkSiteId)
    {
        var fieldValuesText = string.Join(
            ", ",
            request.FieldValues.Select(fv => $"{fv.FieldId}={fv.Value}"));

        logger.LogError(
            "CompleteEvent discarded a worker's answers: eventId={EventId} "
            + "requestedComplianceId={RequestedComplianceId} microtingSdkCaseId={SdkCaseId} "
            + "sdkSiteId={SdkSiteId} fieldValues=[{FieldValues}] comment=\"{Comment}\"",
            eventId, request.ComplianceId, request.MicrotingSdkCaseId, sdkSiteId,
            fieldValuesText, request.Comment);
    }

    /// <summary>
    /// Short English text for the app to show the worker, reusing the
    /// who/when <see cref="BuildAlreadyCompletedResponseAsync"/> already
    /// computed onto <c>Event.CompletedBy</c> / <c>Event.UpdatedAt</c>.
    /// </summary>
    private static string BuildDiscardedReason(Event completedEvent)
    {
        var who = string.IsNullOrEmpty(completedEvent.CompletedBy)
            ? "another worker"
            : completedEvent.CompletedBy;
        var when = completedEvent.UpdatedAt != null
            ? completedEvent.UpdatedAt.ToDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "an earlier date";
        return $"Already completed by {who} on {when}; your answers were not saved.";
    }

    /// <summary>
    /// Idempotent no-op handler for <c>CompleteEvent</c> when the client
    /// sends <c>completed=false</c>. This happens when the flutter UI re-taps
    /// an already-completed row (it sends <c>!o.completed</c>). Returns the
    /// current authoritative state so the client can reconcile its optimistic
    /// flip; performs NO database writes. Also returns the Compliance it
    /// resolved (scoped to the ARP's planning; null when none), the only ids
    /// a contract-version-1 version stamp may use.
    /// <para>
    /// Three observable outcomes:
    /// </para>
    /// <list type="bullet">
    ///   <item><description>ARP missing → <c>NotFound</c> (the flutter
    ///     <c>_isPermanent</c> set already handles this — the row drops out
    ///     of the outbox and into the conflict modal).</description></item>
    ///   <item><description>Compliance gone (row was already normally
    ///     completed) → return a synthesized minimal Event with
    ///     <c>Completed=true</c>; the client treats that as "no longer
    ///     actionable" and removes the row from Drift.</description></item>
    ///   <item><description>Compliance + Case both alive (anomaly: a still-
    ///     actionable row is being un-completed) → return whatever the
    ///     calendar query says about that row today. No DB writes.</description></item>
    /// </list>
    /// </summary>
    private async Task<(CompleteEventResponse Response, Compliance Resolved)> BuildIdempotentCompleteEventResponse(
        int eventId, CompleteEventRequest request, ServerCallContext context)
    {
        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            // Mirrors the main path. flutter _isPermanent treats NotFound as
            // permanent so the outbox row resolves into the conflict modal
            // rather than looping.
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // Resolve the Compliance row using the same PK / fallback pattern as
        // the main CompleteEvent path so behaviour is consistent. Filter on
        // not-removed: a soft-deleted compliance is the signal that the row
        // was already completed via the canonical path.
        var coreForCompliance = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContextForCompliance = coreForCompliance.DbContextHelper.GetDbContext();
        Compliance? compliance;
        if (request.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.Id == (int)request.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(NormalizeRequestId(request.RequestId), request.ComplianceId, request.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id write that names its SDK case
            // acts on THAT case only (authorised planning, caller's site).
            compliance = await FindComplianceForNamedCaseAsync(
                    request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: true,
                    sdkDbContextForCompliance, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — same shape as main CompleteEvent.
            // Bug B fix: drop the c.WorkflowState != Removed filter so a payload
            // with compliance_id=0 can still resolve a retracted/missed-deadline
            // compliance. See CompleteEvent's fallback for the full rationale.
            var validCaseIdsForSite = await sdkDbContextForCompliance.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        var nowUtc = request.ClientTsUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(request.ClientTsUnix).UtcDateTime
            : DateTime.UtcNow;

        Event evt;
        if (compliance == null)
        {
            // No live compliance row — the row was already completed (or never
            // had one). Return Completed=true so the flutter client drops it
            // from Drift via the empty/zero-id "no longer actionable" path.
            evt = new Event
            {
                Id = eventId.ToString(CultureInfo.InvariantCulture),
                PropertyId = arp.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = string.Empty,
                PlanDayKey = nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PlannedAt = string.Empty,
                TaskText = string.Empty,
                CalendarColor = string.Empty,
                Completed = true,
                CompletedBy = request.CompletedBy ?? string.Empty,
                DescriptionHtml = string.Empty,
                Comment = string.Empty
            };

            await PopulateCalendarAttachments(evt, eventId, dbContext, context.CancellationToken)
                .ConfigureAwait(false);

            return (new CompleteEventResponse { Event = evt }, compliance);
        }

        // Compliance still alive — anomaly: a still-actionable row is being
        // re-tapped to un-complete. Return the row's current state from the
        // calendar query so the client converges to server truth (no DB
        // writes — un-completion is intentionally not implemented).
        var dayKey = (compliance.Deadline != default ? compliance.Deadline : nowUtc)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var refreshed = await calendarService.GetTasksForWeek(new CalendarTaskRequestModel
        {
            PropertyId = arp.PropertyId,
            WeekStart = dayKey,
            WeekEnd = dayKey,
            BoardIds = [],
            TagNames = [],
            // #931 — scope the echo read to the caller's site, consistent with
            // the list/stream reads; a worker only ever sees their own events.
            SiteIds = [sdkSiteId],
            ActionableOnly = true,
            // Serve Title/Description in the worker's own site language.
            LanguageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId)
        }).ConfigureAwait(false);

        var refreshedTask = refreshed.Success && refreshed.Model != null
            ? refreshed.Model.FirstOrDefault(t => t.Id == eventId)
            : null;

        if (refreshedTask != null)
        {
            // Mirror the main CompleteEvent path: reuse the envelope +
            // eForm field-structure helpers so the response carries Fields,
            // Comment, and EformId. Without this, an outbox retry (which
            // lands here on the second attempt because the first call
            // already flipped the row to completed) returns an empty-shape
            // Event that wipes Drift's cached field state for the row.
            var refreshedSingleton = new[] { refreshedTask };
            var envelopeByTaskId =
                await LoadEnvelopeByTaskIdAsync(refreshedSingleton).ConfigureAwait(false);
            var fieldsByTaskId =
                await LoadFieldsByTaskIdAsync(refreshedSingleton).ConfigureAwait(false);

            envelopeByTaskId.TryGetValue(refreshedTask.Id, out var envelope);
            var comment = envelope?.EventComment?.Text ?? string.Empty;

            evt = new Event
            {
                Id = refreshedTask.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = refreshedTask.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = refreshedTask.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = refreshedTask.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(refreshedTask.StartHour),
                TaskText = refreshedTask.Title ?? string.Empty,
                CalendarColor = refreshedTask.Color ?? string.Empty,
                Completed = refreshedTask.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = refreshedTask.DescriptionHtml ?? string.Empty,
                Comment = comment,
                EformId = refreshedTask.EformId ?? 0,
                // Stable-identity round-trip — see ListEvents for rationale.
                ComplianceId = refreshedTask.ComplianceId ?? 0,
                MicrotingSdkCaseId = refreshedTask.SdkCaseId ?? 0
            };

            if (fieldsByTaskId.TryGet(refreshedTask, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, eventId, dbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Compliance alive but calendar query didn't surface the row
            // (e.g. ActionableOnly filtered it out). Treat the same as
            // "no longer actionable" so the client drops it. Attachments may
            // still be available if the planning had files.
            evt = new Event
            {
                Id = eventId.ToString(CultureInfo.InvariantCulture),
                PropertyId = arp.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = string.Empty,
                PlanDayKey = dayKey,
                PlannedAt = string.Empty,
                TaskText = string.Empty,
                CalendarColor = string.Empty,
                Completed = true,
                CompletedBy = request.CompletedBy ?? string.Empty,
                DescriptionHtml = string.Empty,
                Comment = string.Empty
            };

            await PopulateCalendarAttachments(evt, eventId, dbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }

        return (new CompleteEventResponse { Event = evt }, compliance);
    }

    /// <summary>
    /// Stores the worker's comment for an event on the underlying SDK Case row.
    ///
    /// Storage path: SDK <c>Case.Custom</c> (free-form string column on the
    /// SDK eFormCore Cases table), JSON-encoded as
    /// <c>{"event_comment":{"text":...,"ts_unix":...}}</c>.
    ///
    /// Rationale (Path A from the design exploration; see PR description):
    /// <list type="bullet">
    ///   <item><description>No new EF entities or migrations — hard
    ///     constraint from the user.</description></item>
    ///   <item><description>The plugin always passes <c>""</c> as the
    ///     <c>custom</c> arg to <c>core.CaseCreate</c> (verified at all
    ///     call sites in <c>BackendConfigurationAreaRulePlanningsServiceHelper</c>,
    ///     <c>BackendConfigurationTaskManagementHelper</c>,
    ///     <c>WorkOrderHelper</c>, <c>DocumentHelper</c>,
    ///     <c>PairItemWithSiteHelper</c>) — so for ARP-derived cases the
    ///     <c>Custom</c> slot is reliably empty and we are not overwriting
    ///     pre-existing data.</description></item>
    ///   <item><description>The only plugin reader of <c>Case.Custom</c> is
    ///     <c>CompliancesGrpcService.ReadComplianceCase</c>, which echoes the
    ///     value through the wire as a free-form passthrough — adding JSON
    ///     does not break that callsite, but clients that surface the raw
    ///     <c>ComplianceCase.Custom</c> field will see the JSON envelope.
    ///     This is acceptable because <c>Custom</c> is documented as
    ///     unstructured.</description></item>
    ///   <item><description><c>SqlController.CaseFindCustomMatchs</c> does an
    ///     equality match on <c>Custom</c>, but it has no callers anywhere
    ///     in the workspace, so the equality-match collision is theoretical
    ///     only.</description></item>
    ///   <item><description>Path B (writing the comment to a designated
    ///     "Comment" field of the eForm template via
    ///     <c>core.CaseUpdate(caseId, fieldValueList, ...)</c>) was rejected
    ///     because there is no guarantee every ARP-bound template carries a
    ///     comment-typed field — would not work universally.</description></item>
    /// </list>
    ///
    /// Edge cases:
    /// <list type="bullet">
    ///   <item><description>Empty <c>text</c> (after trim): clears the
    ///     comment by writing back <c>""</c> to <c>Case.Custom</c>.
    ///     A future "comment history" feature would need to extend the
    ///     envelope or migrate to a dedicated table.</description></item>
    ///   <item><description><c>text.Length &gt; 10_000</c>: rejected with
    ///     <c>InvalidArgument</c> — the comment is intended for short
    ///     worker remarks, not free-form essay storage.</description></item>
    ///   <item><description><c>client_ts_unix == 0</c>: server-side
    ///     <c>DateTime.UtcNow</c> is recorded instead (same fallback as
    ///     CompleteEvent).</description></item>
    /// </list>
    ///
    /// Compliance lookup deliberately includes <c>WorkflowState=Removed</c>
    /// rows so that workers can still attach a comment after CompleteEvent
    /// has soft-deleted the compliance (e.g. "noticed leak, scheduled
    /// repair"). The Case row and its <c>Custom</c> slot survive
    /// completion. CompleteEvent keeps its own not-removed filter — that
    /// path doesn't make sense to re-run.
    ///
    /// Pure-recurrence events without a backing Case (no compliance row at
    /// all) cannot be persisted today; the response echoes the comment back
    /// in a synthesised minimal Event so the client's optimistic write is
    /// preserved, but no SDK write occurs. Materialising the case early or
    /// adopting Path B/C is out of scope here.
    /// </summary>
    public override async Task<SetCommentResponse> SetComment(
        SetCommentRequest request,
        ServerCallContext context)
    {
        const int MaxCommentLength = 10_000;

        var text = request.Text ?? string.Empty;
        if (text.Length > MaxCommentLength)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"Comment text exceeds {MaxCommentLength}-character limit."));
        }

        var eventId = ParseEventId(request.EventId);
        // contract_version 1: "" for legacy requests (unchanged behaviour).
        var requestId = NormalizeRequestId(request.RequestId);

        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // Trim only the right end so leading whitespace in legitimate worker
        // input isn't destroyed; whitespace-only is treated as "clear"
        // (TrimEnd of an all-whitespace string is the empty string). Done
        // up-front so all branches below (write, synthesise) echo the same
        // text on the wire.
        var trimmed = text.TrimEnd();

        // client_ts_unix → UTC; fall back to server-side now.
        var commentAtUtc = request.ClientTsUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(request.ClientTsUnix).UtcDateTime
            : DateTime.UtcNow;

        // Find the Compliance row → SDK Case. Comments must be writable
        // regardless of completion status, so we deliberately do NOT filter
        // out WorkflowState=Removed rows: CompleteEvent soft-deletes the
        // compliance, but the Case row (and its Custom slot) survives, so a
        // worker can still attach a post-completion remark like
        // "noticed leak, scheduled repair". CompleteEvent keeps the
        // not-removed filter on its own lookup — re-completing an already
        // completed task makes no sense there.
        //
        // Stable-identity path: when the client echoes the compliance_id
        // from the Event, look up by PK directly (deterministic — see
        // CompleteEvent for full rationale). Legacy fallback (compliance_id
        // == 0) keeps the existing site-filtered fuzzy lookup so older
        // outbox payloads still drain.
        var coreForCompliance = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContextForCompliance = coreForCompliance.DbContextHelper.GetDbContext();
        Compliance? compliance;
        if (request.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.Id == (int)request.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(requestId, request.ComplianceId, request.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id write that names its SDK case
            // acts on THAT case only (authorised planning, caller's site).
            compliance = await FindComplianceForNamedCaseAsync(
                    request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: false,
                    sdkDbContextForCompliance, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — DO NOT remove. See CompleteEvent.
            // TODO: if a worker has a very large number of cases this list
            // could grow; consider a JOIN-based query if perf becomes an issue.
            var validCaseIdsForSite = await sdkDbContextForCompliance.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        // Truly orphaned task (no compliance row at all → no SDK Case ever
        // existed). Echo the comment back in a synthesised minimal Event so
        // the client can keep its local optimistic write, but skip the SDK
        // write because there is nowhere to store it. This mirrors the
        // synthesise-on-miss fallback used in the success branch below and
        // matches CompleteEvent's behaviour for the same edge case.
        if (compliance == null)
        {
            var orphanEvent = SynthesiseMinimalEvent(eventId, arp.PropertyId, commentAtUtc, trimmed);
            if (requestId.Length > 0)
            {
                await StampWriteReplyAsync(orphanEvent, 0, 0, null).ConfigureAwait(false);
            }
            return new SetCommentResponse { Event = orphanEvent };
        }

        // Reuse the core/sdkDbContext already obtained for the compliance lookup above.
        var core = coreForCompliance;
        var sdkDbContext = sdkDbContextForCompliance;

        var foundCase = await sdkDbContext.Cases
            .FirstOrDefaultAsync(x => x.Id == compliance.MicrotingSdkCaseId)
            .ConfigureAwait(false);

        if (foundCase == null)
        {
            // Compliance points at an SDK Case that no longer exists —
            // genuinely broken state, not a "soft" miss. Fail loudly.
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"Event {eventId}: compliance {compliance.Id} references missing SDK case {compliance.MicrotingSdkCaseId}."));
        }

        // Write — preserve any existing photo metadata in the envelope so a
        // SetComment call doesn't accidentally drop the photos-sync stream's
        // backing rows. An empty comment with no photos collapses the
        // envelope back to "" so the legacy CompliancesGrpcService.
        // ReadComplianceCase passthrough sees an empty string instead of
        // "{...}".
        var replayed = false;
        var echoComment = trimmed;
        if (requestId.Length == 0)
        {
            var existingEnvelope = TryParseEnvelope(foundCase.Custom);
            var nextEnvelope = existingEnvelope ?? new EventCustomEnvelope();
            nextEnvelope.EventComment = string.IsNullOrEmpty(trimmed)
                ? null
                : new EventCommentBody
                {
                    Text = trimmed,
                    TsUnix = ToUnixSeconds(commentAtUtc)
                };
            foundCase.Custom = SerializeEnvelopeOrEmpty(nextEnvelope);
            await foundCase.Update(sdkDbContext).ConfigureAwait(false);
        }
        else
        {
            // contract_version 1: same write, under the occurrence lock, with
            // the request id recorded; a repeat writes nothing and echoes the
            // comment that is stored now.
            (replayed, echoComment) = await ApplyCommentWithRequestIdAsync(
                    compliance.Id, sdkDbContext, foundCase, trimmed, commentAtUtc, requestId)
                .ConfigureAwait(false);
        }

        // Refresh the event for the day in question so the response shape
        // matches CompleteEvent (same synthesise-on-miss fallback).
        var dayKey = (compliance.Deadline != default ? compliance.Deadline : commentAtUtc)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var refreshed = await calendarService.GetTasksForWeek(new CalendarTaskRequestModel
        {
            PropertyId = arp.PropertyId,
            WeekStart = dayKey,
            WeekEnd = dayKey,
            BoardIds = [],
            TagNames = [],
            // #931 — scope the echo read to the caller's site, consistent with
            // the list/stream reads; a worker only ever sees their own events.
            SiteIds = [sdkSiteId],
            ActionableOnly = true,
            // Serve Title/Description in the worker's own site language.
            LanguageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId)
        }).ConfigureAwait(false);

        var refreshedTask = refreshed.Success && refreshed.Model != null
            ? refreshed.Model.FirstOrDefault(t => t.Id == eventId)
            : null;

        // Echo the just-written text on the way out so the client doesn't
        // need a follow-up read. GetTasksForWeek does not currently surface
        // Case.Custom, so populating evt.comment here is the only path.
        Event evt;
        if (refreshedTask != null)
        {
            evt = new Event
            {
                Id = refreshedTask.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = refreshedTask.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = refreshedTask.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = refreshedTask.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(refreshedTask.StartHour),
                TaskText = refreshedTask.Title ?? string.Empty,
                CalendarColor = refreshedTask.Color ?? string.Empty,
                Completed = refreshedTask.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = refreshedTask.DescriptionHtml ?? string.Empty,
                Comment = echoComment
            };

            await PopulateCalendarAttachments(evt, eventId, dbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            evt = SynthesiseMinimalEvent(eventId, arp.PropertyId, commentAtUtc, echoComment);
            // No attachments for synthesized minimal Event — it's for orphaned tasks with no planning.
        }

        if (requestId.Length > 0)
        {
            // contract_version 1, request-id callers only: the real ids (they
            // stay 0 for old apps, whose replies must not change).
            evt.ComplianceId = compliance.Id;
            evt.MicrotingSdkCaseId = compliance.MicrotingSdkCaseId;
            await StampWriteReplyAsync(evt, compliance.Id, compliance.MicrotingSdkCaseId, refreshedTask)
                .ConfigureAwait(false);
        }

        if (!replayed) AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, evt);
        return new SetCommentResponse { Event = evt, Replayed = replayed };
    }

    /// <summary>
    /// Maximum bytes accepted per photo. Mirrors a typical phone-camera
    /// JPEG cap; bigger uploads cause the stream to be aborted with
    /// <c>InvalidArgument</c> mid-flight (we don't know the size up front
    /// because the client is streaming).
    /// </summary>
    private const int MaxPhotoBytes = 20 * 1024 * 1024;

    /// <summary>
    /// Maximum number of photo slots per event. Slots are addressed
    /// 0..MaxPhotoSlots-1. The bound is enforced both by the proto's
    /// <c>slot</c> validation in UploadPhoto and by the clients' UI.
    /// </summary>
    private const int MaxPhotoSlots = 10;

    /// <summary>
    /// Receives an uploaded photo as a stream of <c>UploadPhotoChunk</c>
    /// messages. Wire protocol: the very first chunk MUST be the
    /// <c>meta</c> oneof variant, all subsequent chunks MUST be <c>chunk</c>
    /// (raw bytes). Anything else is rejected with <c>InvalidArgument</c>.
    ///
    /// Storage: the assembled bytes go to S3 via
    /// <c>core.PutFileToS3Storage(stream, fileName)</c> — the same path
    /// <c>BackendConfigurationTaskManagementService.CreateTask</c> uses for
    /// work-order task images. A row is created in the SDK
    /// <c>uploaded_data</c> table to track checksum / extension / filename;
    /// no resizing or thumbnail variants are produced (the existing
    /// TaskManagement code creates 300px / 700px variants via ImageMagick;
    /// for the Event flow the mobile clients work with the original
    /// image, so we keep this v1 storage path simple). Filename mirrors
    /// the TaskManagement convention: <c>{uploaded_data_id}_{checksum}{ext}</c>.
    ///
    /// Slot tracking: the (slot, uploaded_data_id, ts_unix, content_type)
    /// tuple is appended to the <c>event_photos</c> array in the
    /// <c>Case.Custom</c> JSON envelope (the same envelope SetComment uses
    /// for <c>event_comment</c>). Re-uploading to a slot that already
    /// contains a photo soft-deletes the previous <c>UploadedData</c> row
    /// and replaces the entry, so the slot acts as a stable per-event
    /// identifier.
    ///
    /// Validation: <c>content_type</c> must be image/jpeg or image/png,
    /// <c>slot</c> must be in 0..<see cref="MaxPhotoSlots"/>-1, total bytes
    /// capped at <see cref="MaxPhotoBytes"/>. Empty payloads are rejected
    /// to prevent zero-byte files from polluting storage.
    ///
    /// Recurrence-only events (no compliance row, no SDK Case) cannot
    /// store photos — there is no Case.Custom slot to write to. Returns
    /// <c>FailedPrecondition</c> in that branch (vs. SetComment's "echo
    /// back the synthesised event" approach: a comment is metadata the
    /// client can replay later, but uploaded bytes have nowhere to go and
    /// silently discarding them would lose user content).
    /// </summary>
    public override async Task<UploadPhotoResponse> UploadPhoto(
        IAsyncStreamReader<UploadPhotoChunk> requestStream,
        ServerCallContext context)
    {
        // 1. Read first chunk — must be `meta`.
        if (!await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "UploadPhoto stream is empty — at least a meta chunk is required."));
        }

        var firstChunk = requestStream.Current;
        if (firstChunk.KindCase != UploadPhotoChunk.KindOneofCase.Meta)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "First UploadPhotoChunk must carry the meta oneof variant."));
        }

        var meta = firstChunk.Meta;
        // contract_version 1: "" for legacy requests (unchanged behaviour).
        var requestId = NormalizeRequestId(meta.RequestId);

        // 2. Validate metadata up front so we don't waste the upload.
        var eventId = ParseEventId(meta.EventId);
        if (meta.Slot < 0 || meta.Slot >= MaxPhotoSlots)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"slot must be in 0..{MaxPhotoSlots - 1}."));
        }

        var contentType = meta.ContentType?.Trim() ?? string.Empty;
        // Extension is stored WITH a leading dot to align with the in-plugin
        // precedent BackendConfigurationTaskManagementService.CreateTask
        // (line 521: Extension = $".{picture.ContentType.Split("/")[1]}"),
        // which produces ".png" / ".jpg". The SDK + plugin consumer code that
        // builds thumbnail URLs uses the template
        //     $"{Id}_700_{Checksum}{Extension}"
        // (no dot literal — see TaskManagementService line 527, the worker
        // app's image URL builders, etc.). With Extension="png" (no dot) the
        // consumer URL becomes "_700_<hash>png" which 404s against our actual
        // thumbnail keys "_700_<hash>.png" (template below has explicit dot).
        // Switching Extension to ".png" / ".jpg" + dropping the dot literal
        // in our thumbnail templates restores parity with both producer +
        // consumer conventions and fixes the thumbnail-not-found bug
        // reported on-device.
        //
        // The angular admin's EFormFilesController.AddNewImage (line 299:
        // Extension = newFile.FileName.Split(".").Last()) stores Extension
        // without a leading dot — this is a column-level divergence the
        // parity harness already accepts in exchange for matching the
        // consumer URL template that ships everywhere in the SDK + plugin.
        var extension = contentType switch
        {
            "image/jpeg" or "image/jpg" => "jpg",
            "image/png" => "png",
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument,
                "content_type must be image/jpeg, image/jpg, or image/png."))
        };

        // 3. Auth + property access. Mirrors CompleteEvent / SetComment.
        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // SetComment includes Removed compliance rows so post-completion
        // edits are possible; do the same here so a worker can attach a
        // photo to a just-completed event.
        //
        // Stable-identity path: client echoes the compliance_id from the
        // Event it received; we look up by PK directly. Legacy fallback
        // (compliance_id == 0) keeps the site-filtered fuzzy lookup so
        // older outbox payloads still drain. See CompleteEvent for the
        // full rationale.
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        Compliance? compliance;
        if (meta.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.Id == (int)meta.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(requestId, meta.ComplianceId, meta.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id write that names its SDK case
            // acts on THAT case only (authorised planning, caller's site).
            compliance = await FindComplianceForNamedCaseAsync(
                    meta.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: false,
                    sdkDbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — DO NOT remove. See CompleteEvent.
            // TODO: if a worker has a very large number of cases this list
            // could grow; consider a JOIN-based query if perf becomes an issue.
            var validCaseIdsForSite = await sdkDbContext.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        if (compliance == null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"Event {eventId}: no SDK case to attach a photo to (recurrence-only events are not supported in v1)."));
        }

        var foundCase = await sdkDbContext.Cases
            .FirstOrDefaultAsync(x => x.Id == compliance.MicrotingSdkCaseId)
            .ConfigureAwait(false);

        if (foundCase == null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"Event {eventId}: compliance {compliance.Id} references missing SDK case {compliance.MicrotingSdkCaseId}."));
        }

        // 4. Reassemble bytes from subsequent chunks. We allocate to
        // MemoryStream rather than a File or pooled buffer; with 20MB cap
        // and image-upload latency, this is well under typical request
        // memory budgets.
        var ms = new MemoryStream();
        try
        {
            while (await requestStream.MoveNext(context.CancellationToken).ConfigureAwait(false))
            {
                var chunk = requestStream.Current;
                if (chunk.KindCase != UploadPhotoChunk.KindOneofCase.Chunk)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument,
                        "Only the first UploadPhotoChunk may carry meta; all subsequent chunks must be `chunk` bytes."));
                }

                if (chunk.Chunk.Length == 0)
                {
                    continue;
                }

                if (ms.Length + chunk.Chunk.Length > MaxPhotoBytes)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument,
                        $"Photo exceeds {MaxPhotoBytes / (1024 * 1024)} MB limit."));
                }

                chunk.Chunk.WriteTo(ms);
            }

            if (ms.Length == 0)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument,
                    "UploadPhoto stream contained no image bytes."));
            }

            ms.Position = 0;

            // Step 5 (+ thumbnails): the slow part - UploadedData row and the
            // storage writes. Steps 6-7 (AttachUploadAsync) bind it to the case.
            // Legacy requests run both back to back, exactly as before; the
            // request-id path runs only AttachUploadAsync under the lock.
            async Task<SdkUploadedData> PutUploadAsync()
            {
                // 5. Compute checksum + create UploadedData row + write to S3.
                // Order matches TaskManagementService.CreateTask: create
                // UploadedData first to get its Id, then build the filename,
                // then upload. The Update() at the end commits the FileName
                // back so reads can locate the bytes.
                string checksum;
                using (var md5 = MD5.Create())
                {
                    checksum = BitConverter.ToString(await md5.ComputeHashAsync(ms).ConfigureAwait(false))
                        .Replace("-", string.Empty)
                        .ToLowerInvariant();
                }
                ms.Position = 0;

                // FileLocation mirrors angular's intermediate-file path shape
                // (EFormFilesController.AddNewImage line 282/298:
                //     Path.Combine(Path.GetTempPath(), "cases-temp-files",
                //                  $"{DateTime.Now.Ticks}.{ext}")
                // ). Mobile is S3-only — no local file is materialised — but
                // the column is populated with the same string shape so the
                // parity harness sees identical UploadedDatas.FileLocation
                // metadata. The path is column metadata only; nothing on the
                // mobile read path inspects it as a filesystem location.
                var fileLocation = Path.Combine(
                    Path.GetTempPath(),
                    "cases-temp-files",
                    $"{DateTime.Now.Ticks}.{extension}");

                // FileName is written in two phases to mirror angular line 297 + 302
                // (EFormFilesController.AddNewImage):
                //   phase 1 (Create): FileName = $"{hash}.{ext}"
                //   phase 2 (Update): FileName = $"{Id}_{FileName}"
                // The initial UploadedDataVersions row therefore carries the
                // hash-only form, the second version carries "<id>_<hash>.<ext>".
                // Both versions are visible to the parity harness; matching the
                // two-phase shape collapses the column-level divergence on
                // UploadedDataVersions.
                var uploadedData = new SdkUploadedData
                {
                    Checksum = checksum,
                    FileName = $"{checksum}.{extension}",
                    FileLocation = fileLocation,
                    // Stored WITH leading dot (".png" / ".jpg") to match the
                    // SDK + plugin thumbnail-URL template convention
                    // ($"{Id}_700_{Checksum}{Extension}"). See the contract block
                    // at the top of this method for the full rationale.
                    // FileName / fileLocation above keep the explicit "." literal
                    // because they use the local `extension` variable (no dot),
                    // not uploadedData.Extension.
                    Extension = $".{extension}"
                };
                await uploadedData.Create(sdkDbContext).ConfigureAwait(false);

                var fileName = $"{uploadedData.Id}_{uploadedData.FileName}";
                uploadedData.FileName = fileName;
                await uploadedData.Update(sdkDbContext).ConfigureAwait(false);

                // Materialise bytes once: AWS SDK v4 sets AutoCloseStream=true on
                // PutObjectRequest, so each PutFileToS3Storage call disposes the
                // stream it receives. We re-use the bytes for the original + both
                // thumbnails by handing each upload a fresh MemoryStream over the
                // same byte[] (mirrors BackendConfigurationTaskManagementService.cs:530-534).
                ms.Position = 0;
                var photoBytes = ms.ToArray();

                using (var originalMs = new MemoryStream(photoBytes))
                {
                    await PutFileToS3StorageAsync(core, originalMs, fileName).ConfigureAwait(false);
                }

                // Thumbnail generation for raster images, SDK parity. Best-effort:
                // any failure here is logged but does NOT throw, so the FieldValue /
                // envelope writes below still run. The original photo is already on
                // S3 + UploadedData row persisted, so a thumbnail failure means
                // consumers fall back to the original (acceptable degradation) — far
                // better than orphaning the row by short-circuiting the rest of the
                // handler. (uploadedData.Extension is normalized to ".jpg"/".png"
                // by the earlier content-type switch + ".{ext}" stored form, so we
                // only check those two literal values.)
                //
                // Thumbnail templates intentionally have NO dot literal because
                // uploadedData.Extension already carries the leading "." — this
                // matches BackendConfigurationTaskManagementService.cs:526-527 and
                // the consumer-side URL template
                // ($"{Id}_700_{Checksum}{Extension}") that SDK + plugin clients
                // build to fetch our thumbnails.
                if (uploadedData.Extension is ".jpg" or ".png")
                {
                    var smallFilename = $"{uploadedData.Id}_300_{uploadedData.Checksum}{uploadedData.Extension}";
                    var bigFilename = $"{uploadedData.Id}_700_{uploadedData.Checksum}{uploadedData.Extension}";

                    async Task WriteResizedAsync(uint targetWidth, string targetFilename)
                    {
                        using var image = new MagickImage(photoBytes);
                        image.AutoOrient();
                        if (image.Width == 0 || image.Height == 0) return;
                        var ratio = image.Height / (decimal)image.Width;
                        var newHeight = Math.Max(1u, (uint)Math.Round(ratio * targetWidth));
                        image.Resize(targetWidth, newHeight);
                        image.Crop(targetWidth, newHeight);    // SDK parity — Resize may round; Crop pins exact dims
                        using var resizedMs = new MemoryStream();
                        await image.WriteAsync(resizedMs).ConfigureAwait(false);
                        resizedMs.Position = 0;
                        await PutFileToS3StorageAsync(core, resizedMs, targetFilename).ConfigureAwait(false);
                    }

                    try
                    {
                        await WriteResizedAsync(300, smallFilename).ConfigureAwait(false);
                        await WriteResizedAsync(700, bigFilename).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex,
                            "Thumbnail generation failed for UploadedData {Id}; original photo persisted, consumers will fall back to it",
                            uploadedData.Id);
                    }
                }

                return uploadedData;
            }

            // Steps 6-7. A non-empty recordRequestId (contract_version 1 only)
            // is recorded in the envelope in the same Case update as the
            // photo entry.
            async Task AttachUploadAsync(SdkUploadedData uploadedData, string recordRequestId)
            {
                // 6. Mirror angular's FieldValues row insert.
                // EFormFilesController.AddNewImage at line 306-316 creates a NEW
                // FieldValue row per uploaded photo (not an upsert) bound to the
                // Picture-typed Field on the case's CheckList tree:
                //   new FieldValue {
                //     FieldId, CaseId, CheckListId, WorkerId,
                //     DoneAt = DateTime.UtcNow,
                //     UploadedDataId = newUploadedData.Id
                //   }.Create(sdkDbContext);
                //
                // Field-id resolution order:
                //   - meta.FieldId > 0  →  client-provided binding. Validate that
                //     the supplied id resolves to a Picture-typed field that lives
                //     inside this case's CheckList tree. A bogus id (wrong type or
                //     wrong tree) would otherwise corrupt the (CaseId, CheckListId,
                //     FieldId) triple — e.g. landing an UploadedData reference on
                //     a Text/Number/Comment field's row, or on a field belonging to
                //     an unrelated CheckList. We fail loud with InvalidArgument so
                //     client bugs surface instead of silently producing bad data.
                //   - meta.FieldId == 0 →  legacy client. BFS-discover the FIRST
                //     Picture field on the case (s_photo_upload_delete behavior).
                //
                // We keep this write IN ADDITION to the existing Cases.Custom
                // envelope update below, so the mobile read path (which reads
                // from Cases.Custom) is not regressed; both writes coexist.
                // A picture field left out of this round takes no photo: one
                // sent to it is stored without a field, and the legacy pick
                // skips it.
                var leftOut = await LeftOutFieldIdsAsync(core, foundCase.Id).ConfigureAwait(false);
                int resolvedFieldId;
                if (meta.FieldId > 0 && leftOut.Contains(meta.FieldId))
                {
                    LogIgnoredValue(nameof(UploadPhoto), foundCase.Id, meta.FieldId);
                    resolvedFieldId = 0;
                }
                else if (meta.FieldId > 0)
                {
                    resolvedFieldId = await ValidateClientPictureFieldIdAsync(
                            sdkDbContext, meta.FieldId, foundCase.CheckListId,
                            () => AcceptsSignatureUploadAsync(foundCase.CheckListId, context.CancellationToken))
                        .ConfigureAwait(false);
                    if (resolvedFieldId <= 0)
                    {
                        throw new RpcException(new Status(StatusCode.InvalidArgument,
                            $"meta.FieldId {meta.FieldId} is not a Picture field on case " +
                            $"{foundCase.Id}'s checklist tree (root CheckListId={foundCase.CheckListId})."));
                    }
                }
                else
                {
                    resolvedFieldId = await FindPictureFieldIdAsync(sdkDbContext, foundCase.CheckListId, leftOut)
                        .ConfigureAwait(false);
                }
                var pictureField = resolvedFieldId > 0
                    ? await sdkDbContext.Fields
                        .FirstOrDefaultAsync(f => f.Id == resolvedFieldId)
                        .ConfigureAwait(false)
                    : null;
                if (pictureField != null)
                {
                    var fieldValue = new Microting.eForm.Infrastructure.Data.Entities.FieldValue
                    {
                        FieldId = pictureField.Id,
                        CaseId = foundCase.Id,
                        CheckListId = pictureField.CheckListId,
                        WorkerId = foundCase.WorkerId,
                        DoneAt = DateTime.UtcNow,
                        UploadedDataId = uploadedData.Id
                    };
                    await fieldValue.Create(sdkDbContext).ConfigureAwait(false);
                }

                // 7. Update Case.Custom envelope: replace existing entry at
                // slot if present (soft-deleting its UploadedData row), then
                // append the new tuple. Kept for backward compatibility with
                // the existing mobile read path.
                var commentAtUtc = meta.ClientTsUnix > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(meta.ClientTsUnix).UtcDateTime
                    : DateTime.UtcNow;

                var envelope = TryParseEnvelope(foundCase.Custom) ?? new EventCustomEnvelope();
                envelope.EventPhotos ??= new List<EventPhotoBody>();

                var existing = envelope.EventPhotos.FirstOrDefault(p => p.Slot == meta.Slot);
                if (existing != null)
                {
                    if (existing.UploadedDataId > 0)
                    {
                        var stale = await sdkDbContext.UploadedDatas
                            .FirstOrDefaultAsync(u => u.Id == existing.UploadedDataId)
                            .ConfigureAwait(false);
                        if (stale != null)
                        {
                            await stale.Delete(sdkDbContext).ConfigureAwait(false);
                        }
                    }
                    envelope.EventPhotos.Remove(existing);
                }

                envelope.EventPhotos.Add(new EventPhotoBody
                {
                    Slot = meta.Slot,
                    UploadedDataId = uploadedData.Id,
                    TsUnix = ToUnixSeconds(commentAtUtc),
                    ContentType = contentType
                });

                if (recordRequestId.Length > 0)
                {
                    // contract_version 1: remember this upload's storage id.
                    AddAppliedRequest(envelope, recordRequestId, OpUploadPhoto,
                        uploadedData.Id.ToString(CultureInfo.InvariantCulture));
                }

                foundCase.Custom = SerializeEnvelopeOrEmpty(envelope);
                await foundCase.Update(sdkDbContext).ConfigureAwait(false);
            }

            if (requestId.Length == 0)
            {
                var stored = await PutUploadAsync().ConfigureAwait(false);
                await AttachUploadAsync(stored, string.Empty).ConfigureAwait(false);
                AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, null);

                // 8. Echo the new UploadedData id as the storage_id so the
                // client can address subsequent reads / removes.
                return new UploadPhotoResponse
                {
                    StorageId = stored.Id.ToString(CultureInfo.InvariantCulture)
                };
            }

            // contract_version 1. A sequential repeat of an applied request
            // id is answered before any storage work.
            var appliedBefore = FindAppliedRequest(
                await ReadEnvelopeFreshAsync(sdkDbContext, foundCase.Id).ConfigureAwait(false),
                requestId, OpUploadPhoto);
            if (appliedBefore != null)
            {
                return new UploadPhotoResponse { StorageId = appliedBefore.Result, Replayed = true };
            }

            // The slow storage work runs OUTSIDE the occurrence lock, so a
            // completion (old app or new) on the same occurrence never waits
            // behind an upload. Under the lock: re-check, attach, record.
            var prepared = await PutUploadAsync().ConfigureAwait(false);
            var preparedId = prepared.Id.ToString(CultureInfo.InvariantCulture);
            var (storageId, replayed) = await WithOccurrenceLockAsync(compliance.Id, async () =>
            {
                await sdkDbContext.Entry(foundCase).ReloadAsync().ConfigureAwait(false);
                var prior = FindAppliedRequest(TryParseEnvelope(foundCase.Custom), requestId, OpUploadPhoto);
                if (prior != null && prior.Result == preparedId)
                {
                    // Our own attach already landed (execution-strategy retry).
                    return (preparedId, false);
                }

                if (prior != null)
                {
                    // An identical request in flight attached first. Soft-delete
                    // the surplus row; its storage objects stay, as RemovePhoto
                    // and replaced slots leave theirs (the SDK has no delete).
                    await prepared.Delete(sdkDbContext).ConfigureAwait(false);
                    logger.LogInformation(
                        "UploadPhoto: requestId={RequestId} was attached concurrently as UploadedData {AttachedId}; "
                        + "surplus UploadedData {SurplusId} ({FileName}) soft-deleted, its storage object is left unreferenced",
                        requestId, prior.Result, prepared.Id, prepared.FileName);
                    return (prior.Result, true);
                }

                await AttachUploadAsync(prepared, requestId).ConfigureAwait(false);
                return (preparedId, false);
            }).ConfigureAwait(false);

            if (!replayed) AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, null);
            return new UploadPhotoResponse { StorageId = storageId, Replayed = replayed };
        }
        finally
        {
            await ms.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Soft-deletes the photo at the requested slot for an event.
    /// "Soft" = the SDK <c>UploadedData</c> row is marked
    /// <c>WorkflowState=Removed</c> via <c>UploadedData.Delete()</c>; the
    /// S3 object is intentionally left in place because the eFormCore SDK
    /// has no public delete-from-S3 helper, and orphaned objects are
    /// already produced elsewhere in the pipeline (e.g.
    /// <c>BackendConfigurationFilesService</c> only soft-deletes the row).
    /// The slot entry is removed from the envelope so subsequent
    /// ListEvents reads won't surface it.
    ///
    /// Idempotent: removing a slot that doesn't currently hold a photo
    /// returns OK with no error — the client may retry after a partial
    /// failure without needing to know what state the server holds.
    /// </summary>
    public override async Task<RemovePhotoResponse> RemovePhoto(
        RemovePhotoRequest request,
        ServerCallContext context)
    {
        var eventId = ParseEventId(request.EventId);
        if (request.Slot < 0 || request.Slot >= MaxPhotoSlots)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"slot must be in 0..{MaxPhotoSlots - 1}."));
        }

        // contract_version 1: validates request_id (only new apps send it).
        var requestId = NormalizeRequestId(request.RequestId);

        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // Stable-identity path: client echoes the compliance_id from the
        // Event; PK lookup is deterministic. Legacy fallback (== 0) keeps
        // the site-filtered fuzzy lookup so older outbox payloads still
        // drain. See CompleteEvent for full rationale.
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        Compliance? compliance;
        if (request.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.Id == (int)request.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(requestId, request.ComplianceId, request.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id write that names its SDK case
            // acts on THAT case only (authorised planning, caller's site).
            compliance = await FindComplianceForNamedCaseAsync(
                    request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: false,
                    sdkDbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — DO NOT remove. See CompleteEvent.
            // TODO: if a worker has a very large number of cases this list
            // could grow; consider a JOIN-based query if perf becomes an issue.
            var validCaseIdsForSite = await sdkDbContext.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        if (compliance == null)
        {
            // No Case → nothing to remove. Treat as success (idempotent).
            return NothingToRemoveResponse(request);
        }

        var foundCase = await sdkDbContext.Cases
            .FirstOrDefaultAsync(x => x.Id == compliance.MicrotingSdkCaseId)
            .ConfigureAwait(false);

        if (foundCase == null)
        {
            // SDK Case missing → no envelope to clean up. Idempotent.
            return NothingToRemoveResponse(request);
        }

        if (IsContractRemove(request))
        {
            // contract_version 1: request_id and/or expected_storage_id.
            var contractReply = await RemovePhotoWithContractAsync(request, compliance.Id, sdkDbContext, foundCase)
                .ConfigureAwait(false);
            if (contractReply is { Replayed: false, Outcome: RemovePhotoOutcome.Removed })
                AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, null);
            return contractReply;
        }

        var envelope = TryParseEnvelope(foundCase.Custom);
        if (envelope?.EventPhotos == null || envelope.EventPhotos.Count == 0)
        {
            return new RemovePhotoResponse();
        }

        var photo = envelope.EventPhotos.FirstOrDefault(p => p.Slot == request.Slot);
        if (photo == null)
        {
            return new RemovePhotoResponse();
        }

        if (photo.UploadedDataId > 0)
        {
            var uploadedData = await sdkDbContext.UploadedDatas
                .FirstOrDefaultAsync(u => u.Id == photo.UploadedDataId)
                .ConfigureAwait(false);
            if (uploadedData != null
                && uploadedData.WorkflowState != Constants.WorkflowStates.Removed)
            {
                await uploadedData.Delete(sdkDbContext).ConfigureAwait(false);
            }
        }

        envelope.EventPhotos.Remove(photo);
        foundCase.Custom = SerializeEnvelopeOrEmpty(envelope);
        await foundCase.Update(sdkDbContext).ConfigureAwait(false);
        AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, null);

        return new RemovePhotoResponse();
    }

    /// <summary>
    /// Formats StartHour (fractional hour-of-day) as HH:mm; empty for NaN/Infinity/negative; hours wrap modulo 24.
    /// </summary>
    private static string FormatStartHour(double startHour)
    {
        if (double.IsNaN(startHour) || double.IsInfinity(startHour) || startHour < 0) return string.Empty;
        var totalMinutes = (int)Math.Round(startHour * 60.0, MidpointRounding.AwayFromZero);
        var hours = (totalMinutes / 60) % 24;
        var minutes = totalMinutes % 60;
        return $"{hours:D2}:{minutes:D2}";
    }

    private static Event SynthesiseMinimalEvent(
        int eventId, int propertyId, DateTime commentAtUtc, string trimmed)
    {
        return new Event
        {
            Id = eventId.ToString(CultureInfo.InvariantCulture),
            PropertyId = propertyId.ToString(CultureInfo.InvariantCulture),
            BoardId = string.Empty,
            PlanDayKey = commentAtUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            PlannedAt = string.Empty,
            TaskText = string.Empty,
            CalendarColor = string.Empty,
            Completed = false,
            CompletedBy = string.Empty,
            DescriptionHtml = string.Empty,
            Comment = trimmed
        };
    }

    /// <summary>
    /// Serialises the envelope, returning the empty string when nothing
    /// substantive remains (no comment, no photos). The empty-string
    /// collapse is important so that the legacy
    /// <c>CompliancesGrpcService.ReadComplianceCase</c> passthrough — which
    /// echoes <c>Case.Custom</c> as a free-form string — sees a clean empty
    /// value instead of <c>{}</c> after the worker clears the comment and
    /// removes the last photo.
    /// </summary>
    private static string SerializeEnvelopeOrEmpty(EventCustomEnvelope envelope)
    {
        var hasComment = envelope.EventComment != null
            && !string.IsNullOrEmpty(envelope.EventComment.Text);
        var hasPhotos = envelope.EventPhotos is { Count: > 0 };
        // Request-id records keep the envelope alive; they are only ever
        // present when a contract-version-1 request wrote them.
        var hasRequestRecords = !string.IsNullOrEmpty(envelope.CompletedRequestId)
            || !string.IsNullOrEmpty(envelope.CompletingRequestId)
            || envelope.AppliedRequests is { Count: > 0 };
        if (!hasComment && !hasPhotos && !hasRequestRecords)
        {
            return string.Empty;
        }
        return JsonSerializer.Serialize(envelope);
    }

    private static long ToUnixSeconds(DateTime utc)
    {
        return new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();
    }

    private sealed class EventCustomEnvelope
    {
        // Nullable: SetComment with empty text clears the comment slot; a
        // null entry survives serialisation because of the null-handling
        // option below in the writer (System.Text.Json defaults omit nulls
        // only when explicitly opted in, but we accept the trailing null
        // here since the absence on read is what matters).
        [JsonPropertyName("event_comment")]
        public EventCommentBody? EventComment { get; set; }

        [JsonPropertyName("event_photos")]
        public List<EventPhotoBody>? EventPhotos { get; set; }

        // Contract-version-1 request-id bookkeeping (EventsGrpcService.Contract.cs).
        // Omitted when unset so envelopes written by requests without a
        // request id stay byte-identical to what older servers wrote.
        [JsonPropertyName("completed_request_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CompletedRequestId { get; set; }

        // Set while a request-id completion is between its case update and
        // the end of its bundled answers (see StampCompletionInFlight).
        [JsonPropertyName("completing_request_id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CompletingRequestId { get; set; }

        [JsonPropertyName("completing_ts_unix")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? CompletingTsUnix { get; set; }

        [JsonPropertyName("applied_requests")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AppliedRequestRecord> AppliedRequests { get; set; }
    }

    private sealed class EventCommentBody
    {
        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;

        [JsonPropertyName("ts_unix")]
        public long TsUnix { get; set; }
    }

    private sealed class EventPhotoBody
    {
        [JsonPropertyName("slot")]
        public int Slot { get; set; }

        [JsonPropertyName("uploaded_data_id")]
        public int UploadedDataId { get; set; }

        [JsonPropertyName("ts_unix")]
        public long TsUnix { get; set; }

        [JsonPropertyName("content_type")]
        public string ContentType { get; set; } = string.Empty;
    }

    /// <summary>
    /// Updates a single eForm field value on the backing SDK Case and returns
    /// the refreshed Event so the Flutter client can reconcile in one round
    /// trip.
    ///
    /// Field-value wire format: the SDK <c>core.CaseUpdate</c> method accepts a
    /// list of <c>"fieldId|value"</c> strings (same convention used by
    /// <c>CaseUpdateHelper.GetFieldList</c> in every existing update path). We
    /// construct a single-element list from the caller-supplied
    /// <c>field_id</c> and <c>value</c>, which lets the SDK validate field
    /// ownership and persist the answer atomically.
    ///
    /// After <c>CaseUpdate</c>, we call <c>CaseUpdateFieldValues</c> to sync
    /// the SDK's FieldValues table — same two-call pattern as
    /// <c>BackendConfigurationCaseService.Update</c> and
    /// <c>CompliancesGrpcService.UpdateComplianceCase</c>.
    ///
    /// The response Event is assembled by re-reading the calendar task and
    /// reloading fields via <c>LoadFieldsByTaskIdAsync</c>, identical to
    /// the pattern used in <c>SetComment</c>. An envelope read is included so
    /// any comment / photos already written remain visible in the response.
    ///
    /// Authorization mirrors <c>SetComment</c>: caller must have a
    /// <c>PropertyWorker</c> relationship to the task's property. The compliance
    /// must exist (and may be removed/completed — same rationale as SetComment:
    /// a worker might want to fill in a field after marking the task done).
    /// </summary>
    public override async Task<SetFieldValueResponse> SetFieldValue(
        SetFieldValueRequest request,
        ServerCallContext context)
    {
        if (request.FieldId <= 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "field_id must be a positive integer."));
        }

        var eventId = ParseEventId(request.EventId);
        // contract_version 1: "" for legacy requests (unchanged behaviour).
        var requestId = NormalizeRequestId(request.RequestId);

        var arp = await dbContext.AreaRulePlannings
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
            .FirstOrDefaultAsync(x => x.Id == eventId)
            .ConfigureAwait(false);

        if (arp == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Event {eventId} not found."));
        }

        var sdkSiteId = await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);
        if (!await userPropertyAccess.HasAccessAsync(sdkSiteId, arp.PropertyId)
                .ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the event's property."));
        }

        // Resolve the compliance for this ARP's planning.
        //
        // Stable-identity path: client echoes the compliance_id from the
        // Event it received; we look up by PK directly (deterministic —
        // see CompleteEvent for the full rationale). Legacy fallback
        // (compliance_id == 0) preserves the existing site-filtered fuzzy
        // lookup so older outbox payloads still drain.
        //
        // WorkflowState != Removed is enforced on both paths: the practical
        // edit-then-complete flow has the compliance still active when
        // SetFieldValue lands. If it's been soft-deleted, we should NOT
        // write to it.
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        if (requestId.Length > 0)
        {
            // contract_version 1: a repeat of an applied request id is
            // answered from the current state BEFORE the live-compliance
            // lookup, so a repeat that arrives after completion is a replay,
            // not the legacy FAILED_PRECONDITION.
            var appliedOn = await FindComplianceThatAppliedAsync(
                    request.ComplianceId, request.MicrotingSdkCaseId, arp.ItemPlanningId,
                    requestId, OpSetFieldValue, sdkDbContext)
                .ConfigureAwait(false);
            if (appliedOn != null)
            {
                return await BuildSetFieldValueContractReplyAsync(
                        appliedOn, arp.PropertyId, eventId, sdkSiteId, replayed: true, context.CancellationToken)
                    .ConfigureAwait(false);
            }
        }
        Compliance? compliance;
        if (request.ComplianceId > 0)
        {
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.Id == (int)request.ComplianceId)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }
        else if (NamesCaseOnly(requestId, request.ComplianceId, request.MicrotingSdkCaseId))
        {
            // contract_version 1: a request-id write that names its SDK case
            // acts on THAT case only (authorised planning, caller's site).
            compliance = await FindComplianceForNamedCaseAsync(
                    request.MicrotingSdkCaseId, arp.ItemPlanningId, sdkSiteId, liveOnly: true,
                    sdkDbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // Legacy fuzzy lookup — DO NOT remove. See CompleteEvent.
            // TODO: if a worker has a very large number of cases this list
            // could grow; consider a JOIN-based query if perf becomes an issue.
            // Bug B fix: drop the c.WorkflowState != Removed filter so a payload
            // with compliance_id=0 can still resolve a retracted/missed-deadline
            // compliance. See CompleteEvent's fallback for the full rationale.
            var validCaseIdsForSite = await sdkDbContext.Cases
                .Where(c => c.SiteId == sdkSiteId)
                .Select(c => c.Id)
                .ToListAsync()
                .ConfigureAwait(false);
            compliance = await dbContext.Compliances
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed || x.WorkflowState == null)
                .Where(x => x.PlanningId == arp.ItemPlanningId)
                .Where(x => validCaseIdsForSite.Contains(x.MicrotingSdkCaseId))
                .OrderBy(x => x.Deadline)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
        }

        if (compliance == null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"Event {eventId} has no backing Case — field values cannot be persisted yet."));
        }

        var caseId = compliance.MicrotingSdkCaseId;

        // A field left out of this round has no value row: the write succeeds
        // without writing, before the check below would answer "not found".
        if ((await LeftOutFieldIdsAsync(core, caseId).ConfigureAwait(false)).Contains(request.FieldId))
        {
            return await IgnoreLeftOutFieldValueAsync(request, requestId, compliance, arp.PropertyId, eventId,
                    sdkSiteId, sdkDbContext, context.CancellationToken)
                .ConfigureAwait(false);
        }

        var language = await sdkDbContext.Languages.FirstAsync().ConfigureAwait(false);

        // Resolve the FieldValue row PK from the (caseId, eFormFieldId) pair.
        // Core.CaseUpdate's wire format is "[fieldValueId]|[value]" where fieldValueId
        // is the FieldValues table PK, not the eForm template field.Id. Without this
        // lookup the SDK silently fails (or updates a random unrelated FieldValue row
        // that happens to have Id == request.FieldId).
        var fieldValueRowId = await sdkDbContext.FieldValues
            .Where(fv => fv.CaseId == caseId && fv.FieldId == request.FieldId)
            .Select(fv => fv.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (fieldValueRowId == 0)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"No FieldValue row exists for case {caseId} field {request.FieldId}."));
        }

        // Canonicalize the incoming value to match the storage form the angular
        // admin path produces (CaseUpdateHelper.GetFieldValuesByRequestField in
        // eFormApi.BasePn/Infrastructure/Helpers/CaseUpdateHelper.cs:63-186).
        // The angular wire format and the SDK lookups (SqlController.cs:1303-1310,
        // 2249-2261, 3787, 3812) assume:
        //   * CheckBox  → "checked" / "unchecked"
        //   * SingleSelect / MultiSelect → FieldOption.Key (numeric option id),
        //     not the localized translation text
        // The flutter-side gRPC client may send any of: a true/false flag, the
        // localized label ("Ja", "Nej"), or the canonical key ("1"). We
        // normalize here so the device UI does not need to know the storage
        // convention. Other field types pass through unchanged.
        var fieldTypeName = await sdkDbContext.Fields
            .Where(f => f.Id == request.FieldId)
            .Join(sdkDbContext.FieldTypes,
                f => f.FieldTypeId,
                ft => ft.Id,
                (f, ft) => ft.Type)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        var rawValue = request.Value ?? string.Empty;
        var canonicalValue = await CanonicalizeFieldValueAsync(
            sdkDbContext, request.FieldId, fieldTypeName, rawValue, language.Id)
            .ConfigureAwait(false);

        var fieldValueList = new List<string>
        {
            $"{fieldValueRowId}|{canonicalValue}"
        };

        async Task ApplyFieldValueAsync()
        {
            try
            {
                // Core.CaseUpdate wraps in try/catch and returns false on failure
                // (only Log.LogFail side effect — see eform-sdk Core.cs:1665-1669).
                // Without this check the silent write failure would look like
                // success to the client; the next stream poll then overwrites the
                // user's optimistic value with the template default, leaving the
                // user confused. FailedPrecondition is treated by the Flutter side
                // as a permanent error → conflict modal → user can retry.
                var ok = await core.CaseUpdate(caseId, fieldValueList, []).ConfigureAwait(false);
                if (!ok)
                {
                    logger.LogError(
                        "EventsGrpcService.SetFieldValue: Core.CaseUpdate returned false for event {EventId} field {FieldId} caseId {CaseId}",
                        eventId, request.FieldId, caseId);
                    throw new RpcException(new Status(StatusCode.FailedPrecondition,
                        "Field value persistence failed in SDK CaseUpdate"));
                }
                await core.CaseUpdateFieldValues(caseId, language).ConfigureAwait(false);
            }
            catch (RpcException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "EventsGrpcService.SetFieldValue: CaseUpdate failed for event {EventId} field {FieldId}",
                    eventId, request.FieldId);
                throw new RpcException(new Status(StatusCode.Internal,
                    $"Field value update failed: {ex.Message}"));
            }
        }

        if (requestId.Length > 0)
        {
            // contract_version 1: under the occurrence lock (plugin-DB row
            // lock on the Compliance; the SDK writes below use their own
            // connections, so they cannot deadlock against it): re-check,
            // apply, record. Two identical requests in flight serialise here.
            var replayed = await WithOccurrenceLockAsync(compliance.Id, async lockedState =>
            {
                var envelope = await ReadEnvelopeFreshAsync(sdkDbContext, caseId).ConfigureAwait(false);
                if (FindAppliedRequest(envelope, requestId, OpSetFieldValue) != null)
                {
                    return true;
                }

                // Re-check under the lock: a completion that claimed the
                // occurrence after the lookup above must win; the write gets
                // the same answer as a lookup that finds no live compliance.
                // (The legacy path keeps its own pre-existing window.)
                if (lockedState == Constants.WorkflowStates.Removed)
                {
                    throw new RpcException(new Status(StatusCode.FailedPrecondition,
                        $"Event {eventId} has no backing Case — field values cannot be persisted yet."));
                }

                await ApplyFieldValueAsync().ConfigureAwait(false);
                await RecordAppliedRequestAsync(sdkDbContext, caseId, requestId, OpSetFieldValue, string.Empty)
                    .ConfigureAwait(false);
                return false;
            }).ConfigureAwait(false);

            return await BuildSetFieldValueContractReplyAsync(
                    compliance, arp.PropertyId, eventId, sdkSiteId, replayed, context.CancellationToken)
                .ConfigureAwait(false);
        }

        await ApplyFieldValueAsync().ConfigureAwait(false);

        // Reload the event for the response — preserve comment + photos from
        // the envelope exactly as SetComment does.
        var dayKey = (compliance.Deadline != default ? compliance.Deadline : DateTime.UtcNow)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (evt, _) = await BuildSetFieldValueEchoAsync(
                arp.PropertyId, eventId, dayKey, sdkSiteId, context.CancellationToken)
            .ConfigureAwait(false);
        AnnounceSdkWrite(arp.PropertyId, eventId, compliance.Id, evt);

        return new SetFieldValueResponse { Event = evt };
    }

    /// <summary>
    /// SetFieldValue for a field left out of the round: nothing is written and
    /// the answer is the one a write would get. A request id is still recorded,
    /// so a repeat is answered from it, also after the round was completed.
    /// </summary>
    private async Task<SetFieldValueResponse> IgnoreLeftOutFieldValueAsync(SetFieldValueRequest request,
        string requestId, Compliance compliance, int propertyId, int eventId, int sdkSiteId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext, CancellationToken ct)
    {
        var caseId = compliance.MicrotingSdkCaseId;
        LogIgnoredValue(nameof(SetFieldValue), caseId, request.FieldId);
        if (requestId.Length == 0)
        {
            var dayKey = (compliance.Deadline != default ? compliance.Deadline : DateTime.UtcNow)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var (evt, _) = await BuildSetFieldValueEchoAsync(propertyId, eventId, dayKey, sdkSiteId, ct)
                .ConfigureAwait(false);
            return new SetFieldValueResponse { Event = evt };
        }

        var replayed = await WithOccurrenceLockAsync(compliance.Id, async () =>
        {
            var envelope = await ReadEnvelopeFreshAsync(sdkDbContext, caseId).ConfigureAwait(false);
            if (FindAppliedRequest(envelope, requestId, OpSetFieldValue) != null) return true;
            await RecordAppliedRequestAsync(sdkDbContext, caseId, requestId, OpSetFieldValue, string.Empty)
                .ConfigureAwait(false);
            return false;
        }).ConfigureAwait(false);
        return await BuildSetFieldValueContractReplyAsync(compliance, propertyId, eventId, sdkSiteId, replayed, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The Event SetFieldValue answers with: the day re-read through the
    /// calendar with envelope comment, fields and attachments, or a
    /// synthesised minimal Event when the task fell out of the window.
    /// Also returns the calendar row (null for the synthesised Event).
    /// </summary>
    private async Task<(Event Evt, CalendarTaskResponseModel Task)> BuildSetFieldValueEchoAsync(
        int propertyId, int eventId, string dayKey, int sdkSiteId, CancellationToken ct)
    {

        var refreshed = await calendarService.GetTasksForWeek(new CalendarTaskRequestModel
        {
            PropertyId = propertyId,
            WeekStart = dayKey,
            WeekEnd = dayKey,
            BoardIds = [],
            TagNames = [],
            // #931 — scope the echo read to the caller's site, consistent with
            // the list/stream reads; a worker only ever sees their own events.
            SiteIds = [sdkSiteId],
            ActionableOnly = true,
            // Serve Title/Description in the worker's own site language.
            LanguageId = await siteResolver.GetSiteLanguageIdAsync(sdkSiteId)
        }).ConfigureAwait(false);

        var refreshedTask = refreshed.Success && refreshed.Model != null
            ? refreshed.Model.FirstOrDefault(t => t.Id == eventId)
            : null;

        Event evt;
        if (refreshedTask != null)
        {
            evt = new Event
            {
                Id = refreshedTask.Id.ToString(CultureInfo.InvariantCulture),
                PropertyId = refreshedTask.PropertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = refreshedTask.BoardId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                PlanDayKey = refreshedTask.TaskDate ?? string.Empty,
                PlannedAt = FormatStartHour(refreshedTask.StartHour),
                TaskText = refreshedTask.Title ?? string.Empty,
                CalendarColor = refreshedTask.Color ?? string.Empty,
                Completed = refreshedTask.Completed,
                CompletedBy = string.Empty,
                DescriptionHtml = refreshedTask.DescriptionHtml ?? string.Empty,
                Comment = string.Empty,
                EformId = refreshedTask.EformId ?? 0
            };

            // Reload envelope for the worker-supplied comment text.
            var envelopeByTaskId = await LoadEnvelopeByTaskIdAsync(refreshed.Model!).ConfigureAwait(false);
            envelopeByTaskId.TryGetValue(refreshedTask.Id, out var envelope);
            evt.Comment = envelope?.EventComment?.Text ?? string.Empty;

            // Reload fields — CaseUpdateFieldValues has committed by now, so
            // this read returns the just-written value.
            var fieldsByTaskId = await LoadFieldsByTaskIdAsync(refreshed.Model!).ConfigureAwait(false);
            if (fieldsByTaskId.TryGet(refreshedTask, out var fields))
            {
                evt.Fields.AddRange(fields);
            }

            await PopulateCalendarAttachments(evt, eventId, dbContext, ct)
                .ConfigureAwait(false);
        }
        else
        {
            // Task fell out of the window after update — synthesise minimal Event.
            evt = new Event
            {
                Id = eventId.ToString(CultureInfo.InvariantCulture),
                PropertyId = propertyId.ToString(CultureInfo.InvariantCulture),
                BoardId = string.Empty,
                PlanDayKey = dayKey,
                PlannedAt = string.Empty,
                TaskText = string.Empty,
                CalendarColor = string.Empty,
                Completed = false,
                CompletedBy = string.Empty,
                DescriptionHtml = string.Empty,
                Comment = string.Empty
            };

            await PopulateCalendarAttachments(evt, eventId, dbContext, ct)
                .ConfigureAwait(false);
        }

        return (evt, refreshedTask);
    }

    /// <summary>
    /// contract_version 1 reply for a SetFieldValue that carried a request
    /// id (applied now or replayed): the same echo as the legacy reply plus
    /// the real compliance_id / microting_sdk_case_id, version and etag.
    /// </summary>
    private async Task<SetFieldValueResponse> BuildSetFieldValueContractReplyAsync(
        Compliance compliance, int propertyId, int eventId, int sdkSiteId, bool replayed, CancellationToken ct)
    {
        var dayKey = (compliance.Deadline != default ? compliance.Deadline : DateTime.UtcNow)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (evt, task) = await BuildSetFieldValueEchoAsync(propertyId, eventId, dayKey, sdkSiteId, ct)
            .ConfigureAwait(false);
        evt.ComplianceId = compliance.Id;
        evt.MicrotingSdkCaseId = compliance.MicrotingSdkCaseId;
        await StampWriteReplyAsync(evt, compliance.Id, compliance.MicrotingSdkCaseId, task).ConfigureAwait(false);
        if (!replayed) AnnounceSdkWrite(propertyId, eventId, compliance.Id, evt);
        return new SetFieldValueResponse { Event = evt, Replayed = replayed };
    }

    /// <summary>
    /// Live-update hint for a write that touched SDK tables only (the
    /// interceptor cannot see those): after the write succeeded, never for a
    /// replay. The key is the one the reply carries when it names this
    /// occurrence; otherwise event + compliance. In-memory and never throws,
    /// so the reply and the error behaviour are unchanged.
    /// </summary>
    private void AnnounceSdkWrite(int propertyId, int eventId, int complianceId, Event reply)
    {
        if (liveChanges == null) return;
        DateOnly? planDay = null;
        if (reply != null
            && reply.Id == eventId.ToString(CultureInfo.InvariantCulture)
            && (reply.ComplianceId == 0 || reply.ComplianceId == complianceId)
            && DateOnly.TryParseExact(reply.PlanDayKey, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day))
        {
            planDay = day;
        }

        liveChanges.TaskChanged(propertyId, eventId, planDay, complianceId > 0 ? complianceId : null);
    }

    private static int ParseEventId(string raw)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }
        throw new RpcException(new Status(StatusCode.InvalidArgument,
            "event_id must be a numeric AreaRulePlanning id."));
    }

    private static int ParsePropertyId(string raw)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }
        throw new RpcException(new Status(StatusCode.InvalidArgument,
            "property_id must be a numeric property id."));
    }

    /// <summary>
    /// Parse the repeated <c>board_ids</c> wire field into a deduplicated list
    /// of numeric SDK board ids for <c>CalendarTaskRequestModel.BoardIds</c>.
    /// Blank and non-numeric entries are skipped per-entry (not all-or-nothing);
    /// an empty result means "no board filter, show all" downstream in
    /// <c>BackendConfigurationCalendarService.ShouldIncludeTask</c>.
    /// </summary>
    private static List<int> TryParseBoardIds(IEnumerable<string> raws)
    {
        if (raws is null)
        {
            return [];
        }

        var seen = new HashSet<int>();
        var result = new List<int>();
        foreach (var raw in raws)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                && seen.Add(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    /// <summary>
    /// Normalize an incoming SetFieldValue value into the canonical wire form
    /// the angular admin path produces. The reference implementation is
    /// <c>CaseUpdateHelper.GetFieldValuesByRequestField</c>
    /// (eFormApi.BasePn/Infrastructure/Helpers/CaseUpdateHelper.cs:63-186); the
    /// SDK lookups expect:
    ///   * CheckBox  → "checked" / "unchecked" (SqlController.cs:1303-1310,
    ///     2249-2261). Anything truthy ("1", "true", "checked", "yes", "ja") →
    ///     "checked"; anything falsy or empty → "unchecked".
    ///   * SingleSelect / MultiSelect → <c>FieldOption.Key</c> (numeric
    ///     option id), not the localized translation text. SDK matches on
    ///     <c>FieldOption.Key == FieldValue.Value</c> at SqlController.cs:3787
    ///     and 3812. If the caller sent a label instead of a key, we resolve
    ///     it via FieldOptionTranslations against the language (any language
    ///     match counts — labels are unique within a field), and fall back to
    ///     the raw value if no match is found.
    /// All other field types pass through unchanged.
    /// </summary>
    private static async Task<string> CanonicalizeFieldValueAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int fieldId,
        string? fieldTypeName,
        string rawValue,
        int languageId)
    {
        if (string.IsNullOrEmpty(fieldTypeName))
        {
            return rawValue;
        }

        switch (fieldTypeName)
        {
            case Constants.FieldTypes.CheckBox:
            {
                var v = rawValue.Trim();
                if (v.Length == 0)
                {
                    return "unchecked";
                }
                var lower = v.ToLowerInvariant();
                if (lower is "1" or "true" or "checked" or "yes" or "ja")
                {
                    return "checked";
                }
                if (lower is "0" or "false" or "unchecked" or "no" or "nej")
                {
                    return "unchecked";
                }
                // Unknown literal — pass through; the SDK's default branch
                // (SqlController.cs:1309) preserves whatever was stored.
                return v;
            }

            case Constants.FieldTypes.SingleSelect:
            {
                if (string.IsNullOrEmpty(rawValue))
                {
                    return rawValue;
                }
                return await ResolveFieldOptionKeyAsync(
                    sdkDbContext, fieldId, rawValue, languageId).ConfigureAwait(false);
            }

            case Constants.FieldTypes.MultiSelect:
            {
                if (string.IsNullOrEmpty(rawValue))
                {
                    return rawValue;
                }
                // MultiSelect wire format is pipe-joined keys (SqlController.cs:3804).
                // Resolve each segment independently so callers may send either keys,
                // labels, or any mix.
                var segments = rawValue.Split('|');
                var resolved = new List<string>(segments.Length);
                foreach (var seg in segments)
                {
                    if (string.IsNullOrEmpty(seg))
                    {
                        resolved.Add(seg);
                        continue;
                    }
                    resolved.Add(await ResolveFieldOptionKeyAsync(
                        sdkDbContext, fieldId, seg, languageId).ConfigureAwait(false));
                }
                return string.Join("|", resolved);
            }

            default:
                return rawValue;
        }
    }

    /// <summary>
    /// Map a single SingleSelect/MultiSelect input value back to the
    /// canonical <c>FieldOption.Key</c>. Order of resolution:
    ///   1. If <paramref name="rawValue"/> parses as a non-negative integer,
    ///      treat it as an index into the ordered options list (FieldOptions
    ///      for this field, ordered by DisplayOrder ascending — same ordering
    ///      the read side uses in <see cref="AppendKeyValuePairOptions"/>).
    ///      This is the Flutter wire format produced by
    ///      <c>_MultiSelectFieldState._encode</c> /
    ///      <c>_SingleSelectFieldState._encode</c> in
    ///      <c>form_fields_block.dart</c>. Index resolution runs FIRST
    ///      because option keys frequently look like small integers
    ///      ("1", "2", "3" — see SqlController CheckListCreate seeding) and
    ///      a naive "is this an existing Key?" check at step 1 would
    ///      ambiguously consume the Flutter index "1" as Key="1" (the
    ///      FIRST option) when the worker actually tapped the SECOND option
    ///      (index 1). Putting indices first is unambiguous because mobile
    ///      callers (the only ones routed through this gRPC service) ALWAYS
    ///      send indices.
    ///   2. Otherwise, if <paramref name="rawValue"/> matches an existing
    ///      FieldOption.Key for this field, return it as-is — non-mobile
    ///      callers (e.g. tooling exercising SetFieldValue directly) that
    ///      send non-integer keys fall through here.
    ///   3. Otherwise, look up FieldOptionTranslations by Text == rawValue
    ///      for this field. Match on the requested language first; if no
    ///      hit, fall back to any language (translations of the same option
    ///      across languages are mutually exclusive at the Key level).
    ///   4. If nothing matched, return the raw value unchanged so the SDK's
    ///      existing not-found behaviour (newValue stays empty) is preserved —
    ///      diagnosing the failure shifts to the CaseUpdateFieldValues read
    ///      path rather than corrupting writes.
    /// </summary>
    private static async Task<string> ResolveFieldOptionKeyAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int fieldId,
        string rawValue,
        int languageId)
    {
        // Step 1 — Flutter index-based encoding. The mobile client emits
        // positions in the ordered options list (see AppendKeyValuePairOptions
        // for the read-side symmetric encoding). FieldOption.DisplayOrder is
        // a string in the SDK schema; parse defensively with int.MaxValue
        // fallback so unparseable rows sort last — mirroring the read path.
        // Indices take precedence over direct key matches to avoid the
        // collision documented in the contract block above.
        if (int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var index) && index >= 0)
        {
            var orderedKeys = await sdkDbContext.FieldOptions
                .Where(fo => fo.FieldId == fieldId
                             && fo.WorkflowState !=
                                Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
                .Select(fo => new { fo.Key, fo.DisplayOrder })
                .ToListAsync()
                .ConfigureAwait(false);

            var ordered = orderedKeys
                .OrderBy(x => int.TryParse(x.DisplayOrder, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
                .Select(x => x.Key)
                .ToList();

            if (index < ordered.Count)
            {
                var keyAtIndex = ordered[index];
                if (!string.IsNullOrEmpty(keyAtIndex))
                {
                    return keyAtIndex;
                }
            }
        }

        // Step 2 — caller already sent a key (non-integer, or integer that
        // didn't resolve as an index above).
        var keyMatch = await sdkDbContext.FieldOptions
            .Where(fo => fo.FieldId == fieldId
                         && fo.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                         && fo.Key == rawValue)
            .Select(fo => fo.Key)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (!string.IsNullOrEmpty(keyMatch))
        {
            return keyMatch;
        }

        // Step 3a — translate label → key, prefer the requested language.
        var preferred = await (
            from fo in sdkDbContext.FieldOptions
            join fot in sdkDbContext.FieldOptionTranslations
                on fo.Id equals fot.FieldOptionId
            where fo.FieldId == fieldId
                  && fo.WorkflowState !=
                     Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                  && fot.LanguageId == languageId
                  && fot.Text == rawValue
            select fo.Key
        ).FirstOrDefaultAsync().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(preferred))
        {
            return preferred;
        }

        // Step 3b — fall back to any language (handles flutter clients that
        // request a different locale than the worker's primary).
        var anyLang = await (
            from fo in sdkDbContext.FieldOptions
            join fot in sdkDbContext.FieldOptionTranslations
                on fo.Id equals fot.FieldOptionId
            where fo.FieldId == fieldId
                  && fo.WorkflowState !=
                     Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed
                  && fot.Text == rawValue
            select fo.Key
        ).FirstOrDefaultAsync().ConfigureAwait(false);
        if (!string.IsNullOrEmpty(anyLang))
        {
            return anyLang;
        }

        // Step 4 — no match; pass through.
        return rawValue;
    }

    /// <summary>
    /// Load <c>AreaRulePlanningFile</c> rows for a given <paramref name="areaRulePlanningId"/>,
    /// filtering out soft-removed rows, and project them into the <paramref name="proto"/>
    /// <c>Attachments</c> repeated field as <c>AttachmentSource.CalendarFile</c> entries.
    /// Each file is projected with id/originalFileName/mimeType/sizeBytes from the DB row.
    /// </summary>
    internal static async Task PopulateCalendarAttachments(
        Event proto,
        int areaRulePlanningId,
        BackendConfigurationPnDbContext dbContext,
        CancellationToken ct)
    {
        var files = await dbContext.AreaRulePlanningFiles
            .Where(f => f.AreaRulePlanningId == areaRulePlanningId
                     && f.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .OrderBy(f => f.Id)
            .Select(f => new { f.Id, f.OriginalFileName, f.MimeType, f.SizeBytes })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var f in files)
        {
            proto.Attachments.Add(new Attachment
            {
                Source = BackendConfiguration.Pn.Grpc.Documents.AttachmentSource.CalendarFile,
                Id = f.Id,
                OriginalFileName = f.OriginalFileName ?? string.Empty,
                MimeType = f.MimeType ?? string.Empty,
                SizeBytes = f.SizeBytes,
                Name = f.OriginalFileName ?? f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }
    }

    /// <summary>
    /// BFS-walk the CheckList descendant tree rooted at <paramref name="rootCheckListId"/>
    /// and return the Id of the first <c>FieldType.Picture</c> field found that
    /// is not in <paramref name="leftOutFieldIds"/>. Returns 0 when none exists.
    ///
    /// Mirrors the harness picker
    /// (<c>s_photo_upload_delete._findPictureFieldId</c>) so the field bound by
    /// <c>UploadPhoto</c>'s mirrored FieldValue write matches the field the
    /// angular UI passes via <c>EFormFilesController.AddNewImage(fieldId, ...)</c>.
    /// </summary>
    private static async Task<int> FindPictureFieldIdAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int? rootCheckListId,
        IReadOnlySet<int> leftOutFieldIds)
    {
        if (rootCheckListId == null || rootCheckListId.Value <= 0)
        {
            return 0;
        }

        var leftOut = leftOutFieldIds.ToList();
        var pictureFieldTypeId = await sdkDbContext.FieldTypes
            .Where(ft => ft.Type == Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.Picture)
            .Select(ft => (int?)ft.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (pictureFieldTypeId == null || pictureFieldTypeId.Value <= 0)
        {
            return 0;
        }

        var queue = new Queue<int>();
        var seen = new HashSet<int>();
        queue.Enqueue(rootCheckListId.Value);
        seen.Add(rootCheckListId.Value);

        while (queue.Count > 0)
        {
            var clId = queue.Dequeue();

            var fieldId = await sdkDbContext.Fields
                .Where(f => f.CheckListId == clId
                            && f.FieldTypeId == pictureFieldTypeId.Value
                            && !leftOut.Contains(f.Id)
                            && (f.WorkflowState == null
                                || f.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed))
                .OrderBy(f => f.DisplayIndex)
                .ThenBy(f => f.Id)
                .Select(f => (int?)f.Id)
                .FirstOrDefaultAsync()
                .ConfigureAwait(false);
            if (fieldId != null && fieldId.Value > 0)
            {
                return fieldId.Value;
            }

            var children = await sdkDbContext.CheckLists
                .Where(cl => cl.ParentId == clId
                             && (cl.WorkflowState == null
                                 || cl.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed))
                .Select(cl => cl.Id)
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var childId in children)
            {
                if (seen.Add(childId))
                {
                    queue.Enqueue(childId);
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// Validates that a client-supplied <paramref name="clientFieldId"/> resolves
    /// to a Picture-typed Field that lives inside the CheckList tree rooted at
    /// <paramref name="rootCheckListId"/>. Returns the field id on success; 0
    /// otherwise (not in tree, not Picture, removed, or no Picture FieldType
    /// configured at all).
    ///
    /// This guards <c>UploadPhoto</c>'s <c>meta.FieldId &gt; 0</c> branch from
    /// landing an UploadedData reference on a Text/Number/Comment field's row
    /// or on a field that belongs to an unrelated CheckList — both invariants
    /// that <see cref="FindPictureFieldIdAsync"/> already enforced for the
    /// legacy slot-based resolution path.
    ///
    /// Part 4b: when the id is no Picture field of the tree, and only then,
    /// <paramref name="acceptSignature"/> is asked (so an accepted Picture
    /// upload reads nothing new); when it answers true, a Signature-typed
    /// field of the tree is accepted the same way.
    /// </summary>
    private static async Task<int> ValidateClientPictureFieldIdAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int clientFieldId,
        int? rootCheckListId,
        Func<Task<bool>>? acceptSignature = null)
    {
        if (clientFieldId <= 0 || rootCheckListId == null || rootCheckListId.Value <= 0)
        {
            return 0;
        }

        var pictureFieldId = await FieldOfTypeInTreeAsync(sdkDbContext, clientFieldId, rootCheckListId.Value,
                Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.Picture)
            .ConfigureAwait(false);
        if (pictureFieldId > 0 || acceptSignature == null || !await acceptSignature().ConfigureAwait(false))
        {
            return pictureFieldId;
        }

        return await FieldOfTypeInTreeAsync(sdkDbContext, clientFieldId, rootCheckListId.Value,
                Microting.eForm.Infrastructure.Constants.Constants.FieldTypes.Signature)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="clientFieldId"/> when it is a live field of <paramref name="fieldType"/> inside the
    /// CheckList tree rooted at <paramref name="rootCheckListId"/>; 0 otherwise.
    /// </summary>
    private static async Task<int> FieldOfTypeInTreeAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext,
        int clientFieldId,
        int rootCheckListId,
        string fieldType)
    {
        var fieldTypeId = await sdkDbContext.FieldTypes
            .Where(ft => ft.Type == fieldType)
            .Select(ft => (int?)ft.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (fieldTypeId == null || fieldTypeId.Value <= 0)
        {
            return 0;
        }

        // Look up the candidate field once: must exist, be of the type, and
        // not be soft-deleted. We then verify its CheckListId is reachable
        // from rootCheckListId via the CheckList parent/child tree.
        var candidate = await sdkDbContext.Fields
            .Where(f => f.Id == clientFieldId
                        && f.FieldTypeId == fieldTypeId.Value
                        && (f.WorkflowState == null
                            || f.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed))
            .Select(f => new { f.Id, f.CheckListId })
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (candidate == null || candidate.CheckListId == null || candidate.CheckListId.Value <= 0)
        {
            return 0;
        }

        // BFS the CheckList tree rooted at the case's CheckListId; succeed
        // iff candidate.CheckListId is reached.
        var queue = new Queue<int>();
        var seen = new HashSet<int>();
        queue.Enqueue(rootCheckListId);
        seen.Add(rootCheckListId);

        while (queue.Count > 0)
        {
            var clId = queue.Dequeue();
            if (clId == candidate.CheckListId.Value)
            {
                return candidate.Id;
            }

            var children = await sdkDbContext.CheckLists
                .Where(cl => cl.ParentId == clId
                             && (cl.WorkflowState == null
                                 || cl.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed))
                .Select(cl => cl.Id)
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var childId in children)
            {
                if (seen.Add(childId))
                {
                    queue.Enqueue(childId);
                }
            }
        }

        return 0;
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
