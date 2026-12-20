#nullable enable
using System;
using System.Linq;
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
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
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
    ILogger<ComplianceOfficeRegistrationService> logger) : IComplianceOfficeRegistrationService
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
            return await FinishRegisteredAsync(caseId, ct).ConfigureAwait(false);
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

        return await FinishAsync(caseId, alreadyRegistered: false,
            recorded ? [] : [localization.GetString(Errors.RecordFailed)]).ConfigureAwait(false);
    }

    /// <summary>The repeat of a registered round (see <see cref="IComplianceOfficeRegistrationService.RegisterAsync"/>).</summary>
    private async Task<OperationDataResult<OfficeRegistrationResultModel>> FinishRegisteredAsync(int caseId,
        CancellationToken ct)
    {
        OperationDataResult<OfficeRegistrationResultModel>? finished = null;
        await WithOfficeLockAsync(caseId,
            async () => finished = await FinishAsync(caseId, alreadyRegistered: true, []).ConfigureAwait(false),
            ct).ConfigureAwait(false);
        return finished!;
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
