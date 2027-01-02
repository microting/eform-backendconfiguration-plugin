#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using MySqlConnector;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <inheritdoc />
/// <remarks>
/// <para>The hit's insert (<see cref="ControlRuleRunner"/>) decides whether a consequence exists; this only makes the
/// ones still missing, so a replay or an office repeat finishes what a crash left.</para>
/// <para>A follow-up is claimed before it is made. <c>CreateFollowUp</c>'s named lock is node-local on Galera, so it
/// is not what stops a second task: each hit is claimed with one conditional update that moves its
/// <c>Version</c> on (the compare-and-swap value) and stamps <c>UpdatedAt</c> (the claim's time), and only the
/// finisher whose update changed the row makes the follow-up. A claim older than <see cref="StaleClaimAfter"/> is a
/// claimer that crashed and is taken over; <c>CreateFollowUp</c>'s SourceRef lookup still answers with the first
/// task if that claimer had made it. A failed follow-up releases its claim, so the next finish makes it.</para>
/// <para>A reminder needs no claim: the outbox's unique key makes a repeated plan insert nothing. Reminders wait
/// behind <see cref="ControlRemindersSwitch"/>. Neither the claim nor a link writes a version row: a hit's history
/// is its insert, whose version row is repaired here when a crash lost it.</para>
/// </remarks>
public sealed class ControlRuleConsequences(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IBackendConfigurationAdhocService adhocService,
    IWorkerTagMembershipService membership,
    ILogger<ControlRuleConsequences> logger) : IControlRuleConsequences
{
    /// <summary>
    /// A follow-up claim older than this belongs to a finisher that crashed, and may be taken over. Accepted residual
    /// risk: a finisher that is only slow (its CreateFollowUp still running after this) is taken over as well. The
    /// two then ask for the same SourceRef: the take-over gets the slow one's task when that has committed, and a
    /// second task only when the slow one commits after the take-over looked. That needs a CreateFollowUp of more than
    /// two minutes, so it is accepted rather than locked against.
    /// </summary>
    internal static readonly TimeSpan StaleClaimAfter = TimeSpan.FromMinutes(2);

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The parameter the Adhoc service names when it refuses a group without members on the property.</summary>
    private const string GroupRefusedParam = "groupIds";

    /// <summary>Clock seam: a test pins "now".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// Test seam: one attempt of a hit's claim (the conditional update), given the hit and the claim's time; true when
    /// it changed the row. A test makes it throw to stand in for a Galera certification failure.
    /// </summary>
    internal Func<ControlRuleHit, DateTime, Task<bool>>? ClaimAttempt { get; set; }

    /// <summary>C1: reads one stored photo; a test replaces it (the SDK's S3 client is process-static).</summary>
    internal Func<eFormCore.Core, string, Task<System.IO.Stream>> GetFileFromStorageAsync { get; set; } =
        async (core, fileName) => (await core.GetFileFromS3Storage(fileName).ConfigureAwait(false)).ResponseStream;

    public async Task FinishAsync(int caseId, CancellationToken ct = default)
    {
        try
        {
            if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
            {
                return;
            }

            var hits = await dbContext.ControlRuleHits.AsNoTracking()
                .Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId > 0 && x.WorkflowState != Removed
                            && x.LogbookEntryId == null)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            if (hits.Count == 0)
            {
                return;
            }

            await RepairVersionsAsync(hits, ct).ConfigureAwait(false);

            var followUps = hits.Where(x => x.Action == FieldRuleAction.CreateFollowUp && x.AdhocTaskId == null)
                .ToList();
            var reminders = hits.Where(x => x.Action == FieldRuleAction.SendReminder && x.RemindOn == null).ToList();
            if (reminders.Count > 0 && !await ControlRemindersSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
            {
                // A service that does not know control_reminder would send the row as task_due: the hit waits.
                reminders = [];
            }

            if (followUps.Count == 0 && reminders.Count == 0)
            {
                return;
            }

            var facts = await FactsAsync(caseId, followUps.Concat(reminders).ToList(), ct).ConfigureAwait(false);
            foreach (var hit in followUps)
            {
                await FollowUpAsync(hit, () => ControlFollowUpModelAsync(hit, facts)).ConfigureAwait(false);
            }

            foreach (var hit in reminders)
            {
                await ReminderAsync(hit, facts).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            Failed(e, caseId, null, "consequences");
        }
    }

    /// <summary>
    /// L3: the follow-ups of a submitted logbook entry's CreateFollowUp hits, on the entry's property, made through the
    /// same claimed Adhoc create as a control's. No area (a logbook is placed per property) and no reminder (a Logbook
    /// has no SendReminder rule). Never throws: a failure is logged (ids only) and the hit waits for the next finish.
    /// </summary>
    internal async Task FinishEntryAsync(int logbookEntryId, CancellationToken ct = default)
    {
        try
        {
            var hits = await dbContext.ControlRuleHits.AsNoTracking()
                .Where(x => x.LogbookEntryId == logbookEntryId && x.FieldRuleId > 0 && x.WorkflowState != Removed
                            && x.Action == FieldRuleAction.CreateFollowUp && x.AdhocTaskId == null)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            if (hits.Count == 0)
            {
                return;
            }

            await RepairVersionsAsync(hits, ct).ConfigureAwait(false);
            var facts = await EntryFactsAsync(logbookEntryId, hits, ct).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                await FollowUpAsync(hit, () => EntryFollowUpModelAsync(hit, facts)).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            DetachPending();
            SentrySdk.CaptureException(e, scope =>
            {
                scope.SetExtra("logbookEntryId", logbookEntryId);
                scope.SetExtra("consequence", "logbook follow-up");
            });
            logger.LogError(e,
                "The follow-ups of logbook entry {LogbookEntryId} could not be made; the next finish tries again",
                logbookEntryId);
        }
    }

    /// <summary>What a logbook entry's follow-ups are made of, read once.</summary>
    private sealed record EntryFacts(
        DateOnly EntryDate,
        string LogbookName,
        string PropertyName,
        IReadOnlyDictionary<int, string> FieldLabels,
        IReadOnlyDictionary<int, string?> ActionValues);

    private async Task<EntryFacts> EntryFactsAsync(int logbookEntryId, IReadOnlyList<ControlRuleHit> hits,
        CancellationToken ct)
    {
        var entry = await dbContext.LogbookEntries.AsNoTracking().Where(x => x.Id == logbookEntryId)
            .Select(x => new { x.ControlTemplateId, x.PropertyId, x.SubmittedAt, x.CreatedAt })
            .SingleAsync(ct).ConfigureAwait(false);
        var formId = await dbContext.ControlTemplates.AsNoTracking().Where(x => x.Id == entry.ControlTemplateId)
            .Select(x => x.CheckListId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var propertyName = await dbContext.Properties.AsNoTracking().Where(x => x.Id == entry.PropertyId)
            .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var logbookName = await sdk.CheckListTranslations.AsNoTracking()
            .Where(x => x.CheckListId == formId && x.LanguageId == danishId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id).Select(x => x.Text).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var fieldIds = hits.Select(x => x.FieldId).Distinct().ToList();
        var labels = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.FieldId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.FieldId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? "");

        var ruleIds = hits.Select(x => x.FieldRuleId).Distinct().ToList();
        var values = await dbContext.FieldRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (string?)x.ActionValue, ct).ConfigureAwait(false);
        var entryDate = DateOnly.FromDateTime(
            ComplianceFutureTaskGuard.DateInCopenhagen(entry.SubmittedAt ?? entry.CreatedAt));
        return new EntryFacts(entryDate, logbookName ?? "", propertyName ?? "", labels, values);
    }

    /// <summary>The follow-up of a logbook entry's hit: titled by the logbook, with the entry's own reference.</summary>
    private async Task<AdhocFollowUpCreateModel> EntryFollowUpModelAsync(ControlRuleHit hit, EntryFacts facts)
    {
        var value = ValueOf(hit, facts.ActionValues);
        var label = facts.FieldLabels.GetValueOrDefault(hit.FieldId, "");
        var evidence = await EvidenceAsync(hit, value).ConfigureAwait(false);
        return new AdhocFollowUpCreateModel
        {
            SourceRef = ControlFollowUpText.EntrySourceRef(hit),
            PropertyId = hit.PropertyId,
            Title = ControlFollowUpText.OwnTitle(value) ?? ControlFollowUpText.Title(facts.LogbookName, label),
            Description = ControlFollowUpText.WithComment(
                ControlFollowUpText.Description(label, hit.Text, facts.PropertyName, facts.EntryDate),
                evidence.Comment),
            Photos = evidence.Photos,
            DeadlineDate = ControlFollowUpText.Deadline(facts.EntryDate, value.Days),
            CreatorName = ComplianceOfficeRegistrationService.FollowUpCreator,
            WorkerTagId = await GroupOnPropertyAsync(hit, value.WorkerTagId).ConfigureAwait(false),
            Urgent = value.Urgent,
            PropertyLocationId = null
        };
    }

    // ------------------------------------------------------------------ follow-ups

    /// <summary>The follow-up of a control's hit: titled by the control, on the control's area.</summary>
    private async Task<AdhocFollowUpCreateModel> ControlFollowUpModelAsync(ControlRuleHit hit, Facts facts)
    {
        var value = ValueOf(hit, facts.ActionValues);
        var label = facts.FieldLabels.GetValueOrDefault(hit.FieldId, "");
        var evidence = await EvidenceAsync(hit, value).ConfigureAwait(false);
        return new AdhocFollowUpCreateModel
        {
            SourceRef = ControlFollowUpText.SourceRef(hit),
            PropertyId = hit.PropertyId,
            Title = ControlFollowUpText.OwnTitle(value)
                    ?? ControlFollowUpText.Title(facts.ControlNames.GetValueOrDefault(hit.ControlTaskLinkId, ""), label),
            Description = ControlFollowUpText.WithComment(
                ControlFollowUpText.Description(label, hit.Text, facts.PropertyName,
                    facts.RoundDates.GetValueOrDefault(hit.ComplianceId, facts.AnswerDate)),
                evidence.Comment),
            Photos = evidence.Photos,
            DeadlineDate = ControlFollowUpText.Deadline(facts.AnswerDate, value.Days),
            CreatorName = ComplianceOfficeRegistrationService.FollowUpCreator,
            WorkerTagId = await GroupOnPropertyAsync(hit, value.WorkerTagId).ConfigureAwait(false),
            Urgent = value.Urgent,
            PropertyLocationId = facts.Areas.GetValueOrDefault(hit.ControlTaskLinkId)
        };
    }

    /// <summary>
    /// C1: the round's photos and comment for a follow-up whose rule carries them (<c>c=1</c>), from an app's round or
    /// a logbook entry; nothing for any other rule, so a rule saved before C1 makes today's follow-up, and nothing for
    /// an office registration. A photo that cannot be read is skipped (ids only in the log): the follow-up is still
    /// made.
    /// </summary>
    private async Task<(List<AdhocFollowUpPhotoModel> Photos, string? Comment)> EvidenceAsync(ControlRuleHit hit,
        RuleActionValue value)
    {
        if (!value.CarriesEvidence || hit.Source == ControlHitSource.Office || hit.MicrotingSdkCaseId <= 0)
        {
            return ([], null);
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var custom = await sdk.Cases.AsNoTracking().Where(x => x.Id == hit.MicrotingSdkCaseId)
            .Select(x => x.Custom).FirstOrDefaultAsync().ConfigureAwait(false);
        var photos = new List<AdhocFollowUpPhotoModel>();
        foreach (var (fileName, extension) in await ControlCaseEvidence
                     .FollowUpPhotosAsync(sdk, hit.MicrotingSdkCaseId, custom, null,
                         withLogbookFreePhotos: hit.LogbookEntryId != null).ConfigureAwait(false))
        {
            try
            {
                await using var stream = await GetFileFromStorageAsync(core, fileName).ConfigureAwait(false);
                using var bytes = new System.IO.MemoryStream();
                await stream.CopyToAsync(bytes).ConfigureAwait(false);
                if (bytes.Length > 0)
                {
                    photos.Add(new AdhocFollowUpPhotoModel
                    {
                        ContentType = ControlCaseEvidence.ContentTypeOf(extension),
                        Content = bytes.ToArray()
                    });
                }
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "A photo of case {CaseId} could not be read for the follow-up of rule hit {HitId}",
                    hit.MicrotingSdkCaseId, hit.Id);
            }
        }

        return (photos, EventsGrpcService.CommentTextOf(custom));
    }

    /// <summary>
    /// The follow-up of one CreateFollowUp hit, if this finisher wins the hit's claim. <paramref name="model"/> is
    /// built only after the claim is won, and a failure there releases the claim as a failed create does.
    /// </summary>
    private async Task FollowUpAsync(ControlRuleHit hit, Func<Task<AdhocFollowUpCreateModel>> model)
    {
        var claimedAt = UtcNow();
        if (!await TryClaimAsync(hit, claimedAt).ConfigureAwait(false))
        {
            logger.LogDebug("The follow-up of rule hit {HitId} (case {CaseId}) is being made by another request",
                hit.Id, hit.MicrotingSdkCaseId);
            return;
        }

        try
        {
            var taskId = await CreateAsync(await model().ConfigureAwait(false), hit).ConfigureAwait(false);
            await dbContext.ControlRuleHits
                .Where(x => x.Id == hit.Id && x.AdhocTaskId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AdhocTaskId, taskId), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Failed(e, hit.MicrotingSdkCaseId, hit.Id, "follow-up");
            await ReleaseAsync(hit, claimedAt).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One conditional update: true when it moved the hit from the version read to the next one, i.e. this finisher
    /// owns the follow-up. An unclaimed hit is at version 1; a claimed one is taken over only when its claim is stale.
    /// A certification failure or deadlock (Galera, <see cref="IsWriteConflict"/>) can come with no rival, so the
    /// update is tried once more; a second failure, or any other, is a lost claim (the hit waits for the next finish).
    /// </summary>
    internal async Task<bool> TryClaimAsync(ControlRuleHit hit, DateTime now)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await (ClaimAttempt ?? ClaimOnceAsync)(hit, now).ConfigureAwait(false);
            }
            catch (Exception e) when (attempt == 1 && IsWriteConflict(e))
            {
                logger.LogWarning(e, "The claim of rule hit {HitId} (case {CaseId}) hit a write conflict; tried again",
                    hit.Id, hit.MicrotingSdkCaseId);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "The claim of rule hit {HitId} (case {CaseId}) failed; another request has it",
                    hit.Id, hit.MicrotingSdkCaseId);
                return false;
            }
        }
    }

    private async Task<bool> ClaimOnceAsync(ControlRuleHit hit, DateTime now)
    {
        var read = hit.Version;
        var staleBefore = now - StaleClaimAfter;
        return await dbContext.ControlRuleHits
            .Where(x => x.Id == hit.Id && x.AdhocTaskId == null && x.Version == read
                        && (x.Version == 1 || x.UpdatedAt < staleBefore))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Version, read + 1)
                .SetProperty(x => x.UpdatedAt, now), CancellationToken.None)
            .ConfigureAwait(false) == 1;
    }

    /// <summary>
    /// MariaDB 1213 anywhere in the chain (the execution strategy wraps what it gave up on): a deadlock, or a Galera
    /// certification failure, which the server reports as the same error.
    /// </summary>
    internal static bool IsWriteConflict(Exception? e)
    {
        for (; e != null; e = e.InnerException)
        {
            if (e is MySqlException { ErrorCode: MySqlErrorCode.LockDeadlock })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>After a failed follow-up: this finisher's claim is made stale, so the next finish takes it over.</summary>
    private async Task ReleaseAsync(ControlRuleHit hit, DateTime claimedAt)
    {
        try
        {
            var released = claimedAt - StaleClaimAfter - TimeSpan.FromSeconds(1);
            await dbContext.ControlRuleHits
                .Where(x => x.Id == hit.Id && x.AdhocTaskId == null && x.Version == hit.Version + 1
                            && x.UpdatedAt == claimedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, released), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // The claim then turns stale by itself.
            logger.LogWarning(e, "The claim of rule hit {HitId} (case {CaseId}) could not be released", hit.Id,
                hit.MicrotingSdkCaseId);
        }
    }

    /// <summary>
    /// The rule's group when it has a live member on the property; otherwise none, and the follow-up goes to
    /// "Til fordeling" instead of failing on every finish (a template is rolled out to properties where the group may
    /// be empty).
    /// </summary>
    private async Task<int?> GroupOnPropertyAsync(ControlRuleHit hit, int? workerTagId)
    {
        if (workerTagId is not { } tagId)
        {
            return null;
        }

        var members = await membership.GetLiveMemberSiteIdsOnPropertyAsync([tagId], hit.PropertyId,
            CancellationToken.None).ConfigureAwait(false);
        if (members.Count > 0)
        {
            return tagId;
        }

        logger.LogInformation(
            "Worker group {WorkerTagId} has no live member on property {PropertyId}: the follow-up of rule hit {HitId} "
            + "(case {CaseId}) goes to Til fordeling", tagId, hit.PropertyId, hit.Id, hit.MicrotingSdkCaseId);
        return null;
    }

    /// <summary>
    /// The task's id. A group the Adhoc service refuses (it lost its last member on the property since it was checked)
    /// gives "Til fordeling"; a follow-up of the hit that was made and deleted since is the hit's task (it is not made
    /// again). A rule's follow-up has no assignee, so the group is the only recipient that can be refused.
    /// </summary>
    private async Task<int> CreateAsync(AdhocFollowUpCreateModel model, ControlRuleHit hit)
    {
        try
        {
            return (await adhocService.CreateFollowUp(model).ConfigureAwait(false)).Id;
        }
        // Only the group refusal (ValidateRecipientsAsync names its "groupIds" parameter): another ArgumentException
        // is a fault of the model, which "Til fordeling" would not cure.
        catch (ArgumentException e) when (model.WorkerTagId != null && e.ParamName == GroupRefusedParam)
        {
            logger.LogInformation(e,
                "Worker group {WorkerTagId} was refused for the follow-up of rule hit {HitId} (case {CaseId}); it goes "
                + "to Til fordeling", model.WorkerTagId, hit.Id, hit.MicrotingSdkCaseId);
            DetachPending();
            model.WorkerTagId = null;
            return (await adhocService.CreateFollowUp(model).ConfigureAwait(false)).Id;
        }
        catch (AdhocTaskNotFoundException e)
        {
            logger.LogInformation(
                "The follow-up {TaskId} of rule hit {HitId} (case {CaseId}) was deleted since it was made; not made "
                + "again", e.TaskId, hit.Id, hit.MicrotingSdkCaseId);
            return e.TaskId;
        }
    }

    // ------------------------------------------------------------------ reminders

    /// <summary>
    /// The reminder of one SendReminder hit to the case's worker, on the answer date + days from 07:00 to 20:00
    /// property time. A day whose 20:00 has passed plans nothing (the deliverer would only expire it); either way the
    /// day is kept on the hit.
    /// </summary>
    private async Task ReminderAsync(ControlRuleHit hit, Facts facts)
    {
        try
        {
            var day = facts.AnswerDate.AddDays(ValueOf(hit, facts.ActionValues).Days);
            await PlanReminderAsync(hit, facts, day).ConfigureAwait(false);

            var remindOn = (DateTime?)day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            await dbContext.ControlRuleHits
                .Where(x => x.Id == hit.Id && x.RemindOn == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RemindOn, remindOn), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Failed(e, hit.MicrotingSdkCaseId, hit.Id, "reminder");
        }
    }

    /// <summary>The reminder's outbox row, unless it has no worker or task to go to or its day has passed.</summary>
    private async Task PlanReminderAsync(ControlRuleHit hit, Facts facts, DateOnly day)
    {
        var areaRulePlanningId = facts.Links.GetValueOrDefault(hit.ControlTaskLinkId)?.AreaRulePlanningId ?? 0;
        if (facts.SiteId is not ({ } siteId and > 0) || areaRulePlanningId <= 0)
        {
            logger.LogInformation(
                "The reminder of rule hit {HitId} (case {CaseId}) has no worker or no task to go to; not planned",
                hit.Id, hit.MicrotingSdkCaseId);
            return;
        }

        var now = UtcNow();
        var (sendAt, lastAt) = ControlReminderTimes.For(day, facts.Zone);
        if (lastAt <= now)
        {
            logger.LogInformation("The reminder day of rule hit {HitId} (case {CaseId}) has passed; not planned",
                hit.Id, hit.MicrotingSdkCaseId);
            return;
        }

        await TaskNotificationOutbox.PlanAsync(dbContext,
        [
            new TaskNotificationPlan(siteId, hit.PropertyId, areaRulePlanningId,
                day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
                TaskNotificationKinds.ControlReminder, lastAt, sendAt,
                ControlFollowUpText.ReminderTitle(facts.ControlNames.GetValueOrDefault(hit.ControlTaskLinkId, "")),
                ControlFollowUpText.ReminderBody(facts.FieldLabels.GetValueOrDefault(hit.FieldId, ""),
                    facts.PropertyName))
        ], now, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>The rule's action value; one that cannot be read (never saved so) is the office's 7 days.</summary>
    private RuleActionValue ValueOf(ControlRuleHit hit, IReadOnlyDictionary<int, string?> actionValues)
    {
        if (RuleActionValue.TryParse(actionValues.GetValueOrDefault(hit.FieldRuleId), out var value))
        {
            return value;
        }

        logger.LogWarning("Rule {RuleId} of rule hit {HitId} has no readable action value; {Days} days are used",
            hit.FieldRuleId, hit.Id, ComplianceOfficeRegistrationService.FollowUpDays);
        return new RuleActionValue(ComplianceOfficeRegistrationService.FollowUpDays, null, false);
    }

    // ------------------------------------------------------------------ the version rows

    /// <summary>
    /// A hit stored without its version row (a failure between the hit's two saves) gets the row its insert would have
    /// written. The runner's pre-read treats such a hit as recorded, so this is the only place that repairs it.
    /// </summary>
    private async Task RepairVersionsAsync(IReadOnlyList<ControlRuleHit> hits, CancellationToken ct)
    {
        try
        {
            var ids = hits.Select(x => x.Id).ToList();
            var versioned = (await dbContext.ControlRuleHitVersions.AsNoTracking()
                    .Where(x => ids.Contains(x.ControlRuleHitId))
                    .Select(x => x.ControlRuleHitId)
                    .Distinct()
                    .ToListAsync(ct).ConfigureAwait(false))
                .ToHashSet();
            var missing = hits.Where(x => !versioned.Contains(x.Id)).ToList();
            if (missing.Count == 0)
            {
                return;
            }

            foreach (var hit in missing)
            {
                dbContext.ControlRuleHitVersions.Add(InsertVersionOf(hit));
            }

            await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
            logger.LogInformation("Repaired the version rows of rule hits {HitIds} (case {CaseId})",
                string.Join(",", missing.Select(x => x.Id)), hits[0].MicrotingSdkCaseId);
        }
        catch (Exception e)
        {
            DetachPending();
            logger.LogWarning(e, "The version rows of the rule hits of case {CaseId} could not be repaired",
                hits[0].MicrotingSdkCaseId);
        }
    }

    /// <summary>The version row <see cref="PnBase.Create"/> writes for a new hit.</summary>
    internal static ControlRuleHitVersion InsertVersionOf(ControlRuleHit hit) => new()
    {
        ControlRuleHitId = hit.Id,
        ControlTaskLinkId = hit.ControlTaskLinkId,
        PropertyId = hit.PropertyId,
        ComplianceId = hit.ComplianceId,
        MicrotingSdkCaseId = hit.MicrotingSdkCaseId,
        FieldId = hit.FieldId,
        FieldRuleId = hit.FieldRuleId,
        Action = hit.Action,
        Source = hit.Source,
        EvidenceMissing = hit.EvidenceMissing,
        AdhocTaskId = null,
        LogbookEntryId = hit.LogbookEntryId,
        RemindOn = null,
        Text = hit.Text,
        Version = 1,
        WorkflowState = Constants.WorkflowStates.Created,
        CreatedAt = hit.CreatedAt,
        UpdatedAt = hit.CreatedAt,
        CreatedByUserId = hit.CreatedByUserId,
        UpdatedByUserId = hit.CreatedByUserId
    };

    // ------------------------------------------------------------------ facts

    /// <summary>What the consequences of a case's hits are made of, read once.</summary>
    private sealed record Facts(
        DateOnly AnswerDate,
        int? SiteId,
        string PropertyName,
        TimeZoneInfo Zone,
        IReadOnlyDictionary<int, ControlTaskLink> Links,
        IReadOnlyDictionary<int, int?> Areas,
        IReadOnlyDictionary<int, string> ControlNames,
        IReadOnlyDictionary<int, string> FieldLabels,
        IReadOnlyDictionary<int, DateOnly> RoundDates,
        IReadOnlyDictionary<int, string?> ActionValues);

    private async Task<Facts> FactsAsync(int caseId, IReadOnlyList<ControlRuleHit> hits, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);

        // The answer date, as 4a's office follow-ups read it.
        var sdkCase = await sdk.Cases.AsNoTracking().Where(x => x.Id == caseId)
            .Select(x => new { x.SiteId, x.DoneAtUserModifiable, x.DoneAt })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var answeredAt = sdkCase?.DoneAtUserModifiable ?? sdkCase?.DoneAt ?? UtcNow();
        var answerDate = DateOnly.FromDateTime(ComplianceFutureTaskGuard.DateInCopenhagen(answeredAt));

        var propertyId = hits[0].PropertyId;
        var property = await dbContext.Properties.AsNoTracking().Where(x => x.Id == propertyId)
            .Select(x => new { x.Name, x.TimeZone })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        var linkIds = hits.Select(x => x.ControlTaskLinkId).Distinct().ToList();
        var links = await dbContext.ControlTaskLinks.AsNoTracking().Where(x => linkIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var controlNames = new Dictionary<int, string>();
        foreach (var link in links.Values)
        {
            controlNames[link.Id] = await ControlNaming.NameAsync(dbContext, link, danishId, ct).ConfigureAwait(false);
        }

        var fieldIds = hits.Select(x => x.FieldId).Distinct().ToList();
        var labels = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.FieldId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.FieldId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? "");

        var complianceIds = hits.Select(x => x.ComplianceId).Distinct().ToList();
        var roundDates = (await dbContext.Compliances.AsNoTracking().Where(x => complianceIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Deadline })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => DateOnly.FromDateTime(x.Deadline));

        // The rule in any state: it may have been removed from the template since the round was answered.
        var ruleIds = hits.Select(x => x.FieldRuleId).Distinct().ToList();
        var values = await dbContext.FieldRules.AsNoTracking().Where(x => ruleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => (string?)x.ActionValue, ct).ConfigureAwait(false);

        var areas = await ControlFollowUpArea.OfAsync(dbContext, propertyId, links.Values, ct).ConfigureAwait(false);
        return new Facts(answerDate, sdkCase?.SiteId, property?.Name ?? "", PropertyTimeZones.Resolve(property?.TimeZone),
            links, areas, controlNames, labels, roundDates, values);
    }

    // ------------------------------------------------------------------ failures

    /// <summary>Identifiers only: a hit's text, the answers and the comment are free text and may name people.</summary>
    private void Failed(Exception e, int caseId, int? hitId, string what)
    {
        DetachPending();
        SentrySdk.CaptureException(e, scope =>
        {
            scope.SetExtra("caseId", caseId);
            scope.SetExtra("hitId", hitId);
            scope.SetExtra("consequence", what);
        });
        logger.LogError(e,
            "The control rule {Consequence} of case {CaseId} (hit {HitId}) could not be made; the next finish tries again",
            what, caseId, hitId);
    }

    /// <summary>
    /// Leaves nothing unsaved in the request's shared context after a failure (the completion and the office
    /// registration have saved everything before the consequences run).
    /// </summary>
    private void DetachPending()
    {
        try
        {
            foreach (var entry in dbContext.ChangeTracker.Entries()
                         .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not detach the unsaved rows of a control rule consequence");
        }
    }
}
