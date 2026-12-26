using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// gRPC adapter for the mobile "Adhoc task" feature. Every RPC resolves the caller as an <see cref="AdhocActor"/>
/// (<see cref="IAdhocActorResolver.ResolveGrpcAsync"/>: <c>RpcException(Unauthenticated)</c> when the caller has no SDK
/// site) and forwards it to <see cref="IBackendConfigurationAdhocService"/>, the service also behind
/// <c>AdhocController</c>; what the actor may do is decided there by <see cref="AdhocPolicy"/> (spec §6.3).
///
/// Typed service exceptions map to RPC status codes:
/// <see cref="AdhocTaskNotFoundException"/>/<see cref="AdhocTagNotFoundException"/>/
/// <see cref="AdhocTaskPhotoNotFoundException"/>/<see cref="AdhocAreaNotFoundException"/>
/// -&gt; <c>NotFound</c> (in <c>GetPhoto</c> only, a <see cref="FileNotFoundException"/>
/// from photo storage counts as a missing photo);
/// <see cref="AdhocTaskUnauthorizedException"/> -&gt; <c>PermissionDenied</c> (except <c>MarkSeen</c>, see there);
/// <see cref="AdhocPreconditionException"/> -&gt; <c>FailedPrecondition</c> with the reason as detail;
/// any other <see cref="ArgumentException"/> (bad input, e.g. an empty tag name) -&gt; <c>InvalidArgument</c>.
///
/// <c>UploadPhoto</c>/<c>GetPhoto</c> follow the same meta-first streaming shape as
/// <c>EventsGrpcService.UploadPhoto</c>/a 64KB-chunked download, delegating storage to the service.
///
/// No <c>[Authorize]</c>, although §6.3 asks for it: the host maps plugin endpoints after <c>UseRouting</c> without
/// <c>UseAuthorization</c>, so endpoint authorization metadata would fail EVERY call (the same reason
/// <c>BackendConfigurationHub</c> has none). A token-less caller has no current user, so the actor resolver answers
/// <c>Unauthenticated</c> before the service is reached.
///
/// Every RPC in adhoc.proto is implemented. New request fields are mapped into the service models; the service applies them from
/// their slice (spec §17.2).
/// </summary>
public class AdhocGrpcService(
    IBackendConfigurationAdhocService adhocService,
    IAdhocActorResolver actorResolver,
    IAdhocAccessResolver accessResolver,
    IAdhocLiveSyncGate liveSync,
    ILogger<AdhocGrpcService> logger)
    : AdhocGrpc.AdhocGrpcBase
{
    /// <summary>Mirrors EventsGrpcService.UploadPhoto's cap — no size hint on the wire, so we bound eagerly.</summary>
    private const int MaxPhotoBytes = 20 * 1024 * 1024;

    private const int PhotoChunkSize = 64 * 1024;

    public override async Task<CurrentWorker> GetCurrentWorker(
        GetCurrentWorkerRequest request,
        ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var access = await accessResolver.ResolveAsync(actor).ConfigureAwait(false);
        var properties = await adhocService.ListProperties(actor).ConfigureAwait(false);

        // worker_id stays GrpcSiteResolver's site (decision F3), so old clients see the id they always saw.
        var response = new CurrentWorker
        {
            WorkerId = actor.PrimarySiteId!.Value.ToString(CultureInfo.InvariantCulture),
            DisplayName = actor.Name,
            // A Leder flag on one of the worker's sites; never Owner (the App channel has no global role).
            IsLeader = access.LeaderPropertyIds.Count > 0,
        };
        response.PropertyIds.AddRange(properties.Select(p => p.Id.ToString(CultureInfo.InvariantCulture)));
        response.SiteIds.AddRange(actor.SiteIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var me = await adhocService.GetMe(actor).ConfigureAwait(false);
        response.TimeZone = me?.TimeZone ?? string.Empty;
        response.LiveSync = await liveSync.IsEnabledAsync().ConfigureAwait(false);
        // J13: the new app prompts for an update before the cutoff; empty/unset when the settings are not set.
        response.MinClientVersion = me?.MinClientVersion ?? string.Empty;
        var cutoff = ToTimestamp(me?.ClientUnsupportedAfter);
        if (cutoff != null) response.ClientUnsupportedAfter = cutoff;
        return response;
    }

    /// <summary>
    /// No cursor: today's full list. A cursor: the delta (spec §10.1). The client treats <c>visible_task_ids</c> as
    /// the authority and fetches with <c>GetTask</c> every id it does not hold (access gained without a row change is
    /// only there, not in <c>tasks</c>); see <see cref="IBackendConfigurationAdhocService.ListTasksDelta"/>.
    /// </summary>
    public override async Task<ListTasksResponse> ListTasks(ListTasksRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var scope = MapScope(request.Scope);
        var propertyId = ParseOptionalId(request.PropertyId);

        var response = new ListTasksResponse();
        if (string.IsNullOrEmpty(request.Cursor))
        {
            // Old clients send no cursor: today's full list, no delta fields (§11.2).
            var tasks = await adhocService.ListTasks(actor, scope, propertyId).ConfigureAwait(false);
            response.Tasks.AddRange(await ToWireListAsync(actor, tasks).ConfigureAwait(false));
            return response;
        }

        var delta = await adhocService.ListTasksDelta(actor, scope, propertyId, request.Cursor).ConfigureAwait(false);
        response.Tasks.AddRange(await ToWireListAsync(actor, delta.Tasks).ConfigureAwait(false));
        response.RemovedTaskIds.AddRange(delta.RemovedTaskIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        response.VisibleTaskIds.AddRange(delta.VisibleTaskIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        response.NextCursor = delta.NextCursor;
        response.FullResync = delta.FullResync;
        return response;
    }

    public override async Task<GetTaskResponse> GetTask(GetTaskRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        var task = await RunAsync(() => adhocService.GetTask(actor, taskId)).ConfigureAwait(false);
        return new GetTaskResponse { Task = await ToWireAsync(actor, task).ConfigureAwait(false) };
    }

    public override async Task<TaskResponse> CreateTask(CreateTaskRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var model = MapCreateModel(request);

        var task = await RunAsync(() => adhocService.CreateTask(actor, model)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<TaskResponse> UpdateTask(UpdateTaskRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.Id, "id");
        var model = MapCreateModel(request);

        var task = await RunAsync(() => adhocService.UpdateTask(actor, taskId, model)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    /// <summary>Reassign / Overdrag (spec §13.2): the full new set; a replay of the key answers with the task.</summary>
    public override async Task<TaskResponse> Reassign(ReassignRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");
        var model = new AdhocReassignModel
        {
            SiteIds = ParseIdList(request.SiteIds),
            GroupIds = ParseIdList(request.GroupIds),
            ClientRequestId = NullIfEmpty(request.ClientRequestId),
        };

        var task = await RunAsync(() => adhocService.Reassign(actor, taskId, model)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<TaskResponse> SetCompleted(SetCompletedRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        // WS-T S4: older apps send no location (null) and complete exactly as before.
        var position = request.Location is { } location
            ? new AdhocPosition(location.Latitude, location.Longitude, location.AccuracyMeters,
                location.CapturedAt?.ToDateTime())
            : null;
        var task = await RunAsync(() => adhocService.SetCompleted(actor, taskId, request.Completed, null, position))
            .ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<TaskResponse> Archive(ArchiveRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        var task = await RunAsync(() => adhocService.Archive(actor, taskId)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<TaskResponse> Reopen(ReopenRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        var task = await RunAsync(() => adhocService.Reopen(actor, taskId)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<DeleteResponse> Delete(DeleteRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        await RunVoidAsync(() => adhocService.Delete(actor, taskId)).ConfigureAwait(false);
        return new DeleteResponse();
    }

    public override async Task<TaskResponse> AddComment(AddCommentRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        var task = await RunAsync(() => adhocService.AddComment(actor, taskId, request.Text ?? string.Empty, NullIfEmpty(request.ClientRequestId)))
            .ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    public override async Task<TaskResponse> RemovePhoto(RemoveTaskPhotoRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");
        var photoId = ParseRequiredId(request.PhotoId, "photo_id");

        var task = await RunAsync(() => adhocService.RemovePhoto(actor, taskId, photoId)).ConfigureAwait(false);
        return await ToTaskResponseAsync(actor, task).ConfigureAwait(false);
    }

    /// <summary>
    /// The app opened the task (spec §13.4). A refused task is <c>NotFound</c> like a vanished one, never
    /// <c>PermissionDenied</c> (K2): the app's outbox drops a NotFound seen marker, while a denied one would sit in the
    /// rejected-changes strip after the worker merely lost the task. One code for both adds no existence oracle.
    /// </summary>
    public override async Task<MarkSeenResponse> MarkSeen(MarkSeenRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var taskId = ParseRequiredId(request.TaskId, "task_id");

        await RunVoidAsync(() => NotFoundIfDeniedAsync(taskId, () => adhocService.MarkSeen(actor, taskId)))
            .ConfigureAwait(false);
        return new MarkSeenResponse();
    }

    /// <summary>Whether the caller's create on the property becomes a submission (K6, spec §9.2).</summary>
    public override async Task<CreatePolicy> GetCreatePolicy(GetCreatePolicyRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var propertyId = ParseRequiredId(request.PropertyId, "property_id");

        var policy = await RunAsync(() => adhocService.GetCreatePolicy(actor, propertyId)).ConfigureAwait(false);
        return new CreatePolicy { Locked = policy.Locked, IsLeader = policy.IsLeader, Reason = policy.Reason };
    }

    /// <summary>The worker groups with a live member on the property, in the service's (Danish) order (K7).</summary>
    public override async Task<ListGroupsResponse> ListGroups(ListGroupsRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var propertyId = ParseRequiredId(request.PropertyId, "property_id");

        var groups = await RunAsync(() => adhocService.ListGroups(actor, propertyId)).ConfigureAwait(false);

        var response = new ListGroupsResponse();
        response.Groups.AddRange(groups.Select(MapGroup));
        return response;
    }

    public override async Task<ListAdhocPropertiesResponse> ListProperties(
        ListAdhocPropertiesRequest request,
        ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var properties = await adhocService.ListProperties(actor).ConfigureAwait(false);

        var response = new ListAdhocPropertiesResponse();
        response.Properties.AddRange(properties.Select(p => new PropertyRef
        {
            Id = p.Id.ToString(CultureInfo.InvariantCulture),
            Name = p.Name
        }));
        return response;
    }

    public override async Task<ListAreasResponse> ListAreas(ListAreasRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var propertyId = ParseRequiredId(request.PropertyId, "property_id");

        var areas = await RunAsync(() => adhocService.ListAreas(actor, propertyId)).ConfigureAwait(false);

        var response = new ListAreasResponse();
        response.Areas.AddRange(areas.Select(a => new AreaRef
        {
            Id = a.Id.ToString(CultureInfo.InvariantCulture),
            PropertyId = a.PropertyId.ToString(CultureInfo.InvariantCulture),
            Name = a.Name
        }));
        return response;
    }

    public override async Task<ListWorkersResponse> ListWorkers(ListWorkersRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var propertyId = ParseRequiredId(request.PropertyId, "property_id");

        var workers = await RunAsync(() => adhocService.ListWorkers(actor, propertyId)).ConfigureAwait(false);

        var response = new ListWorkersResponse();
        response.Workers.AddRange(workers.Select(w => new WorkerRef
        {
            Id = w.WorkerId.ToString(CultureInfo.InvariantCulture),
            DisplayName = w.DisplayName
        }));
        return response;
    }

    public override async Task<ListTagsResponse> ListTags(ListTagsRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var tags = await adhocService.ListTags(actor).ConfigureAwait(false);

        var response = new ListTagsResponse();
        response.Tags.AddRange(tags.Select(MapTag));
        return response;
    }

    public override async Task<TagResponse> CreateTag(CreateTagRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var tag = await RunAsync(() => adhocService.CreateTag(actor, request.Name ?? string.Empty))
            .ConfigureAwait(false);
        return new TagResponse { Tag = MapTag(tag) };
    }

    public override async Task<TagResponse> RenameTag(RenameTagRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var tagId = ParseRequiredId(request.Id, "id");

        var tag = await RunAsync(() => adhocService.RenameTag(actor, tagId, request.Name ?? string.Empty))
            .ConfigureAwait(false);
        return new TagResponse { Tag = MapTag(tag) };
    }

    public override async Task<DeleteTagResponse> DeleteTag(DeleteTagRequest request, ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var tagId = ParseRequiredId(request.Id, "id");

        await RunVoidAsync(() => adhocService.DeleteTag(actor, tagId)).ConfigureAwait(false);
        return new DeleteTagResponse();
    }

    /// <summary>
    /// Receives an uploaded photo as a stream of <c>UploadPhotoChunk</c>
    /// messages: the first message MUST carry the <c>meta</c> oneof variant
    /// (task_id + content_type), every subsequent message MUST carry
    /// <c>chunk</c> bytes. Assembled bytes + content_type are handed to
    /// <see cref="IBackendConfigurationAdhocService.SavePhoto"/>, which owns
    /// the actual S3/UploadedData persistence (B4).
    /// </summary>
    public override async Task<UploadPhotoResponse> UploadPhoto(
        IAsyncStreamReader<UploadPhotoChunk> requestStream,
        ServerCallContext context)
    {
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
        var taskId = ParseRequiredId(meta.TaskId, "task_id");
        var contentType = meta.ContentType?.Trim() ?? string.Empty;

        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);

        using var ms = new MemoryStream();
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

        var photoId = await RunAsync(() => adhocService.SavePhoto(actor, taskId, ms.ToArray(), contentType, NullIfEmpty(meta.ClientRequestId)))
            .ConfigureAwait(false);

        return new UploadPhotoResponse { PhotoId = photoId.ToString(CultureInfo.InvariantCulture) };
    }

    /// <summary>
    /// Streams a photo back as a <c>meta</c> message (content_type) followed
    /// by <see cref="PhotoChunkSize"/>-sized <c>chunk</c> messages, reading
    /// from the <see cref="Stream"/> handed back by
    /// <see cref="IBackendConfigurationAdhocService.GetPhoto"/>.
    /// </summary>
    public override async Task GetPhoto(
        GetPhotoRequest request,
        IServerStreamWriter<PhotoChunk> responseStream,
        ServerCallContext context)
    {
        var actor = await actorResolver.ResolveGrpcAsync(context).ConfigureAwait(false);
        var photoId = ParseRequiredId(request.PhotoId, "photo_id");

        var (content, contentType) = await RunAsync(async () =>
        {
            try
            {
                return await adhocService.GetPhoto(actor, photoId).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                // The photo row exists but its locally stored file is gone: a missing photo, not a server fault.
                throw new AdhocTaskPhotoNotFoundException(photoId);
            }
        }).ConfigureAwait(false);

        await using (content.ConfigureAwait(false))
        {
            await responseStream.WriteAsync(new PhotoChunk
            {
                Meta = new PhotoMeta { ContentType = contentType ?? string.Empty }
            }, context.CancellationToken).ConfigureAwait(false);

            var buffer = new byte[PhotoChunkSize];
            int bytesRead;
            while ((bytesRead = await content
                       .ReadAsync(buffer, 0, buffer.Length, context.CancellationToken)
                       .ConfigureAwait(false)) > 0)
            {
                await responseStream.WriteAsync(new PhotoChunk
                {
                    Chunk = ByteString.CopyFrom(buffer, 0, bytesRead)
                }, context.CancellationToken).ConfigureAwait(false);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private static string NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>K2: a refusal answers like a missing task.</summary>
    private static async Task NotFoundIfDeniedAsync(int taskId, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (AdhocTaskUnauthorizedException)
        {
            throw new AdhocTaskNotFoundException(taskId);
        }
    }

    /// <summary>Runs a service call, mapping the typed Adhoc exceptions to RPC status codes.</summary>
    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (AdhocTaskNotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (AdhocTagNotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (AdhocTaskPhotoNotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (AdhocAreaNotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (AdhocTaskUnauthorizedException ex)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, ex.Message));
        }
        catch (AdhocPreconditionException ex)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Reason));
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    private static async Task RunVoidAsync(Func<Task> action)
    {
        await RunAsync(async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    private static int ParseRequiredId(string raw, string fieldName)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }
        throw new RpcException(new Status(StatusCode.InvalidArgument, $"{fieldName} must be a numeric id."));
    }

    private static int? ParseOptionalId(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    private static TaskScopeFilter MapScope(TaskScope scope) => scope switch
    {
        TaskScope.Mine => TaskScopeFilter.Mine,
        TaskScope.Everyone => TaskScopeFilter.Everyone,
        TaskScope.Completed => TaskScopeFilter.Completed,
        TaskScope.CreatedByMe => TaskScopeFilter.CreatedByMe,
        _ => TaskScopeFilter.All
    };

    private static List<int> ParseIdList(IEnumerable<string> raws) =>
        raws
            .Select(r => int.TryParse(r, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                ? id
                : (int?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToList();

    private static DateTime? FromTimestamp(Timestamp timestamp) =>
        timestamp is null ? null : timestamp.ToDateTime();

    private static Timestamp ToTimestamp(DateTime? value) =>
        value.HasValue ? Timestamp.FromDateTime(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)) : null;

    /// <summary>
    /// Shared by CreateTask/UpdateTask: both requests carry the identical
    /// AdhocTaskDraft-shaped field set (UpdateTaskRequest additionally has
    /// `id`, handled by the caller).
    /// </summary>
    private static AdhocTaskCreateModel MapCreateModel(CreateTaskRequest request) => new()
    {
        Title = request.Title ?? string.Empty,
        Description = request.Description ?? string.Empty,
        Urgent = request.Urgent,
        PropertyId = ParseRequiredId(request.PropertyId, "property_id"),
        AreaId = ParseOptionalId(request.AreaId),
        TagIds = ParseIdList(request.TagIds),
        PhotoIds = ParseIdList(request.PhotoIds),
        VisibleFrom = FromTimestamp(request.VisibleFrom),
        Deadline = FromTimestamp(request.Deadline),
        VisibleReminder = request.VisibleReminder,
        DeadlineReminder = request.DeadlineReminder,
        DeadlineReminderRepeat = (int)request.DeadlineReminderRepeat,
        VisibleReminderTimeMinutes = request.VisibleReminderMinutes,
        DeadlineReminderTimeMinutes = request.DeadlineReminderMinutes,
        ExecutionRule = (int)request.ExecutionRule,
        AssignedWorkerIds = ParseIdList(request.AssignedWorkerIds),
        GroupIds = ParseIdList(request.GroupIds),
        DeadlineDate = ParseDeadlineDate(request.DeadlineDate),
        DeadlineTimeMinutes = request.HasDeadlineTimeMinutes ? request.DeadlineTimeMinutes : null,
        ClientRequestId = NullIfEmpty(request.ClientRequestId),
    };

    private static AdhocTaskCreateModel MapCreateModel(UpdateTaskRequest request) => new()
    {
        Title = request.Title ?? string.Empty,
        Description = request.Description ?? string.Empty,
        Urgent = request.Urgent,
        PropertyId = ParseRequiredId(request.PropertyId, "property_id"),
        AreaId = ParseOptionalId(request.AreaId),
        TagIds = ParseIdList(request.TagIds),
        PhotoIds = ParseIdList(request.PhotoIds),
        VisibleFrom = FromTimestamp(request.VisibleFrom),
        Deadline = FromTimestamp(request.Deadline),
        VisibleReminder = request.VisibleReminder,
        DeadlineReminder = request.DeadlineReminder,
        DeadlineReminderRepeat = (int)request.DeadlineReminderRepeat,
        VisibleReminderTimeMinutes = request.VisibleReminderMinutes,
        DeadlineReminderTimeMinutes = request.DeadlineReminderMinutes,
        ExecutionRule = (int)request.ExecutionRule,
        AssignedWorkerIds = ParseIdList(request.AssignedWorkerIds),
        DeadlineDate = ParseDeadlineDate(request.DeadlineDate),
        DeadlineTimeMinutes = request.HasDeadlineTimeMinutes ? request.DeadlineTimeMinutes : null,
        SkipPhotoReconcile = request.SkipPhotoReconcile,
        SkipAssigneeReconcile = request.SkipAssigneeReconcile,
        ExpectedEditVersion = request.ExpectedEditVersion,
    };

    /// <summary>"yyyy-MM-dd" (tenant zone) or "" for none; anything else is InvalidArgument.</summary>
    private static DateOnly? ParseDeadlineDate(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        throw new RpcException(new Status(StatusCode.InvalidArgument, "deadline_date must be yyyy-MM-dd."));
    }

    /// <summary>
    /// One task for the wire with its <c>seen_by_me</c> (K5: on every response, so a write response that replaces the
    /// app's cached row never brings the "Ny" badge back).
    /// </summary>
    private async Task<AdhocTask> ToWireAsync(AdhocActor actor, AdhocTaskModel model)
    {
        var seen = await SeenByMeAsync(actor, [model.Id]).ConfigureAwait(false);
        return MapTask(model, seen.Contains(model.Id));
    }

    /// <summary>The tasks for the wire, with one <see cref="IBackendConfigurationAdhocService.SeenTaskIds"/> query.</summary>
    private async Task<List<AdhocTask>> ToWireListAsync(AdhocActor actor, IReadOnlyList<AdhocTaskModel> models)
    {
        var seen = await SeenByMeAsync(actor, models.Select(m => m.Id).ToList()).ConfigureAwait(false);
        return models.Select(m => MapTask(m, seen.Contains(m.Id))).ToList();
    }

    private async Task<TaskResponse> ToTaskResponseAsync(AdhocActor actor, AdhocTaskModel model) =>
        new() { Task = await ToWireAsync(actor, model).ConfigureAwait(false) };

    private Task<IReadOnlySet<int>> SeenByMeAsync(AdhocActor actor, IReadOnlyCollection<int> taskIds) =>
        adhocService.SeenTaskIds(actor, taskIds);

    private static AdhocTask MapTask(AdhocTaskModel model, bool seenByMe)
    {
        var task = new AdhocTask
        {
            Id = model.Id.ToString(CultureInfo.InvariantCulture),
            CreatedBy = model.CreatedByWorkerId.ToString(CultureInfo.InvariantCulture),
            CreatedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(model.CreatedAt, DateTimeKind.Utc)),
            Title = model.Title,
            Description = model.Description,
            Urgent = model.Urgent,
            PropertyId = model.PropertyId.ToString(CultureInfo.InvariantCulture),
            AreaId = model.AreaId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            VisibleReminder = model.VisibleReminder,
            DeadlineReminder = model.DeadlineReminder,
            DeadlineReminderRepeat = (ReminderRepeat)model.DeadlineReminderRepeat,
            VisibleReminderMinutes = model.VisibleReminderTimeMinutes,
            DeadlineReminderMinutes = model.DeadlineReminderTimeMinutes,
            ExecutionRule = (ExecutionRule)model.ExecutionRule,
            Completed = model.Completed,
            CompletedBy = model.CompletedByWorkerId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Archived = model.Archived,
            // The proto enum has the base enum's numbers (WS-D P2).
            Status = (AdhocStatus)(int)model.Status,
            CreatedByName = model.CreatedByName ?? string.Empty,
            CompletedByName = model.CompletedByName ?? string.Empty,
            EditVersion = model.EditVersion,
            DeadlineDate = model.DeadlineDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            FolderId = model.FolderId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            UpdatedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(model.UpdatedAt, DateTimeKind.Utc)),
            SeenByMe = seenByMe,
            Source = (int)model.Source,
            Asap = model.Asap,
        };

        if (model.DeadlineTimeMinutes.HasValue) task.DeadlineTimeMinutes = model.DeadlineTimeMinutes.Value;

        var visibleFrom = ToTimestamp(model.VisibleFrom);
        if (visibleFrom != null) task.VisibleFrom = visibleFrom;

        var deadline = ToTimestamp(model.Deadline);
        if (deadline != null) task.Deadline = deadline;

        var completedAt = ToTimestamp(model.CompletedAt);
        if (completedAt != null) task.CompletedAt = completedAt;

        var archivedAt = ToTimestamp(model.ArchivedAt);
        if (archivedAt != null) task.ArchivedAt = archivedAt;

        task.TagIds.AddRange(model.TagIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        task.Photos.AddRange(model.Photos.Select(p => new AdhocPhoto
        {
            Id = p.Id.ToString(CultureInfo.InvariantCulture),
            ContentType = p.ContentType
        }));
        task.AssignedWorkerIds.AddRange(model.AssignedWorkerIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        task.GroupIds.AddRange(model.GroupIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        task.AssignmentLog.AddRange(model.AssignmentLog.Select(l =>
        {
            var entry = new AssignmentLogEntry
            {
                ChangedBy = l.ChangedByWorkerId.ToString(CultureInfo.InvariantCulture),
                ChangedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(l.ChangedAt, DateTimeKind.Utc))
            };
            entry.FromWorkerIds.AddRange(l.FromWorkerIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            entry.ToWorkerIds.AddRange(l.ToWorkerIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
            return entry;
        }));
        task.Events.AddRange(model.Events.Select(MapEvent));
        task.Comments.AddRange(model.Comments.Select(c => new AdhocComment
        {
            AuthorId = c.AuthorWorkerId.ToString(CultureInfo.InvariantCulture),
            CreatedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc)),
            Text = c.Text,
            AuthorName = c.AuthorName ?? string.Empty
        }));

        return task;
    }

    /// <summary>One timeline entry (spec §14); a synthesized event has no row, so its id is "".</summary>
    private static AdhocEvent MapEvent(AdhocEventModel model)
    {
        static IEnumerable<string> Ids(IEnumerable<int> ids) => ids.Select(id => id.ToString(CultureInfo.InvariantCulture));

        var wire = new AdhocEvent
        {
            Id = model.Id > 0 ? model.Id.ToString(CultureInfo.InvariantCulture) : string.Empty,
            Type = (AdhocEventType)(int)model.Type,
            ActorId = model.ActorSiteId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ActorName = model.ActorName ?? string.Empty,
            At = Timestamp.FromDateTime(DateTime.SpecifyKind(model.OccurredAt, DateTimeKind.Utc)),
            Text = model.Comment ?? string.Empty,
        };
        wire.AddedSiteIds.AddRange(Ids(model.AddedSiteIds));
        wire.RemovedSiteIds.AddRange(Ids(model.RemovedSiteIds));
        wire.AddedGroupIds.AddRange(Ids(model.AddedGroupIds));
        wire.RemovedGroupIds.AddRange(Ids(model.RemovedGroupIds));
        return wire;
    }

    private static GroupRef MapGroup(AdhocGroupModel model)
    {
        var group = new GroupRef { Id = model.Id.ToString(CultureInfo.InvariantCulture), Name = model.Name };
        group.MemberSiteIds.AddRange(model.MemberSiteIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return group;
    }

    private static AdhocTag MapTag(AdhocTagModel model) => new()
    {
        Id = model.Id.ToString(CultureInfo.InvariantCulture),
        Name = model.Name,
        IsUserTag = model.IsUserTag
    };
}
