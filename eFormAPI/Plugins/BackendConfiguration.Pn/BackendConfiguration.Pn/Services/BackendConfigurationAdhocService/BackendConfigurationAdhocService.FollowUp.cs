#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using LocationModule = Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule;
using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;
using SharedAreas;

/// <summary>Phase 6: follow-up tasks from inspections ("Opfølgning fra kontrol").</summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>Seconds a concurrent create of the same SourceRef waits for the first one.</summary>
    private const int FollowUpLockSeconds = 10;

    public async Task<AdhocTaskModel> CreateFollowUp(AdhocFollowUpCreateModel model)
    {
        var (sourceRef, title, photos) = await ValidateFollowUpAsync(model);

        if (await FindFollowUpAsync(sourceRef) is { } existing)
        {
            return await MapToModelAsync(existing, await LoadAssignedWorkerIdsAsync(existing.Id));
        }

        // Only a create checks the optional fields: a repeat answers with the first task whatever they say.
        await ValidateFollowUpOptionalsAsync(model);
        var creatorName = model.CreatorName?.Trim() ?? AdhocFollowUp.CreatorName;

        // Photos first, outside the transaction (as the legacy migrator does): an orphan upload after a failure is
        // harmless, a task that points at missing bytes is not.
        var uploads = new List<(StoredUpload Upload, string ContentType)>();
        var committed = false;
        try
        {
            foreach (var (photo, extension) in photos)
            {
                uploads.Add((await StorePhotoBytesAsync(photo.Content, extension), photo.ContentType));
            }

            var inserted = false;
            var task = await WithFollowUpLockAsync(sourceRef, () => AdhocWrite.InTransactionAsync(dbContext, async () =>
            {
                inserted = false;
                // A concurrent call with the same SourceRef may have made the task while this one stored its photos.
                if (await FindFollowUpAsync(sourceRef) is { } raced)
                {
                    return raced;
                }

                var row = await InsertFollowUpAsync(model, sourceRef, title, creatorName, uploads);
                inserted = true;
                return row;
            }));
            committed = inserted;

            await dbContext.Entry(task).ReloadAsync();
            return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(task.Id));
        }
        finally
        {
            if (!committed)
            {
                foreach (var (upload, _) in uploads)
                {
                    await DiscardUploadAsync(upload);
                }
            }
        }
    }

    /// <summary>Everything the create needs, checked before anything is written; ArgumentException otherwise.</summary>
    private async Task<(string SourceRef, string Title, List<(AdhocFollowUpPhotoModel Photo, string Extension)> Photos)>
        ValidateFollowUpAsync(
        AdhocFollowUpCreateModel? model)
    {
        if (model == null)
        {
            throw new ArgumentException("The follow-up is missing.");
        }

        var sourceRef = model.SourceRef?.Trim() ?? "";
        if (sourceRef.Length == 0 || sourceRef.Length > AdhocFollowUp.SourceRefMaxLength)
        {
            throw new ArgumentException(
                $"sourceRef must be 1..{AdhocFollowUp.SourceRefMaxLength} characters.", nameof(model.SourceRef));
        }

        var title = RequireText(model.Title, "title", nameof(model.Title), AdhocFollowUp.TitleMaxLength);

        // There is no per-property Adhoc switch (Property.WorkorderEnable is legacy and unread since phase 5): a live
        // property is an Adhoc property.
        if (!await dbContext.Properties.AnyAsync(p =>
                p.Id == model.PropertyId && p.WorkflowState != Constants.WorkflowStates.Removed))
        {
            throw new ArgumentException($"Property {model.PropertyId} was not found.", nameof(model.PropertyId));
        }

        var photos = new List<(AdhocFollowUpPhotoModel Photo, string Extension)>();
        foreach (var photo in model.Photos ?? [])
        {
            if (photo?.Content is not { Length: > 0 })
            {
                throw new ArgumentException("Photo content must not be empty.", nameof(model.Photos));
            }

            photos.Add((photo, NormalizePhotoExtension(photo.ContentType)));
        }

        return (sourceRef, title, photos);
    }

    /// <summary>The trimmed text, which must be 1..<paramref name="max"/> characters.</summary>
    private static string RequireText(string? value, string label, string paramName, int max)
    {
        var text = value?.Trim() ?? "";
        return text.Length is 0 || text.Length > max
            ? throw new ArgumentException($"{label} must be 1..{max} characters.", paramName)
            : text;
    }

    /// <summary>
    /// The optional fields of a new follow-up, checked before anything is written: the creator name (1..250 characters
    /// after trim), the assignee (a live worker of the property) and the worker group (at least one live member on the
    /// property).
    /// </summary>
    private async Task ValidateFollowUpOptionalsAsync(AdhocFollowUpCreateModel model)
    {
        if (model.CreatorName != null)
        {
            RequireText(model.CreatorName, "creatorName", nameof(model.CreatorName),
                AdhocFollowUp.CreatorNameMaxLength);
        }

        if (model.PropertyLocationId is { } areaId
            && !await SharedAreaStore.LiveAndOpen(dbContext, model.PropertyId)
                .AnyAsync(a => a.Id == areaId && a.Kind != PropertyLocationKind.PropertyRoot))
        {
            throw new ArgumentException($"Area {areaId} is not an open area of property {model.PropertyId}.",
                nameof(model.PropertyLocationId));
        }

        if (model.AssigneeSiteId is not null || model.WorkerTagId is not null)
        {
            await ValidateRecipientsAsync(model.PropertyId,
                model.AssigneeSiteId is { } siteId ? [siteId] : [],
                model.WorkerTagId is { } tagId ? [tagId] : [], false);
        }
    }

    /// <summary>The follow-up made for <paramref name="sourceRef"/>; one deleted since is not found.</summary>
    private async Task<AdhocTaskEntity?> FindFollowUpAsync(string sourceRef)
    {
        var task = await dbContext.AdhocTasks
            .Where(t => t.Source == AdhocTaskSource.Control && t.SourceRef == sourceRef)
            .OrderBy(t => t.Id)
            .FirstOrDefaultAsync();
        if (task?.WorkflowState == Constants.WorkflowStates.Removed)
        {
            throw new AdhocTaskNotFoundException(task.Id);
        }

        return task;
    }

    /// <summary>
    /// The task (Til fordeling, no deadline, system creator), its photos and the Created event on channel System. No
    /// push: a task without recipients notifies nobody, as a web create without recipients does. With an assignee and/or
    /// a worker group the task is New with its assignment rows, its Created and Dispatched events and the Assigned
    /// pushes of a web create with recipients. <c>Urgent</c> is set only when true. With a deadline date it carries the
    /// deadline columns an ordinary create writes.
    /// </summary>
    private async Task<AdhocTaskEntity> InsertFollowUpAsync(AdhocFollowUpCreateModel model, string sourceRef,
        string title, string creatorName, List<(StoredUpload Upload, string ContentType)> uploads)
    {
        List<int> siteIds = model.AssigneeSiteId is { } siteId ? [siteId] : [];
        List<int> groupIds = model.WorkerTagId is { } tagId ? [tagId] : [];
        var hasRecipients = siteIds.Count > 0 || groupIds.Count > 0;

        var task = new AdhocTaskEntity
        {
            Title = title,
            Description = model.Description ?? "",
            PropertyId = model.PropertyId,
            ExecutionRule = (int)AdhocExecutionRuleValue.AssignedOnly,
            Source = AdhocTaskSource.Control,
            SourceRef = sourceRef,
            CreatedByKind = AdhocActorKind.System,
            CreatedByName = creatorName,
            Urgent = model.Urgent == true,
            AreaId = model.PropertyLocationId is { } areaId ? await FollowUpAreaAsync(areaId) : null,
        };
        if (model.DeadlineDate is { } date)
        {
            ApplyDeadline(task, DeadlineForDate(date, null, await TenantZoneAsync()));
        }

        var transition = AdhocTransition.CreateWebWithRecipients;
        AdhocTransitions.ApplyStatus(task,
            hasRecipients ? await CreateStatusAsync(transition) : AdhocTaskStatus.ToDistribute);
        await task.Create(dbContext);

        foreach (var id in siteIds)
        {
            await new AdhocTaskAssignment { AdhocTaskId = task.Id, WorkerId = id }.Create(dbContext);
        }

        if (siteIds.Count > 0)
        {
            await AppendAssignmentLogAsync(task.Id, 0, [], siteIds);
        }

        foreach (var id in groupIds)
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = task.Id, WorkerTagId = id }.Create(dbContext);
        }

        foreach (var (upload, contentType) in uploads)
        {
            await new AdhocTaskPhoto
            {
                AdhocTaskId = task.Id,
                UploadedDataId = upload.Id,
                ContentType = contentType,
            }.Create(dbContext);
        }

        var system = new AdhocAccess(AdhocActor.System(creatorName), false, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());
        if (hasRecipients)
        {
            await AppendCreatedAsync(system, task, transition, siteIds, groupIds);
        }
        else
        {
            await AdhocEvents.AppendAsync(dbContext, system, task.Id, task.PropertyId, AdhocEventType.Created);
        }

        return task;
    }

    /// <summary>
    /// The Adhoc area of a control's shared area (6c). Switch on: the area's twin; the area and the areas above it
    /// that Adhoc does not use yet get the Adhoc row and their twin (closed upward). Switch off: the property's live
    /// Adhoc area of the area's name, made when there is none. Runs inside the follow-up's transaction.
    /// </summary>
    private async Task<int> FollowUpAreaAsync(int areaId)
    {
        var area = await dbContext.PropertyLocations.SingleAsync(a => a.Id == areaId);
        if (await SharedAreasSwitch.IsEnabledAsync(dbContext))
        {
            var chain = new List<PropertyLocation>();
            PropertyLocation? current = area;
            while (current is not null && chain.All(x => x.Id != current.Id))
            {
                chain.Add(current);
                current = current.ParentId is { } parentId
                    ? await dbContext.PropertyLocations.SingleOrDefaultAsync(a => a.Id == parentId
                        && a.WorkflowState != Constants.WorkflowStates.Removed
                        && a.Kind != PropertyLocationKind.PropertyRoot)
                    : null;
            }

            foreach (var at in Enumerable.Reverse(chain))
            {
                await SharedAreaStore.AddModuleAsync(dbContext, at.Id, LocationModule.Adhoc);
                await AdhocTwins.EnsureTwinAsync(dbContext, at);
            }

            return (await AdhocTwins.TwinOfAsync(dbContext, area.Id))!.Id;
        }

        var name = area.Name.Trim();
        var existing = (await dbContext.AdhocAreas
                .Where(a => a.PropertyId == area.PropertyId && a.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(a => a.Id).ToListAsync())
            .FirstOrDefault(a => SharedAreaStore.SameName(a.Name, name));
        if (existing is not null)
        {
            return existing.Id;
        }

        var made = new AdhocArea { PropertyId = area.PropertyId, Name = name };
        await made.Create(dbContext);
        return made.Id;
    }

    /// <summary>
    /// Runs <paramref name="work"/> holding a MariaDB named lock for <paramref name="sourceRef"/>, released only after
    /// its transaction has committed, so a concurrent create of the same SourceRef sees the first one's row. There is
    /// no unique index on (Source, SourceRef) to catch the race (no base migration in phase 6).
    /// </summary>
    private async Task<T> WithFollowUpLockAsync<T>(string sourceRef, Func<Task<T>> work)
    {
        // A lock name is at most 64 characters: hash the reference.
        var name = "adhoc-followup:" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sourceRef)));
        await dbContext.Database.OpenConnectionAsync();
        try
        {
            var acquired = (await dbContext.Database
                .SqlQueryRaw<int?>("SELECT GET_LOCK({0}, {1}) AS `Value`", name, FollowUpLockSeconds)
                .ToListAsync()).SingleOrDefault();
            if (acquired != 1)
            {
                throw new InvalidOperationException($"Another follow-up for '{sourceRef}' is being created; try again.");
            }

            try
            {
                return await work();
            }
            finally
            {
                await dbContext.Database
                    .SqlQueryRaw<int?>("SELECT RELEASE_LOCK({0}) AS `Value`", name)
                    .ToListAsync();
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }
}
