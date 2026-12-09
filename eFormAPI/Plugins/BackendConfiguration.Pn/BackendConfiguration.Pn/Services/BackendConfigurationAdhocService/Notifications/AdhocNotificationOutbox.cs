#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The push outbox (spec §15, decision J10): one Pending AdhocNotifications row per recipient site, written in the
/// trigger's transaction and sent by the service plugin's AdhocNotificationJob. Title and body are rendered here, in
/// the recipient's language (Danish, else English).
/// </summary>
public static class AdhocNotificationOutbox
{
    public const string Danish = "da";
    public const string English = "en";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>(title, body) templates per language; {actor} and {title} are filled in by <see cref="Render"/>.</summary>
    private static readonly Dictionary<(AdhocNotificationType, string), (string Title, string Body)> Texts = new()
    {
        [(AdhocNotificationType.Assigned, Danish)] = ("{actor} har givet dig en opgave", "{title} · Adhoc"),
        [(AdhocNotificationType.Assigned, English)] = ("{actor} gave you a task", "{title} · Adhoc"),
        [(AdhocNotificationType.Resent, Danish)] = ("Opgaven er sendt igen", "{title} · Adhoc"),
        [(AdhocNotificationType.Resent, English)] = ("The task was sent again", "{title} · Adhoc"),
        [(AdhocNotificationType.CompletedToCreator, Danish)] = ("{actor} har udført {title}", "Adhoc"),
        [(AdhocNotificationType.CompletedToCreator, English)] = ("{actor} completed {title}", "Adhoc"),
    };

    /// <summary>Who acted, when the actor has no name snapshot.</summary>
    private static readonly Dictionary<string, string> NoName = new()
    {
        [Danish] = "En kollega",
        [English] = "A colleague",
    };

    /// <summary>
    /// Queues one Pending push per site in <paramref name="recipientSiteIds"/>, skipping the actor's own sites and
    /// keys that already exist (removed rows included: the unique index covers them). A no-op while
    /// <see cref="AdhocSettings.IsDispatchPushEnabledAsync"/> is false, so no backlog builds up while push is off.
    /// </summary>
    /// <param name="languages">
    /// Looks up the SDK language codes of the recipient sites (a missing site is Danish); only called when there is
    /// something to queue, so a tenant with push off never asks the SDK.
    /// </param>
    public static async Task EnqueueAsync(BackendConfigurationPnDbContext db, AdhocAccess access,
        AdhocNotificationType type, AdhocTaskEntity task, int eventId, IEnumerable<int> recipientSiteIds,
        DateTime nowUtc, Func<IReadOnlyCollection<int>, Task<Dictionary<int, string>>>? languages = null)
    {
        var sites = Recipients(access, recipientSiteIds);
        if (sites.Count == 0 || !await AdhocSettings.IsDispatchPushEnabledAsync(db))
        {
            return;
        }

        var languageBySite = languages == null ? null : await languages(sites);
        var keys = sites.ToDictionary(site => DedupeKey(type, task.Id, site, eventId));
        var keyList = keys.Keys.ToList();
        var existing = (await db.AdhocNotifications.AsNoTracking()
                .Where(n => keyList.Contains(n.DedupeKey))
                .Select(n => n.DedupeKey)
                .ToListAsync())
            .ToHashSet();

        foreach (var (key, site) in keys.Where(k => !existing.Contains(k.Key)))
        {
            var (title, body) = Render(type, access.Actor.Name, task.Title,
                languageBySite?.GetValueOrDefault(site));
            await new AdhocNotification
            {
                Type = type,
                AdhocTaskId = task.Id,
                RecipientSiteId = site,
                Channel = AdhocNotificationChannel.Push,
                PayloadJson = JsonSerializer.Serialize(new { title, body }, PayloadJson),
                Status = AdhocNotificationStatus.Pending,
                Attempts = 0,
                NextAttemptAt = nowUtc,
                DedupeKey = key,
            }.Create(db);
        }
    }

    /// <summary>
    /// The live, distinct recipient sites minus the actor's own (J10: nobody is notified of their own action).
    /// </summary>
    private static List<int> Recipients(AdhocAccess access, IEnumerable<int> recipientSiteIds) =>
        recipientSiteIds.Where(site => site > 0 && !access.IsOwnSite(site)).Distinct().Order().ToList();

    /// <summary>The J10 texts; <paramref name="languageCode"/> "da…" or missing = Danish, anything else = English.</summary>
    public static (string Title, string Body) Render(AdhocNotificationType type, string actorName, string taskTitle,
        string? languageCode = null)
    {
        var language = string.IsNullOrEmpty(languageCode)
                       || languageCode.StartsWith(Danish, StringComparison.OrdinalIgnoreCase)
            ? Danish
            : English;
        if (!Texts.TryGetValue((type, language), out var template))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "No push text for this notification type.");
        }

        var actor = string.IsNullOrWhiteSpace(actorName) ? NoName[language] : actorName.Trim();
        return (Fill(template.Title), Fill(template.Body));

        string Fill(string text) => text.Replace("{actor}", actor).Replace("{title}", taskTitle);
    }

    /// <summary>§15: {type}:{taskId}:{recipient}:{eventId}, the recipient as "s{siteId}".</summary>
    public static string DedupeKey(AdhocNotificationType type, int taskId, int siteId, int eventId) =>
        $"{(int)type}:{taskId}:s{siteId}:{eventId}";
}
