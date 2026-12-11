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

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Which slice of the caller's visible-task set <see cref="Services.BackendConfigurationAdhocService.IBackendConfigurationAdhocService.ListTasks"/>
/// returns, mirroring the Dart <c>TaskScope</c> enum plus the dashboard-only
/// <see cref="CreatedByMe"/> value (spec's proto <c>TaskScope</c> also has
/// this fifth value). <see cref="All"/> returns the caller's full
/// `TaskVisibility.canSee` set with no further scope narrowing - this is what
/// the mobile client requests, filtering scope locally afterwards. The other
/// values replicate `TaskVisibility.matchesScope` exactly.
/// </summary>
public enum TaskScopeFilter
{
    All = 0,
    Mine = 1,
    Everyone = 2,
    Completed = 3,
    CreatedByMe = 4,
}

/// <summary>
/// Read model for an ad-hoc task, returned by every <c>IBackendConfigurationAdhocService</c>
/// method that hands back a task. Worker ids are plain SDK site ids (int) at
/// this layer - the gRPC/REST façades (B5/B6) render them as decimal strings
/// on the wire per the plan's worker-identity convention.
/// </summary>
public class AdhocTaskModel
{
    public int Id { get; set; }
    public int CreatedByWorkerId { get; set; }
    public DateTime CreatedAt { get; set; }

    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Urgent { get; set; }

    public int PropertyId { get; set; }
    public int? AreaId { get; set; }

    public List<int> TagIds { get; set; } = [];
    public List<AdhocTaskPhotoModel> Photos { get; set; } = [];

    public DateTime? VisibleFrom { get; set; }
    public DateTime? Deadline { get; set; }

    public bool VisibleReminder { get; set; }
    public bool DeadlineReminder { get; set; }

    // 0 = none, 1 = weekdays (mirrors AdhocTaskEntity.DeadlineReminderRepeat).
    public int DeadlineReminderRepeat { get; set; }

    // Minutes from midnight.
    public int VisibleReminderTimeMinutes { get; set; } = 480;
    public int DeadlineReminderTimeMinutes { get; set; } = 480;

    // 0 = assignedOnly, 1 = everyone (mirrors AdhocTaskEntity.ExecutionRule).
    public int ExecutionRule { get; set; }

    public List<int> AssignedWorkerIds { get; set; } = [];
    public List<AdhocAssignmentLogModel> AssignmentLog { get; set; } = [];

    public bool Completed { get; set; }
    public int? CompletedByWorkerId { get; set; }
    public DateTime? CompletedAt { get; set; }

    public bool Archived { get; set; }
    public DateTime? ArchivedAt { get; set; }

    public List<AdhocCommentModel> Comments { get; set; } = [];

    // --- M6 (spec §17.1). Filled from the entity's columns; Status, Events, SeenBy, DeadlineState, FolderPath,
    // GroupIds, CommentCount, AssigneeNames and GroupNames stay at their defaults until WS-H/WS-I/WS-J fill them. ---
    public AdhocTaskStatus Status { get; set; }
    public int EditVersion { get; set; }
    public string CreatedByName { get; set; } = "";
    public AdhocActorKind CreatedByKind { get; set; }
    public string? CompletedByName { get; set; }
    public List<int> GroupIds { get; set; } = [];
    public List<AdhocEventModel> Events { get; set; } = [];
    public List<AdhocSeenModel> SeenBy { get; set; } = [];
    public DateOnly? DeadlineDate { get; set; }
    public int? DeadlineTimeMinutes { get; set; }
    public int? FolderId { get; set; }
    public string? FolderPath { get; set; }
    public AdhocTaskSource Source { get; set; }
    public string? SourceRef { get; set; }
    public DateTime UpdatedAt { get; set; }
    public int CommentCount { get; set; }
    public List<string> AssigneeNames { get; set; } = [];
    public List<string> GroupNames { get; set; } = [];
    /// <summary>"none" | "overdue" | "yesterday" | "today" | "future" | "done".</summary>
    public string DeadlineState { get; set; } = "none";
    /// <summary>"Snarest" (phase 6): an open control follow-up without a deadline (<c>AdhocFollowUp.IsAsap</c>).</summary>
    public bool Asap { get; set; }
}

