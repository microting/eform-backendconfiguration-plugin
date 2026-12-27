#nullable enable
using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Errors = BackendConfiguration.Pn.Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationErrors;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <inheritdoc />
/// <remarks>
/// The round is registered through today's <see cref="IBackendConfigurationCompliancesService.Update"/>, unchanged,
/// with the compliance page's source: the worker and the done date go on the SDK case as when the worker answers.
/// The registrar is only in <c>ControlOfficeRegistrations</c>; a deviation only in <c>ControlRuleHits</c>. Both are
/// written after the reply succeeded and never fail the request (a failure answers 200 with a warning). The unique
/// key of a hit is the follow-up's idempotency guard: a follow-up that fails leaves its hit without an Adhoc task,
/// and the next POST makes it. This file holds the checks and the order; the round, its form and the writes after
/// the reply are in the partial files beside it.
/// </remarks>
internal sealed partial class ComplianceOfficeRegistrationService(
    BackendConfigurationPnDbContext dbContext,
    ItemsPlanningPnDbContext itemsPlanningDbContext,
    IEFormCoreService coreHelper,
    IUserService userService,
    IBackendConfigurationCompliancesService compliancesService,
    IBackendConfigurationAdhocService adhocService,
    IBackendConfigurationLocalizationService localization,
    ILogger<ComplianceOfficeRegistrationService> logger,
    // Part 4b: the answer rules run on the registered answers. Null (fixtures only) runs no rules, as in 4a.
    IControlRuleRunner? controlRuleRunner = null,
    // Part 4b (final review I2): the retry of a round the app completed finishes its owed rule follow-ups. Null
    // (fixtures only) refuses that retry as before (409 "already done").
    IControlRuleConsequences? controlRuleConsequences = null) : IComplianceOfficeRegistrationService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Clock seam: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Test seam: runs after every check and before the round's lock is taken.</summary>
    internal Func<Task>? BeforeReply { get; set; }

    /// <summary>Seconds a second registration of the same round waits for the first (a test shortens it).</summary>
    internal int LockTimeoutSeconds { get; set; } = 30;

    // ------------------------------------------------------------------ the dialog

    public async Task<OperationDataResult<OfficeRegistrationFormModel>> GetAsync(int complianceId,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var compliance = await ComplianceAsync(complianceId, ct).ConfigureAwait(false);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var round = await RoundAsync(compliance, sdk, ct).ConfigureAwait(false);
        if (round.State is ControlEffectiveState.Closed or ControlEffectiveState.DeletedOutside)
        {
            throw ComplianceRequestException.NotFound(Errors.RoundNotFound);
        }

        var caseId = compliance.MicrotingSdkCaseId;
        if (caseId <= 0)
        {
            throw ComplianceRequestException.Conflict(Errors.NotDeployed);
        }

        var form = await FormAsync(core, sdk, caseId, ct).ConfigureAwait(false);
        var workers = await WorkersAsync(compliance.PropertyId, sdk, ct).ConfigureAwait(false);
        return new OperationDataResult<OfficeRegistrationFormModel>(true, new OfficeRegistrationFormModel
        {
            ComplianceId = compliance.Id,
            PropertyId = compliance.PropertyId,
            PropertyName = round.PropertyName,
            ControlName = round.ControlName,
            PlannedDate = compliance.Deadline.Date,
            DefaultWorkerSiteId = await DefaultWorkerAsync(round.Link, workers, ct).ConfigureAwait(false),
            Workers = workers,
            Fields = form.Fields,
            AlreadyRegistered = await RegisteredAsync(caseId, ct).ConfigureAwait(false)
        });
    }

    // ------------------------------------------------------------------ the registration

    public async Task<OperationDataResult<OfficeRegistrationResultModel>> RegisterAsync(int complianceId,
        OfficeRegistrationModel model, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var compliance = await ComplianceAsync(complianceId, ct).ConfigureAwait(false);
        var caseId = compliance.MicrotingSdkCaseId;

        // A round the office registered is done (its Compliance row removed): finish what is missing, before the
        // "already done" refusal below can answer.
        if (caseId > 0 && await RegisteredAsync(caseId, ct).ConfigureAwait(false))
        {
            return await FinishRegisteredAsync(caseId, compliance.Id, ct).ConfigureAwait(false);
        }

        // Part 4b (final review I2): a round the app completed, with a rule follow-up still owed. The app never sends
        // a completion that succeeded again, so "Opret opfølgninger igen" is the hit's retry.
        if (await AppFollowUpsRetryableAsync(compliance, ct).ConfigureAwait(false))
        {
            return await FinishAppRoundAsync(caseId, ct).ConfigureAwait(false);
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var round = await RoundAsync(compliance, sdk, ct).ConfigureAwait(false);
        if (round.State is ControlEffectiveState.Closed or ControlEffectiveState.DeletedOutside)
        {
            throw ComplianceRequestException.NotFound(Errors.RoundNotFound);
        }

        // These four refusals are the Status tab's CanRegister rule (ComplianceStatusService.MayRegister), each with
        // its own answer.
        var sdkCase = caseId <= 0
            ? null
            : await sdk.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == caseId, ct).ConfigureAwait(false);
        if (compliance.WorkflowState == Removed || sdkCase is { Status: 100 })
        {
            throw ComplianceRequestException.Conflict(Errors.AlreadyDone);
        }

        if (sdkCase == null)
        {
            throw ComplianceRequestException.Conflict(Errors.NotDeployed);
        }

        var today = ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());
        if (compliance.Deadline.Date > today)
        {
            throw ComplianceRequestException.BadRequest(Errors.FutureTask);
        }

        // A date only ("yyyy-MM-dd", or midnight UTC): a time or an offset would move the day.
        if (model.DoneDate.TimeOfDay != TimeSpan.Zero || model.DoneDate.Kind == DateTimeKind.Local)
        {
            throw ComplianceRequestException.BadRequest(Errors.DoneDateInvalid);
        }

        if (model.DoneDate.Date > today)
        {
            throw ComplianceRequestException.BadRequest(Errors.DoneDateInFuture);
        }

        if (!await WorksOnPropertyAsync(model.SiteId, compliance.PropertyId, sdk, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(Errors.WorkerNotOnProperty);
        }

        var form = await FormAsync(core, sdk, caseId, ct).ConfigureAwait(false);
        var answers = OfficeAnswerValidator.Validate(form.Fields, model.Answers, model.Note);
        if (answers.Errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(answers.Errors
                .Select(e => e.Label == null ? localization.GetString(e.Key) : $"{e.Label}: {localization.GetString(e.Key)}")
                .Distinct()
                .ToList());
        }

        var reply = new ReplyRequest
        {
            Id = caseId,
            ExtraId = compliance.Id,
            SiteId = model.SiteId,
            DoneAt = DateTime.SpecifyKind(model.DoneDate.Date, DateTimeKind.Utc),
            IsDoneAtEditable = true,
            ElementList = form.Reply.ElementList.Select(e => EditRequest(e, answers.Values, form.FieldValueIds))
                .ToList()
        };

        // The registrar is read before the reply: after it the round is done, and nothing may throw outside the record.
        var registrar = await RegistrarAsync().ConfigureAwait(false);
        if (BeforeReply != null)
        {
            await BeforeReply().ConfigureAwait(false);
        }

        var recorded = false;
        // GET_LOCK is node-local (Galera) and ends with its connection (a transient reconnect inside the body); the
        // live re-read below and Update's own WorkflowState filter remain the backstop in both cases.
        await WithOfficeLockAsync(caseId, async () =>
        {
            // A second POST of the same round that passed the checks above while the first was replying.
            if (!await dbContext.Compliances.AsNoTracking()
                    .AnyAsync(x => x.Id == compliance.Id && x.WorkflowState != Removed, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.Conflict(Errors.AlreadyDone);
            }

            var replied = await compliancesService.Update(reply, ComplianceFutureTaskGuard.ComplianceSource)
                .ConfigureAwait(false);
            if (!replied.Success)
            {
                throw new ComplianceRequestException(StatusCodes.Status409Conflict, [replied.Message]);
            }

            // The round is done from here: nothing after this line may fail the request, nor be cancelled.
            recorded = await RecordAsync(round.Link.Id, compliance, registrar, model.Note, answers.Deviations).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        var finished = await FinishAsync(caseId, alreadyRegistered: false,
            recorded ? [] : [localization.GetString(Errors.RecordFailed)]).ConfigureAwait(false);
        // Part 4b: the rules run after the office's own follow-ups and outside the lock, as those follow-ups are: the
        // round is done and its answers stored, so the rules read what was registered, and each rule follow-up is
        // guarded by its hit's own claim, not by the lock.
        return await WithRulesAsync(finished, caseId, compliance.Id, model.Note?.Trim()).ConfigureAwait(false);
    }

    /// <summary>
    /// Part 4b: the answer rules on the registered answers, with the note as the comment, after the office's own
    /// follow-ups. Their follow-ups are not assigned and their reminder goes to the chosen worker. Never fails the
    /// request: a rule follow-up still owed afterwards adds 4a's "follow-up failed" warning, as the Status tab's
    /// retry button (FollowUpsPending) shows it. Without a runner the answer is 4a's.
    /// </summary>
    private async Task<OperationDataResult<OfficeRegistrationResultModel>> WithRulesAsync(
        OperationDataResult<OfficeRegistrationResultModel> finished, int caseId, int complianceId, string? note)
    {
        if (controlRuleRunner == null)
        {
            return finished;
        }

        try
        {
            await controlRuleRunner.RunAsync(new ControlRuleRun(caseId, complianceId, ControlHitSource.Office,
                string.IsNullOrEmpty(note) ? null : note), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Identifiers only, as the follow-ups' failures: the note is free text.
            SentrySdk.CaptureException(e, scope =>
            {
                scope.SetExtra("caseId", caseId);
                scope.SetExtra("complianceId", complianceId);
            });
            logger.LogError(e, "The control rule run of the office registration of case {CaseId} failed", caseId);
        }

        if (await RuleFollowUpsOwedAsync(caseId, ControlFollowUpRules.Owed).ConfigureAwait(false))
        {
            var warning = localization.GetString(Errors.FollowUpFailed);
            if (!finished.Model.Warnings.Contains(warning))
            {
                finished.Model.Warnings.Add(warning);
            }
        }

        return finished;
    }

    /// <summary>
    /// True when a rule hit of the case that <paramref name="owed"/> picks (the office's, or the app's) still has no
    /// follow-up and no finisher is making it (or that could not be read). A hit whose claim is fresh (<see cref="ControlRuleConsequences.StaleClaimAfter"/>) is being made by
    /// another request; one at version 1 is unclaimed, and a released or stale claim waits for the next finish.
    /// </summary>
    private async Task<bool> RuleFollowUpsOwedAsync(int caseId, Expression<Func<ControlRuleHit, bool>> owed)
    {
        try
        {
            var staleBefore = UtcNow() - ControlRuleConsequences.StaleClaimAfter;
            return await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                .Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId > 0
                            && (x.Version == 1 || x.UpdatedAt < staleBefore))
                .AnyAsync(owed, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The rule follow-ups of case {CaseId} could not be read", caseId);
            return true;
        }
    }

    /// <summary>The repeat of a registered round (see <see cref="IComplianceOfficeRegistrationService.RegisterAsync"/>).</summary>
    private async Task<OperationDataResult<OfficeRegistrationResultModel>> FinishRegisteredAsync(int caseId,
        int complianceId, CancellationToken ct)
    {
        OperationDataResult<OfficeRegistrationResultModel>? finished = null;
        await WithOfficeLockAsync(caseId, async () =>
        {
            finished = await FinishAsync(caseId, alreadyRegistered: true, []).ConfigureAwait(false);
            // Part 4b: 4a's retry button ("Opret opfølgninger igen") also finishes the rule consequences a failure
            // left. Under the lock with 4a's repeat, as the repeat's follow-ups are made there; the note stored by the
            // first POST is the comment, since a repeat sends none.
            if (controlRuleRunner != null)
            {
                finished = await WithRulesAsync(finished, caseId, complianceId,
                    await StoredNoteAsync(caseId).ConfigureAwait(false)).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return finished!;
    }

    /// <summary>
    /// True for a round that is done (its Compliance row removed, or its case answered) and has an app rule hit whose
    /// follow-up is owed (<see cref="ControlFollowUpRules.AppOwed"/>), when there are consequences to finish it with.
    /// </summary>
    private async Task<bool> AppFollowUpsRetryableAsync(Compliance compliance, CancellationToken ct)
    {
        var caseId = compliance.MicrotingSdkCaseId;
        if (caseId <= 0 || controlRuleConsequences == null
            || !await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null).Where(x => x.MicrotingSdkCaseId == caseId)
                .AnyAsync(ControlFollowUpRules.AppOwed, ct).ConfigureAwait(false))
        {
            return false;
        }

        if (compliance.WorkflowState == Removed)
        {
            return true;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Cases.AsNoTracking().AnyAsync(x => x.Id == caseId && x.Status == 100, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The retry of an app round: the rule consequences' own finish (each follow-up claimed per hit, so made once),
    /// under the round's lock as the registered repeat is. Never fails: a follow-up still owed afterwards is 4a's
    /// "follow-up failed" warning. The answer lists the round's rule follow-ups; nothing was registered.
    /// </summary>
    private async Task<OperationDataResult<OfficeRegistrationResultModel>> FinishAppRoundAsync(int caseId,
        CancellationToken ct)
    {
        await WithOfficeLockAsync(caseId,
            () => controlRuleConsequences!.FinishAsync(caseId, CancellationToken.None), ct).ConfigureAwait(false);

        var result = new OfficeRegistrationResultModel { CaseId = caseId, AlreadyRegistered = true };
        try
        {
            result.FollowUpTaskIds = await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                .Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId > 0 && x.WorkflowState != Removed
                            && x.Action == FieldRuleAction.CreateFollowUp && x.AdhocTaskId != null)
                .OrderBy(x => x.Id)
                .Select(x => x.AdhocTaskId!.Value)
                .ToListAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The rule follow-ups of case {CaseId} could not be read", caseId);
        }

        if (await RuleFollowUpsOwedAsync(caseId, ControlFollowUpRules.AppOwed).ConfigureAwait(false))
        {
            result.Warnings.Add(localization.GetString(Errors.FollowUpFailed));
        }

        return new OperationDataResult<OfficeRegistrationResultModel>(true, result);
    }

    /// <summary>The note the registration stored (the comment evidence of its rules); null when it has none.</summary>
    private async Task<string?> StoredNoteAsync(int caseId)
    {
        try
        {
            return await dbContext.ControlOfficeRegistrations.AsNoTracking()
                .Where(x => x.MicrotingSdkCaseId == caseId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => x.Note)
                .FirstOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The note of the office registration of case {CaseId} could not be read", caseId);
            return null;
        }
    }

    /// <summary>Runs <paramref name="body"/> under the round's office lock; 409 "busy" while another holds it.</summary>
    private async Task WithOfficeLockAsync(int caseId, Func<Task> body, CancellationToken ct)
    {
        var lockName = ComplianceNamedLocks.OfficeLockNameFor(
            await ComplianceNamedLocks.DatabaseNameAsync(dbContext, ct).ConfigureAwait(false), caseId);
        if (!await ComplianceNamedLocks.WithNamedLockAsync(dbContext, lockName, LockTimeoutSeconds, body, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(Errors.Busy);
        }
    }

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}
