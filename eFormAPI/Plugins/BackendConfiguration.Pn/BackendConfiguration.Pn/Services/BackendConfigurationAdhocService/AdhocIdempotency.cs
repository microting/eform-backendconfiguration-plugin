#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using MySqlConnector;

/// <summary>
/// <c>client_request_id</c> handling (spec §10.2): the app's outbox sends the same key on every retry of one
/// operation, and the server answers a replay with what the first call produced. The key is looked up first; the
/// unique indexes (which include removed rows) catch the concurrent case.
/// </summary>
internal static class AdhocIdempotency
{
    /// <summary>The ClientRequestId column width.</summary>
    public const int MaxLength = 64;

    /// <summary>"" and null mean "no key" (old clients); a key longer than the column is refused.</summary>
    public static string? Normalize(string? clientRequestId)
    {
        if (string.IsNullOrEmpty(clientRequestId))
        {
            return null;
        }

        if (clientRequestId.Length > MaxLength)
        {
            throw new ArgumentException($"client_request_id must be at most {MaxLength} characters.",
                nameof(clientRequestId));
        }

        return clientRequestId;
    }

    /// <summary>
    /// The key is held by another actor's row (the unique index is per task or per creator site, and web users share
    /// site 0). Refused rather than replayed: the other actor's result is not the caller's.
    /// </summary>
    public static ArgumentException KeyInUse() =>
        new("client_request_id is already used by another request.", "clientRequestId");

    /// <summary>MariaDB 1062: another request inserted the same key first.</summary>
    public static bool IsDuplicateKey(DbUpdateException ex) =>
        ex.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry };

    /// <summary>
    /// Runs <paramref name="insert"/> in a transaction. When a concurrent request with the same key won the unique
    /// index, our rows are rolled back: the tracker is cleared, <paramref name="onDuplicate"/> cleans up anything
    /// outside the transaction, and the caller's own earlier result (<paramref name="replay"/>) is returned. A key held
    /// by another actor (replay null) is <see cref="KeyInUse"/>.
    /// </summary>
    public static async Task<T> InsertOrRecoverAsync<T>(BackendConfigurationPnDbContext db, string? key,
        Func<Task<T>> insert, Func<Task<T?>> replay, Func<Task>? onDuplicate = null) where T : class
    {
        try
        {
            return await AdhocWrite.InTransactionAsync(db, insert);
        }
        catch (DbUpdateException ex) when (key != null && IsDuplicateKey(ex))
        {
            db.ChangeTracker.Clear();
            if (onDuplicate != null)
            {
                await onDuplicate();
            }

            return await replay() ?? throw KeyInUse();
        }
    }
}

/// <summary>
/// Who owns a key for a replay: a worker by its sites, a web user by its eForm user id - never the site 0 web users
/// share. Null (<see cref="For"/>) = the actor never replays (System, or a worker without a site).
/// </summary>
internal sealed record AdhocActorKey(AdhocActorKind Kind, List<int> SiteIds, int UserId)
{
    public static AdhocActorKey? For(AdhocActor actor)
    {
        var siteIds = actor.SiteIds.Where(id => id > 0).ToList();
        return actor.Kind switch
        {
            AdhocActorKind.Worker when siteIds.Count > 0 => new AdhocActorKey(AdhocActorKind.Worker, siteIds, -1),
            AdhocActorKind.User when actor.UserId != null => new AdhocActorKey(AdhocActorKind.User, [], actor.UserId.Value),
            _ => null,
        };
    }
}

/// <summary>The PhotoAdded / PhotoRemoved event payload (decision G4), stored as <c>{"photoId":N}</c>.</summary>
internal sealed record AdhocPhotoPayload(int PhotoId);
