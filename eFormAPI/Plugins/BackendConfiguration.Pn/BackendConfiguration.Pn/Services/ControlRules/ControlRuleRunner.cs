#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <inheritdoc />
/// <remarks>
/// Every row is read in any state: the compliance is soft-deleted by the completion, the case by its CaseDelete, and
/// an offline round can arrive after its form version was retired or its link regenerated or removed. The
/// <c>ControlRuleHits</c> key (case, field, rule) is the idempotency authority: hits already there are not inserted
/// again, and an insert another request won is skipped and detached, so the shared context of the request holds
/// nothing a later save would fail on.
/// </remarks>
public sealed class ControlRuleRunner(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlFormFields controlFormFields,
    ILogger<ControlRuleRunner> logger,
    // Part 4b, step 4: the follow-ups and reminders of the case's hits. Null (fixtures only) writes the hits only.
    IControlRuleConsequences? consequences = null) : IControlRuleRunner
{
    /// <summary>The width of <see cref="ControlRuleHit.Text"/>.</summary>
    internal const int TextLength = 1000;

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string CheckedText = "Ja";
    private const string UncheckedText = "Nej";

    private static readonly IReadOnlyDictionary<(int FieldId, string Key), string> NoOptionTexts =
        new Dictionary<(int, string), string>();

    /// <summary>Called just before each hit is inserted; a test makes another request win the key there.</summary>
    internal Func<ControlRuleHit, Task>? BeforeInsertAsync { get; set; }

    public async Task RunAsync(ControlRuleRun run, CancellationToken ct = default)
    {
        try
        {
            if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
            {
                return;
            }

            var isControlCase = await RunSwitchedOnAsync(run, ct).ConfigureAwait(false);

            // Step 4: also when this run added nothing, so a replay or an office repeat finishes what a crash left;
            // only for a control case, so an ordinary completion never reads the part-4 tables.
            if (isControlCase && consequences != null)
            {
                await consequences.FinishAsync(run.CaseId, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            DetachUnsavedHits();
            logger.LogWarning(
                "The control rule run of case {CaseId} (compliance {ComplianceId}, source {Source}) was cancelled; "
                + "a replay runs it again", run.CaseId, run.ComplianceId, run.Source);
        }
        catch (Exception e)
        {
            DetachUnsavedHits();
            // Identifiers only: answers, the comment and the note are free text and may name people.
            SentrySdk.CaptureException(e, scope =>
            {
                scope.SetExtra("caseId", run.CaseId);
                scope.SetExtra("complianceId", run.ComplianceId);
                scope.SetExtra("source", run.Source.ToString());
            });
            logger.LogError(e,
                "The control rule run of case {CaseId} (compliance {ComplianceId}, source {Source}) failed; "
                + "a replay runs it again", run.CaseId, run.ComplianceId, run.Source);
        }
    }

    /// <summary>
    /// Writes the run's missing hits. True for a control case (a control form whose round has a control link), the
    /// only case whose hits are read or written; false for anything else, which touches no part-4 table.
    /// </summary>
    private async Task<bool> RunSwitchedOnAsync(ControlRuleRun run, CancellationToken ct)
    {
        var compliance = await dbContext.Compliances.AsNoTracking()
            .Where(x => x.Id == run.ComplianceId)
            .Select(x => new { x.PlanningId, x.PropertyId })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (compliance == null)
        {
            return false;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.AsNoTracking()
            .Where(x => x.Id == run.CaseId)
            .Select(x => new { x.CheckListId, x.Custom })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (sdkCase?.CheckListId is not { } formId)
        {
            return false;
        }

        var root = await sdk.CheckLists.AsNoTracking()
            .Where(x => x.Id == formId)
            .Select(x => x.ParentId ?? x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (!await controlFormFields.IsControlFormAsync(root, ct).ConfigureAwait(false))
        {
            return false;
        }

        // The control of the round's planning: live first, then the latest generation.
        var linkId = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.ItemPlanningId == compliance.PlanningId && x.PropertyId == compliance.PropertyId)
            .OrderBy(x => x.WorkflowState == Removed)
            .ThenByDescending(x => x.Generation)
            .ThenByDescending(x => x.Id)
            .Select(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (linkId == 0)
        {
            return false;
        }

        // A field left out of the round has no answer, and is not "unchecked" either: it fires nothing.
        var leftOut = await LeftOutFields.ReadAsync(core, run.CaseId, logger, ct).ConfigureAwait(false);
        var roundFieldIds = (await sdk.Fields.AsNoTracking()
                .Where(f => f.CheckListId == root || f.CheckList.ParentId == root)
                .Select(f => f.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(id => !leftOut.Contains(id))
            .ToList();
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var facts = await controlFormFields.ReadAsync(roundFieldIds, danishId, withRules: true, ct)
            .ConfigureAwait(false);
        var ruleFields = facts.Values.Where(x => x.Rules.Count > 0).OrderBy(x => x.FieldId).ToList();
        if (ruleFields.Count == 0)
        {
            return true;
        }

        var answers = await AnswersAsync(sdk, run.CaseId, ruleFields.Select(x => x.FieldId).ToList(), ct)
            .ConfigureAwait(false);
        var comment = run.Source == ControlHitSource.Office
            ? run.OfficeNote
            : EventsGrpcService.CommentTextOf(sdkCase.Custom);
        // The office uploads no photo: a RequirePhoto hit of an office registration is always EvidenceMissing.
        var hasPhoto = run.Source != ControlHitSource.Office
                       && (await HasPhotoAsync(sdk, run.CaseId, roundFieldIds, ct).ConfigureAwait(false)
                           || await ControlCaseEvidence.HasFreePhotoAsync(sdk, sdkCase.Custom, ct)
                               .ConfigureAwait(false));
        var evidence = new RuleEvidence(hasPhoto, !string.IsNullOrWhiteSpace(comment));
        var fired = ControlRuleEvaluator.Evaluate(ruleFields.Select(ToRuleField).ToList(), answers, evidence);
        if (fired.Count == 0)
        {
            return true;
        }

        var recorded = (await dbContext.ControlRuleHits.AsNoTracking()
                .Where(x => x.MicrotingSdkCaseId == run.CaseId)
                .Select(x => new { x.FieldId, x.FieldRuleId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.FieldId, x.FieldRuleId))
            .ToHashSet();
        var owed = fired.Where(x => !recorded.Contains((x.FieldId, x.RuleId))).ToList();
        if (owed.Count == 0)
        {
            return true;
        }

        var optionTexts = await OptionTextsAsync(sdk,
            owed.Select(x => facts[x.FieldId]).Where(IsSelect).Select(x => x.FieldId).Distinct().ToList(),
            danishId, ct).ConfigureAwait(false);
        foreach (var rule in owed)
        {
            await InsertAsync(new ControlRuleHit
            {
                ControlTaskLinkId = linkId,
                PropertyId = compliance.PropertyId,
                ComplianceId = run.ComplianceId,
                MicrotingSdkCaseId = run.CaseId,
                FieldId = rule.FieldId,
                FieldRuleId = rule.RuleId,
                Action = rule.Action,
                Source = run.Source,
                EvidenceMissing = rule.EvidenceMissing,
                Text = AnswerText(facts[rule.FieldId], answers.GetValueOrDefault(rule.FieldId), optionTexts)
            }).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// L3: the rules of a submitted logbook entry, on its own local case. The hits carry the entry
    /// (<c>LogbookEntryId</c>), no link and no compliance (both 0). A SendReminder rule is skipped (a Logbook has
    /// none: L1's validator). Never throws: a failure is logged (ids only) and a repeat runs it again; a repeat adds
    /// nothing (the same key).
    /// </summary>
    internal async Task RunEntryAsync(LogbookEntry entry, CancellationToken ct = default)
    {
        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdk = core.DbContextHelper.GetDbContext();
            var caseId = entry.MicrotingSdkCaseId;
            var sdkCase = await sdk.Cases.AsNoTracking()
                .Where(x => x.Id == caseId)
                .Select(x => new { x.CheckListId, x.Custom })
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (caseId <= 0 || sdkCase?.CheckListId is not { } formId)
            {
                return;
            }

            var root = await sdk.CheckLists.AsNoTracking()
                .Where(x => x.Id == formId)
                .Select(x => x.ParentId ?? x.Id)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (!await controlFormFields.IsControlFormAsync(root, ct).ConfigureAwait(false))
            {
                return;
            }

            // A Logbook has no frequency: every field of the form is in the entry.
            var fieldIds = await sdk.Fields.AsNoTracking()
                .Where(f => f.CheckListId == root || f.CheckList.ParentId == root)
                .Select(f => f.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
            var facts = await controlFormFields.ReadAsync(fieldIds, danishId, withRules: true, ct)
                .ConfigureAwait(false);
            var ruleFields = facts.Values
                .Select(x => x with { Rules = x.Rules.Where(r => r.Action != FieldRuleAction.SendReminder).ToList() })
                .Where(x => x.Rules.Count > 0)
                .OrderBy(x => x.FieldId)
                .ToList();
            if (ruleFields.Count == 0)
            {
                return;
            }

            var answers = await AnswersAsync(sdk, caseId, ruleFields.Select(x => x.FieldId).ToList(), ct)
                .ConfigureAwait(false);
            var comment = EventsGrpcService.CommentTextOf(sdkCase.Custom);
            // LB-G5: the entry's free photos count as a photo too.
            var hasPhoto = await HasPhotoAsync(sdk, caseId, fieldIds, ct).ConfigureAwait(false)
                           || await ControlCaseEvidence.HasFreePhotoAsync(sdk, sdkCase.Custom, ct)
                               .ConfigureAwait(false)
                           || await LogbookFreePhotos.AnyAsync(sdk, caseId, ct).ConfigureAwait(false);
            var fired = ControlRuleEvaluator.Evaluate(ruleFields.Select(ToRuleField).ToList(), answers,
                new RuleEvidence(hasPhoto, !string.IsNullOrWhiteSpace(comment)));
            if (fired.Count == 0)
            {
                return;
            }

            var recorded = (await dbContext.ControlRuleHits.AsNoTracking()
                    .Where(x => x.MicrotingSdkCaseId == caseId)
                    .Select(x => new { x.FieldId, x.FieldRuleId })
                    .ToListAsync(ct).ConfigureAwait(false))
                .Select(x => (x.FieldId, x.FieldRuleId))
                .ToHashSet();
            var owed = fired.Where(x => !recorded.Contains((x.FieldId, x.RuleId))).ToList();
            if (owed.Count == 0)
            {
                return;
            }

            var optionTexts = await OptionTextsAsync(sdk,
                owed.Select(x => facts[x.FieldId]).Where(IsSelect).Select(x => x.FieldId).Distinct().ToList(),
                danishId, ct).ConfigureAwait(false);
            foreach (var rule in owed)
            {
                await InsertAsync(new ControlRuleHit
                {
                    ControlTaskLinkId = 0,
                    PropertyId = entry.PropertyId,
                    ComplianceId = 0,
                    LogbookEntryId = entry.Id,
                    MicrotingSdkCaseId = caseId,
                    FieldId = rule.FieldId,
                    FieldRuleId = rule.RuleId,
                    Action = rule.Action,
                    Source = ControlHitSource.App,
                    EvidenceMissing = rule.EvidenceMissing,
                    Text = AnswerText(facts[rule.FieldId], answers.GetValueOrDefault(rule.FieldId), optionTexts)
                }).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            DetachUnsavedHits();
            SentrySdk.CaptureException(e, scope => scope.SetExtra("logbookEntryId", entry.Id));
            logger.LogError(e, "The rule run of logbook entry {LogbookEntryId} (case {CaseId}) failed; a repeat runs it "
                               + "again", entry.Id, entry.MicrotingSdkCaseId);
        }
    }

    /// <summary>One hit; one another request inserted first is skipped and leaves the shared context.</summary>
    private async Task InsertAsync(ControlRuleHit hit)
    {
        try
        {
            if (BeforeInsertAsync != null)
            {
                await BeforeInsertAsync(hit).ConfigureAwait(false);
            }

            await hit.Create(dbContext).ConfigureAwait(false);
        }
        catch (DbUpdateException e) when (AdhocIdempotency.IsDuplicateKey(e))
        {
            dbContext.Entry(hit).State = EntityState.Detached;
            logger.LogInformation(
                "Another request recorded rule {RuleId} of field {FieldId} on case {CaseId} first; skipped",
                hit.FieldRuleId, hit.FieldId, hit.MicrotingSdkCaseId);
        }
    }

    /// <summary>The newest live value row of each field.</summary>
    private static async Task<Dictionary<int, string?>> AnswersAsync(MicrotingDbContext sdk, int caseId,
        IReadOnlyCollection<int> fieldIds, CancellationToken ct) =>
        (await sdk.FieldValues.AsNoTracking()
            .Where(v => v.CaseId == caseId && v.WorkflowState != Removed && v.FieldId != null
                        && fieldIds.Contains(v.FieldId.Value))
            .Select(v => new { v.Id, FieldId = v.FieldId!.Value, v.Value })
            .ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(x => x.FieldId)
        .ToDictionary(g => g.Key, string? (g) => g.MaxBy(x => x.Id)!.Value);

    /// <summary>
    /// A photo of the round: a live value row of a Picture field of the round (<paramref name="roundFieldIds"/>: a
    /// field left out of it does not count) with a live upload. Never the case's photo envelope, and never a
    /// Signature field's upload.
    /// </summary>
    private static Task<bool> HasPhotoAsync(MicrotingDbContext sdk, int caseId,
        IReadOnlyCollection<int> roundFieldIds, CancellationToken ct) =>
        sdk.FieldValues.AsNoTracking().AnyAsync(v =>
            v.CaseId == caseId && v.WorkflowState != Removed && v.UploadedDataId != null
            && v.FieldId != null && roundFieldIds.Contains(v.FieldId.Value)
            && v.Field.FieldType.Type == FieldTypes.Picture
            && sdk.UploadedDatas.Any(u => u.Id == v.UploadedDataId && u.WorkflowState != Removed), ct);

    /// <summary>The Danish text of each option key of the fields: a live option's first, then a removed one's.</summary>
    private static async Task<IReadOnlyDictionary<(int FieldId, string Key), string>> OptionTextsAsync(
        MicrotingDbContext sdk, IReadOnlyCollection<int> fieldIds, int languageId, CancellationToken ct)
    {
        if (fieldIds.Count == 0)
        {
            return NoOptionTexts;
        }

        return (await sdk.FieldOptionTranslations.AsNoTracking()
                .Where(t => t.LanguageId == languageId && fieldIds.Contains(t.FieldOption.FieldId))
                .Select(t => new
                {
                    t.FieldOption.FieldId, t.FieldOption.Key, IsRemoved = t.FieldOption.WorkflowState == Removed,
                    t.Id, t.Text
                })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => !string.IsNullOrEmpty(x.Key) && !string.IsNullOrEmpty(x.Text))
            .GroupBy(x => (x.FieldId, x.Key))
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.IsRemoved).ThenBy(x => x.Id).First().Text);
    }

    private static bool IsSelect(ControlFieldFacts field) =>
        field.FieldType is FieldTypes.SingleSelect or FieldTypes.MultiSelect;

    private static RuleField ToRuleField(ControlFieldFacts field) => new(field.FieldId, field.FieldType,
        Limit(field.MinValue), Limit(field.MaxValue), field.Rules);

    private static decimal? Limit(string? text) =>
        ControlRuleEvaluator.TryParseNumber(text, out var value) ? value : null;

    /// <summary>
    /// The answer as a person reads it: a select's option texts in Danish (a key without one stays the key), "Ja" /
    /// "Nej" for a CheckBox, a Number with its unit; at most <see cref="TextLength"/> characters.
    /// </summary>
    internal static string AnswerText(ControlFieldFacts field, string? answer,
        IReadOnlyDictionary<(int FieldId, string Key), string> optionTexts)
    {
        var text = field.FieldType switch
        {
            FieldTypes.CheckBox => answer == ComplianceTemplateValidator.CheckBoxChecked ? CheckedText : UncheckedText,
            FieldTypes.SingleSelect or FieldTypes.MultiSelect => string.Join(", ",
                (answer ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(key => optionTexts.GetValueOrDefault((field.FieldId, key)) ?? key)),
            FieldTypes.Number when !string.IsNullOrEmpty(field.Unit) && !string.IsNullOrEmpty(answer) =>
                $"{answer} {field.Unit}",
            _ => answer ?? string.Empty
        };
        return text.Length > TextLength ? text[..TextLength] : text;
    }

    /// <summary>After a failure: no hit (or its version) this run added may stay Added in the shared context.</summary>
    private void DetachUnsavedHits()
    {
        try
        {
            foreach (var entry in dbContext.ChangeTracker.Entries()
                         .Where(x => x.State == EntityState.Added
                                     && x.Entity is ControlRuleHit or ControlRuleHitVersion)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not detach the unsaved control rule hits");
        }
    }
}