/// <summary>
/// A photo attached to a task. <see cref="Id"/> is the owning
/// <c>AdhocTaskPhoto</c> row's PK (what <c>GetPhoto</c>/B4 addresses), not
/// the underlying SDK <c>UploadedData</c> id.
/// </summary>
public class AdhocTaskPhotoModel
{
    public int Id { get; set; }
    public string ContentType { get; set; } = "";
}

/// <summary>
/// The fields a client submits on <c>CreateTask</c>/<c>UpdateTask</c> -
/// everything on <see cref="AdhocTaskModel"/> except the server-stamped
/// fields (id, createdBy, createdAt, completedBy, completedAt, archivedAt,
/// assignmentLog, comments), matching the Dart <c>AdhocTaskDraft</c>
/// exclusion list exactly.
/// </summary>
public class AdhocTaskCreateModel
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Urgent { get; set; }

    public int PropertyId { get; set; }
    public int? AreaId { get; set; }

    public List<int> TagIds { get; set; } = [];

    /// <summary>
    /// Ids of already-uploaded <c>AdhocTaskPhoto</c> rows to keep attached.
    /// On <c>CreateTask</c> this is always effectively empty (a photo can
    /// only be uploaded, via <c>SavePhoto</c>, against an existing task id).
    /// On <c>UpdateTask</c> this is the reconciliation set: any existing
    /// photo row for the task whose id is missing from this list is
    /// soft-deleted; ids not belonging to the task are ignored. Only the caller's own and legacy photos are
    /// removed this way (decision G5). Null = leave the photos alone (REST <c>PUT</c>, decision G6).
    /// </summary>
    public List<int>? PhotoIds { get; set; }

    public DateTime? VisibleFrom { get; set; }
    public DateTime? Deadline { get; set; }

    public bool VisibleReminder { get; set; }
    public bool DeadlineReminder { get; set; }
    public int DeadlineReminderRepeat { get; set; }
    public int VisibleReminderTimeMinutes { get; set; } = 480;
    public int DeadlineReminderTimeMinutes { get; set; } = 480;

    public int ExecutionRule { get; set; }

    /// <summary>Null = leave the assignees alone on update (decision G6); empty on create.</summary>
    public List<int>? AssignedWorkerIds { get; set; }

    // --- M6 (spec §17.1); the service ignores them until their slice (WS-G/WS-H/WS-J). ---
    public string? ClientRequestId { get; set; }
    public List<int> GroupIds { get; set; } = [];
    public DateOnly? DeadlineDate { get; set; }
    public int? DeadlineTimeMinutes { get; set; }
    public int? FolderId { get; set; }
    public bool SkipPhotoReconcile { get; set; }
    public bool SkipAssigneeReconcile { get; set; }
    /// <summary>The EditVersion the caller read (§10.4); see ClaimEditVersionAsync for when 0 is checked.</summary>
    public int ExpectedEditVersion { get; set; }
}

public class AdhocCommentModel
{
    public int AuthorWorkerId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Text { get; set; } = "";

    // --- M6: the real author (spec §6.1). AuthorWorkerId is 0 for a web user without a site. ---
    public string AuthorName { get; set; } = "";
    public AdhocActorKind AuthorKind { get; set; }
    public int? AuthorUserId { get; set; }
}

public class AdhocAssignmentLogModel
{
    public int ChangedByWorkerId { get; set; }
    public DateTime ChangedAt { get; set; }
    public List<int> FromWorkerIds { get; set; } = [];
    public List<int> ToWorkerIds { get; set; } = [];
}

/// <summary>
/// <see cref="IsUserTag"/> is caller-relative: true when the tag's
/// <c>OwnerWorkerId</c> equals the worker who asked for it (their own
/// personal tag); false for global tags (null owner).
/// </summary>
public class AdhocTagModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsUserTag { get; set; }
}

public class AdhocAreaModel
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public string Name { get; set; } = "";
}

public class AdhocPropertyModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class AdhocWorkerModel
{
    public int WorkerId { get; set; }
    public string DisplayName { get; set; } = "";
    public List<int> PropertyIds { get; set; } = [];
}

/// <summary>
/// The dashboard table query shape (spec §5.2) - consumed by
/// <see cref="Services.BackendConfigurationAdhocService.IBackendConfigurationAdhocService.IndexTasks"/>
/// (M5/P2), which pushes every one of these filters into SQL rather than
/// filtering an already-loaded <c>List&lt;AdhocTaskModel&gt;</c> in memory
/// (the scale concern B6's own report flagged).
/// </summary>
public class AdhocTaskFiltersModel
{
    public int? PropertyId { get; set; }
    public int? AreaId { get; set; }
    public AdhocTaskStatusFilter? Status { get; set; }
    public List<int> TagIds { get; set; } = [];

