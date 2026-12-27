#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Helpers;
using Leder;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Notifications;

/// <summary>
/// The push triggers of §15 (D-14): create with recipients, Udsend / Udsend igen, Reassign, Markér udført, a
/// submission to the leaders (push or e-mail) and a comment. UpdateTask is not a trigger (D-14), so an old app adding
/// assignees through it notifies nobody. Overdue rows are written by the service plugin.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>
    /// Queues <paramref name="type"/> for <paramref name="recipients"/> minus the actor's own sites, in the recipients'
    /// languages, keyed on <paramref name="eventId"/>. Nothing while AdhocDispatchPushEnabled is off (J10).
    /// </summary>
    private Task QueuePushAsync(AdhocAccess access, AdhocNotificationType type, AdhocTaskEntity task, int eventId,
        IEnumerable<int> recipients) =>
        AdhocNotificationOutbox.EnqueueAsync(dbContext, access, type, task, eventId, recipients,
            Clock.GetUtcNow().UtcDateTime, SiteLanguageCodesAsync);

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

    /// <summary>
    /// Submit to Til fordeling (§15): the live leaders on the task's property, minus the actor's sites. A leader with a
    /// live Adhoc app token gets a push (their own categories and quiet hours apply when it is sent); any other leader
    /// gets e-mail (only while AdhocDispatchEmailEnabled is on) by the mode of the web user with the worker's address (none, at once, or in the next daily summary),
    /// and nothing without a usable address. Keyed on the Submitted event.
    /// </summary>
    private async Task QueueSubmittedAsync(AdhocAccess access, AdhocTaskEntity task, AdhocTaskEvent submitted)
    {
        var pushOn = await AdhocSettings.IsDispatchPushEnabledAsync(dbContext);
        var emailOn = await AdhocSettings.IsDispatchEmailEnabledAsync(dbContext);
        if (!pushOn && !emailOn)
        {
            return;
        }

        var propertySites = await dbContext.PropertyWorkers.AsNoTracking()
            .Where(pw => pw.PropertyId == task.PropertyId && pw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(pw => pw.WorkerId)
            .Distinct()
            .ToListAsync();
        // Leader push and e-mail go to the worker, as the app does: a role leader counts (R17a).
        var leaders = (await LederAssignmentStore.AppLederSiteIdsAsync(dbContext, propertySites))
            .Where(site => !access.IsOwnSite(site))
            .Order()
            .ToList();
        if (leaders.Count == 0)
        {
            return;
        }

        var withApp = (await dbContext.DeviceTokens.AsNoTracking()
                .Where(t => t.AppId == DeviceAppIds.Adhoc && leaders.Contains(t.SdkSiteId)
                            && t.WorkflowState != Constants.WorkflowStates.Removed
                            && t.FcmToken != null && t.FcmToken != "")
                .Select(t => t.SdkSiteId)
                .ToListAsync())
            .ToHashSet();

        List<AdhocRecipient> recipients = [];
        foreach (var site in leaders)
        {
            if (withApp.Contains(site))
            {
                recipients.Add(new AdhocRecipient(site, AdhocNotificationChannel.Push));
                continue;
            }

            if (!emailOn || leaderEmails == null)
            {
                continue;
            }

            var (email, userId, mode) = await leaderEmails.ResolveAsync(site);
            if (email != null && mode != AdhocEmailMode.None)
            {
                recipients.Add(new AdhocRecipient(site, AdhocNotificationChannel.Email, email, userId,
                    Summary: mode == AdhocEmailMode.DailySummary));
            }
        }

        var now = Clock.GetUtcNow().UtcDateTime;
        var summaryAt = recipients.Any(r => r.Summary)
            ? AdhocNotificationOutbox.NextSummaryUtc(now, await AdhocTimeZone.ResolveAsync(dbContext))
            : (System.DateTime?)null;
        await AdhocNotificationOutbox.EnqueueAsync(dbContext, access, AdhocNotificationType.SubmittedToLeaders, task,
            submitted.Id.ToString(), recipients, now, SiteLanguageCodesAsync, summaryAt);
    }

    /// <summary>
    /// Comment (§15): the task's effective recipients and its creator when a worker, minus the author's sites, keyed on
    /// the comment. A recipient with an unsent Comment push for the task gets no second one (one per task and person).
    /// </summary>
    private async Task QueueCommentAsync(AdhocAccess access, AdhocTaskEntity task, AdhocTaskComment comment)
    {
        if (!await AdhocSettings.IsDispatchPushEnabledAsync(dbContext))
        {
            return;
        }

        var recipients = await EffectiveRecipientsAsync(task.PropertyId, await LoadAssignedWorkerIdsAsync(task.Id),
            await LoadGroupIdsAsync(task.Id), task.ExecutionRule);
        if (task.CreatedByKind == AdhocActorKind.Worker && task.CreatedByWorkerId > 0)
        {
            recipients.Add(task.CreatedByWorkerId);
        }

        var waiting = await dbContext.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == task.Id && n.Type == AdhocNotificationType.Comment
                        && n.Status == AdhocNotificationStatus.Pending && n.RecipientSiteId != null)
            .Select(n => n.RecipientSiteId!.Value)
            .ToListAsync();
        recipients.ExceptWith(waiting);

        await QueuePushAsync(access, AdhocNotificationType.Comment, task, comment.Id, recipients);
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
