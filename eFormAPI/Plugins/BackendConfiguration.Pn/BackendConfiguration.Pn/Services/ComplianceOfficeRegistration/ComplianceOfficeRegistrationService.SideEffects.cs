#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ControlRules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Sentry;
using Errors = BackendConfiguration.Pn.Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationErrors;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>
/// What is written after the reply succeeded: the registrar and the deviations, then the follow-ups. The round is
/// done by then, so none of it fails the request or is cancelled with it; a failure becomes a warning.
/// </summary>
internal sealed partial class ComplianceOfficeRegistrationService
{
    /// <summary>The follow-up's creator.</summary>
    internal const string FollowUpCreator = "Compliance (ny)";

    /// <summary>A follow-up is due this many days after the done date.</summary>
    internal const int FollowUpDays = 7;

    /// <summary>The width of <c>ControlOfficeRegistration.RegisteredByName</c>.</summary>
    internal const int RegisteredByNameMaxLength = 250;

    private const string TitleSeparator = " – ";

    /// <summary>Times the registrar and the deviations are tried before the request settles for a warning.</summary>
    private const int RecordAttempts = 2;

    /// <summary>Test seam: runs inside each attempt to record the registration, before it writes.</summary>
    internal Func<Task>? BeforeRecord { get; set; }

    /// <summary>Test seam: runs after an attempt's transaction committed (its answer lost, as a test makes it).</summary>
    internal Func<Task>? AfterRecord { get; set; }

    /// <summary>Who registers: the user's id and name, the name cut to its column.</summary>
    private sealed record Registrar(int UserId, string Name);

    private async Task<Registrar> RegistrarAsync()
    {
        var name = (await userService.GetCurrentUserFullName().ConfigureAwait(false))?.Trim() ?? "";
        return new Registrar(userService.UserId,
            name.Length > RegisteredByNameMaxLength ? name[..RegisteredByNameMaxLength] : name);
    }