    /// <summary>true = task must have ALL of <see cref="TagIds"/>; false = ANY.</summary>
    public bool TagsMatchAll { get; set; }

    public string? SearchText { get; set; }

    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public string? SortColumn { get; set; }
    public bool SortAscending { get; set; } = true;

    // --- M6 (spec §17.1); WS-H/WS-I apply them. ---

    /// <summary>0 Open, 1 Done, 2 Archived, 3 ToDistribute; replaces <see cref="Status"/>, which is still accepted.</summary>
    public int? Tab { get; set; }
    public int? FolderId { get; set; }
    public bool IncludeSubfolders { get; set; } = true;
    public bool NoFolder { get; set; }
    public int? AssigneeSiteId { get; set; }
    public int? AssigneeGroupId { get; set; }
    public DateTime? CompletedFrom { get; set; }
    public DateTime? CompletedTo { get; set; }
}

public enum AdhocTaskStatusFilter
{
    Open = 0,
    Completed = 1,
    Archived = 2,
}

/// <summary>
/// <c>IndexTasks</c>' response - the same paged shape <c>ListTasks</c>/
/// <c>AdhocController.Index</c> used to build in-memory (<c>Paged&lt;AdhocTaskModel&gt;</c>),
/// plus the three status counts the mockup's status-select tabs render
/// ("Åbne (12)" / "Løste (4)" / "Arkiverede (1)"). The counts reflect every
/// filter on the request EXCEPT <see cref="AdhocTaskFiltersModel.Status"/>
/// itself, so switching status tabs doesn't change the other tabs' counts.
/// </summary>
public class AdhocTaskIndexResultModel : Microting.eFormApi.BasePn.Infrastructure.Models.Common.Paged<AdhocTaskModel>
{
    public int OpenCount { get; set; }
    public int CompletedCount { get; set; }
    public int ArchivedCount { get; set; }
    public int ToDistributeCount { get; set; }
}

// ---------------------------------------------------------------------
// REST-only request bodies (B6, AdhocController). These don't need a
// gRPC counterpart — they carry exactly one small piece of caller input
// each and are bound directly from the request body/query.
// ---------------------------------------------------------------------

/// <summary>
/// Body for <c>POST {id}/completed</c> - mirrors the gRPC SetCompletedRequest.completed
/// field, plus the dashboard-only (M5/P3) <see cref="CompletedByWorkerId"/>: the
/// "Vælg hvem der udfører opgaven" performer select in the "Udfør opgave" modal.
/// When set, the service stamps that worker as <c>CompletedByWorkerId</c> instead
/// of the (synthetic, dashboard) caller, after validating the worker belongs to
/// the task's property.
/// </summary>
public class AdhocSetCompletedModel
{
    public bool Completed { get; set; } = true;
    public int? CompletedByWorkerId { get; set; }
}

/// <summary>Body for <c>POST {id}/comments</c>.</summary>
public class AdhocCommentCreateModel
{
    public string Text { get; set; } = "";

    /// <summary>"" or null = no dedupe (§10.2); applied from S2 (WS-G).</summary>
    public string? ClientRequestId { get; set; }
}

/// <summary>Body for <c>POST tags</c> / <c>PUT tags/{id}</c>.</summary>
public class AdhocTagCreateModel
{
    public string Name { get; set; } = "";
}

/// <summary>Body for <c>POST areas</c> (area-management spec 2026-07-30) - batch create, one name per line in the dashboard modal.</summary>
public class AdhocAreaCreateModel
{
    public int PropertyId { get; set; }
    public List<string> Names { get; set; } = [];
}

/// <summary>Body for <c>PUT areas/{id}</c>.</summary>
public class AdhocAreaRenameModel
{
    public string Name { get; set; } = "";
}

/// <summary>Body for <c>POST {id}/copy</c> (M5/P3) - mirrors the mockup's Kopier modal's Ja/Nej-med-kommentarer choice.</summary>
public class AdhocCopyTaskModel
{
    public bool IncludeComments { get; set; }
}
