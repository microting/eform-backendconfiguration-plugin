#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>The task timeline (spec §14): one AdhocTaskEvents row per thing that happened.</summary>
public static class AdhocEvents
{
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Inserts one event stamped with the actor (kind, user, name, channel, and the R-3 site for
    /// <paramref name="propertyId"/>) and touches the task. <paramref name="payload"/> is stored as camelCase JSON;
    /// <paramref name="position"/> (a valid completion location) fills the event's coordinates.
    /// </summary>
    public static async Task<AdhocTaskEvent> AppendAsync(BackendConfigurationPnDbContext db, AdhocAccess access,
        int taskId, int propertyId, AdhocEventType type, object? payload = null, string? clientRequestId = null,
        AdhocPosition? position = null)
    {
        var actor = access.Actor;
        var row = new AdhocTaskEvent
        {
            AdhocTaskId = taskId,
            Type = type,
            ActorKind = actor.Kind,
            ActorSiteId = access.StampSiteFor(propertyId),
            ActorUserId = actor.UserId,
            ActorName = actor.Name,
            OccurredAt = DateTime.UtcNow,
            Channel = actor.Channel,
            PayloadJson = payload == null ? null : JsonSerializer.Serialize(payload, payload.GetType(), PayloadJson),
            ClientRequestId = clientRequestId,
            Latitude = position?.Latitude,
            Longitude = position?.Longitude,
            AccuracyMeters = position?.AccuracyMeters,
        };
        await row.Create(db);
        await AdhocWrite.TouchAsync(db, taskId);
        return row;
    }
}
