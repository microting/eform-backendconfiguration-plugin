#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Access;
using Hubs;
using Infrastructure.Models.Adhoc;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

/// <summary>
/// <see cref="IBackendConfigurationAdhocService"/> as registered in DI: every task write sends an adhoc live hint
/// through the scoped <see cref="IAdhocChangeSignal"/> once the write has returned. A refused or failed write rethrows
/// and sends nothing. Every interface method is listed in <see cref="SignalledMethods"/> or
/// <see cref="NotSignalledMethods"/> (AdhocWriteSignalGuardTests).
/// </summary>
public sealed class SignallingAdhocService(BackendConfigurationAdhocService inner, IAdhocChangeSignal signal)
    : IBackendConfigurationAdhocService
{
    internal static readonly IReadOnlySet<string> SignalledMethods = new HashSet<string>
    {
        nameof(CreateTask), nameof(CreateFollowUp), nameof(CopyTask), nameof(UpdateTask), nameof(Dispatch),
        nameof(Reassign), nameof(SetCompleted), nameof(Archive), nameof(Restore), nameof(Reopen), nameof(AddComment),
        nameof(SavePhoto), nameof(RemovePhoto), nameof(Delete),
    };

    internal static readonly IReadOnlySet<string> NotSignalledMethods = new HashSet<string>
    {
        // Reads.
        nameof(ListTasks), nameof(IndexTasks), nameof(GetTask), nameof(ListProperties), nameof(ListAreas),
        nameof(ListWorkers), nameof(ListGroups), nameof(ListTags), nameof(GetPhoto), nameof(ListHistory),
        nameof(GetMe), nameof(ListTasksDelta), nameof(SeenTaskIds), nameof(GetCreatePolicy),
        // Seen is per viewer; it changes nothing another device shows.
        nameof(MarkSeen),
        // Reference data (areas, tags) is reloaded with the next list fetch; no task hint for it.
        nameof(CreateAreas), nameof(RenameArea), nameof(DeleteArea), nameof(CreateTag), nameof(RenameTag),
        nameof(DeleteTag),
    };

    // ------------------------------------------------------------------ signalled

    public async Task<AdhocTaskModel> CreateTask(AdhocActor actor, AdhocTaskCreateModel model)
    {
        await signal.BeforeAsync([]);
        var result = await inner.CreateTask(actor, model);
        return await ChangedAsync(result, [result.Id]);
    }

    public async Task<AdhocTaskModel> CreateFollowUp(AdhocFollowUpCreateModel model)
    {
        await signal.BeforeAsync([]);
        var result = await inner.CreateFollowUp(model);
        return await ChangedAsync(result, [result.Id]);
    }

    public async Task<AdhocTaskModel> CopyTask(AdhocActor actor, int taskId, bool includeComments)
    {
        await signal.BeforeAsync([]);
        var result = await inner.CopyTask(actor, taskId, includeComments);
        return await ChangedAsync(result, [result.Id]);
    }

    public Task<AdhocTaskModel> UpdateTask(AdhocActor actor, int taskId, AdhocTaskCreateModel model) =>
        WriteAsync(taskId, () => inner.UpdateTask(actor, taskId, model));

    public Task<AdhocDispatchResultModel> Dispatch(AdhocActor actor, int taskId, AdhocDispatchModel model) =>
        WriteAsync(taskId, () => inner.Dispatch(actor, taskId, model));

    public Task<AdhocTaskModel> Reassign(AdhocActor actor, int taskId, AdhocReassignModel model) =>
        WriteAsync(taskId, () => inner.Reassign(actor, taskId, model));

    public Task<AdhocTaskModel> SetCompleted(AdhocActor actor, int taskId, bool completed,
        int? completedByWorkerId = null, AdhocPosition? position = null) =>
        WriteAsync(taskId, () => inner.SetCompleted(actor, taskId, completed, completedByWorkerId, position));

    public Task<AdhocTaskModel> Archive(AdhocActor actor, int taskId) =>
        WriteAsync(taskId, () => inner.Archive(actor, taskId));

    public Task<AdhocTaskModel> Restore(AdhocActor actor, int taskId) =>
        WriteAsync(taskId, () => inner.Restore(actor, taskId));

    public Task<AdhocTaskModel> Reopen(AdhocActor actor, int taskId) =>
        WriteAsync(taskId, () => inner.Reopen(actor, taskId));

    public Task<AdhocTaskModel> AddComment(AdhocActor actor, int taskId, string text, string? clientRequestId = null) =>
        WriteAsync(taskId, () => inner.AddComment(actor, taskId, text, clientRequestId));

    public Task<int> SavePhoto(AdhocActor actor, int taskId, byte[] bytes, string contentType,
        string? clientRequestId = null) =>
        WriteAsync(taskId, () => inner.SavePhoto(actor, taskId, bytes, contentType, clientRequestId));

    public Task<AdhocTaskModel> RemovePhoto(AdhocActor actor, int taskId, int photoId) =>
        WriteAsync(taskId, () => inner.RemovePhoto(actor, taskId, photoId));

    public async Task Delete(AdhocActor actor, int taskId)
    {
        await signal.BeforeAsync([taskId]);
        await inner.Delete(actor, taskId);
        signal.Changed([taskId], AdhocChangeKinds.Removed);
        await signal.FlushAsync();
    }

    private async Task<T> WriteAsync<T>(int taskId, Func<Task<T>> write)
    {
        await signal.BeforeAsync([taskId]);
        var result = await write();
        return await ChangedAsync(result, [taskId]);
    }

    private async Task<T> ChangedAsync<T>(T result, IReadOnlyCollection<int> taskIds)
    {
        signal.Changed(taskIds);
        await signal.FlushAsync();
        return result;
    }

    // ------------------------------------------------------------------ pass-through

    public Task<List<AdhocTaskModel>> ListTasks(AdhocActor actor, TaskScopeFilter scope, int? propertyId) =>
        inner.ListTasks(actor, scope, propertyId);

    public Task<AdhocTaskIndexResultModel> IndexTasks(AdhocActor actor, AdhocTaskFiltersModel filters) =>
        inner.IndexTasks(actor, filters);

    public Task<AdhocTaskModel> GetTask(AdhocActor actor, int taskId) => inner.GetTask(actor, taskId);

    public Task<List<AdhocPropertyModel>> ListProperties(AdhocActor actor) => inner.ListProperties(actor);

    public Task<List<AdhocAreaModel>> ListAreas(AdhocActor actor, int propertyId) => inner.ListAreas(actor, propertyId);

    public Task<List<AdhocAreaModel>> CreateAreas(AdhocActor actor, int propertyId, List<string> names) =>
        inner.CreateAreas(actor, propertyId, names);

    public Task<AdhocAreaModel> RenameArea(AdhocActor actor, int areaId, string name) =>
        inner.RenameArea(actor, areaId, name);

    public Task DeleteArea(AdhocActor actor, int areaId) => inner.DeleteArea(actor, areaId);

    public Task<List<AdhocWorkerModel>> ListWorkers(AdhocActor actor, int? propertyId) =>
        inner.ListWorkers(actor, propertyId);

    public Task<List<AdhocGroupModel>> ListGroups(AdhocActor actor, int propertyId) =>
        inner.ListGroups(actor, propertyId);

    public Task<List<AdhocTagModel>> ListTags(AdhocActor actor) => inner.ListTags(actor);

    public Task<AdhocTagModel> CreateTag(AdhocActor actor, string name) => inner.CreateTag(actor, name);

    public Task<AdhocTagModel> RenameTag(AdhocActor actor, int tagId, string name) =>
        inner.RenameTag(actor, tagId, name);

    public Task DeleteTag(AdhocActor actor, int tagId) => inner.DeleteTag(actor, tagId);

    public Task<(Stream Content, string ContentType)> GetPhoto(AdhocActor actor, int photoId) =>
        inner.GetPhoto(actor, photoId);

    public Task<Paged<AdhocTaskHistoryRowModel>> ListHistory(AdhocActor actor, AdhocHistoryFiltersModel filters) =>
        inner.ListHistory(actor, filters);

    public Task<AdhocMeModel> GetMe(AdhocActor actor) => inner.GetMe(actor);

    public Task<AdhocTaskDeltaModel> ListTasksDelta(AdhocActor actor, TaskScopeFilter scope, int? propertyId,
        string cursor) =>
        inner.ListTasksDelta(actor, scope, propertyId, cursor);

    public Task MarkSeen(AdhocActor actor, int taskId) => inner.MarkSeen(actor, taskId);

    public Task<IReadOnlySet<int>> SeenTaskIds(AdhocActor actor, IReadOnlyCollection<int> taskIds) =>
        inner.SeenTaskIds(actor, taskIds);

    public Task<AdhocCreatePolicyModel> GetCreatePolicy(AdhocActor actor, int propertyId) =>
        inner.GetCreatePolicy(actor, propertyId);
}