    /// <summary>
    /// The registrar and the deviations, in one transaction, tried twice. A second attempt that finds the
    /// registration already stored (the first commit landed, its answer did not) is a success. False when both
    /// attempts failed: the round stays done, Sentry and the log get its identifiers (<see cref="RecordFailedFacts"/>),
    /// and the warning asks the office to make the follow-ups by hand.
    /// </summary>
    private async Task<bool> RecordAsync(int linkId, Compliance compliance, Registrar registrar, string? rawNote,
        IReadOnlyList<OfficeDeviation> deviations)
    {
        var userId = registrar.UserId;
        var name = registrar.Name;
        var note = rawNote?.Trim();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (attempt > 1 && await RegisteredAsync(compliance.MicrotingSdkCaseId, CancellationToken.None)
                        .ConfigureAwait(false))
                {
                    return true;
                }

                await AdhocWrite.InTransactionAsync(dbContext, async () =>
                {
                    if (BeforeRecord != null)
                    {
                        await BeforeRecord().ConfigureAwait(false);
                    }

                    await new ControlOfficeRegistration
                    {
                        MicrotingSdkCaseId = compliance.MicrotingSdkCaseId,
                        RegisteredByUserId = userId,
                        RegisteredByName = name,
                        RegisteredAt = UtcNow(),
                        Note = string.IsNullOrEmpty(note) ? null : note,
                        CreatedByUserId = userId,
                        UpdatedByUserId = userId
                    }.Create(dbContext).ConfigureAwait(false);
                    foreach (var deviation in deviations)
                    {
                        await new ControlRuleHit
                        {
                            ControlTaskLinkId = linkId,
                            PropertyId = compliance.PropertyId,
                            ComplianceId = compliance.Id,
                            MicrotingSdkCaseId = compliance.MicrotingSdkCaseId,
                            FieldId = deviation.FieldId,
                            FieldRuleId = 0,
                            Action = FieldRuleAction.CreateFollowUp,
                            Source = ControlHitSource.Office,
                            Text = deviation.Note,
                            CreatedByUserId = userId,
                            UpdatedByUserId = userId
                        }.Create(dbContext).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
                if (AfterRecord != null)
                {
                    await AfterRecord().ConfigureAwait(false);
                }

                return true;
            }
            catch (Exception e)
            {
                dbContext.ChangeTracker.Clear();
                if (attempt < RecordAttempts)
                {
                    logger.LogWarning(e, "Recording the office registration of case {CaseId} failed; trying again",
                        compliance.MicrotingSdkCaseId);
                    continue;
                }

                // Identifiers only: a note is free text and may name people, so it never reaches Sentry or the log
                // (the host also sends error logs to Sentry). The office is told to enter the deviations again.
                var facts = RecordFailedFacts(compliance, userId, deviations);
                SentrySdk.CaptureException(e, scope =>
                {
                    foreach (var (key, value) in facts)
                    {
                        scope.SetExtra(key, value);
                    }
                });
                logger.LogError(e,
                    "The office registration of case {CaseId} (compliance {ComplianceId}) was replied but could not be "
                    + "recorded; registrar user {UserId}; deviation field ids: {DeviationFieldIds}",
                    facts["caseId"], facts["complianceId"], facts["registeredByUserId"], facts["deviationFieldIds"]);
                return false;
            }
        }
    }

    /// <summary>What Sentry and the log get when the record is lost: identifiers only, never a note or a name.</summary>
    internal static IReadOnlyDictionary<string, object> RecordFailedFacts(Compliance compliance, int userId,
        IReadOnlyList<OfficeDeviation> deviations) => new Dictionary<string, object>
    {
        ["caseId"] = compliance.MicrotingSdkCaseId,
        ["complianceId"] = compliance.Id,
        ["registeredByUserId"] = userId,
        ["deviationFieldIds"] = string.Join(",", deviations.Select(d => d.FieldId))
    };

    /// <summary>
    /// Makes the follow-up of every office hit of the case that has none yet, then answers with all of them. A
    /// follow-up that fails is logged and warned about; its hit waits for the next POST. Two POSTs that run this at
    /// once ask for the same SourceRef, which the Adhoc service answers with its first task.
    /// </summary>
    private async Task<OperationDataResult<OfficeRegistrationResultModel>> FinishAsync(int caseId,
        bool alreadyRegistered, IReadOnlyList<string> warnings)
    {
        var ct = CancellationToken.None;
        var allWarnings = warnings.ToList();
        List<int> taskIds = [];
        try
        {
            var pending = await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                // Office deviations only: the office's rule hits (part 4b) are made, unassigned, by the rule run.
                .Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId == 0)
                .Where(ControlFollowUpRules.Owed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            if (pending.Count > 0 && await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                    .Where(x => x.MicrotingSdkCaseId == caseId)
                    .AnyAsync(ControlFollowUpRules.AppRuled, ct).ConfigureAwait(false))
            {
                // Part 4b: the worker completed the round in the app too (it raced the reply), and its rule hits make
                // the follow-ups (claimed per hit, so once): the office's would double them.
                logger.LogInformation(
                    "Case {CaseId} was completed in the app too; its office deviations {HitIds} get no follow-up",
                    caseId, string.Join(",", pending.Select(x => x.Id)));
                pending = [];
            }

            if (pending.Count > 0)
            {
                var facts = await FollowUpFactsAsync(caseId, pending, ct).ConfigureAwait(false);
                foreach (var hit in pending)
                {
                    if (!await FollowUpAsync(hit, facts, ct).ConfigureAwait(false))
                    {
                        allWarnings.Add(localization.GetString(Errors.FollowUpFailed));
                    }
                }
            }

            taskIds = await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                .Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId == 0 && x.WorkflowState != Removed
                            && x.AdhocTaskId != null)
                .OrderBy(x => x.Id)
                .Select(x => x.AdhocTaskId!.Value)
                .ToListAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // The hits are stored: the next POST finds them and finishes.
            SentrySdk.CaptureException(e);
            logger.LogError(e, "The follow-ups of case {CaseId} could not be made", caseId);
            dbContext.ChangeTracker.Clear();
            allWarnings.Add(localization.GetString(Errors.FollowUpFailed));
        }

        return new OperationDataResult<OfficeRegistrationResultModel>(true, new OfficeRegistrationResultModel
        {
            CaseId = caseId,
            FollowUpTaskIds = taskIds.Distinct().ToList(),
            AlreadyRegistered = alreadyRegistered,
            Warnings = allWarnings.Distinct().ToList()
        });
    }

