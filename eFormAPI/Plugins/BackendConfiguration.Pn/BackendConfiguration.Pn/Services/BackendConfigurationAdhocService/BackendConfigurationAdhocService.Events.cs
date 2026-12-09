#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The task timeline on read (spec §14): the AdhocTaskEvents rows, plus - for history from before S3 - "Oprettet",
/// the old assignment-log rows as Reassigned and "Udført", synthesized from the task's columns. Nothing synthesized is
/// written back.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>Fills <see cref="AdhocTaskModel.Events"/> and <see cref="AdhocTaskModel.SeenBy"/>.</summary>
    private async Task MapEventsAsync(AdhocTaskEntity task, AdhocTaskModel model)
    {
        var rows = await dbContext.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == task.Id && e.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .ToListAsync();

        var events = rows.Select(ToEventModel).ToList();
        if (!rows.Any(e => e.Type is AdhocEventType.Created or AdhocEventType.Submitted))
        {
            events.InsertRange(0, await SynthesizeAsync(task, model, rows.Count > 0 ? rows[0].OccurredAt : null,
                rows.Any(e => e.Type == AdhocEventType.Completed)));
        }

        model.Events = events;
        model.SeenBy = rows.Where(e => e.Type == AdhocEventType.Seen)
            .Select(e => new AdhocSeenModel { Name = e.ActorName ?? "", At = e.OccurredAt })
            .ToList();
    }

    /// <summary>The history a pre-S3 task has only in its columns: everything before the first real event.</summary>
    private async Task<List<AdhocEventModel>> SynthesizeAsync(AdhocTaskEntity task, AdhocTaskModel model,
        DateTime? firstEventAt, bool hasCompletedEvent)
    {
        bool BeforeEvents(DateTime at) => firstEventAt == null || at < firstEventAt;

        var log = model.AssignmentLog.Where(l => BeforeEvents(l.ChangedAt)).ToList();
        var completed = !hasCompletedEvent && task.CompletedAt.HasValue && BeforeEvents(task.CompletedAt.Value);
        var siteIds = log.Select(l => l.ChangedByWorkerId).ToList();
        if (completed && string.IsNullOrEmpty(task.CompletedByName) && task.CompletedByWorkerId.HasValue)
        {
            siteIds.Add(task.CompletedByWorkerId.Value);
        }

        var names = await SiteNamesAsync(siteIds);

        // Pre-M6 rows carry no completer name: the SDK site name, if there is a site.
        string CompleterName()
        {
            if (!string.IsNullOrEmpty(task.CompletedByName))
            {
                return task.CompletedByName;
            }

            return task.CompletedByWorkerId is { } siteId ? names.GetValueOrDefault(siteId, "") : "";
        }

        var synthesized = new List<AdhocEventModel>
        {
            new()
            {
                Type = AdhocEventType.Created,
                ActorKind = task.CreatedByKind,
                ActorSiteId = task.CreatedByWorkerId > 0 ? task.CreatedByWorkerId : null,
                ActorUserId = task.CreatedByEformUserId,
                ActorName = model.CreatedByName,
                OccurredAt = task.CreatedAt,
                Synthesized = true,
            },
        };

        synthesized.AddRange(log.Select(l => new AdhocEventModel
        {
            Type = AdhocEventType.Reassigned,
            ActorKind = AdhocActorKind.Worker,
            ActorSiteId = l.ChangedByWorkerId > 0 ? l.ChangedByWorkerId : null,
            ActorName = names.GetValueOrDefault(l.ChangedByWorkerId, ""),
            OccurredAt = l.ChangedAt,
            AddedSiteIds = l.ToWorkerIds.Except(l.FromWorkerIds).ToList(),
            RemovedSiteIds = l.FromWorkerIds.Except(l.ToWorkerIds).ToList(),
            Synthesized = true,
        }));

        if (completed)
        {
            synthesized.Add(new AdhocEventModel
            {
                Type = AdhocEventType.Completed,
                ActorKind = task.CompletedByKind,
                ActorSiteId = task.CompletedByWorkerId,
                ActorUserId = task.CompletedByUserId,
                ActorName = CompleterName(),
                OccurredAt = task.CompletedAt!.Value,
                Synthesized = true,
            });
        }

        return synthesized;
    }

    private static AdhocEventModel ToEventModel(AdhocTaskEvent row)
    {
        var model = new AdhocEventModel
        {
            Id = row.Id,
            Type = row.Type,
            ActorKind = row.ActorKind,
            ActorSiteId = row.ActorSiteId,
            ActorUserId = row.ActorUserId,
            ActorName = row.ActorName ?? "",
            OccurredAt = row.OccurredAt,
            Channel = row.Channel,
        };

        if (string.IsNullOrWhiteSpace(row.PayloadJson))
        {
            return model;
        }

        try
        {
            using var payload = JsonDocument.Parse(row.PayloadJson);
            var root = payload.RootElement;
            model.AddedSiteIds = Ids(root, "addedSites");
            model.RemovedSiteIds = Ids(root, "removedSites");
            model.AddedGroupIds = Ids(root, "addedGroups");
            model.RemovedGroupIds = Ids(root, "removedGroups");
            model.Comment = Text(root, "comment");
            model.FolderPath = Text(root, "toPath");
            model.DeadlineCleared = root.ValueKind == JsonValueKind.Object
                                    && root.TryGetProperty("deadlineCleared", out var cleared)
                                    && cleared.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            // A payload that does not parse is shown without its details; the event itself still renders.
        }

        return model;
    }

    private static List<int> Ids(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value)
                                               && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => v.GetInt32()).ToList()
            : [];

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value)
                                               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
