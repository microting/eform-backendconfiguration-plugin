#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Errors = BackendConfiguration.Pn.Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationErrors;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// "Opret opfølgninger igen" (Task 7b): a round the office registered whose follow-up could not be made reports
/// <see cref="ControlRoundModel.FollowUpsPending"/> on the Status tab, and the button posts the registration again
/// (the repeat path, which makes only the missing follow-ups). The button's body is the one the Angular service sends:
/// no worker (site 0), so a round the office has not registered is refused and never registered by it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class OfficeRegistrationFollowUpRetryTests : ComplianceStatusTestBase
{
    /// <summary>A Wednesday, well in the past.</summary>
    private static readonly DateTime Today = new(2025, 2, 12, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime D(int month, int day) => new(2025, month, day, 0, 0, 0, DateTimeKind.Utc);

    private sealed record OfficeControl(int LinkId, int PlanningId);

    [SetUp]
    public async Task OfficeTenant()
    {
        await UseRecordedAdhocSettingsAsync();
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        await RequestAsync((IUserService user) =>
        {
            user.GetCurrentUserFullName().Returns(Task.FromResult("Ole Kontor"));
            return Task.FromResult(0);
        });
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A running control on the tenant's property whose template has a required number "Aflæst".</summary>
    private async Task<OfficeControl> ControlAsync()
    {
        var name = $"Retry {Guid.NewGuid():N}"[..20];
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = name, Type = ControlTemplateType.ScheduledControl
        }));
        Assert.That(created.Success, Is.True, created.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
        model.Fields =
        [
            new ComplianceFieldModel
            {
                FieldType = FieldTypes.Number, Required = true,
                Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = "Aflæst" }]
            }
        ];
        var saved = await TemplatesAsync(x => x.UpdateAsync(model.Id, model));
        Assert.That(saved.Success, Is.True, saved.Message);

        var group = await SeedWorkerTagAsync($"Hold {name}", PropertyId, SiteId);
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, created.Model, group);
        return new OfficeControl(linkId, planningId);
    }

    private async Task<int> AflaestAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var checkListId = await sdk.Cases.Where(x => x.Id == caseId).Select(x => x.CheckListId).SingleAsync();
        return await (from field in sdk.Fields
                      join page in sdk.CheckLists on field.CheckListId equals page.Id
                      join text in sdk.FieldTranslations on field.Id equals text.FieldId
                      where page.ParentId == checkListId && text.LanguageId == DanishLanguageId && text.Text == "Aflæst"
                      select field.Id)
            .SingleAsync();
    }

    private Task<T> OfficeAsync<T>(Func<IComplianceOfficeRegistrationService, Task<T>> call,
        Action<ComplianceOfficeRegistrationService>? configure = null) =>
        RequestAsync((IComplianceOfficeRegistrationService x) =>
        {
            var service = (ComplianceOfficeRegistrationService)x;
            service.UtcNow = () => Today.AddHours(10);
            configure?.Invoke(service);
            return call(x);
        });

    /// <summary>The first registration, from the dialog: worker, done date and one deviation on "Aflæst".</summary>
    private async Task<OfficeRegistrationResultModel> RegisterWithDeviationAsync(int complianceId, int fieldId)
    {
        var answer = await OfficeAsync(x => x.RegisterAsync(complianceId, new OfficeRegistrationModel
        {
            SiteId = SiteId, DoneDate = D(2, 11),
            Answers = [new OfficeRegistrationAnswerModel
            {
                FieldId = fieldId, Value = "3", Deviation = true, DeviationNote = "Utæt"
            }]
        }, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    /// <summary>
    /// "Opret opfølgninger igen", as compliance-office-registration.service.ts posts it
    /// (<c>OFFICE_FOLLOW_UP_RETRY_BODY</c>): no worker, no answers.
    /// </summary>
    private static OfficeRegistrationModel RetryBody() => new()
    {
        SiteId = 0, DoneDate = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), Note = null, Answers = []
    };

    private async Task<OfficeRegistrationResultModel> RetryAsync(int complianceId)
    {
        var answer = await OfficeAsync(x => x.RegisterAsync(complianceId, RetryBody(), CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    private async Task<ControlRoundModel> RoundAsync(int linkId, int complianceId)
    {
        var answer = await RequestAsync((IComplianceStatusService x) =>
        {
            ((ComplianceStatusService)x).UtcNow = () => Today.AddHours(10);
            return x.GetRoundsAsync(linkId, D(2, 1), D(2, 28), CancellationToken.None);
        });
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model.Rounds.Single(x => x.ComplianceId == complianceId);
    }

    private static async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys);
        }

        Assert.Fail("the call was not refused");
        return default;
    }

    private static Task<int> FollowUpsOfAsync(BackendConfigurationPnDbContext db, int complianceId) =>
        db.AdhocTasks.CountAsync(x => x.SourceRef != null && x.SourceRef.StartsWith($"ctl:{complianceId}:"));

    private async Task<string> WrittenAsync(int complianceId, int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var registrations = await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == caseId);
        var hits = await db.ControlRuleHits.AsNoTracking().Where(x => x.ComplianceId == complianceId)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.AdhocTaskId, x.Version }).ToListAsync();
        var sdkCase = await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.Id == caseId)
            .Select(x => new { x.Status, x.Version, x.SiteId }).SingleAsync();
        return $"registrations={registrations} hits={string.Join(";", hits)} tasks={await FollowUpsOfAsync(db,
            complianceId)} case={sdkCase}";
    }

    // ------------------------------------------------------------------ the tests

    [Test]
    public async Task Retry_FollowUpFailed_PendingUntilTheRetryMakesItOnce()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var field = await AflaestAsync(round.CaseId);
        FollowUpsFail = true;
        var failed = await RegisterWithDeviationAsync(round.ComplianceId, field);
        Assert.That(failed.FollowUpTaskIds, Is.Empty);

        var before = await RoundAsync(control.LinkId, round.ComplianceId);
        Assert.That((before.Done, before.RegisteredByOffice, before.FollowUpsPending, before.CanRegister),
            Is.EqualTo((true, true, true, false)));
        Assert.That(before.Deviations.Single().AdhocTaskId, Is.Null);

        FollowUpsFail = false;
        var calls = FollowUpCalls;
        var retried = await RetryAsync(round.ComplianceId);

        Assert.That((retried.AlreadyRegistered, retried.CaseId), Is.EqualTo((true, round.CaseId)));
        Assert.That(retried.FollowUpTaskIds, Has.Count.EqualTo(1));
        Assert.That(retried.Warnings, Is.Empty);
        Assert.That(FollowUpCalls, Is.EqualTo(calls + 1), "the missing follow-up was asked for once");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await FollowUpsOfAsync(db, round.ComplianceId), Is.EqualTo(1));
            Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
                Is.EqualTo(1), "the retry registers nothing again");
        }

        var after = await RoundAsync(control.LinkId, round.ComplianceId);
        Assert.That(after.FollowUpsPending, Is.False);
        Assert.That(after.Deviations.Single().AdhocTaskId, Is.EqualTo(retried.FollowUpTaskIds[0]));

        // A second retry (the button is gone, but a stale panel may still post): nothing more is made.
        var written = await WrittenAsync(round.ComplianceId, round.CaseId);
        calls = FollowUpCalls;
        var second = await RetryAsync(round.ComplianceId);

        Assert.That(second.FollowUpTaskIds, Is.EqualTo(retried.FollowUpTaskIds));
        Assert.That(second.Warnings, Is.Empty);
        Assert.That(FollowUpCalls, Is.EqualTo(calls), "no follow-up was asked for again");
        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(written));
    }

    [Test]
    public async Task Retry_FollowUpFailsAgain_StillPending_WithTheWarning()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var field = await AflaestAsync(round.CaseId);
        FollowUpsFail = true;
        await RegisterWithDeviationAsync(round.ComplianceId, field);

        var retried = await RetryAsync(round.ComplianceId);

        var warning = await RequestAsync((IBackendConfigurationLocalizationService x) =>
            Task.FromResult(x.GetString(Errors.FollowUpFailed)));
        Assert.That(retried.Warnings, Is.EqualTo(new[] { warning }));
        Assert.That(retried.FollowUpTaskIds, Is.Empty);
        Assert.That((await RoundAsync(control.LinkId, round.ComplianceId)).FollowUpsPending, Is.True);
    }

    [Test]
    public async Task Retry_NothingPending_Answers200WithoutWarnings_MakesNothing()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var field = await AflaestAsync(round.CaseId);
        var registered = await RegisterWithDeviationAsync(round.ComplianceId, field);
        Assert.That((await RoundAsync(control.LinkId, round.ComplianceId)).FollowUpsPending, Is.False,
            "the follow-up was made at once");
        var written = await WrittenAsync(round.ComplianceId, round.CaseId);
        var calls = FollowUpCalls;

        var retried = await RetryAsync(round.ComplianceId);

        Assert.That(retried.AlreadyRegistered, Is.True);
        Assert.That(retried.FollowUpTaskIds, Is.EqualTo(registered.FollowUpTaskIds));
        Assert.That(retried.Warnings, Is.Empty);
        Assert.That(FollowUpCalls, Is.EqualTo(calls));
        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(written));
    }

    [Test]
    public async Task Pending_OnlyOnARoundTheOfficeRegistered()
    {
        var control = await ControlAsync();
        var open = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 3));
        var byApp = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 5), done: true);

        Assert.That((await RoundAsync(control.LinkId, open.ComplianceId)).FollowUpsPending, Is.False);
        Assert.That((await RoundAsync(control.LinkId, byApp.ComplianceId)).FollowUpsPending, Is.False);
    }

    /// <summary>The button's body never registers a round: without a worker the registration is refused.</summary>
    [Test]
    public async Task RetryBody_OnARoundNotRegistered_Refused_NothingWritten()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var before = await WrittenAsync(round.ComplianceId, round.CaseId);

        var (code, keys) = await RefusalAsync(() =>
            OfficeAsync(x => x.RegisterAsync(round.ComplianceId, RetryBody(), CancellationToken.None)));

        Assert.That((code, keys.Single()), Is.EqualTo((400, Errors.WorkerNotOnProperty)));
        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(before));
    }

    /// <summary>The retry runs under the round's lock: while another holds it, 409 "busy" and nothing is made.</summary>
    [Test]
    public async Task Retry_RoundLocked_Answers409Busy_NothingMade()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var field = await AflaestAsync(round.CaseId);
        FollowUpsFail = true;
        await RegisterWithDeviationAsync(round.ComplianceId, field);
        FollowUpsFail = false;
        var before = await WrittenAsync(round.ComplianceId, round.CaseId);
        var calls = FollowUpCalls;

        await using var holder = CreateFreshBackendConfigurationDbContext();
        await holder.Database.OpenConnectionAsync();
        var lockName = ComplianceNamedLocks.OfficeLockNameFor(
            await ComplianceNamedLocks.DatabaseNameAsync(holder, CancellationToken.None), round.CaseId);
        Assert.That((await holder.Database.SqlQueryRaw<int?>("SELECT GET_LOCK({0}, 0) AS `Value`", lockName)
            .ToListAsync()).Single(), Is.EqualTo(1));
        try
        {
            var (code, keys) = await RefusalAsync(() => OfficeAsync(
                x => x.RegisterAsync(round.ComplianceId, RetryBody(), CancellationToken.None),
                service => service.LockTimeoutSeconds = 1));

            Assert.That((code, keys.Single()), Is.EqualTo((409, Errors.Busy)));
            Assert.That(FollowUpCalls, Is.EqualTo(calls));
            Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(before));
        }
        finally
        {
            await holder.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", lockName);
            await holder.Database.CloseConnectionAsync();
        }

        Assert.That((await RetryAsync(round.ComplianceId)).FollowUpTaskIds, Has.Count.EqualTo(1),
            "once the lock is free the retry makes it");
    }

    [Test]
    public async Task Retry_ModuleOff_Answers404()
    {
        await SwitchOffAsync();
        var (code, keys) = await RefusalAsync(() =>
            OfficeAsync(x => x.RegisterAsync(1, RetryBody(), CancellationToken.None)));
        Assert.That((code, keys.Single()), Is.EqualTo((404, ComplianceRolloutErrors.ModuleOff)));
    }
}