    /// <summary>One hit's follow-up, its task id kept on the hit; false (logged) when it could not be made.</summary>
    private async Task<bool> FollowUpAsync(ControlRuleHit hit, FollowUpFacts facts, CancellationToken ct)
    {
        try
        {
            var task = await adhocService.CreateFollowUp(new AdhocFollowUpCreateModel
            {
                SourceRef = $"ctl:{hit.ComplianceId}:{hit.FieldId}:{hit.FieldRuleId}",
                PropertyId = hit.PropertyId,
                Title = FollowUpTitle(facts.ControlNames.GetValueOrDefault(hit.ControlTaskLinkId, ""),
                    facts.FieldLabels.GetValueOrDefault(hit.FieldId, "")),
                Description = $"{hit.Text} · {facts.PropertyName}",
                AssigneeSiteId = facts.WorkerSiteId,
                DeadlineDate = facts.DoneDate.AddDays(FollowUpDays),
                CreatorName = FollowUpCreator,
                PropertyLocationId = facts.Areas.GetValueOrDefault(hit.ControlTaskLinkId)
            }).ConfigureAwait(false);
            var tracked = await dbContext.ControlRuleHits.SingleAsync(x => x.Id == hit.Id, ct).ConfigureAwait(false);
            tracked.AdhocTaskId = task.Id;
            await tracked.Update(dbContext).ConfigureAwait(false);
            return true;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "The follow-up of hit {HitId} (case {CaseId}) could not be made", hit.Id,
                hit.MicrotingSdkCaseId);
            dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    private sealed record FollowUpFacts(
        string PropertyName,
        IReadOnlyDictionary<int, string> ControlNames,
        IReadOnlyDictionary<int, int?> Areas,
        IReadOnlyDictionary<int, string> FieldLabels,
        int? WorkerSiteId,
        DateOnly DoneDate);

    /// <summary>
    /// What the follow-ups of the case's hits are made of, read once: names, the controls' areas, the worker and the
    /// done date.
    /// </summary>
    private async Task<FollowUpFacts> FollowUpFactsAsync(int caseId, IReadOnlyList<ControlRuleHit> hits,
        CancellationToken ct)
    {
        var propertyId = hits[0].PropertyId;
        var propertyName = await dbContext.Properties.AsNoTracking().Where(x => x.Id == propertyId)
            .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "";
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);

        var linkIds = hits.Select(x => x.ControlTaskLinkId).Distinct().ToList();
        var links = await dbContext.ControlTaskLinks.AsNoTracking().Where(x => linkIds.Contains(x.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        var controlNames = new Dictionary<int, string>();
        foreach (var link in links)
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

        var sdkCase = await sdk.Cases.AsNoTracking().Where(x => x.Id == caseId)
            .Select(x => new { x.SiteId, x.DoneAtUserModifiable, x.DoneAt })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var doneAt = sdkCase?.DoneAtUserModifiable ?? sdkCase?.DoneAt ?? UtcNow();
        var areas = await ControlFollowUpArea.OfAsync(dbContext, propertyId, links, ct).ConfigureAwait(false);
        return new FollowUpFacts(propertyName, controlNames, areas, labels, sdkCase?.SiteId,
            DateOnly.FromDateTime(ComplianceFutureTaskGuard.DateInCopenhagen(doneAt)));
    }

    /// <summary>"&lt;kontrol&gt; – &lt;felt&gt;", at most the Adhoc title's width; the control's part is shortened first.</summary>
    internal static string FollowUpTitle(string control, string field)
    {
        var max = AdhocFollowUp.TitleMaxLength;
        var title = $"{control}{TitleSeparator}{field}";
        if (title.Length <= max)
        {
            return title;
        }

        var room = max - TitleSeparator.Length - field.Length;
        return room >= 2 ? $"{control[..(room - 1)]}…{TitleSeparator}{field}" : title[..max];
    }
}
