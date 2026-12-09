#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Notifications;

/// <summary>
/// The push triggers of §15 (D-14) that ship in S5: create with recipients, Udsend / Udsend igen, Reassign and
/// Markér udført. UpdateTask is not a trigger (D-14), so an old app adding assignees through it notifies nobody.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>
    /// Queues <paramref name="type"/> for <paramref name="recipients"/> minus the actor's own sites, in the recipients'
    /// languages, keyed on <paramref name="eventId"/>. Nothing while AdhocDispatchPushEnabled is off (J10).
    /// </summary>
    private async Task QueuePushAsync(AdhocAccess access, AdhocNotificationType type, AdhocTaskEntity task,
        int eventId, IEnumerable<int> recipients)
    {
        var sites = AdhocNotificationOutbox.Recipients(access, recipients);
        if (sites.Count == 0 || !await AdhocSettings.IsDispatchPushEnabledAsync(dbContext))
        {
            return;
        }

        await AdhocNotificationOutbox.EnqueueAsync(dbContext, access, type, task, eventId, sites,
            Clock.GetUtcNow().UtcDateTime, await SiteLanguageCodesAsync(sites));
    }

    /// <summary>
    /// Markér udført (§15): CompletedToCreator to the creator when it is a worker, and to the dispatching leader (J18:
    /// the site of the latest Dispatched/Redispatched event) when that is someone else. Never to the completer.
    /// </summary>
    private async Task QueueCompletedAsync(AdhocAccess access, AdhocTaskEntity task, AdhocTaskEvent completed)
    {
        List<int> recipients = [];
        if (task.CreatedByKind == AdhocActorKind.Worker && task.CreatedByWorkerId > 0)
        {
            recipients.Add(task.CreatedByWorkerId);
        }

        var leader = await dbContext.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == task.Id
                        && (e.Type == AdhocEventType.Dispatched || e.Type == AdhocEventType.Redispatched))
            .OrderByDescending(e => e.Id)
            .Select(e => e.ActorSiteId)
            .FirstOrDefaultAsync();
        if (leader is > 0)
        {
            recipients.Add(leader.Value);
        }

        await QueuePushAsync(access, AdhocNotificationType.CompletedToCreator, task, completed.Id, recipients);
    }

    /// <summary>SDK language code per site; empty without a core (the outbox then renders Danish).</summary>
    private async Task<Dictionary<int, string>> SiteLanguageCodesAsync(IReadOnlyCollection<int> siteIds)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        if (core == null)
        {
            return [];
        }

        await using var sdk = core.DbContextHelper.GetDbContext();
        var ids = siteIds.ToList();
        return await (from site in sdk.Sites.AsNoTracking()
                join language in sdk.Languages.AsNoTracking() on site.LanguageId equals language.Id
                where ids.Contains(site.Id)
                select new { site.Id, language.LanguageCode })
            .ToDictionaryAsync(x => x.Id, x => x.LanguageCode ?? "");
    }
}
