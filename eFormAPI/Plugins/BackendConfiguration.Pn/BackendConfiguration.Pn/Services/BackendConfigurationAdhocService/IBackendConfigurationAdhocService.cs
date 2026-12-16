/*
The MIT License (MIT)

Copyright (c) 2007 - 2022 Microting A/S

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

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

/// <summary>
/// Shared task CRUD + visibility service for ad-hoc tasks, consumed by <c>AdhocGrpcService</c> (app) and
/// <c>AdhocController</c> (web). Every method takes the caller as an <see cref="AdhocActor"/>, resolved once at the
/// edge by <see cref="IAdhocActorResolver"/>; the service turns it into roles per property
/// (<see cref="IAdhocAccessResolver"/>) and decides every operation with <see cref="AdhocPolicy"/> (spec §6.3). There is
/// no "full access" flag any more: with <c>AdhocAccessEnforced</c> off a web actor is simply Owner everywhere (§7.4).
/// Refusals throw <see cref="AdhocTaskUnauthorizedException"/>.
/// </summary>
public interface IBackendConfigurationAdhocService
{
    /// <summary>The app list: every task the actor may See (§6.3), narrowed by <paramref name="scope"/>.</summary>
    Task<List<AdhocTaskModel>> ListTasks(AdhocActor actor, TaskScopeFilter scope, int? propertyId);

    /// <summary>
    /// The dashboard table: visibility and every filter pushed into SQL, only the current page mapped. The status
    /// counts are computed against every filter except <see cref="AdhocTaskFiltersModel.Status"/> itself.
    /// </summary>
    Task<AdhocTaskIndexResultModel> IndexTasks(AdhocActor actor, AdhocTaskFiltersModel filters);

    Task<AdhocTaskModel> GetTask(AdhocActor actor, int taskId);

    /// <summary>Creates a task on a property where the actor has at least the Employee role.</summary>
    Task<AdhocTaskModel> CreateTask(AdhocActor actor, AdhocTaskCreateModel model);

    /// <summary>
    /// Phase 6: a follow-up task from an inspection, created by the system actor "Kontrol i AppM6" with Source
    /// Control, no recipients (Til fordeling) and no deadline ("Snarest"). Idempotent on (Control, SourceRef): a repeat
    /// answers with the existing task; one deleted since is <see cref="AdhocTaskNotFoundException"/>. Invalid input
    /// (empty or too long SourceRef or title, unknown or removed property, a photo that is empty or not JPEG/PNG) is
    /// <see cref="System.ArgumentException"/>, before anything is written. The caller (the owner-only REST route)
    /// does the authorization.
    /// </summary>
    Task<AdhocTaskModel> CreateFollowUp(AdhocFollowUpCreateModel model);

    /// <summary>
    /// Edit (leader or creator). An old app client (no version header) that may See but not Edit is accepted and
    /// ignored, as before M6 (§11.5); a new client gets PermissionDenied.
    /// </summary>
    Task<AdhocTaskModel> UpdateTask(AdhocActor actor, int taskId, AdhocTaskCreateModel model);

    /// <summary>
    /// Udsend / Udsend igen (spec §13.1): leader only; full replace of sites and groups, optional deadline and comment,
    /// EditVersion++, one Dispatched/Redispatched event and the pushes (Q14). A retry with the same clientRequestId
    /// answers with the current task and toast (J8).
    /// </summary>
    Task<AdhocDispatchResultModel> Dispatch(AdhocActor actor, int taskId, AdhocDispatchModel model);

    /// <summary>
    /// Reassign / Overdrag (spec §13.2): recipient, creator or leader - locked recipients included (Q2); only on ny or
    /// igang. Full replace of sites and groups, no EditVersion bump, one Reassigned event, Assigned to the added
    /// recipients. A retry with the same clientRequestId answers with the current task (J8).
    /// </summary>
    Task<AdhocTaskModel> Reassign(AdhocActor actor, int taskId, AdhocReassignModel model);

    /// <summary>
    /// Complete / Uncomplete. <paramref name="completedByWorkerId"/> (web performer select) is stamped instead of the
    /// actor when set, after checking that worker has a PropertyWorker row on the task's property; throws
    /// <see cref="System.ArgumentException"/> if not. <paramref name="position"/> (app, WS-T S4) is stamped on the
    /// Completed event when valid; dropped when out of range, ignored on an uncomplete.
    /// </summary>
    Task<AdhocTaskModel> SetCompleted(AdhocActor actor, int taskId, bool completed, int? completedByWorkerId = null,
        AdhocPosition? position = null);

    Task<AdhocTaskModel> Archive(AdhocActor actor, int taskId);

    /// <summary>Leader/owner "Gendan" (§5.2): Archived back to Done when it was completed, else New.</summary>
    Task<AdhocTaskModel> Restore(AdhocActor actor, int taskId);

    /// <summary>Leader (Restore) or creator (Edit): clears archived and completed (§5.2 "Reopen" for old clients).</summary>
    Task<AdhocTaskModel> Reopen(AdhocActor actor, int taskId);

    /// <summary>Soft delete of the task and its assignments, logs, comments, photos and tag joins.</summary>
    Task Delete(AdhocActor actor, int taskId);

    Task<AdhocTaskModel> AddComment(AdhocActor actor, int taskId, string text, string? clientRequestId = null);

    /// <summary>
    /// Duplicates a task the actor may See into a new task created by the actor: same fields, tags and assignments
    /// (with a fresh assignment-log row), uncompleted and unarchived. Photos become new rows sharing the SAME
    /// UploadedDataId (no FK cascade, no single-owner assumption in GetPhoto). Comments are copied only when
    /// <paramref name="includeComments"/> is true, author and text verbatim; CreatedAt is "now" (PnBase.Create).
    /// </summary>
    Task<AdhocTaskModel> CopyTask(AdhocActor actor, int taskId, bool includeComments);

    /// <summary>Every live property for Owner/Web Adhoc; otherwise the actor's leader and employee properties.</summary>
    Task<List<AdhocPropertyModel>> ListProperties(AdhocActor actor);

    /// <summary>Areas of a property where the actor has at least the Employee role.</summary>
    Task<List<AdhocAreaModel>> ListAreas(AdhocActor actor, int propertyId);

    /// <summary>
    /// Batch-creates areas: trims, drops empties, silently skips case-insensitive duplicates (idempotent re-submit).
    /// Throws <see cref="System.ArgumentException"/> for an unknown property.
    /// </summary>
    Task<List<AdhocAreaModel>> CreateAreas(AdhocActor actor, int propertyId, List<string> names);

    /// <summary>
    /// Renames an active area. A caller without a role on the area's property gets
    /// <see cref="AdhocAreaNotFoundException"/>, the same as for an unknown id (no enumeration).
    /// </summary>
    Task<AdhocAreaModel> RenameArea(AdhocActor actor, int areaId, string name);

    /// <summary>Soft-deletes an area; tasks keep their AreaId. Access as <see cref="RenameArea"/>.</summary>
    Task DeleteArea(AdhocActor actor, int areaId);

    /// <summary>
    /// Non-resigned workers linked to the property, named from SDK Sites.Name. Without a property (null or ≤ 0): the
    /// workers of every property <see cref="ListProperties"/> returns for the caller, each once.
    /// </summary>
    Task<List<AdhocWorkerModel>> ListWorkers(AdhocActor actor, int? propertyId);

    /// <summary>
    /// The worker groups with a live member on <paramref name="propertyId"/>, with those members (spec §17.1 GET groups),
    /// sorted by Danish name then id. Needs a role on the property.
    /// </summary>
    Task<List<AdhocGroupModel>> ListGroups(AdhocActor actor, int propertyId);

    Task<List<AdhocTagModel>> ListTags(AdhocActor actor);

    Task<AdhocTagModel> CreateTag(AdhocActor actor, string name);

    Task<AdhocTagModel> RenameTag(AdhocActor actor, int tagId, string name);

    /// <summary>Soft-deletes a tag and every AdhocTaskTag join referencing it.</summary>
    Task DeleteTag(AdhocActor actor, int tagId);

    /// <summary>Stores the bytes through <see cref="IAdhocPhotoStorage"/>, creates UploadedData + AdhocTaskPhoto (AddPhoto).</summary>
    Task<int> SavePhoto(AdhocActor actor, int taskId, byte[] bytes, string contentType, string? clientRequestId = null);

    /// <summary>Streams a photo of a task the actor may See.</summary>
    Task<(Stream Content, string ContentType)> GetPhoto(AdhocActor actor, int photoId);

    /// <summary>
    /// Historik: one row per completed or archived task the actor may See, newest completion first; the date range is
    /// whole days, inclusive of both ends.
    /// </summary>
    Task<Paged<AdhocTaskHistoryRowModel>> ListHistory(AdhocActor actor, AdhocHistoryFiltersModel filters);

    /// <summary>GET adhoc/me: the actor's kind, name, highest role and the properties it reaches.</summary>
    Task<AdhocMeModel> GetMe(AdhocActor actor);

    /// <summary>
    /// Delta list (spec §10.1): the visible tasks changed since <paramref name="cursor"/> (5 s overlap), the tasks
    /// removed since then and the whole visible id set. An unparsable, 30-day-old or future cursor is a full resync.
    /// <para>
    /// Client contract: <c>VisibleTaskIds</c> is the authority. The client drops every cached task not in it, and
    /// fetches with <c>GetTask</c> every id in it that it does not hold - visibility gained without a change to the
    /// task row (added to a group, granted the property, assigned on another path) puts the id in
    /// <c>VisibleTaskIds</c> but not in <c>Tasks</c>. <c>RemovedTaskIds</c> may name tasks the client never held
    /// (decision G8); ignore those.
    /// </para>
    /// </summary>
    Task<AdhocTaskDeltaModel> ListTasksDelta(AdhocActor actor, TaskScopeFilter scope, int? propertyId, string cursor);

    /// <summary>
    /// Soft-deletes one photo (the blob stays for the purge), writes PhotoRemoved {photoId}, touches the task and
    /// returns it. An already removed photo returns the task (idempotent); a photo of another task is not found.
    /// </summary>
    Task<AdhocTaskModel> RemovePhoto(AdhocActor actor, int taskId, int photoId);

    /// <summary>
    /// The first view per (task, site), stamped on the R-3 site (K1): one AdhocTaskSeen row and one Seen event;
    /// a repeat, or a concurrent duplicate (K3), is a no-op. Never bumps EditVersion or changes the status.
    /// </summary>
    Task MarkSeen(AdhocActor actor, int taskId);

    /// <summary>The ids in <paramref name="taskIds"/> seen through any of the actor's sites (K1); one query.</summary>
    Task<IReadOnlySet<int>> SeenTaskIds(AdhocActor actor, IReadOnlyCollection<int> taskIds);

    /// <summary>
    /// Whether the actor's create on <paramref name="propertyId"/> is a submission (K6): locked by submit_only, and
    /// whether the actor leads the property. Needs the Employee role there.
    /// </summary>
    Task<AdhocCreatePolicyModel> GetCreatePolicy(AdhocActor actor, int propertyId);
}
